using System;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace AltMate;

internal sealed unsafe partial class SubmarineCycle
{
    private const uint CeruleumTank = 10155;
    private const uint MagitekRepairMaterials = 10373;
    private readonly SubmarineSupplyGate supplyGate = new();
    private long supplyHoldRemaining;
    internal bool PausedForSupplies => supplyGate.Held.HasValue;

    private static SubmarineSupplyCounts? ReadCycleSupplies()
    {
        var inventory = InventoryManager.Instance();
        if (inventory == null) return null;
        var fuel = 0;
        var repair = 0;
        foreach (var type in Bags)
        {
            var bag = inventory->GetInventoryContainer(type);
            if (bag == null || !bag->IsLoaded) return null;
            for (var i = 0; i < bag->Size; i++)
            {
                var slot = bag->GetInventorySlot(i);
                if (slot == null || slot->Quantity <= 0) continue;
                if (slot->ItemId == CeruleumTank) fuel += slot->Quantity;
                else if (slot->ItemId == MagitekRepairMaterials) repair += slot->Quantity;
            }
        }
        return new SubmarineSupplyCounts(fuel, repair);
    }

    private static string FormatCycleSupplies(SubmarineSupplyCounts counts) => Loc.L(
        $"青燐水バレル {counts.Fuel}個 / 魔導機械修理材 {counts.Repair}個",
        $"Ceruleum Tanks: {counts.Fuel} / Magitek Repair Materials: {counts.Repair}");

    private void ShowSupplyHold(SubmarineSupplyCounts counts) => Status = Loc.L(
        $"{current.Name} — 補充待ち（一時停止）：{FormatCycleSupplies(counts)}。両方100個以上に補充して再開してください。",
        $"{current.Name} — Paused for supplies: {FormatCycleSupplies(counts)}. Restock both to at least 100 before resuming.");

    private bool CheckCycleSupplies(bool afterVoyages = false)
    {
        var wasRecorded = supplyGate.AfterDispatch.HasValue;
        var decision = supplyGate.Check(ReadCycleSupplies(), afterVoyages);
        if (!wasRecorded && supplyGate.AfterDispatch is { } observed)
        {
            plugin.Configuration.SubmarineCycleSupplySnapshots[current.Id] =
                new SubmarineSupplySnapshot(observed.Fuel, observed.Repair, DateTimeOffset.UtcNow);
            plugin.Configuration.Save();
        }
        switch (decision)
        {
            case SubmarineSupplyDecision.Ready:
                return true;
            case SubmarineSupplyDecision.WaitForInventory:
                Status = Loc.L($"{current.Name} — 燃料・修理材の所持数を確認中",
                    $"{current.Name} — Checking fuel and repair supplies");
                return false;
            default:
                StopMovement();
                supplyHoldRemaining = Math.Max(15000, deadline - Environment.TickCount64);
                if (supplyGate.Held is { } stock) ShowSupplyHold(stock);
                return false;
        }
    }

    internal void ResumeAfterRestock()
    {
        if (!Running || !PausedForSupplies) return;
        if (!IsReady || Plugin.PlayerState.ContentId != current.Id)
        {
            Status = Loc.L($"{current.Name}で操作可能になってから再開してください。",
                $"Log in as {current.Name} and wait until ready before resuming.");
            return;
        }

        try
        {
            ValidateStart(requireTravel: true);
            switch (supplyGate.Resume(ReadCycleSupplies()))
            {
                case SubmarineSupplyDecision.WaitForInventory:
                    Status = Loc.L("所持品の読み込みが完了してから再開してください。",
                        "Wait for your inventory to finish loading before resuming.");
                    return;
                case SubmarineSupplyDecision.Refill:
                    if (supplyGate.Held is { } stock) ShowSupplyHold(stock);
                    return;
            }

            deadline = Environment.TickCount64 + supplyHoldRemaining;
            nextTick = 0;
            if (stage == Stage.Voyages)
            {
                panelExitStartedAt = 0;
                panelIdleSince = 0;
            }
            Status = Loc.L($"{current.Name} — 周回を再開しました", $"{current.Name} — Cycle resumed");
        }
        catch (Exception ex)
        {
            Status = ex.Message;
        }
    }
}
