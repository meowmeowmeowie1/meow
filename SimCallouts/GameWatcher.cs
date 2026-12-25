using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Network;
using ObjectKind = Dalamud.Game.ClientState.Objects.Enums.ObjectKind;
using BattleCharaStruct = FFXIVClientStructs.FFXIV.Client.Game.Character.BattleChara;
using LuminaAction = Lumina.Excel.Sheets.Action;
using LuminaStatus = Lumina.Excel.Sheets.Status;

namespace SimCallouts;

// Writes the log lines a parser would have written had the simulator's events come from the server.
// Actions, markers and tethers are caught in the game functions the simulator calls. Casts, statuses
// and jumps are read off the characters every frame: they stay readable whichever packet set them,
// and need no signature of our own to break on a patch.
public sealed unsafe class GameWatcher : IDisposable
{
    private const uint HeadMarkerCategory = 0x22;
    private const uint TetherCategory = 0x23;
    private const uint DeathCategory = 0x06;
    private const uint DeathAnimationCategory = 0x0E;
    private const float JumpDistance = 1f;
    private const float RefreshedBySeconds = 0.5f;

    private readonly record struct CastSeen(uint ActionId, float Elapsed);
    private readonly record struct StatusSeen(float Remaining, ushort Param);

    private sealed class Tracked
    {
        public CastSeen? Cast;
        public Vector3 Position;
        public Dictionary<(ushort Id, uint Source), StatusSeen> Statuses = [];
    }

    private readonly SimDetector detector;
    private readonly LineOutlet outlet;
    private readonly IFramework framework;
    private readonly IObjectTable objects;
    private readonly IDataManager data;
    private readonly ICondition condition;
    private readonly IPluginLog log;

    private readonly Hook<PacketDispatcher.Delegates.HandleActorControlPacket> actorControlHook;
    private readonly Hook<ActionEffectHandler.Delegates.Receive> actionEffectHook;

    private readonly Dictionary<uint, Tracked> tracked = [];
    private readonly HashSet<uint> present = [];
    private bool wasInCombat;
    private bool hadEnemies;
    private bool warned;

    public bool Simulating { get; private set; }

    public GameWatcher(SimDetector detector, LineOutlet outlet, IFramework framework, IObjectTable objects, IDataManager data,
        ICondition condition, IGameInteropProvider interop, IPluginLog log)
    {
        this.detector = detector;
        this.outlet = outlet;
        this.framework = framework;
        this.objects = objects;
        this.data = data;
        this.condition = condition;
        this.log = log;
        actorControlHook = interop.HookFromAddress<PacketDispatcher.Delegates.HandleActorControlPacket>(
            (nint)PacketDispatcher.MemberFunctionPointers.HandleActorControlPacket, OnActorControl);
        actionEffectHook = interop.HookFromAddress<ActionEffectHandler.Delegates.Receive>(
            (nint)ActionEffectHandler.MemberFunctionPointers.Receive, OnActionEffect);
        actorControlHook.Enable();
        actionEffectHook.Enable();
        framework.Update += OnUpdate;
    }

    public void Dispose()
    {
        framework.Update -= OnUpdate;
        actorControlHook.Dispose();
        actionEffectHook.Dispose();
    }

    private void OnUpdate(IFramework _)
    {
        var simulating = detector.IsSimulating();
        if (simulating != Simulating)
        {
            Simulating = simulating;
            tracked.Clear();
            wasInCombat = false;
            hadEnemies = false;
            log.Information(simulating ? $"Simulation started ({detector.Simulator})." : "Simulation ended.");
            if (simulating) StartNewPull();
        }
        if (Simulating) Guard(ReadCharacters);
    }

    private void ReadCharacters()
    {
        var inCombat = condition[ConditionFlag.InCombat];
        var characters = objects.OfType<IBattleChara>()
            .Where(c => c.ObjectKind is ObjectKind.Pc or ObjectKind.BattleNpc && c.EntityId is not (0 or Actor.NoId)).ToList();
        var hasEnemies = characters.Any(c => c.ObjectKind == ObjectKind.BattleNpc);
        // A pull ends as combat drops, or, for a simulator that never drops it, as its enemies go.
        if ((wasInCombat && !inCombat) || (hadEnemies && !hasEnemies)) StartNewPull();
        wasInCombat = inCombat;
        hadEnemies = hasEnemies;

        present.Clear();
        foreach (var character in characters)
        {
            present.Add(character.EntityId);
            var isNew = !tracked.TryGetValue(character.EntityId, out var seen);
            if (isNew) tracked[character.EntityId] = seen = new Tracked { Position = character.Position };
            ReadPosition(character, seen!, isNew);
            ReadStatuses(character, seen!);
            ReadCast(character, seen!);
        }
        foreach (var id in tracked.Keys.Where(id => !present.Contains(id)).ToList()) tracked.Remove(id);
    }

    // Two wipes: cactbot stops on the first and only clears what it remembers of the pull on the next.
    private void StartNewPull()
    {
        tracked.Clear();
        outlet.Write(LogLines.Wipe());
        outlet.Write(LogLines.Wipe());
    }

    private void ReadPosition(IBattleChara character, Tracked seen, bool isNew)
    {
        var position = character.Position;
        if (character.ObjectKind == ObjectKind.BattleNpc && (isNew || Vector3.Distance(position, seen.Position) > JumpDistance))
            outlet.Write(LogLines.ActorSetPos(character.EntityId, position, character.Rotation));
        seen.Position = position;
    }

    private void ReadCast(IBattleChara character, Tracked seen)
    {
        var cast = ((BattleCharaStruct*)character.Address)->GetCastInfo();
        if (cast == null || !cast->IsCasting)
        {
            seen.Cast = null;
            return;
        }
        var now = new CastSeen(cast->ActionId, cast->CurrentCastTime);
        var started = seen.Cast is not { } before || before.ActionId != now.ActionId || now.Elapsed < before.Elapsed;
        seen.Cast = now;
        if (!started) return;

        if (PhaseHints.For(cast->ActionId) is { } skipped) outlet.Write(LogLines.PhaseHint(skipped));
        var source = Describe(character);
        outlet.Write(LogLines.StartsCasting(source, cast->ActionId, ActionName(cast->ActionId), Describe(cast->TargetId.ObjectId), cast->TotalCastTime));
        var target = (Vector3)cast->TargetLocation;
        outlet.Write(LogLines.StartsCastingExtra(source.Id, cast->ActionId, target == default ? source.Position : target, cast->Rotation));
    }

    private void ReadStatuses(IBattleChara character, Tracked seen)
    {
        var manager = ((BattleCharaStruct*)character.Address)->GetStatusManager();
        if (manager == null) return;
        var now = new Dictionary<(ushort Id, uint Source), StatusSeen>();
        foreach (ref var status in manager->Status)
            if (status.StatusId != 0)
                now[(status.StatusId, status.SourceObject.ObjectId)] = new StatusSeen(MathF.Abs(status.RemainingTime), status.Param);

        foreach (var (key, status) in now)
        {
            if (seen.Statuses.TryGetValue(key, out var before)
                && before.Param == status.Param && status.Remaining <= before.Remaining + RefreshedBySeconds) continue;
            outlet.Write(LogLines.GainsEffect(key.Id, StatusName(key.Id), status.Remaining, Describe(key.Source), Describe(character), status.Param));
        }
        foreach (var (key, status) in seen.Statuses)
            if (!now.ContainsKey(key))
                outlet.Write(LogLines.LosesEffect(key.Id, StatusName(key.Id), Describe(key.Source), Describe(character), status.Param));
        seen.Statuses = now;
    }

    private void OnActorControl(uint entityId, uint category, uint arg1, uint arg2, uint arg3, uint arg4, uint arg5, uint arg6, uint arg7,
        uint arg8, GameObjectId targetId, bool isRecorded)
    {
        actorControlHook.Original(entityId, category, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, targetId, isRecorded);
        if (!Simulating) return;
        Guard(() =>
        {
            switch (category)
            {
                case HeadMarkerCategory:
                    outlet.Write(LogLines.HeadMarker(Describe(entityId), arg1));
                    break;
                case TetherCategory:
                    outlet.Write(LogLines.Tether(Describe(entityId), Describe(arg3), arg2));
                    break;
                case DeathCategory or DeathAnimationCategory:
                    outlet.Write(LogLines.Defeated(Describe(entityId)));
                    break;
                case var extra when LogLines.IsExtraCategory(extra):
                    // Cactbot looks up where the actor last landed, which a spawn alone never logs.
                    if (objects.SearchByEntityId(entityId) is { } actor)
                        outlet.Write(LogLines.ActorSetPos(entityId, actor.Position, actor.Rotation));
                    outlet.Write(LogLines.ActorControlExtra(entityId, category, arg1, arg2, arg3, arg4));
                    break;
            }
        });
    }

    private void OnActionEffect(uint casterId, Character* caster, Vector3* at,
        ActionEffectHandler.Header* header, ActionEffectHandler.TargetEffects* effects, GameObjectId* targets)
    {
        if (Simulating && header != null)
        {
            try
            {
                LogAction(casterId, header, effects, targets);
            }
            catch (Exception e)
            {
                Warn(e);
            }
        }
        actionEffectHook.Original(casterId, caster, at, header, effects, targets);
    }

    private void LogAction(uint casterId, ActionEffectHandler.Header* header, ActionEffectHandler.TargetEffects* effects, GameObjectId* targets)
    {
        var source = Describe(casterId);
        var name = ActionName(header->ActionId);
        if (header->NumTargets == 0 || effects == null || targets == null)
        {
            outlet.Write(LogLines.Ability(source, header->ActionId, name, Actor.None, [], header->GlobalSequence, 0, 1,
                header->AnimationLock, header->RotationInt));
            return;
        }
        Span<(uint, uint)> pairs = stackalloc (uint, uint)[8];
        for (var i = 0; i < header->NumTargets; i++)
        {
            for (var k = 0; k < pairs.Length; k++)
            {
                ref var effect = ref effects[i].Effects[k];
                pairs[k] = ((uint)(effect.Type | effect.Param0 << 8 | effect.Param1 << 16) | (uint)effect.Param2 << 24,
                    (uint)effect.Value << 16 | (uint)effect.Param4 << 8 | effect.Param3);
            }
            outlet.Write(LogLines.Ability(source, header->ActionId, name, Describe(targets[i].ObjectId), pairs, header->GlobalSequence, i, header->NumTargets,
                header->AnimationLock, header->RotationInt));
        }
    }

    private Actor Describe(uint entityId)
    {
        if (entityId is 0 or Actor.NoId) return Actor.None;
        return objects.SearchByEntityId(entityId) switch
        {
            ICharacter character => Describe(character),
            { } other => new Actor(entityId, other.Name.TextValue, other.Position, other.Rotation, 0, 0, 0, 0),
            null => Actor.None with { Id = entityId },
        };
    }

    private static Actor Describe(ICharacter c)
        => new(c.EntityId, c.Name.TextValue, c.Position, c.Rotation, c.CurrentHp, c.MaxHp, c.CurrentMp, c.MaxMp);

    private string ActionName(uint id) => data.GetExcelSheet<LuminaAction>().GetRowOrDefault(id)?.Name.ExtractText() ?? "";
    private string StatusName(uint id) => data.GetExcelSheet<LuminaStatus>().GetRowOrDefault(id)?.Name.ExtractText() ?? "";

    // Never let a mistake here reach the game.
    private void Guard(System.Action action)
    {
        try
        {
            action();
        }
        catch (Exception e)
        {
            Warn(e);
        }
    }

    private void Warn(Exception e)
    {
        if (warned) return;
        warned = true;
        log.Error(e, "Could not read a simulated event; later ones of this session are not reported.");
    }
}
