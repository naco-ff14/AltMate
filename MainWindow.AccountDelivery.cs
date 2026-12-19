using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;

namespace AltMate;

public sealed partial class MainWindow
{
    private ulong deliveryTarget;
    private string deliveryQuery = "";
    private readonly Dictionary<uint,string> deliveryItems = new();
    private (uint Id,string Name)[] deliveryMatches = [];

    private List<uint> tradeHistory = new();
    private bool historyOpen;
    private string historyError = "";

    private void SelectTradeItem(uint id, string name)
    {
        deliveryItems[id] = name;
        try
        {
            TradeItemHistory.Remember(id);
            historyError = "";
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Could not save trade item history");
            historyError = "対象品に追加しましたが、共有履歴を保存できませんでした。";
        }
    }

    private void DrawTradeHistory()
    {
        if (ImGui.BeginCombo("共有履歴", "過去に選んだアイテム（最新30件）"))
        {
            if (!historyOpen)
            {
                try { tradeHistory = TradeItemHistory.Read(); historyError = ""; }
                catch (Exception ex)
                {
                    Plugin.Log.Warning(ex, "Could not read trade item history");
                    tradeHistory.Clear();
                    historyError = "共有履歴を読み込めませんでした。";
                }
            }
            historyOpen = true;
            if (tradeHistory.Count == 0 && historyError.Length == 0) ImGui.TextUnformatted("履歴はまだありません");
            var sheet = Plugin.DataManager.GetExcelSheet<Item>();
            foreach (var id in tradeHistory)
            {
                if (!sheet.TryGetRow(id, out var row) || row.IsUntradable) continue;
                var name = row.Name.ToString();
                if (ImGui.Selectable($"{name}##history{id}", deliveryItems.ContainsKey(id)))
                    SelectTradeItem(id, name);
            }
            ImGui.EndCombo();
        }
        else historyOpen = false;
        if (historyError.Length != 0) ImGui.TextWrapped(historyError);
    }

    private long deliveryStockRevision = -1;
    private readonly Dictionary<uint, string[]> deliveryStockLines = new();

    private void DrawDeliveryStock(AccountDelivery service)
    {
        if (deliveryItems.Count == 0 || !ImGui.TreeNode("保存済み在庫（全キャラ）")) return;
        var revision = plugin.ItemInventory.Revision;
        if (revision != deliveryStockRevision)
        {
            deliveryStockLines.Clear();
            deliveryStockRevision = revision;
        }
        foreach (var item in deliveryItems)
        {
            if (!deliveryStockLines.TryGetValue(item.Key, out var lines))
            {
                lines = service.SavedStock(item.Key)
                    .GroupBy(r => $"{r.OwnerName}@{r.WorldName} / {r.StorageName}")
                    .OrderBy(g => g.Key).Select(g => $"{g.Key} ×{g.Sum(r=>r.Quantity)}").ToArray();
                deliveryStockLines[item.Key] = lines;
            }
            ImGui.TextUnformatted(item.Value);
            if (lines.Length == 0) ImGui.TextUnformatted("保存済みの対象在庫なし");
            foreach (var line in lines) ImGui.TextUnformatted(line);
        }
        ImGui.TreePop();
    }

    private void DrawAccountDelivery()
    {
        if (!ImGui.CollapsingHeader("アカウント内アイテム受け渡し")) return;
        var service = plugin.AccountDelivery;
        var receive = service.ReceiveEnabled;
        if (ImGui.Checkbox("Bとして受け取りを確認する",ref receive)) service.ReceiveEnabled = receive;
        ImGui.TextWrapped("B側でDropboxの自動受取を設定し、受け取り確認を有効にしてください。送り元はAltMateでログインを確認し、ゲーム内のアカウント情報がAと一致したキャラです。初回は対象キャラごとに更新後一度ログインしてください。");
        if (!service.Running)
        {
            var peers = service.Receivers();
            if (peers.Length == 0) ImGui.TextWrapped("受取待機中のBが見つかりません。両側を同じ版に更新し、B側で受取確認をオンにしてください。");
            var b = peers.FirstOrDefault(p=>p.ContentId==deliveryTarget);
            if (ImGui.BeginCombo("受取キャラB",b?.CharacterName ?? "選択"))
            {
                foreach (var p in peers)
                    if (ImGui.Selectable($"{p.CharacterName} ({p.WorldName})##{p.ContentId}",p.ContentId==deliveryTarget))
                        deliveryTarget=p.ContentId;
                ImGui.EndCombo();
            }
            DrawTradeHistory();
            if (ImGui.InputText("アイテム名またはID",ref deliveryQuery,100))
            {
                var query=deliveryQuery.Trim();
                deliveryMatches=query.Length==0 ? [] : Plugin.DataManager.GetExcelSheet<Item>()
                    .Where(i=>i.RowId>1 && !i.IsUntradable && (i.RowId.ToString()==query || i.Name.ToString().Contains(query,StringComparison.OrdinalIgnoreCase)))
                    .Take(15).Select(i=>(i.RowId,i.Name.ToString())).ToArray();
            }
            foreach (var item in deliveryMatches)
                if (!deliveryItems.ContainsKey(item.Id) && ImGui.SmallButton($"+ {item.Name}##{item.Id}")) SelectTradeItem(item.Id, item.Name);
            foreach (var item in deliveryItems.ToArray())
                if (ImGui.SmallButton($"解除：{item.Value}##{item.Key}")) deliveryItems.Remove(item.Key);
            DrawDeliveryStock(service);
            if (ImGui.Button("回収・受け渡し開始")) service.Start(deliveryTarget,deliveryItems.Keys);
        }
        else if (ImGui.Button("受け渡し停止")) service.Stop();
        ImGui.TextWrapped(service.Status);
        foreach (var line in service.Report) ImGui.TextWrapped(line);
        ImGui.Separator();
    }
}