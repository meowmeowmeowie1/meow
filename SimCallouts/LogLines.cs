using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;

namespace SimCallouts;

public readonly record struct Actor(uint Id, string Name, Vector3 Position, float Heading, uint Hp, uint MaxHp, uint Mp, uint MaxMp)
{
    public const uint NoId = 0xE0000000;
    public static readonly Actor None = new(NoId, "", default, 0f, 0, 0, 0, 0);
}

// Network log lines as FFXIV_ACT_Plugin (types under 256) and OverlayPlugin (256 up) write them.
// Field order: cactbot's resources/netlog_defs.ts. Its x/y are the ground plane, z is the height.
public static class LogLines
{
    private const int EffectSlots = 8;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // OverlayPlugin only writes ActorControlExtra lines for these.
    private static readonly HashSet<uint> ExtraCategories = [0x31, 0x3E, 0x3F, 0xB8, 0x197, 0x19D];

    public static bool IsExtraCategory(uint category) => ExtraCategories.Contains(category);

    public static string StartsCasting(Actor source, uint actionId, string action, Actor target, float seconds)
        => Line(20, $"{Who(source)}|{actionId:X}|{Clean(action)}|{Who(target)}|{N(seconds, 3)}|{Where(source.Position, source.Heading)}");

    public static string StartsCastingExtra(uint sourceId, uint actionId, Vector3 at, float heading)
        => Line(263, $"{sourceId:X8}|{actionId:X4}|{Where(at, heading, 3)}");

    public static string Ability(Actor source, uint actionId, string action, Actor target, ReadOnlySpan<(uint Flags, uint Value)> effects,
        uint sequence, int index, int count, float animationLock = 0f, ushort rotation = 0)
    {
        var pairs = new string[EffectSlots];
        for (var i = 0; i < EffectSlots; i++)
            pairs[i] = i < effects.Length ? $"{effects[i].Flags:X}|{effects[i].Value:X}" : "0|0";
        var targetState = target.Id == Actor.NoId ? "|||||||||" : State(target);
        return Line(count > 1 ? 22 : 21,
            $"{Who(source)}|{actionId:X}|{Clean(action)}|{Who(target)}|{string.Join('|', pairs)}|{targetState}|{State(source)}|{sequence:X8}|{index}|{count}|"
            + $"00||01|{actionId:X}|{actionId:X}|{N(animationLock, 3)}|{rotation:X4}");
    }

    public static string GainsEffect(uint statusId, string status, float seconds, Actor source, Actor target, ushort param)
        => Line(26, $"{statusId:X}|{Clean(status)}|{N(MathF.Abs(seconds), 2)}|{Who(source)}|{Who(target)}|{param:X2}|{target.MaxHp}|{source.MaxHp}");

    public static string LosesEffect(uint statusId, string status, Actor source, Actor target, ushort param)
        => Line(30, $"{statusId:X}|{Clean(status)}|0.00|{Who(source)}|{Who(target)}|{param:X2}|{target.MaxHp}|{source.MaxHp}");

    public static string HeadMarker(Actor target, uint markerId)
        => Line(27, $"{Who(target)}|0000|0000|{markerId:X4}|0000|0000|0000");

    public static string Tether(Actor source, Actor target, uint tetherId)
        => Line(35, $"{Who(source)}|{Who(target)}|0000|0000|{tetherId:X4}|{target.Id:X8}|000F|0000");

    public static string Defeated(Actor target)
        => Line(25, $"{Who(target)}|{Actor.NoId:X8}|");

    public static string ActorSetPos(uint id, Vector3 at, float heading)
        => Line(271, $"{id:X8}|{N(heading, 4)}|00|00|{N(at.X, 4)}|{N(at.Z, 4)}|{N(at.Y, 4)}");

    public static string ActorControlExtra(uint id, uint category, uint p1, uint p2, uint p3, uint p4)
        => Line(273, $"{id:X8}|{category:X4}|{p1:X}|{p2:X}|{p3:X}|{p4:X}");

    // The director's wipe.
    public static string Wipe() => Line(33, "80030000|4000000F|00|00|00|00");

    // A cast from no one: cactbot's phase trackers go by the id alone, its callouts also by the caster.
    public static string PhaseHint(uint actionId) => StartsCasting(Actor.None, actionId, "", Actor.None, 0f);

    private static string Line(int type, string fields)
        => string.Create(Inv, $"{type:00}|{DateTimeOffset.Now:O}|{fields}|0000000000000000");

    private static string Who(Actor actor) => $"{actor.Id:X8}|{Clean(actor.Name)}";

    private static string State(Actor a) => $"{a.Hp}|{a.MaxHp}|{a.Mp}|{a.MaxMp}|||{Where(a.Position, a.Heading)}";

    private static string Where(Vector3 p, float heading, int digits = 2)
        => $"{N(p.X, digits)}|{N(p.Z, digits)}|{N(p.Y, digits)}|{N(heading, digits)}";

    private static string N(float value, int digits) => value.ToString("F" + digits, Inv);

    private static string Clean(string text) => text.Replace('|', '❘').Replace('\r', ' ').Replace('\n', ' ');
}
