using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;

namespace AltMate;

public sealed partial class CharacterLinkCoordinator
{
    private readonly BmrDistanceLease bmrDistance = new();
    private long nextBmrDistanceCheckAt;
    private bool bmrDistanceYielded;
    public string BmrCombatDistanceStatus { get; private set; } = string.Empty;

    private void UpdateBmrCombatDistance(bool eligible, LinkedCharacterState? leader)
    {
        var config = plugin.Configuration;
        if (!config.BmrRoleCombatDistanceEnabled && bmrDistance.Applied is null)
        {
            bmrDistanceYielded = false;
            BmrCombatDistanceStatus = string.Empty;
            return;
        }

        var tick = Environment.TickCount64;
        if (tick < nextBmrDistanceCheckAt)
            return;
        nextBmrDistanceCheckAt = tick + 750;
        if (!IsPluginLoaded("BossModReborn"))
        {
            bmrDistance.Forget();
            BmrCombatDistanceStatus = Loc.L("BMR未読込", "BMR is not loaded");
            return;
        }
        if (IsPluginLoaded("BossMod"))
        {
            BmrCombatDistanceStatus = Loc.L("BossModとBMRを同時に使う場合は適用しません。", "Not applied with two BossMod providers.");
            return;
        }

        var inCombat = Plugin.Condition[ConditionFlag.InCombat];
        if (!inCombat || !config.BmrRoleCombatDistanceEnabled || runtimeStopped || !config.LinkEnabled)
            bmrDistanceYielded = false;
        if (!eligible || !config.BmrRoleCombatDistanceEnabled || runtimeStopped || !config.LinkEnabled ||
            IsLeader || !combatBmrActive || !inCombat ||
            Plugin.ClientState.IsPvP || IsAutomationSuspended() || leader is not { PlayerObjectId: not 0 } ||
            Plugin.TargetManager.Target is not IBattleNpc { IsTargetable: true, CurrentHp: > 0 } enemy ||
            BmrCombatDistance.ForJob(config, Plugin.PlayerState.ClassJob.RowId) is not { } desired ||
            !Plugin.ObjectTable.PlayerObjects.Any(x => x.GameObjectId == leader.PlayerObjectId &&
                x.Name.TextValue.Equals(leader.CharacterName, StringComparison.OrdinalIgnoreCase)))
        {
            RestoreBmrCombatDistance();
            return;
        }
        if (bmrDistanceYielded)
        {
            BmrCombatDistanceStatus = Loc.L("BMR側で変更された距離設定を優先しました。", "Kept a distance change made in BMR.");
            return;
        }

        try
        {
            var ipc = Plugin.PluginInterface;
            if (!ipc.GetIpcSubscriber<bool>("BossMod.HasActiveModule").InvokeFunc() ||
                !ipc.GetIpcSubscriber<uint, bool>("BossMod.HasModuleByDataId").InvokeFunc(enemy.BaseId))
            {
                RestoreBmrCombatDistance();
                return;
            }
            if (!string.IsNullOrWhiteSpace(ipc.GetIpcSubscriber<string?>("BossMod.AI.GetPreset").InvokeFunc()) ||
                ReadBmrDistanceField("MovementMode") != "Full" ||
                ReadBmrDistanceBoolean("FollowTarget") != true || ReadBmrDistanceBoolean("FollowDuringActiveBossModule") != true ||
                ReadBmrDistanceBoolean("ForbidMovement") != false)
            {
                RestoreBmrCombatDistance();
                BmrCombatDistanceStatus = Loc.L("BMRのAIプリセットや移動設定を優先しています。", "BMR AI preset or movement settings take precedence.");
                return;
            }
            if (bmrDistance.Applied is { } prior)
            {
                if (ReadBmrCombatRange() is not { } current)
                    return;
                if (current != prior)
                {
                    RestoreBmrCombatDistance();
                    if (bmrDistance.Applied is null)
                        bmrDistanceYielded = true;
                    BmrCombatDistanceStatus = Loc.L("BMR側で変更された距離設定を優先しました。", "Kept a distance change made in BMR.");
                    return;
                }
                if (prior == desired)
                    return;
                RestoreBmrCombatDistance();
            }

            BmrCombatDistanceStatus = bmrDistance.Acquire(desired, ReadBmrCombatRange, WriteBmrCombatRangeField)
                ? $"{Loc.L("戦闘距離の目安", "Preferred combat distance")}: {desired.Min:0.0}–{desired.Max:0.0} y"
                : Loc.L("BMRの一時的な距離設定を利用できません。", "Unable to set a temporary BMR distance.");
        }
        catch (Exception)
        {
            RestoreBmrCombatDistance();
            BmrCombatDistanceStatus = Loc.L("このBMRではボス距離を確認できません。", "Unable to verify boss distances with this BMR version.");
        }
    }

    private void RestoreBmrCombatDistance()
    {
        if (bmrDistance.Applied is null)
        {
            BmrCombatDistanceStatus = string.Empty;
            return;
        }
        if (!IsPluginLoaded("BossModReborn"))
        {
            bmrDistance.Forget();
            BmrCombatDistanceStatus = string.Empty;
            return;
        }
        if (IsPluginLoaded("BossMod"))
            return;
        BmrCombatDistanceStatus = bmrDistance.Release(ReadBmrCombatRange, WriteBmrCombatRangeField)
            ? string.Empty
            : Loc.L("BMRの距離設定の復元待ち", "Waiting to restore BMR distance settings");
    }

    private static string? ReadBmrDistanceField(string field)
    {
        try
        {
            var rows = Plugin.PluginInterface
                .GetIpcSubscriber<List<string>, bool, List<string>>("BossMod.Configuration")
                .InvokeFunc(new List<string> { "AIConfig", field }, false);
            return rows is { Count: 1 } ? rows[0] : null;
        }
        catch (Exception) { return null; }
    }

    private static bool? ReadBmrDistanceBoolean(string field) => bool.TryParse(ReadBmrDistanceField(field), out var value) ? value : null;

    private static BmrDistance? ReadBmrCombatRange()
    {
        return float.TryParse(ReadBmrDistanceField("MinDistance"), NumberStyles.Float, CultureInfo.CurrentCulture, out var min) &&
            float.TryParse(ReadBmrDistanceField("MaxDistanceToTarget"), NumberStyles.Float, CultureInfo.CurrentCulture, out var max)
            ? new BmrDistance(min, max) : null;
    }

    private static bool WriteBmrCombatRangeField(bool minimum, float value, bool transient)
    {
        try
        {
            var args = new List<string> { "AIConfig", minimum ? "MinDistance" : "MaxDistanceToTarget",
                value.ToString("R", CultureInfo.CurrentCulture) };
            // SetTransient preserves the on-disk baseline. ConsoleCommand(save:false) removes
            // just the named override on release; never use BMR's global ClearTransient command.
            var result = transient
                ? Plugin.PluginInterface.GetIpcSubscriber<List<string>, List<string>>("BossMod.Configuration.SetTransient").InvokeFunc(args)
                : Plugin.PluginInterface.GetIpcSubscriber<List<string>, bool, List<string>>("BossMod.Configuration").InvokeFunc(args, false);
            return result is { Count: 0 };
        }
        catch (Exception) { return false; }
    }
}
