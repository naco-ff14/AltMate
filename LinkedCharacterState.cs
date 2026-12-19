using System;

namespace AltMate;

public sealed class LinkedCharacterState
{
    public ulong PlayerObjectId { get; set; }
    public string? BmrPreset { get; set; }
    public bool BmrPresetKnown { get; set; }
    public bool BmrForceDisabled { get; set; }
    public bool? BmrAiEnabled { get; set; }
    public Guid BmrAiOperation { get; set; }
    public int Protocol { get; set; }
    public uint Sequence { get; set; }
    public string LinkKey { get; set; } = string.Empty;
    public string Kind { get; set; } = "state";
    public ulong ContentId { get; set; }
    public string CharacterName { get; set; } = "不明";
    public string WorldName { get; set; } = "不明";
    public uint TerritoryType { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public float Rotation { get; set; }
    public string JobName { get; set; } = "—";
    public uint CurrentHp { get; set; }
    public uint MaxHp { get; set; }
    public bool InCombat { get; set; }
    public bool CombatStackRequested { get; set; }
    public bool Mounted { get; set; }
    public bool RidingPillion { get; set; }
    public bool Flying { get; set; }
    public bool InDuty { get; set; }
    public uint DutySectionGeneration { get; set; }
    public bool DutySectionLoading { get; set; }
    public byte CastActionType { get; set; }
    public uint CastActionId { get; set; }
    public uint ActiveAetheryteId { get; set; }
    public uint ActiveCustomAetheryteId { get; set; }
    public uint ActiveResidentialAetheryteId { get; set; }
    public string LastAction { get; set; } = string.Empty;
    public string CombatStatus { get; set; } = string.Empty;
    public string OccultTravelStatus { get; set; } = string.Empty;
    public string GeneralTravelStatus { get; set; } = string.Empty;
    public string HousingTravelStatus { get; set; } = string.Empty;
    public string AreaSyncStatus { get; set; } = string.Empty;
    public string TreasureStatus { get; set; } = string.Empty;
    public string WorldLinkStatus { get; set; } = string.Empty;
    public uint DestinationAetheryteId { get; set; }
    public byte DestinationSubIndex { get; set; }
    public ushort HousingWorldId { get; set; }
    public ushort HousingTerritoryId { get; set; }
    public byte HousingWard { get; set; }
    public byte HousingPlot { get; set; }
    public ulong HousingHouseId { get; set; }
    public DateTime ReceivedAtUtc { get; set; }
    public bool LinkEnabled { get; set; }
    public ulong LeaderContentId { get; set; }
    public bool AutoFollow { get; set; }
    public bool SyncJumpEnabled { get; set; }
    public bool SyncSprintEnabled { get; set; }
    public long MovementActionSentAtUnixMilliseconds { get; set; }
    public bool AutoRidePillion { get; set; }
    public bool MountRouletteFallbackEnabled { get; set; }
    public bool AutoAcceptPartyInviteEnabled { get; set; }
    public bool PauseInCombat { get; set; }
    public bool FollowNearby { get; set; }
    public float FollowDistance { get; set; }
    public bool PreferBossModFollow { get; set; }
    public bool VnavmeshStuckRecoveryEnabled { get; set; }
    public bool SyncLeaderInteractionEnabled { get; set; }
    public bool CombatLinkEnabled { get; set; }
    public bool AutoBarrierLeaderEnabled { get; set; }
    public bool UseBossModReborn { get; set; }
    public BossModCombatRole BossModRole { get; set; }
    public bool UseRotationSolverReborn { get; set; }
    public float DeepDungeonCombatDelaySeconds { get; set; } = 3f;
    public float CombatStopDelaySeconds { get; set; }
    public bool OccultAethernetSyncEnabled { get; set; }
    public bool SyncReturnEnabled { get; set; }
    public bool SyncDutyCommenceEnabled { get; set; }
    public bool SyncTeleportInvitationEnabled { get; set; }
    public bool SyncRegularTeleportEnabled { get; set; }
    public bool SyncCityAethernetEnabled { get; set; }
    public bool SyncResidentialAethernetEnabled { get; set; }
    public bool SyncZoneBoundaryEnabled { get; set; }
    public bool SyncFreeCompanyEstateEnabled { get; set; }
    public bool AutoOpenNearbyTreasureEnabled { get; set; }
    public uint InteractionSequence { get; set; }
    public bool DutyObjectInteraction { get; set; }
    public uint InteractionTargetDataId { get; set; }
    public string InteractionTargetName { get; set; } = string.Empty;
    public float InteractionTargetX { get; set; }
    public float InteractionTargetY { get; set; }
    public float InteractionTargetZ { get; set; }
    public long SharedConfigurationRevision { get; set; }
    public ulong TargetContentId { get; set; }
    public ushort EmoteId { get; set; }
}
