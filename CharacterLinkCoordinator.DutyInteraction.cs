using System;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;

namespace AltMate;

public sealed partial class CharacterLinkCoordinator
{
    private string dutyObjectConfirmationTarget = string.Empty;
    private Hook<InteractWithObjectDelegate>? dutyObjectInteractionHook;

    private unsafe delegate ulong InteractWithObjectDelegate(TargetSystem* system, GameObject* target, bool checkLineOfSight);

    private uint dutyObjectConfirmationTerritory;
    private uint pendingInteractionTerritory;
    private bool pendingDutyObjectInteraction;
    private bool observedDutyObjectInteraction;
    private DateTime lastNativeDutyObjectInteractionUtc;
    private uint lastNativeDutyObjectDataId;

    private static bool CanSyncDutyObjects() =>
        Plugin.Condition[ConditionFlag.BoundByDuty] && !Plugin.Condition[ConditionFlag.InDeepDungeon];

    private unsafe void TryHookDutyObjectInteraction()
    {
        try
        {
            dutyObjectInteractionHook = Plugin.InteropProvider.HookFromAddress<InteractWithObjectDelegate>(
                (nint)TargetSystem.MemberFunctionPointers.InteractWithObject, InteractWithObjectDetour);
            dutyObjectInteractionHook.Enable();
        }
        catch (Exception exception)
        {
            Plugin.Log.Warning(exception, "コンテンツ内のオブジェクト操作を監視できませんでした。");
        }
    }

    private unsafe ulong InteractWithObjectDetour(TargetSystem* system, GameObject* target, bool checkLineOfSight)
    {
        try
        {
            if (target != null && target->BaseId != 0 &&
                plugin.Configuration.LinkEnabled && !runtimeStopped &&
                plugin.Configuration.SyncLeaderInteractionEnabled && IsLeader &&
                CanSyncDutyObjects() && target->GetIsTargetable() &&
                target->GetObjectKind() == ObjectKind.EventObj &&
                Plugin.ObjectTable.LocalPlayer is { } local)
            {
                var position = new Vector3(target->Position.X, target->Position.Y, target->Position.Z);
                if (Vector3.DistanceSquared(local.Position, position) <= 16f)
                {
                    lastNativeDutyObjectInteractionUtc = DateTime.UtcNow;
                    lastNativeDutyObjectDataId = target->BaseId;
                    BroadcastInteraction(target->BaseId, target->GetName().ToString(), position, true);
                }
            }
        }
        catch (Exception exception)
        {
            Plugin.Log.Verbose(exception, "コンテンツ内の操作をフォロワーと共有できませんでした。");
        }
        return dutyObjectInteractionHook!.Original(system, target, checkLineOfSight);
    }
}
