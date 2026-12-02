using System;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;

namespace AltMate;

public sealed partial class CharacterLinkCoordinator
{
    private const uint PraetoriumTerritory = 1044;
    private string praetoriumConfirmationTarget = string.Empty;
    private Hook<InteractWithObjectDelegate>? praetoriumInteractionHook;

    private unsafe delegate ulong InteractWithObjectDelegate(TargetSystem* system, GameObject* target, bool checkLineOfSight);

    private static bool IsPraetoriumObject(uint territory, uint dataId) =>
        territory == PraetoriumTerritory && dataId is 2012811 or 2012813 or 2012815 or 2012817 or 2012819;

    private unsafe void TryHookPraetoriumInteraction()
    {
        try
        {
            praetoriumInteractionHook = Plugin.InteropProvider.HookFromAddress<InteractWithObjectDelegate>(
                (nint)TargetSystem.MemberFunctionPointers.InteractWithObject, InteractWithObjectDetour);
            praetoriumInteractionHook.Enable();
        }
        catch (Exception exception)
        {
            Plugin.Log.Warning(exception, "プラエトリウムのオブジェクト操作を監視できませんでした。");
        }
    }

    private unsafe ulong InteractWithObjectDetour(TargetSystem* system, GameObject* target, bool checkLineOfSight)
    {
        try
        {
            if (target != null && IsPraetoriumObject(Plugin.ClientState.TerritoryType, target->BaseId) &&
                plugin.Configuration.LinkEnabled && !runtimeStopped &&
                plugin.Configuration.SyncLeaderInteractionEnabled && IsLeader &&
                Plugin.Condition[ConditionFlag.BoundByDuty] && target->GetIsTargetable() &&
                Plugin.ObjectTable.LocalPlayer is { } local)
            {
                var position = new Vector3(target->Position.X, target->Position.Y, target->Position.Z);
                if (Vector3.DistanceSquared(local.Position, position) <= 16f)
                    BroadcastInteraction(target->BaseId, target->GetName().ToString(), position);
            }
        }
        catch (Exception exception)
        {
            Plugin.Log.Verbose(exception, "プラエトリウムの操作をフォロワーと共有できませんでした。");
        }
        return praetoriumInteractionHook!.Original(system, target, checkLineOfSight);
    }
}
