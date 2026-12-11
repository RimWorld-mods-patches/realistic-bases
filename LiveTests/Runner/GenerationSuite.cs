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
    ];

    public override async Task RunAsync()
    {
        await Step("RBG01", () => Generate("flat", "Flat"));
    }

    private async Task<JsonNode> Generate(string terrain, string hilliness)
    {
        var result = await game.RequestAsync("rb generate", "rb_generated", new JsonObject { ["terrain"] = terrain }, ct,
            GenerationSeconds);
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
        return result;
    }

    /// <summary>
    /// The key=value facts of the mod's last log event of that name for the map, written as
    /// "[RealisticBases:Pn] event=NAME tick=T map=M key=value ...".
    /// </summary>
    private Dictionary<string, string> LogEvent(string name, int? map)
    {
        var pattern = new Regex($@"\[RealisticBases:P\d\] event={name} tick=\d+ map={map} (.*)$");
        // Shared read: the log is still open for writing.
        using var stream = new FileStream(game.LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var line = new StreamReader(stream).ReadToEnd().Split('\n').Select(l => pattern.Match(l.TrimEnd('\r')))
            .LastOrDefault(m => m.Success)
            ?? throw new CaseFailure($"No {name} event for map {map} in the log");
        return line.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .ToDictionary(kv => kv[0], kv => kv.Length > 1 ? kv[1] : "");
    }
}
