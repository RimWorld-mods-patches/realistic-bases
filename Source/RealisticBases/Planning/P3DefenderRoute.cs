using System;
using System.Collections.Generic;
using System.Linq;

namespace RealisticBases.Planning
{
    public sealed class P3DefenderRouteAudit
    {
        internal P3DefenderRouteAudit(bool allowed, string reason, int cells, int exterior, int exposed)
        {
            Allowed = allowed; Reason = reason; Cells = cells; Exterior = exterior; Exposed = exposed;
        }
        public bool Allowed { get; }
        public string Reason { get; }
        public int Cells { get; }
        public int Exterior { get; }
        public int Exposed { get; }
    }

    // Check every cell of the actual path, including the transfer across a
    // gate. A covered endpoint alone says nothing about the route to it.
    public static class P3DefenderRoute
    {
        // Full multi-layer compounds can require a longer internal walk. Keep
        // the same finite limit in generation preflight and live assignments.
        public const int MaximumCells = 160;
        public const int MaximumExteriorCells = 12;
        public const int MaximumExposedCells = 8;
        // Supplying an exterior emplacement is not a post-to-post combat
        // transfer. Keep it on declared corridors with bounded exposure, but
        // allow the short wrap around a bastion/field corner.
        public const int MaximumServiceExteriorCells = 32;
        // Bound both the search frontier and the more expensive native queries.
        private const int MaximumServiceLabels = 32768;
        private const int MaximumServiceNativeQueries = 128;

        // Native eight-way movement rounds the corners of cardinal planner
        // routes. Declare one cell of legal clearance, not an entire exterior
        // rectangle. Exposure and aggregate route limits remain authoritative.
        public static IReadOnlyList<GridPoint> TransitEnvelope(TerrainSnapshot terrain,
            IEnumerable<GridPoint> routes, IEnumerable<GridPoint> opaque)
        {
            var blockers = new HashSet<GridPoint>(opaque ?? Enumerable.Empty<GridPoint>());
            var result = new HashSet<GridPoint>(routes ?? Enumerable.Empty<GridPoint>());
            foreach (GridPoint c in result.ToArray())
                for (int x = -1; x <= 1; x++)
                    for (int z = -1; z <= 1; z++)
                    {
                        GridPoint n = new GridPoint(c.X + x, c.Z + z);
                        if (terrain.InBounds(n) && terrain[n].Has(TerrainTraits.Standable) &&
                            !terrain[n].Has(TerrainTraits.Water) && !blockers.Contains(n)) result.Add(n);
                    }
            return result.OrderBy(c => c).ToList().AsReadOnly();
        }

        // Validate complete native paths through a small declared gateway set.
        // A defender on another front must enter through its local gate before
        // crossing the compound; the destination gate alone is not sufficient.
        public static GridPoint? NextWaypoint(GridPoint from, GridPoint destination, GridPoint center,
            GridPoint? destinationGate, IEnumerable<GridPoint> entryGates,
            Func<GridPoint, GridPoint, IReadOnlyList<GridPoint>> nativePath,
            IReadOnlyCollection<GridPoint> defended, IReadOnlyCollection<GridPoint> interior,
            IEnumerable<GridPoint> hostileCells, IReadOnlyCollection<GridPoint> opaque, Action<int> reportLength = null)
        {
            var gates = (entryGates ?? Enumerable.Empty<GridPoint>()).Distinct()
                // Nearby sally ports can all lead to forbidden shortcuts. The
                // farther compound/field gate may be the only legal crossing.
                // Search the finite declared gateway set; retain full-route
                // area, length and exposure checks below.
                .OrderBy(g => Math.Abs(g.X - from.X) + Math.Abs(g.Z - from.Z)).ThenBy(g => g).ToArray();
            var chains = new List<GridPoint[]> { new[] { destination } };
            GridPoint exit = destinationGate ?? destination;
            chains.Add(new[] { exit, destination });
            chains.Add(new[] { center, exit, destination });
            foreach (GridPoint entry in gates)
            {
                chains.Add(new[] { entry, exit, destination });
                chains.Add(new[] { entry, center, exit, destination });
            }
            var cache = new Dictionary<Tuple<GridPoint, GridPoint>, IReadOnlyList<GridPoint>>();
            GridPoint? best = null;
            int bestLength = int.MaxValue;
            foreach (GridPoint[] candidate in chains)
            {
                GridPoint[] chain = candidate.TakeWhile(c => !c.Equals(destination)).Concat(new[] { destination })
                    .Where(c => !c.Equals(from)).Distinct().ToArray();
                if (chain.Length == 0) continue;
                var full = new List<GridPoint>();
                GridPoint current = from;
                bool found = true;
                foreach (GridPoint next in chain)
                {
                    var key = Tuple.Create(current, next);
                    if (!cache.TryGetValue(key, out IReadOnlyList<GridPoint> leg)) cache[key] = leg = nativePath(current, next);
                    if (leg == null || leg.Count == 0 || !leg[0].Equals(current) || !leg[leg.Count - 1].Equals(next))
                    { found = false; break; }
                    full.AddRange(full.Count == 0 ? leg : leg.Skip(1));
                    if (full.Count > MaximumCells) { found = false; break; }
                    current = next;
                }
                // Check aggregate length, exposure and outside crossings, not
                // just individually safe legs whose totals could exceed limits.
                if (!found || full.Count >= bestLength || !Audit(full, defended, interior, hostileCells, opaque).Allowed) continue;
                bestLength = full.Count;
                best = chain[0];
            }
            reportLength?.Invoke(best.HasValue ? bestLength : 0);
            return best;
        }

        // Native shortest paths may cut across undeclared exterior cells even
        // when a legal service corridor exists. Search only declared walkable
        // cells, then choose a progressing native leg whose complete remainder
        // still satisfies the same aggregate movement/exposure limits.
        public static GridPoint? ServiceDetour(GridPoint from, IEnumerable<GridPoint> destinations,
            Func<GridPoint, bool> walkable, Func<GridPoint, GridPoint, IReadOnlyList<GridPoint>> nativePath,
            IReadOnlyCollection<GridPoint> defended, IReadOnlyCollection<GridPoint> interior,
            IEnumerable<GridPoint> hostileCells, IReadOnlyCollection<GridPoint> opaque,
            int maximumExterior = MaximumExteriorCells)
        {
            var area = new HashSet<GridPoint>(defended);
            var goals = new HashSet<GridPoint>(destinations.Where(c => !c.Equals(from)));
            goals.IntersectWith(area);
            if (!area.Contains(from) || goals.Count == 0) return null;

            var interiorSet = new HashSet<GridPoint>(interior ?? Enumerable.Empty<GridPoint>());
            var blockers = new HashSet<GridPoint>(opaque ?? Enumerable.Empty<GridPoint>());
            var enemies = (hostileCells ?? Enumerable.Empty<GridPoint>()).ToArray();
            var start = new ServiceLabel(from, null, interiorSet.Contains(from) ? 0 : 1, ExposureAt(from));
            if (start.Exterior > maximumExterior) return null;

            // A null entry is a non-walkable cell. Cache the lower bound on
            // first encounter so only cells reached by the search are measured.
            var exposureByCell = new Dictionary<GridPoint, int?> { [from] = start.Exposed };
            var labelsByCell = new Dictionary<GridPoint, List<ServiceLabel>> { [from] = new List<ServiceLabel> { start } };
            var queue = new Queue<ServiceLabel>();
            queue.Enqueue(start);
            int admitted = 1;
            var nativeLegs = new Dictionary<GridPoint, IReadOnlyList<GridPoint>>();
            GridPoint[] offsets = { new GridPoint(0, 1), new GridPoint(1, 0),
                new GridPoint(0, -1), new GridPoint(-1, 0) };
            while (queue.Count > 0)
            {
                ServiceLabel current = queue.Dequeue();
                if (current.Dominated) continue;
                if (goals.Contains(current.Cell))
                {
                    var route = new GridPoint[current.Length];
                    for (ServiceLabel step = current; step != null; step = step.Previous)
                        route[step.Length - 1] = step.Cell;
                    if (!AuditBoundedRoute(route, area, interiorSet, enemies, blockers, maximumExterior, MaximumExposedCells).Allowed)
                        continue;
                    for (int i = Math.Min(32, route.Length - 1); i > 0; i--)
                    {
                        GridPoint waypoint = route[i];
                        if (!nativeLegs.TryGetValue(waypoint, out IReadOnlyList<GridPoint> leg))
                        {
                            if (nativeLegs.Count >= MaximumServiceNativeQueries) return null;
                            nativeLegs[waypoint] = leg = nativePath(from, waypoint);
                        }
                        int remainderLength = route.Length - i - 1;
                        if (leg == null || leg.Count < 2 || leg.Count > MaximumCells - remainderLength ||
                            !leg[0].Equals(from) || !leg[leg.Count - 1].Equals(waypoint)) continue;
                        var full = leg.Concat(route.Skip(i + 1)).ToList();
                        if (AuditBoundedRoute(full, area, interiorSet, enemies, blockers, maximumExterior, MaximumExposedCells).Allowed)
                            return waypoint;
                    }
                    continue;
                }
                if (current.Length >= MaximumCells) continue;
                foreach (GridPoint offset in offsets)
                {
                    var next = new GridPoint(current.Cell.X + offset.X, current.Cell.Z + offset.Z);
                    if (!area.Contains(next)) continue;
                    int exterior = current.Exterior + (interiorSet.Contains(next) ? 0 : 1);
                    if (exterior > maximumExterior) continue;
                    if (!exposureByCell.TryGetValue(next, out int? exposure))
                        exposureByCell[next] = exposure = walkable(next) ? ExposureAt(next) : (int?)null;
                    if (!exposure.HasValue || current.Exposed + exposure.Value > MaximumExposedCells) continue;

                    var candidate = new ServiceLabel(next, current, exterior, current.Exposed + exposure.Value);
                    if (!labelsByCell.TryGetValue(next, out List<ServiceLabel> alternatives))
                        labelsByCell[next] = alternatives = new List<ServiceLabel>();
                    // Dominance can hide a viable route when a later door exposes
                    // earlier cells or a different prefix offers better native
                    // waypoints. The full audit still controls acceptance.
                    if (alternatives.Any(label => label.Dominates(candidate))) continue;
                    if (admitted >= MaximumServiceLabels) return null;
                    for (int i = alternatives.Count - 1; i >= 0; i--)
                    {
                        ServiceLabel existing = alternatives[i];
                        if (!candidate.Dominates(existing)) continue;
                        existing.Dominated = true;
                        alternatives.RemoveAt(i);
                    }
                    alternatives.Add(candidate);
                    queue.Enqueue(candidate);
                    admitted++;
                }
            }
            return null;

            int ExposureAt(GridPoint cell)
            {
                // Open this cell alone. Other doors can shelter it unless the
                // complete route also crosses them, which the audit checks.
                bool wasOpaque = blockers.Remove(cell);
                bool exposed = IsExposed(cell, enemies, blockers);
                if (wasOpaque) blockers.Add(cell);
                return exposed ? 1 : 0;
            }
        }

        private sealed class ServiceLabel
        {
            public ServiceLabel(GridPoint cell, ServiceLabel previous, int exterior, int exposed)
            {
                Cell = cell;
                Previous = previous;
                Length = (previous?.Length ?? 0) + 1;
                Exterior = exterior;
                Exposed = exposed;
            }

            public GridPoint Cell { get; }
            public ServiceLabel Previous { get; }
            public int Length { get; }
            public int Exterior { get; }
            public int Exposed { get; }
            public bool Dominated { get; set; }

            public bool Dominates(ServiceLabel other) =>
                Length <= other.Length && Exterior <= other.Exterior && Exposed <= other.Exposed;
        }

        public static P3DefenderRouteAudit Audit(IEnumerable<GridPoint> route,
            IReadOnlyCollection<GridPoint> defended, IReadOnlyCollection<GridPoint> interior,
            IEnumerable<GridPoint> hostileCells, IReadOnlyCollection<GridPoint> opaque,
            int maximumCells = MaximumCells, int maximumExterior = MaximumExteriorCells,
            int maximumExposed = MaximumExposedCells)
        {
            List<GridPoint> cells = (route ?? Enumerable.Empty<GridPoint>()).ToList();
            if (cells.Count == 0 || cells.Count > maximumCells)
                return new P3DefenderRouteAudit(false, "route_length", cells.Count, 0, 0);
            var defendedSet = new HashSet<GridPoint>(defended ?? Enumerable.Empty<GridPoint>());
            var interiorSet = new HashSet<GridPoint>(interior ?? Enumerable.Empty<GridPoint>());
            var blockers = new HashSet<GridPoint>(opaque ?? Enumerable.Empty<GridPoint>());
            var enemies = (hostileCells ?? Enumerable.Empty<GridPoint>()).ToArray();
            return AuditBoundedRoute(cells, defendedSet, interiorSet, enemies, blockers, maximumExterior, maximumExposed);
        }

        // Callers verify the applicable length limit before auditing the cells.
        private static P3DefenderRouteAudit AuditBoundedRoute(IReadOnlyList<GridPoint> cells, HashSet<GridPoint> defendedSet,
            HashSet<GridPoint> interiorSet, GridPoint[] enemies, HashSet<GridPoint> blockers,
            int maximumExterior, int maximumExposed)
        {
            // A pawn opens a door on its own path; evaluate exposure while
            // crossing it instead of treating that door as permanent cover.
            if (blockers.Count > 0 && cells.Any(blockers.Contains))
            {
                blockers = new HashSet<GridPoint>(blockers);
                blockers.ExceptWith(cells);
            }
            int exterior = 0, exposed = 0;
            for (int i = 0; i < cells.Count; i++)
            {
                GridPoint c = cells[i];
                if (!defendedSet.Contains(c)) return new P3DefenderRouteAudit(false, "outside_defended_area", cells.Count, exterior, exposed);
                if (i > 0 && Math.Abs(c.X - cells[i - 1].X) + Math.Abs(c.Z - cells[i - 1].Z) > 2)
                    return new P3DefenderRouteAudit(false, "discontinuous_path", cells.Count, exterior, exposed);
                if (!interiorSet.Contains(c)) exterior++;
                if (IsExposed(c, enemies, blockers)) exposed++;
                if (exterior > maximumExterior)
                    return new P3DefenderRouteAudit(false, "long_exterior_transfer", cells.Count, exterior, exposed);
                if (exposed > maximumExposed)
                    return new P3DefenderRouteAudit(false, "route_under_fire", cells.Count, exterior, exposed);
            }
            return new P3DefenderRouteAudit(true, "safe_bounded_route", cells.Count, exterior, exposed);
        }

        private static bool IsExposed(GridPoint cell, GridPoint[] enemies, HashSet<GridPoint> blockers)
        {
            foreach (GridPoint enemy in enemies)
                if (P4BFireLane.CanEngage(enemy, cell, 0, 45, blockers)) return true;
            return false;
        }
    }
}
