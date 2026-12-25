using System.Globalization;
using System.Numerics;
using System.Text.Json;
using SimCallouts;

// One JSON event per input line; its log lines come out as one JSON array per output line.
while (Console.ReadLine() is { } input)
{
    var e = JsonDocument.Parse(input).RootElement;
    string S(string name) => e.TryGetProperty(name, out var v) ? v.GetString() ?? "" : "";
    float F(string name) => e.TryGetProperty(name, out var v) ? v.GetSingle() : 0f;
    uint Hex(string name) => S(name) is { Length: > 0 } s ? uint.Parse(s, NumberStyles.HexNumber) : 0;
    var at = new Vector3(F("x"), 0f, F("y"));
    var source = new Actor(Hex("sourceId"), S("source"), at, F("heading"), 1000, 1000, 10000, 10000);
    var target = new Actor(Hex("targetId"), S("target"), default, 0f, 100, 100, 10000, 10000);
    var id = Hex("id");
    List<string> lines = [];
    switch (S("type"))
    {
        case "StartsUsing":
            if (PhaseHints.For(id) is { } skipped && !e.TryGetProperty("noHint", out _)) lines.Add(LogLines.PhaseHint(skipped));
            lines.Add(LogLines.StartsCasting(source, id, S("name"), target, F("seconds")));
            break;
        case "StartsUsingExtra": lines.Add(LogLines.StartsCastingExtra(source.Id, id, at, F("heading"))); break;
        case "Ability": lines.Add(LogLines.Ability(source, id, S("name"), target, [(0x750003, 0x36C60000)], 7, 0, e.TryGetProperty("aoe", out _) ? 8 : 1)); break;
        case "GainsEffect": lines.Add(LogLines.GainsEffect(id, S("name"), F("seconds"), source, target, (ushort)Hex("count"))); break;
        case "LosesEffect": lines.Add(LogLines.LosesEffect(id, S("name"), source, target, 0)); break;
        case "HeadMarker": lines.Add(LogLines.HeadMarker(target, id)); break;
        case "Tether": lines.Add(LogLines.Tether(source, target, id)); break;
        case "WasDefeated": lines.Add(LogLines.Defeated(target)); break;
        case "ActorSetPos": lines.Add(LogLines.ActorSetPos(source.Id, at, F("heading"))); break;
        case "ActorControlExtra": lines.Add(LogLines.ActorControlExtra(source.Id, Hex("category"), Hex("param1"), 0, 0, 0)); break;
        case "Wipe": lines.Add(LogLines.Wipe()); break;
        default: throw new ArgumentException(input);
    }
    Console.WriteLine(JsonSerializer.Serialize(lines));
}
