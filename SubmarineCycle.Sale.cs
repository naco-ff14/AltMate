using System;
using FFXIVClientStructs.FFXIV.Client.UI;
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
    private long dismissConfirmationUntil;
    private ulong selectedRetainerId;
    private long nextRetainerDialogueAt;
    private SellItemDelegate? sellItem;
    private (RewardItem Item, int Before, int Quantity, bool Split, long Deadline)? pendingInventoryChange;
    private readonly Dictionary<RewardItem, int> inventoryBeforeVoyages = new();
    private readonly Dictionary<RewardItem, int> saleGoals = new();
    private readonly List<string> skippedSales = new();

    internal sealed record SalePreview(ulong Owner, SaleLine[] Items);
    internal readonly record struct SaleLine(uint Id, bool Hq, string Name, int Quantity);

    internal SalePreview PreviewSale()
    {
        ValidateStart(requireTravel: false);
        var owner = Plugin.PlayerState.ContentId;
        var items = Plugin.DataManager.GetExcelSheet<Item>();
        var isProtected = Plugin.PluginInterface.GetIpcSubscriber<uint, bool>(Ar + "IsItemProtected");
        var lines = new List<SaleLine>();
        foreach (var id in plugin.Configuration.SubmarineCycleSellItems.Distinct().Order())
        {
            var row = items.GetRowOrDefault(id);
            if (row is null || row.Value.PriceLow == 0 || isProtected.InvokeFunc(id)) continue;
            Add(new RewardItem(id, false));
            Add(new RewardItem(id, true));
        }
        if (lines.Count == 0)
            throw new InvalidOperationException("売却可能な登録品が所持品にありません。");
        return new(owner, lines.ToArray());

        void Add(RewardItem item)
        {
            var quantity = BagSlots(item).Sum(x => x.Quantity);
            if (quantity > 0)
                lines.Add(new(item.Id, item.HighQuality, item.DisplayName(items), quantity));
        }
    }

    internal void StartSaleOnly(SalePreview confirmed)
    {
        if (Running) return;
        try
        {
            ValidateStart(requireTravel: false);
            if (Plugin.PlayerState.ContentId != confirmed.Owner)
                throw new InvalidOperationException("キャラクターが切り替わりました。売却をやり直してください。");
            var housing = HousingManager.Instance();
            if (housing == null || !housing->IsInWorkshop())
                throw new InvalidOperationException("地下工房に入ってから売却を開始してください。");
            var active = RequireCharacter(Plugin.PlayerState.ContentId);
            var actual = PreviewSale();
            if (!actual.Items.SequenceEqual(confirmed.Items))
                throw new InvalidOperationException("売却対象が変わりました。内容を再確認してください。");
            saleGoals.Clear();
            inventoryBeforeVoyages.Clear();
            foreach (var line in actual.Items)
            {
                var item = new RewardItem(line.Id, line.Hq);
                saleGoals[item] = line.Quantity;
                inventoryBeforeVoyages[item] = 0;
            }

            InitializeSell();
            AcquireAccountLease(active.Account);
            current = active;
            queue.Clear();
            rewards.Clear();
            sold.Clear();
            skippedSales.Clear();
            History.Clear();
            SaleOnly = true;
            Running = true;
            Enter(Stage.Bell);
        }
        catch (Exception ex) { Stop(ex.Message); }

    }

    private void InitializeSell()
    {
        var address = Plugin.SigScanner.ScanText("48 89 5C 24 ?? 48 89 6C 24 ?? 48 89 74 24 ?? 57 48 83 EC 30 48 8B 5C 24 ?? 41 8B F0");
        sellItem = Marshal.GetDelegateForFunctionPointer<SellItemDelegate>(address);
    }

    private long retryRestoreAt;
    internal bool RestorePending => restoreRetainerAutomation && retryRestoreAt != 0;

    private bool RestoreRetainerAutomation(bool force = false)
    {
        if (!restoreRetainerAutomation) return true;
        if (!force && Environment.TickCount64 < retryRestoreAt) return false;
        try
        {
            Plugin.PluginInterface.GetIpcSubscriber<bool, object>("AutoRetainer.SetSuppressed").InvokeAction(false);
            restoreRetainerAutomation = false;
            retryRestoreAt = 0;
            return true;
        }
        catch (Exception ex)
        {
            if (!RestorePending || force)
                Plugin.Log.Warning(ex, "AutoRetainerのリテイナー処理を復元できませんでした。");
            retryRestoreAt = Environment.TickCount64 + 5000;
            return false;
        }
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
            Add(item.ItemIdPrimary, item.ItemCountPrimary, item.ItemHQPrimary);
            Add(item.ItemIdAdditional, item.ItemCountAdditional, item.ItemHQAdditional);
        }

        void Add(uint id, int amount, bool highQuality)
        {
            if (id == 0 || amount <= 0) return;
            var item = new RewardItem(id, highQuality);
            rewards[item] = rewards.GetValueOrDefault(item) + amount;
        }
    }

    private void PrepareSale()
    {
        if (!expectedReturns.IsSubsetOf(voyages))
            throw new InvalidOperationException("帰還結果をすべて記録できなかったため、売却を中止しました。");
        saleGoals.Clear();
        var itemSheet = Plugin.DataManager.GetExcelSheet<Item>();
        foreach (var (item, quantity) in rewards)
        {
            if (!sellItems.Contains(item.Id)) continue;
            var currentQuantity = BagSlots(item).Sum(x => x.Quantity);
            if (!inventoryBeforeVoyages.TryGetValue(item, out var previousQuantity) ||
                currentQuantity - previousQuantity < quantity)
            {
                var name = item.DisplayName(itemSheet);
                var before = inventoryBeforeVoyages.ContainsKey(item) ? previousQuantity.ToString() : "未記録";
                skippedSales.Add($"{name}（回収 {quantity}個、所持 {before} → {currentQuantity}個）");
                continue;
            }
            saleGoals[item] = quantity;
        }
        if (saleGoals.Count == 0)
            CompleteCharacter("帰還・出航完了");
        else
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
        dismissConfirmationUntil = 0;
        selectedRetainerId = 0;
        nextRetainerDialogueAt = 0;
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

    private static bool SelectRetainerOption(bool dismiss)
    {
        var addon = (AddonSelectString*)ReadyAddon("SelectString");
        if (addon == null) return false;
        var menu = &addon->PopupMenu.PopupMenu;
        if (menu->EntryNames == null) return false;
        // The game appends the current deposit count to the localized action label.
        var row = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Addon>().GetRow(dismiss ? 2383u : 2378u);
        var label = row.Text.ExtractText().Trim();
        var japanese = dismiss ? "リテイナーを帰す" : "アイテムの受け渡し";
        for (var i = 0; i < menu->EntryCount; i++)
        {
            var text = menu->EntryNames[i].ToString().Trim();
            if (!text.StartsWith(japanese, StringComparison.Ordinal) &&
                (label.Length == 0 || !text.StartsWith(label, StringComparison.OrdinalIgnoreCase))) continue;
            addon->AtkUnitBase.FireCallbackInt(i);
            return true;
        }
        return false;
    }

    private void AdvanceRetainerDialogue()
    {
        var now = Environment.TickCount64;
        if (now < nextRetainerDialogueAt) return;
        var talk = ReadyAddon("Talk");
        var stage = AtkStage.Instance();
        if (talk == null || stage == null) return;
        var click = new AtkEvent
        {
            Listener = &talk->AtkEventListener,
            Target = &stage->AtkEventTarget,
        };
        AtkEventData data = default;
        talk->ReceiveEvent(AtkEventType.MouseClick, 0, &click, &data);
        nextRetainerDialogueAt = now + 600;
    }

    private bool HandleBuybackDialog()
    {
        const string expected = "リテイナーを帰すと売却依頼アイテムの買い戻しができなくなりますが、よろしいですか?";
        static string Clean(string value) => string.Concat(value.Where(c =>
            !char.IsWhiteSpace(c) && !char.IsControl(c) && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format))
            .Replace('？', '?');

        var now = Environment.TickCount64;
        var visible = false;
        for (var i = 1; i <= 99; i++)
        {
            var unit = (AtkUnitBase*)Plugin.GameGui.GetAddonByName("SelectYesno", i).Address;
            if (unit == null) break;
            if (!unit->IsVisible) continue;
            visible = true;
            if (!saleFinished || sold.Count == 0 || selectedRetainerId == 0)
            {
                Status = $"{current.Name} — 売却完了前の確認・手動操作待ち";
                return true;
            }
            if (now >= dismissConfirmationUntil)
            {
                Status = $"{current.Name} — 帰還確認の受付時間外・手動操作待ち";
                return true;
            }
            Status = $"{current.Name} — 買い戻し確認文の読み込み待ち";
            if (!unit->IsReady) continue;
            var node = unit->GetTextNodeById(2);
            if (node == null) continue;
            var prompt = Clean(node->NodeText.ToString());
            if (prompt.Length == 0) continue;
            if (prompt != expected)
            {
                Status = $"{current.Name} — 買い戻し確認文と不一致・手動操作待ち";
                continue;
            }
            var dialog = (AddonSelectYesno*)unit;
            Status = $"{current.Name} — 買い戻し確認の「はい」有効化待ち";
            if (dialog->YesButton == null || !dialog->YesButton->IsEnabled) return true;
            if (now < nextBuybackClick) return true;
            nextBuybackClick = now + 1500;
            Status = $"{current.Name} — 買い戻し終了を確認・帰還待ち";
            unit->FireCallbackInt(0);
            return true;
        }
        return visible;
    }

    private long nextBuybackClick;

    private void UpdateSale()
    {
        if (saleFinished && !Plugin.Condition[ConditionFlag.OccupiedSummoningBell])
        {
            if (!RestoreRetainerAutomation()) return;
            CompleteCharacter(SaleOnly ? "リテイナー売却完了" : "帰還・出航・リテイナー売却完了");
            return;
        }
        if (Plugin.TargetManager.Target?.EntityId != interactionTarget)
            throw new InvalidOperationException("売却中にリテイナーベルからターゲットが変わりました。");
        if (!Plugin.Condition[ConditionFlag.OccupiedSummoningBell]) return;
        if (Call(Ar + "IsBusy"))
            throw new InvalidOperationException("ベルで別のAutoRetainer処理が開始されました。");
        if (pendingInventoryChange is { } pending)
        {
            var currentSlots = BagSlots(pending.Item);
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
                sold[pending.Item] = sold.GetValueOrDefault(pending.Item) + pending.Quantity;
            pendingInventoryChange = null;
        }

        if (HandleBuybackDialog()) return;

        var retainer = AgentModule.Instance()->GetAgentByInternalId(AgentId.Retainer);
        var inventoryOpen = ReadyAddon("InventoryRetainer") != null || ReadyAddon("InventoryRetainerLarge") != null;
        if (!inventoryOpen)
        {
            if (selectedRetainerId != 0 && VisibleAddon("SelectString"))
            {
                var action = saleFinished ? "リテイナーを帰す" : "アイテムの受け渡し";
                Status = $"{current.Name} — 「{action}」の選択待ち";
                if (ReadyAddon("SelectString") == null || Environment.TickCount64 < nextRetainerDialogueAt) return;
                if (!SelectRetainerOption(saleFinished))
                {
                    Status = $"{current.Name} — 「{action}」がメニューに見つかりません";
                    return;
                }
                if (saleFinished) dismissConfirmationUntil = Environment.TickCount64 + 15000;
                nextRetainerDialogueAt = Environment.TickCount64 + 1000;
                Status = $"{current.Name} — 「{action}」選択済み・画面切替待ち";
                return;
            }
            var list = ReadyAddon("RetainerList");
            if (saleFinished && list != null)
            {
                dismissConfirmationUntil = 0;
                list->FireCallbackInt(-1);
            }
            else if (selectedRetainerId != 0 && VisibleAddon("Talk"))
            {
                Status = $"{current.Name} — リテイナーの会話を進めています";
                AdvanceRetainerDialogue();
            }
            else if (selectedRetainerId == 0 && list != null)
                SelectFirstAvailableRetainer(list);
            else
                Status = $"{current.Name} — リテイナー画面の表示待ち";
            return;
        }
        Status = $"{current.Name} — 所持品の読み込み待ち";
        if (retainer == null || !retainer->IsAgentActive()) return;
        if (saleFinished)
        {
            retainer->Hide();
            return;
        }
        var manager = RetainerManager.Instance();
        if (selectedRetainerId == 0 || manager == null || manager->LastSelectedRetainerId != selectedRetainerId)
            throw new InvalidOperationException("選択したリテイナーを確認できません。");

        Status = $"{current.Name} — リテイナーで所持品を売却中";
        var goal = saleGoals.FirstOrDefault(x => sold.GetValueOrDefault(x.Key) < x.Value);
        if (goal.Key.Id == 0)
        {
            saleFinished = true;
            // Closing the inventory can lead directly to the warning without a menu callback.
            dismissConfirmationUntil = Environment.TickCount64 + 15000;
            retainer->Hide();
            return;
        }

        var item = goal.Key;
        var id = item.Id;
        var row = Plugin.DataManager.GetExcelSheet<Item>().GetRowOrDefault(id);
        if (row is null || row.Value.PriceLow == 0 ||
            Plugin.PluginInterface.GetIpcSubscriber<uint, bool>(Ar + "IsItemProtected").InvokeFunc(id))
            throw new InvalidOperationException($"保護されているか売却できないアイテムです（{id}）。");

        var slots = BagSlots(item);
        var remaining = goal.Value - sold.GetValueOrDefault(item);
        var before = slots.Sum(x => x.Quantity);
        if (!inventoryBeforeVoyages.TryGetValue(item, out var previousQuantity) || before - previousQuantity < remaining ||
            (SaleOnly && before != remaining))
            throw new InvalidOperationException($"売却前の所持数が回収記録と一致しません（{id}）。");

        var slot = slots.FirstOrDefault(x => x.Quantity <= remaining);
        if (slot.Quantity != 0)
        {
            var inventory = InventoryManager.Instance();
            var bag = inventory == null ? null : inventory->GetInventoryContainer(slot.Container);
            var live = bag == null || !bag->IsLoaded || slot.Index >= bag->Size ? null : bag->GetInventorySlot(slot.Index);
            if (live == null || live->ItemId != id || live->Quantity != slot.Quantity ||
                live->Flags != (item.HighQuality ? InventoryItem.ItemFlags.HighQuality : InventoryItem.ItemFlags.None))
                throw new InvalidOperationException("売却直前に所持品が変わったため停止しました。");
            var commandModule = &((AgentRetainer*)retainer)->InventoryContextEvent;
            sellItem!((nint)commandModule, slot.Index, slot.Container, 0, HaveRetainerSellItem);
            pendingInventoryChange = (item, before, slot.Quantity, false, Environment.TickCount64 + 5000);
            return;
        }

        slot = slots[0];
        InventoryManager.Instance()->SplitItem(slot.Container, slot.Index, remaining);
        pendingInventoryChange = (item, before, remaining, true, Environment.TickCount64 + 5000);
    }

    private readonly record struct BagSlot(InventoryType Container, ushort Index, int Quantity);

    private readonly record struct RewardItem(uint Id, bool HighQuality)
    {
        public string DisplayName(Lumina.Excel.ExcelSheet<Item> items)
        {
            var name = items.GetRowOrDefault(Id)?.Name.ToString() ?? Id.ToString();
            return HighQuality ? $"{name} HQ" : name;
        }
    }

    private static List<BagSlot> BagSlots(RewardItem item)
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
                if (slot != null && slot->ItemId == item.Id && slot->Quantity > 0 &&
                    slot->Flags == (item.HighQuality ? InventoryItem.ItemFlags.HighQuality : InventoryItem.ItemFlags.None))
                    result.Add(new BagSlot(type, i, slot->Quantity));
            }
        }
        return result;
    }
}
