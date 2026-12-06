using System;
using System.Collections.Generic;
using System.Linq;
using RealisticBases.Planning;

internal static class P3PostReachabilityTests
{
    public static void PerDefenderAssignments()
    {
        var posts = new[] { Post("a", 1), Post("b", 2) };
        var roster = new[] { Defender(1, Array.Empty<string>()), Defender(2, new[] { "b" }), Defender(3, new[] { "a" }) };
        GarrisonPlan plan = Assign(roster, posts);
        Check(plan.State == GarrisonState.HoldSectors, "an isolated lowest-ID defender does not force fallback");
        Check(For(plan, 1).PostId.Length == 0 && For(plan, 2).PostId == "b" && For(plan, 3).PostId == "a",
            "peers with disjoint reachability each take their own post");
        GarrisonPlan repeated = Assign(Enumerable.Reverse(roster).ToArray(), Enumerable.Reverse(posts).ToArray());
        Check(plan.Assignments.Select(a => (a.DefenderId, a.Role, a.PostId, a.Destination, a.Reason)).SequenceEqual(
            repeated.Assignments.Select(a => (a.DefenderId, a.Role, a.PostId, a.Destination, a.Reason))),
            "assignments stay deterministic when inputs arrive in another order");

        var inverse = new[] { Defender(1, new[] { "a", "b" }), Defender(2, Array.Empty<string>()) };
        GarrisonPlan inversePlan = Assign(inverse, posts);
        Check(inversePlan.State == GarrisonState.HoldSectors && For(inversePlan, 1).PostId == "a",
            "one defender can make two distinct outer options viable");
        Check(For(inversePlan, 2).PostId.Length == 0, "a later defender cannot inherit a reachable peer's free post");
    }

    public static void OuterDefenseEligibility()
    {
        var posts = new[] { Post("a", 1), Post("b", 2), Post("ruined", 3, usable: false),
            Post("inner", 4, inner: true), Post("mortar", 5, mortar: true) };
        var unreachable = new[] { Defender(1, new[] { "ruined", "inner", "mortar" }, canOperateMortar: true) };
        Check(!GarrisonDoctrine.HasViableOuterDefense(unreachable, posts), "no defender can reach a valid outer post");
        GarrisonPlan fallback = Assign(unreachable, posts);
        Check(fallback.State == GarrisonState.InnerFallback && For(fallback, 1).PostId == "inner",
            "losing all outer access triggers fallback to a reachable inner post");
        var oneValid = new[] { Defender(1, new[] { "a", "ruined", "inner", "mortar" }, canOperateMortar: true) };
        Check(!GarrisonDoctrine.HasViableOuterDefense(oneValid, posts), "only one listed post counts as a valid outer option");
        Check(!GarrisonDoctrine.HasViableOuterDefense(Array.Empty<DefenderCandidate>(), posts), "no active defenders means no viable post");

        var reachableIds = new List<string> { "ruined" };
        DefenderCandidate snapshot = Defender(1, reachableIds);
        reachableIds[0] = "a";
        Check(snapshot.CanReachPost("ruined") && !snapshot.CanReachPost("RUINED") && !snapshot.CanReachPost("a"),
            "reachability is copied and matched by ordinal post ID");
        GarrisonPlan plan = Assign(new[] { snapshot, Defender(2, new[] { "a", "b" }) }, posts);
        Check(For(plan, 1).PostId.Length == 0, "a listed but physically invalid post remains ineligible");
        Check(Defender(3, null).CanReachPost("a") && !Defender(4, Array.Empty<string>()).CanReachPost("a"),
            "unspecified reachability is unrestricted and an empty snapshot forbids every post");
    }

    public static void ReleasesUnreachablePosts()
    {
        var posts = new[] { Post("a", 1), Post("b", 2) };
        var peer = Defender(2, new[] { "b" });
        foreach (string sector in new[] { "north", "west" })
        {
            var previous = Defender(1, new[] { "a", "b" }, "b", GarrisonRole.RangedPost);
            GarrisonAssignment retained = For(Assign(new[] { previous, peer }, posts, sector), 1);
            Check(retained.PostId == "b" && retained.Reason == (sector == "north" ? "held_attacked_side" : "stable_assignment"),
                "the reachable previous post is retained by the expected assignment rule");
            var stranded = Defender(1, new[] { "a" }, "b", GarrisonRole.RangedPost);
            GarrisonPlan changed = Assign(new[] { stranded, peer }, posts, sector);
            Check(For(changed, 1).PostId == "a" && For(changed, 2).PostId == "b",
                "an unreachable post is released immediately even when another pawn can reach it");
        }
    }

    public static void WatchAndReserves()
    {
        var posts = new[] { Post("a", 1), Post("b", 2), Post("mortar", 3, mortar: true) };
        var defenders = new[] {
            Defender(1, Array.Empty<string>(), "mortar", GarrisonRole.MortarOperator, canOperateMortar: true),
            Defender(2, new[] { "mortar" }, canOperateMortar: true),
            Defender(3, new[] { "b" }, "a", GarrisonRole.RangedPost),
            Defender(4, new[] { "a" })
        };
        GarrisonPlan routine = Assign(defenders, posts, hostileThreat: false);
        Check(routine.State == GarrisonState.Routine && For(routine, 3).PostId == "b" && For(routine, 1).PostId.Length == 0,
            "routine watch replaces an inaccessible previous post and skips an isolated watcher");
        GarrisonPlan watch = Assign(defenders, posts, assaultSignal: false);
        Check(watch.State == GarrisonState.Watch && For(watch, 3).PostId == "b" && For(watch, 4).PostId == "a",
            "watch defenders retain only reachable posts");
        foreach (GarrisonPlan plan in new[] { watch, Assign(defenders, posts) })
            Check(For(plan, 1).PostId.Length == 0 && For(plan, 2).Role == GarrisonRole.MortarOperator && For(plan, 2).PostId == "mortar",
                "a reachable crew takes over from the prior operator during watch and assault");

        var reserveRoster = new[] { Defender(1, Array.Empty<string>()), Defender(2, new[] { "a", "reinforce" }),
            Defender(3, new[] { "b" }), Defender(4, Array.Empty<string>()), Defender(5, Array.Empty<string>()) };
        var reservePosts = new[] { Post("a", 1), Post("b", 2), Post("reinforce", 3) };
        GarrisonAssignment reserve = For(Assign(reserveRoster, reservePosts, safeTransferPosts: new[] { "reinforce" },
            threatSeverity: 20), 1);
        Check(reserve.PostId.Length == 0 && reserve.Reason == "funded_mobile_reserve_staging",
            "a globally safe transfer does not grant the reserve access to an unreachable post");
    }

    private static DefenderCandidate Defender(int id, IEnumerable<string> reachable, string previous = null,
        GarrisonRole? previousRole = null, bool canOperateMortar = false) =>
        new DefenderCandidate(id, DefenderWeaponClass.LongRanged, 36, canOperateMortar, false, false, false, false,
            previous, previousRole, lastAssignmentTick: 900, reachablePostIds: reachable);

    private static DefensivePost Post(string id, int x, bool inner = false, bool mortar = false, bool usable = true) =>
        new DefensivePost(id, "north", new GridPoint(x, 0), 8, 30, true, true, true, mortar, inner, usable);

    private static GarrisonPlan Assign(DefenderCandidate[] defenders, DefensivePost[] posts, string threatenedSector = "north",
        bool hostileThreat = true, bool assaultSignal = true, IEnumerable<string> safeTransferPosts = null, int threatSeverity = 0) =>
        GarrisonDoctrine.Assign(new GarrisonSituation(1000, defenders, posts, hostileThreat, threatenedSector, false,
            GarrisonDoctrine.HasViableOuterDefense(defenders, posts), true, new GridPoint(0, 1), new GridPoint(0, 2),
            safeTransferPosts: safeTransferPosts, threatSeverity: threatSeverity, assaultSignal: assaultSignal));

    private static GarrisonAssignment For(GarrisonPlan plan, int id) => plan.Assignments.Single(a => a.DefenderId == id);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
