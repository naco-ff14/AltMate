using System;

namespace AltMate;

internal enum LinkedFrameStage
{
    Idle, Loading, Leader, WaitingForLeader, OtherWorld, SealedTransfer, DutyExit, DutySection,
    ExternalNavigation, LinkedTravel, BoundaryRoute, Interaction, Combat, Follow,
}

internal interface ILinkedFrameProbes
{
    bool TrySealedTransfer();
    bool TryDutyExit();
    bool TryDutySection();
    void PrepareCombatBackend();
    bool ExternalNavigationOwnsMovement();
}

internal static class LinkedFramePriority
{
    // Keep probes lazy: native callbacks have side effects and must not both run in one frame.
    // Generic struct dispatch lets the real framework update reuse this order without delegates.
    internal static LinkedFrameStage Resolve<T>(ref T probes) where T : struct, ILinkedFrameProbes
    {
        if (probes.TrySealedTransfer())
            return LinkedFrameStage.SealedTransfer;
        if (probes.TryDutyExit())
            return LinkedFrameStage.DutyExit;
        if (probes.TryDutySection())
            return LinkedFrameStage.DutySection;
        probes.PrepareCombatBackend();
        return probes.ExternalNavigationOwnsMovement() ? LinkedFrameStage.ExternalNavigation : LinkedFrameStage.Follow;
    }
}

internal struct SealedTransferHold
{
    private ulong leader;
    private uint territory;
    private DateTime expiresUtc;

    internal void Submitted(ulong leaderId, uint territoryId, DateTime now)
    {
        leader = leaderId;
        territory = territoryId;
        expiresUtc = now.AddSeconds(2);
    }

    internal bool OwnsFrame(ulong leaderId, uint territoryId, DateTime now)
    {
        if (leader != 0 && leader == leaderId && territory == territoryId && now < expiresUtc)
            return true;
        Reset();
        return false;
    }

    internal void Reset() => this = default;
}
