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

    private long rosterPreviewAt;
    private string rosterPreviewKey = "";
    private void DrawAccountDelivery()
    {
        var service = plugin.AccountDelivery;
        DrawDeliverySender(service);
        ImGui.Separator();
    }

    private void DrawDeliverySender(AccountDelivery service)
    {
        if (service.DiscoveryActive)
        {
            if (ImGui.Button("名簿確認を停止")) service.FinishDiscovery("名簿確認を停止しました");
        }
        else if (!service.Running)
        {
            var resume = service.ResumeLabel();
            if (resume != null && RunButton(resume)) { service.Resume(); return; }
            var peers = service.Receivers();
            if (peers.Length == 0) ImGui.TextWrapped("受取キャラが見つかりません。別アカウントでログインし、受取側でも最新版のAltMateを読み込んでください。");
            var b = peers.FirstOrDefault(p=>p.ContentId==deliveryTarget);
            if (ImGui.BeginCombo("受取キャラB",b?.CharacterName ?? "選択"))
            {
                foreach (var p in peers)
                    if (ImGui.Selectable($"{p.CharacterName} ({p.WorldName})##{p.ContentId}",p.ContentId==deliveryTarget))
                        deliveryTarget=p.ContentId;
                ImGui.EndCombo();
            }
            ImGui.Spacing();
            ImGui.TextColored(ThemeAccent, "渡すアイテム");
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
            if (deliveryItems.Count > 0 && ImGui.Button(Loc.L("選択アイテムを一括クリア", "Clear selected items")))
                deliveryItems.Clear();
            float remaining = 0;
            foreach (var item in deliveryItems.ToArray())
            {
                var label = $"{item.Value}  ×";
                var width = ImGui.CalcTextSize(label).X + 2 * ImGui.GetStyle().FramePadding.X;
                if (remaining >= width + ImGui.GetStyle().ItemSpacing.X) ImGui.SameLine();
                else remaining = ImGui.GetContentRegionAvail().X;
                if (ImGui.Button($"{label}##remove{item.Key}")) deliveryItems.Remove(item.Key);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("受け渡し対象から外す");
                remaining -= width + ImGui.GetStyle().ItemSpacing.X;
            }
            var previewKey = $"{Plugin.PlayerState.ContentId}/{deliveryTarget}/{plugin.ItemInventory.Revision}/" + string.Join(",",deliveryItems.Keys);
            if (previewKey != rosterPreviewKey || Environment.TickCount64 >= rosterPreviewAt)
            {
                service.Preview(deliveryTarget,deliveryItems.Keys);
                rosterPreviewKey = previewKey;
                rosterPreviewAt = Environment.TickCount64 + 5000;
            }
            var names = service.PreviewNames.ToArray();
            ImGui.Separator();
            ImGui.TextColored(ThemeAccent, $"送り元　{names.Length} キャラ");
            if (names.Length > 0) ImGui.TextWrapped(string.Join("　/　", names));
            var canStart = b != null && names.Length > 0 && deliveryItems.Count > 0;
            ImGui.BeginDisabled(!canStart);
            if (RunButton("回収・受け渡し開始", new System.Numerics.Vector2(ImGui.GetContentRegionAvail().X, 0)))
                service.Start(deliveryTarget,deliveryItems.Keys);
            ImGui.EndDisabled();
            if (deliveryItems.Count > 0 && ImGui.TreeNode("名簿の管理"))
            {
                if (ImGui.Button("別DCを含む名簿を更新（ログアウトします）"))
                    service.Discover(deliveryItems.Keys);
                ImGui.TreePop();
            }
        }
        else if (RunButton("受け渡し停止")) service.Stop();
        ImGui.TextWrapped(service.Status);
        if (service.Report.Any() && ImGui.TreeNode("実行結果"))
        {
            foreach (var line in service.Report) ImGui.TextWrapped(line);
            ImGui.TreePop();
        }
    }
}
