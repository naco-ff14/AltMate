using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;

namespace AltMate;

internal sealed unsafe partial class SubmarineCycle
{
    private static readonly InventoryType[] Bags =
        [InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4];

    private delegate void SellItemDelegate(nint commandModule, uint slot, InventoryType inventory, uint unused, uint command);
    private const uint HaveRetainerSellItem = 5;
    private bool restoreRetainerAutomation;
    private bool saleFinished;
    private ulong selectedRetainerId;
    private SellItemDelegate? sellItem;
    private (uint Id, int Before, int Quantity, bool Split, long Deadline)? pendingInventoryChange;
    private readonly Dictionary<uint, int> inventoryBeforeVoyages = new();
    private readonly Dictionary<uint, int> saleGoals = new();

    private void InitializeSell()
    {
        var address = Plugin.SigScanner.ScanText("48 89 5C 24 ?? 48 89 6C 24 ?? 48 89 74 24 ?? 57 48 83 EC 30 48 8B 5C 24 ?? 41 8B F0");
        sellItem = Marshal.GetDelegateForFunctionPointer<SellItemDelegate>(address);
    }

    private void RestoreRetainerAutomation()
    {
        if (!restoreRetainerAutomation) return;
        restoreRetainerAutomation = false;
        try { Plugin.PluginInterface.GetIpcSubscriber<bool, object>("AutoRetainer.SetSuppressed").InvokeAction(false); }
        catch (Exception ex) { Plugin.Log.Warning(ex, "AutoRetainerのリテイナー処理を復元できませんでした。"); }
    }

    private void CaptureResult()
    {
        var addon = (AtkUnitBase*)Plugin.GameGui.GetAddonByName("AirShipExplorationResult").Address;
        if (addon == null || !addon->IsVisible) return;
        var housing = HousingManager.Instance();
        if (housing == null || housing->WorkshopTerritory == null) return;
        var vessel = housing->WorkshopTerritory->Submersible.DataPointers[4].Value;
        if (vessel == null) return;

        var name = System.Text.Encoding.UTF8.GetString(vessel->Name).TrimEnd('\0');
        if (!enabledSubmarines.Contains(name) || !voyages.Add(name)) return;
        sawResult = true;
        foreach (var item in vessel->GatheredData)
        {
            Add(item.ItemIdPrimary, item.ItemCountPrimary);
            Add(item.ItemIdAdditional, item.ItemCountAdditional);
        }

        void Add(uint id, int amount)
        {
            if (id != 0 && amount > 0) rewards[id] = rewards.GetValueOrDefault(id) + amount;
        }
    }

    private void PrepareSale()
    {
        if (!expectedReturns.IsSubsetOf(voyages))
            throw new InvalidOperationException("帰還結果をすべて記録できなかったため、売却を中止しました。");
        saleGoals.Clear();
        foreach (var (id, quantity) in rewards)
        {
            if (!sellItems.Contains(id)) continue;
            var increase = BagSlots(id).Sum(x => x.Quantity) - inventoryBeforeVoyages.GetValueOrDefault(id);
            if (increase < quantity)
                throw new InvalidOperationException($"回収品 {id} の所持数が一致しません。AutoRetainerの自動売却・破棄を確認してください。");
            saleGoals[id] = quantity;
        }
        Enter(Stage.Bell, 90);
    }

    private void UpdateBell()
    {
        var housing = HousingManager.Instance();
        if (housing == null || !housing->IsInWorkshop())
            throw new InvalidOperationException("地下工房のリテイナーベルを利用できません。");
        if (Occupied || Call(Ar + "IsBusy")) return;
        var name = Plugin.DataManager.GetExcelSheet<EObjName>().GetRow(2000401).Singular.ToString();
        var local = Plugin.ObjectTable.LocalPlayer!;
        var bell = Plugin.ObjectTable
            .Where(x => x.IsTargetable && (x.ObjectKind is ObjectKind.EventObj or ObjectKind.HousingEventObject) &&
                (x.BaseId == 2000401 || string.Equals(x.Name.TextValue, name, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(x => System.Numerics.Vector3.DistanceSquared(x.Position, local.Position)).FirstOrDefault();
        if (bell is null) return;
        if (!Call("AutoRetainer.GetSuppressed"))
        {
            Plugin.PluginInterface.GetIpcSubscriber<bool, object>("AutoRetainer.SetSuppressed").InvokeAction(true);
            restoreRetainerAutomation = true;
        }
        if (!ApproachAndInteract(bell)) return;
        Enter(Stage.Sell, 180);
        interactionTarget = bell.EntityId;
        pendingInventoryChange = null;
        saleFinished = false;
        selectedRetainerId = 0;
    }

    private static AtkUnitBase* ReadyAddon(string name)
    {
        var addon = (AtkUnitBase*)Plugin.GameGui.GetAddonByName(name).Address;
        return addon != null && addon->IsVisible && addon->IsReady ? addon : null;
    }

    private void SelectFirstAvailableRetainer(AtkUnitBase* list)
    {
        var manager = RetainerManager.Instance();
        if (manager == null || !manager->IsReady) return;
        for (uint index = 0; index < 10; index++)
        {
            const uint firstRetainerOffset = 3;
            const uint retainerRowWidth = 10;
            const uint activeFlagOffset = 8;
            var activeFlag = firstRetainerOffset + index * retainerRowWidth + activeFlagOffset;
            if (activeFlag >= list->AtkValuesCount) break;
            if (list->AtkValues[activeFlag].Type != AtkValueType.Bool || !list->AtkValues[activeFlag].Bool)
                continue;
            var retainer = manager->GetRetainerBySortedIndex(index);
            if (retainer == null || retainer->RetainerId == 0) continue;
            selectedRetainerId = retainer->RetainerId;
            var args = stackalloc AtkValue[4];
            args[0].SetInt(2);
            args[1].SetUInt(index);
            args[2] = default;
            args[3] = default;
            list->FireCallback(4, args, true);
            return;
        }
    }

    private static bool SelectRetainerOption(uint textId) =>
        SelectMenu(Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Addon>().GetRow(textId).Text.ToString().Trim());

    private void UpdateSale()
    {
        if (saleFinished && !Plugin.Condition[ConditionFlag.OccupiedSummoningBell])
        {
            RestoreRetainerAutomation();
            CompleteCharacter("帰還・出航・リテイナー売却完了");
            return;
        }
        if (Plugin.TargetManager.Target?.EntityId != interactionTarget)
            throw new InvalidOperationException("売却中にリテイナーベルからターゲットが変わりました。");
        if (!Plugin.Condition[ConditionFlag.OccupiedSummoningBell]) return;
        if (Call(Ar + "IsBusy"))
            throw new InvalidOperationException("ベルで別のAutoRetainer処理が開始されました。");
        if (pendingInventoryChange is { } pending)
        {
            var currentSlots = BagSlots(pending.Id);
            var quantity = currentSlots.Sum(x => x.Quantity);
            var confirmed = pending.Split
                ? quantity == pending.Before && currentSlots.Any(x => x.Quantity == pending.Quantity)
                : quantity == pending.Before - pending.Quantity;
            if (!confirmed)
            {
                if (Environment.TickCount64 >= pending.Deadline)
                    throw new InvalidOperationException("売却またはスタック分割を確認できません。");
                return;
            }
            if (!pending.Split)
                sold[pending.Id] = sold.GetValueOrDefault(pending.Id) + pending.Quantity;
            pendingInventoryChange = null;
        }

        var retainer = AgentModule.Instance()->GetAgentByInternalId(AgentId.Retainer);
        var inventoryOpen = ReadyAddon("InventoryRetainer") != null || ReadyAddon("InventoryRetainerLarge") != null;
        var list = ReadyAddon("RetainerList");
        if (saleFinished)
        {
            if (inventoryOpen && retainer != null && retainer->IsAgentActive())
                retainer->Hide();
            else if (!SelectRetainerOption(2383) && list != null)
                list->FireCallbackInt(-1);
            return;
        }

        if (!inventoryOpen || retainer == null || !retainer->IsAgentActive())
        {
            if (!SelectRetainerOption(2378) && list != null)
                SelectFirstAvailableRetainer(list);
            return;
        }
        var manager = RetainerManager.Instance();
        if (selectedRetainerId == 0 || manager == null || manager->LastSelectedRetainerId != selectedRetainerId)
            throw new InvalidOperationException("選択したリテイナーを確認できません。");

        var goal = saleGoals.FirstOrDefault(x => sold.GetValueOrDefault(x.Key) < x.Value);
        if (goal.Key == 0)
        {
            saleFinished = true;
            retainer->Hide();
            return;
        }

        var id = goal.Key;
        var item = Plugin.DataManager.GetExcelSheet<Item>().GetRowOrDefault(id);
        if (item is null || item.Value.PriceLow == 0 ||
            Plugin.PluginInterface.GetIpcSubscriber<uint, bool>(Ar + "IsItemProtected").InvokeFunc(id))
            throw new InvalidOperationException($"保護されているか売却できないアイテムです（{id}）。");

        var slots = BagSlots(id);
        var remaining = goal.Value - sold.GetValueOrDefault(id);
        var before = slots.Sum(x => x.Quantity);
        if (before - inventoryBeforeVoyages.GetValueOrDefault(id) < remaining)
            throw new InvalidOperationException($"売却前の所持数が回収記録と一致しません（{id}）。");

        var slot = slots.FirstOrDefault(x => x.Quantity <= remaining);
        if (slot.Quantity != 0)
        {
            var commandModule = &((AgentRetainer*)retainer)->InventoryContextEvent;
            sellItem!((nint)commandModule, slot.Index, slot.Container, 0, HaveRetainerSellItem);
            pendingInventoryChange = (id, before, slot.Quantity, false, Environment.TickCount64 + 5000);
            return;
        }

        slot = slots[0];
        InventoryManager.Instance()->SplitItem(slot.Container, slot.Index, remaining);
        pendingInventoryChange = (id, before, remaining, true, Environment.TickCount64 + 5000);
    }

    private readonly record struct BagSlot(InventoryType Container, ushort Index, int Quantity);

    private static List<BagSlot> BagSlots(uint itemId)
    {
        var result = new List<BagSlot>();
        var inventory = InventoryManager.Instance();
        if (inventory == null) throw new InvalidOperationException("所持品を取得できません。");
        foreach (var type in Bags)
        {
            var bag = inventory->GetInventoryContainer(type);
            if (bag == null || !bag->IsLoaded)
                throw new InvalidOperationException("所持品の読み込みが完了していません。");
            for (ushort i = 0; i < bag->Size; i++)
            {
                var slot = bag->GetInventorySlot(i);
                if (slot != null && slot->ItemId == itemId && slot->Quantity > 0 &&
                    slot->Flags == InventoryItem.ItemFlags.None)
                    result.Add(new BagSlot(type, i, slot->Quantity));
            }
        }
        return result;
    }
}
