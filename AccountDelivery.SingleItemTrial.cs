using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Lumina.Excel.Sheets;

namespace AltMate;

internal sealed unsafe partial class AccountDelivery
{
    private string? trialWorld;
    private uint trialKey;
    private int expectedSlotRemaining;
    private bool trialNumeric;
    private long trialArrived;
    private Dictionary<uint,int> trialBefore = new();

    internal void StartSingleItemTrial(uint item, string destination)
    {
        if (Running || discoveryActive) return;
        try
        {
            if (LiveAccount()==0 || Plugin.PlayerState.CharacterName != "Tomo Peony" ||
                Plugin.PlayerState.HomeWorld.Value.Name.ToString() != "Pandaemonium")
                throw new InvalidOperationException("Tomo Peony@Pandaemoniumで開始してください");
            if (Plugin.PlayerState.HomeWorld.RowId != Plugin.PlayerState.CurrentWorld.RowId || !BagReady() ||
                Plugin.Condition.Any(ConditionFlag.InCombat,ConditionFlag.BoundByDuty,ConditionFlag.OccupiedSummoningBell))
                throw new InvalidOperationException("Tomoのホームワールドで、呼び鈴を閉じて開始してください");
            if (!Plugin.DataManager.GetExcelSheet<Item>().TryGetRow(item,out var row) || item <= 1 || row.IsUntradable)
                throw new InvalidOperationException("テストするアイテムを1種類選んでください");
            var world = Plugin.DataManager.GetExcelSheet<World>().FirstOrDefault(w=>w.IsPublic &&
                w.Name.ToString().Equals(destination.Trim(),StringComparison.OrdinalIgnoreCase));
            if (world.RowId == 0 || world.RowId == Plugin.PlayerState.CurrentWorld.RowId)
                throw new InvalidOperationException("移動先に別の公開ワールドを指定してください");
            if (Busy("Lifestream.IsBusy") || AutoRetainerState("GetMultiModeStatus") || AutoRetainerState("IsBusy"))
                throw new InvalidOperationException("LifestreamとAutoRetainerを待機状態にしてください");
            Directory.CreateDirectory(Folder);
            senderAccount = LiveAccount();
            accountLease = Lease($"automation-account-{senderAccount}.lock");
            donor = new Sender(Plugin.PlayerState.ContentId,"Tomo Peony@Pandaemonium");
            recipient = 0;
            donors.Clear();
            visited.Clear();
            selected = 0;
            closing = false;
            pendingKey = 0;
            teleportTerritory = 0;
            auditWorld = null;
            items = [item];
            trialBefore = BagCounts(items);
            confirmedBags = new(trialBefore);
            trialWorld = world.Name.ToString();
            trialKey = 0;
            trialNumeric = false;
            trialArrived = 0;
            Report.Clear();
            Enter(Step.Bell,"1個テスト：リテイナーを確認",360);
            AuditInventory("1個テスト開始",trialWorld);
        }
        catch (Exception ex) { Stop(ex.Message); }
    }

    private void VerifyTrialTravel()
    {
        if (Busy("Lifestream.IsBusy") || !BagReady()) return;
        if (Plugin.PlayerState.CurrentWorld.Value.Name.ToString()!=trialWorld)
        {
            if (requested) return;
            ChangeDeliveryWorld(trialWorld!);
            requested = lsOwned = true;
            return;
        }
        if (trialArrived == 0) trialArrived = Environment.TickCount64;
        if (Environment.TickCount64-trialArrived < 5000) return;
        var after = BagCounts(items);
        var before = trialBefore.GetValueOrDefault(trialKey);
        var count = after.GetValueOrDefault(trialKey);
        bool ok = count == before+1 && confirmedBags != null &&
            after.OrderBy(x=>x.Key).SequenceEqual(confirmedBags.OrderBy(x=>x.Key));
        var name = Plugin.DataManager.GetExcelSheet<Item>().GetRow(trialKey % Hq).Name;
        var result = $"1個テスト{(ok ? "成功" : "不一致")}：{name}{(trialKey >= Hq ? " HQ" : " NQ")}、取り出し前 {before} → 取り出し後 {before+1} → {trialWorld}到着後 {count}";
        AuditInventory("1個テスト結果",result);
        Stop(result);
    }
}
