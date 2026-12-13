using System;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace AltMate;

public sealed partial class CharacterLinkCoordinator
{
    private DateTime nextSealedAreaTransferCheckUtc;
    private SealedTransferHold sealedTransferHold;

    private unsafe bool UpdateSealedAreaTransfer(LinkedCharacterState leader, DateTime now)
    {
        var config = plugin.Configuration;
        var currentTerritory = Plugin.ClientState.TerritoryType;
        if (!config.SyncSealedAreaTransferEnabled ||
            !leader.LinkEnabled || !leader.InDuty || leader.LeaderContentId != leader.ContentId ||
            currentTerritory == 0 || leader.TerritoryType != currentTerritory ||
            !IsInStableDutyTerritory() || Plugin.ClientState.IsPvP ||
            Plugin.Condition.Any(ConditionFlag.WatchingCutscene, ConditionFlag.WatchingCutscene78,
                ConditionFlag.OccupiedInCutSceneEvent, ConditionFlag.Unconscious, ConditionFlag.TradeOpen) ||
            Plugin.ObjectTable.LocalPlayer is not { CurrentHp: > 0 })
        {
            sealedTransferHold.Reset();
            return false;
        }
        if (sealedTransferHold.OwnsFrame(leader.ContentId, currentTerritory, now))
        {
            AreaSyncStatus = "封鎖空間への強制転送：移動待ち";
            return true;
        }
        if (now < nextSealedAreaTransferCheckUtc)
            return false;

        nextSealedAreaTransferCheckUtc = now.AddMilliseconds(250);
        var addon = (AddonSelectYesno*)Plugin.GameGui.GetAddonByName("SelectYesno").Address;
        if (addon == null || !addon->AtkUnitBase.IsVisible || addon->PromptText == null ||
            addon->YesButton == null || !addon->YesButton->IsEnabled ||
            !MatchesSealedAreaTransferPrompt(addon->PromptText->NodeText.ToString()) ||
            !Plugin.PartyList.Any(member => (ulong)member.ContentId == leader.ContentId))
            return false;

        addon->AtkUnitBase.FireCallbackInt(0);
        sealedTransferHold.Submitted(leader.ContentId, currentTerritory, now);
        nextSealedAreaTransferCheckUtc = now.AddSeconds(2);
        AreaSyncStatus = "封鎖空間への強制転送：承認を送信";
        Plugin.Log.Information("AltMate: submitted the sealed-area transfer confirmation.");
        return true;
    }

    private static bool MatchesSealedAreaTransferPrompt(string actual)
    {
        const uint sealedAreaTransferPrompt = 102631;
        var row = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Addon>()
            .GetRowOrDefault(sealedAreaTransferPrompt);
        return SealedAreaTransferPolicy.MatchesPrompt(row?.Text.ToString(), actual);
    }
}
