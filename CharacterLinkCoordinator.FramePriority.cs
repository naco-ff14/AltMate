using System;

namespace AltMate;

public sealed partial class CharacterLinkCoordinator
{
    private LinkedFrameStage linkedFrameStage;

    internal string LinkedFrameStatus => linkedFrameStage switch
    {
        LinkedFrameStage.Loading => Loc.L("ロード・エリア切り替え待ち", "Waiting for loading or zone transition"),
        LinkedFrameStage.Leader => Loc.L("リーダー。フォロワーの状態はキャラ一覧で確認", "Leader. See the character list for followers."),
        LinkedFrameStage.WaitingForLeader => Loc.L("リーダーからの状態更新待ち", "Waiting for a fresh leader status"),
        LinkedFrameStage.OtherWorld => Loc.L("別ワールドのため待機", "Waiting: leader is in another world"),
        LinkedFrameStage.SealedTransfer or LinkedFrameStage.DutyExit => Loc.Status(AreaSyncStatus),
        LinkedFrameStage.DutySection => Loc.Status(LastAction),
        LinkedFrameStage.ExternalNavigation => Loc.L("他のvnavmesh移動の完了待ち", "Waiting for another vnavmesh movement"),
        LinkedFrameStage.LinkedTravel => Loc.L("転送・別エリア移動を優先", "Prioritizing travel or zone transition"),
        LinkedFrameStage.BoundaryRoute => Loc.L("リーダーが通った境界まで移動中", "Retracing the leader's route to the zone boundary"),
        LinkedFrameStage.Interaction => Loc.L("連携中のNPC・オブジェクト操作を優先", "Prioritizing a linked NPC or object interaction"),
        LinkedFrameStage.Combat => Loc.Status(LastAction),
        LinkedFrameStage.Follow => Loc.Status(LastAction),
        _ => Loc.L("追従停止中", "Following is stopped"),
    };

    private readonly struct LinkedFrameworkProbes(
        CharacterLinkCoordinator owner, LinkedCharacterState leader, DateTime now, bool stableDuty, bool differentTerritory) : ILinkedFrameProbes
    {
        public bool TrySealedTransfer() => owner.UpdateSealedAreaTransfer(leader, now);

        public bool TryDutyExit()
        {
            owner.ObserveDutyFollowTrail(leader);
            return stableDuty && owner.UpdateDutyExitSync(leader, now);
        }

        public bool TryDutySection() => owner.UpdateDutySectionFollow(leader, now);

        public void PrepareCombatBackend()
        {
            if (differentTerritory)
            {
                owner.UpdateBmrRoleDodge(false);
                return;
            }
            owner.UpdateFollowerBmrStartup();
            owner.SyncLeaderBmrControls(leader);
            owner.UpdateBmrRoleDodge(stableDuty && leader.InDuty &&
                leader.TerritoryType == Plugin.ClientState.TerritoryType, leader);
        }

        public bool ExternalNavigationOwnsMovement() =>
            !owner.vnavRecoveryActive && owner.IsVnavMovementRunning() && !owner.lifestreamBusyThisFrame;
    }
}
