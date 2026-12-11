using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using LudeonTK;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LiveTests;

// Realistic Bases' actions. The harness compiles this test mod without a reference to the mod under test, so they reach
// its code by reflection, and each fails with the member it misses when a rename breaks it.
public static partial class Actions
{
    private const string DebugActionsType = "RealisticBases.Diagnostics.P0DebugActions";
    private const string MapStateType = "RealisticBases.Persistence.P0MapState";
    private const string GeneratorDef = "RB_P0_Base_Faction";

    /// <summary>
    /// Generates a hostile settlement of the first hostile humanlike faction on a new temperate forest tile, through the
    /// same path as the mod's "Generate isolated ... settlement" debug actions, and reports it. Request: "terrain", one
    /// of flat, foothill or mountainous (default flat). Emits rb_generated with the map, the settlement, the generator,
    /// whether the mod's map state is active, and counts of the faction's residents and buildings.
    /// </summary>
    [DebugAction(Category, "Live: rb generate", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void RbGenerate()
    {
        var request = Request();
        var terrain = Str(request, "terrain") ?? "flat";
        Require(terrain is "flat" or "foothill" or "mountainous", $"Unknown terrain {terrain}; use flat, foothill or mountainous");

        // The overload with the terrain flags; the parameterless one is the debug action itself.
        var generate = ModType(DebugActionsType).GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .FirstOrDefault(m => m.Name == "GenerateIsolatedHostileSettlement" && m.GetParameters().Length == 6);
        Require(generate != null, $"No {DebugActionsType}.GenerateIsolatedHostileSettlement; was it renamed?");

        var before = Find.Maps.Select(m => m.uniqueID).ToHashSet();
        generate.Invoke(null, new object[]
        {
            false, terrain == "mountainous", terrain == "foothill", terrain == "flat", null, 0,
        });
        var map = Find.Maps.FirstOrDefault(m => !before.Contains(m.uniqueID));
        Require(map != null, "No new map after generation; see the log for the reason");

        var settlement = map.Parent as Settlement;
        var faction = settlement?.Faction;
        Emit("rb_generated", new Dictionary<string, object>
        {
            ["map"] = map.uniqueID,
            ["settlement"] = settlement?.ID ?? -1,
            ["faction"] = faction?.def.defName,
            ["generator"] = map.generatorDef?.defName,
            ["ours"] = map.generatorDef?.defName == GeneratorDef,
            ["map_state_active"] = MapStateActive(map),
            ["residents"] = faction == null ? 0 : map.mapPawns.SpawnedPawnsInFaction(faction).Count(p => p.RaceProps.Humanlike),
            ["buildings"] = faction == null ? 0 : map.listerThings.AllThings.Count(t => t is Building && t.Faction == faction),
            ["hilliness"] = Find.WorldGrid[map.Tile].hilliness.ToString(),
        });
    }

    private static Type ModType(string name)
    {
        var type = GenTypes.GetTypeInAnyAssembly(name);
        Require(type != null, $"No type {name}; is Realistic Bases loaded, and was the type renamed?");
        return type;
    }

    private static bool MapStateActive(Map map)
    {
        var type = ModType(MapStateType);
        var component = map.components.FirstOrDefault(c => type.IsInstanceOfType(c));
        Require(component != null, $"Map {map.uniqueID} has no {type.Name}");
        var active = type.GetProperty("Active");
        Require(active != null, $"No {type.Name}.Active; was it renamed?");
        return (bool)active.GetValue(component);
    }
}
