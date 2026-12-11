using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LiveTests.Runner;

/// <summary>
/// Realistic Bases in one game: it generates hostile settlements through the mod's own generation path and checks what
/// the game holds afterwards. Any error the mod logs, such as a rejected plan or a failed spawn, fails the run through
/// the log check.
/// </summary>
internal sealed class GenerationSuite(Peer game, CancellationToken token) : SuiteBase([game], token)
{
    public static readonly ModRequirement RealisticBases = new("romangr.realisticbases", "Realistic Bases",
        "https://github.com/RimWorld-mods-patches/realistic-bases");

    public static readonly SuiteDefinition Definition = new("generation",
        "Generates hostile settlements in one game and checks the layout, residents and the mod's map state",
        [RealisticBases], SuiteDefinition.SingleGame, (peers, ct) => new GenerationSuite(peers[0], ct));

    /// <summary>Map generation of a 160x160 settlement map, with planning, takes 10 to 60 seconds.</summary>
    private const int GenerationSeconds = 300;

    private List<CaseResult>? cases;

    public override List<CaseResult> Cases => cases ??=
    [
        new("RBG01", "A flat settlement generates with our generator, residents and buildings"),
        .. Stages.Select(s => new CaseResult(s.Id, $"A {s.Stage} settlement plans at its stage, with no weapon above {s.MaxWeaponTech}")),
        new("RBG06", "A visited settlement keeps its residents and things across a save and load, and its garrison reloads"),
    ];

    /// <summary>
    /// Tech stages planned once each instead of the faction's, and the highest weapon tech level their residents may
    /// carry. A Neolithic settlement also has no turret.
    /// </summary>
    private static readonly (string Id, string Stage, string MaxWeaponTech)[] Stages =
    [
        ("RBG02", "Neolithic", "Neolithic"),
        ("RBG03", "Medieval", "Medieval"),
        ("RBG04", "IndustrialLate", "Industrial"),
        ("RBG05", "Spacer", "Spacer"),
    ];

    // Verse.TechLevel, in order.
    private static readonly string[] TechLevels = ["Undefined", "Animal", "Neolithic", "Medieval", "Industrial", "Spacer", "Ultra", "Archotech"];

    public override async Task RunAsync()
    {
        await Step("RBG01", async () => (await Generate("flat", "Flat")).Result);
        foreach (var (id, stage, maxWeaponTech) in Stages)
            await Step(id, () => GenerateAtStage(stage, maxWeaponTech));
        await Step("RBG06", SaveLoad);
    }

    /// <summary>
    /// A save and load of the game with a settlement a colonist visits, so its map stays: the maps of the earlier cases
    /// have no colonist on them, and the game removes them a tick after they are generated. Paused first, so the
    /// visitor and the garrison do not fight before the save.
    /// </summary>
    private async Task<JsonNode> SaveLoad()
    {
        await game.InvokeAsync("pause", ct);
        var (generated, _) = await Generate("flat", "Flat", visit: true);
        var visited = ((int?)generated["map"])!.Value.ToString();
        var loaded = await SaveLoadAsync(game, new JsonObject { ["rb_settlements"] = true });
        var maps = loaded["before"]!["rb_settlements"]!.AsObject().Select(p => p.Key).ToList();
        if (!maps.Contains(visited))
            throw new CaseFailure($"The visited settlement's map {visited} was gone before the save; maps: {string.Join(", ", maps)}");
        // The garrison logs it while the save loads.
        foreach (var map in maps)
            LogEvent("CONTROLLER_RELOADED", int.Parse(map));
        return new JsonObject { ["maps"] = new JsonArray(maps.Select(m => (JsonNode)m).ToArray()) };
    }

    private async Task<JsonNode> GenerateAtStage(string stage, string maxWeaponTech)
    {
        var (result, plan) = await Generate("flat", "Flat", stage);
        var map = result["map"];
        if (plan.GetValueOrDefault("stage") != stage || plan.GetValueOrDefault("stageMode") != "debug-once")
            throw new CaseFailure($"Map {map} was planned at stage {plan.GetValueOrDefault("stage")} " +
                $"({plan.GetValueOrDefault("stageMode")}), not {stage} (debug-once)");
        if ((string?)result["max_weapon_tech"] is { } carried && Array.IndexOf(TechLevels, carried) > Array.IndexOf(TechLevels, maxWeaponTech))
            throw new CaseFailure($"Map {map}: a {stage} resident carries a {carried} weapon; weapons: {result["weapons"]?.ToJsonString()}");
        if (stage == "Neolithic" && plan.GetValueOrDefault("turret") != "none")
            throw new CaseFailure($"Map {map}: the Neolithic settlement has turret {plan.GetValueOrDefault("turret")}");
        result["plan"] = new JsonObject(plan.Where(p => p.Key is "stage" or "stageMode" or "residents" or "turret" or "success")
            .Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value)));
        return result;
    }

    private async Task<(JsonObject Result, Dictionary<string, string> Plan)> Generate(string terrain, string hilliness,
        string? stage = null, bool visit = false)
    {
        var request = new JsonObject { ["terrain"] = terrain, ["visit"] = visit };
        if (stage != null) request["stage"] = stage;
        var result = await game.RequestAsync("rb generate", "rb_generated", request, ct, GenerationSeconds);
        var map = (int?)result["map"];
        if ((bool?)result["ours"] != true)
            throw new CaseFailure($"Map {map} used generator {result["generator"]}, not Realistic Bases'");
        if ((bool?)result["map_state_active"] != true)
            throw new CaseFailure($"Map {map}: the mod's map state is not active, so no settlement was spawned");
        if ((string?)result["hilliness"] != hilliness)
            throw new CaseFailure($"Map {map} is on a {result["hilliness"]} tile, not {hilliness}");
        if ((int?)result["residents"] is not > 0)
            throw new CaseFailure($"Map {map} has no residents of {result["faction"]}");
        if ((int?)result["buildings"] is not > 0)
            throw new CaseFailure($"Map {map} has no buildings of {result["faction"]}");
        // Every fallback to vanilla's settlement logs an error first, which fails the run through the log check.
        var validate = LogEvent("FINAL_VALIDATE", map);
        foreach (var fact in new[] { "terrainUnchangedAfterSettlement", "noTrapsOrIEDs", "edgeReachablePassDoors" })
            if (!validate.TryGetValue(fact, out var value) || value != "True")
                throw new CaseFailure($"Map {map}: FINAL_VALIDATE has {fact}={value ?? "nothing"}");
        result["final_validate"] = new JsonObject(validate.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value)));
        var plan = LogEvent("PROCEDURAL_PLAN", map);
        if (plan.GetValueOrDefault("success") != "True")
            throw new CaseFailure($"Map {map}: PROCEDURAL_PLAN has success={plan.GetValueOrDefault("success")}");
        return (result, plan);
    }

    /// <summary>
    /// The key=value facts of the mod's last log event of that name for the map, written as
    /// "[RealisticBases:Pn] event=NAME tick=T map=M key=value ...".
    /// </summary>
    private Dictionary<string, string> LogEvent(string name, int? map) =>
        FindLogEvent(name, map) ?? throw new CaseFailure($"No {name} event for map {map} in the log");

    private Dictionary<string, string>? FindLogEvent(string name, int? map)
    {
        var pattern = new Regex($@"\[RealisticBases:P\d\] event={name} tick=\d+ map={map} (.*)$");
        // Shared read: the log is still open for writing.
        using var stream = new FileStream(game.LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var line = new StreamReader(stream).ReadToEnd().Split('\n').Select(l => pattern.Match(l.TrimEnd('\r')))
            .LastOrDefault(m => m.Success);
        if (line == null) return null;
        // A value with spaces in it, such as a rejection summary, splits into words; the first value of a key wins.
        var facts = new Dictionary<string, string>();
        foreach (var pair in line.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2)))
            facts.TryAdd(pair[0], pair.Length > 1 ? pair[1] : "");
        return facts;
    }
}
