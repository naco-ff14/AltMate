using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace AltMate;

public sealed partial class MainWindow
{
    private SubmarineCycle.SalePreview? salePreview;
    private string salePreviewError = "";
    private string submarineSaleSearch = "";
    private (uint Id, string Name)[] submarineSaleMatches = [];
    private SubmarineCycle.Character[] submarineConfirmedCharacters = [];
    private string submarineRosterError = "";
    private ulong submarineRosterOwner;
    private long submarineRosterRefreshAt;

    private void DrawSubmarineCycle()
    {
        var cycle = plugin.SubmarineCycle;
        var config = plugin.Configuration;
        var currentId = Plugin.PlayerState.IsLoaded ? Plugin.PlayerState.ContentId : 0;
        var now = Environment.TickCount64;
        if (currentId != submarineRosterOwner || now >= submarineRosterRefreshAt)
        {
            submarineRosterOwner = currentId;
            submarineRosterRefreshAt = now + 3000;
            submarineConfirmedCharacters = SubmarineCycle.GetConfirmedCharacters(currentId, out submarineRosterError);
        }
        var characters = submarineConfirmedCharacters;
        var selection = config.SubmarineCycleCharacters.Where(id => characters.Any(character => character.Id == id)).ToArray();

        if (cycle.Running)
        {
            if (cycle.PausedForSupplies)
            {
                if (ImGui.Button(Loc.L("補充後に再開", "Resume after restocking")))
                    Plugin.Framework.RunOnFrameworkThread(cycle.ResumeAfterRestock);
                ImGui.SameLine();
            }
            if (ImGui.Button(cycle.SaleOnly ? Loc.L("売却停止", "Stop sale") : Loc.L("周回停止", "Stop cycle")))
                Plugin.Framework.RunOnFrameworkThread(() => cycle.Stop(cycle.SaleOnly ? "売却を停止しました。" : "周回を停止しました。"));
        }
        else
        {
            ImGui.BeginDisabled(selection.Length == 0);
            if (ImGui.Button(Loc.L("選択したキャラで周回開始", "Start cycle for selected characters")))
                Plugin.Framework.RunOnFrameworkThread(() => cycle.Start(selection));
            ImGui.EndDisabled();
            ImGui.SameLine();
            ImGui.BeginDisabled(currentId == 0 || config.SubmarineCycleSellItems.Count == 0);
            if (ImGui.Button(Loc.L("売却だけ実行", "Sell only")))
            {
                salePreview = null;
                salePreviewError = "";
                try { salePreview = cycle.PreviewSale(); }
                catch (Exception ex) { salePreviewError = ex.Message; }
                ImGui.OpenPopup("##subcycle-sell-only-confirm");
            }
            ImGui.EndDisabled();
            if (ImGui.BeginPopup("##subcycle-sell-only-confirm"))
            {
                ImGui.TextWrapped(Loc.L(
                    "地下工房のリテイナーベルで、現在のキャラの所持品にあるリスト登録品をHQ・NQともに売却します。周回前から持っていた分も対象です。",
                    "Sell listed items from the current character’s bags through the workshop summoning bell. This includes both HQ and NQ and items already in your bags before the cycle."));
                var preview = salePreview;
                if (preview == null) ImGui.TextWrapped(salePreviewError);
                else if (preview.Owner != currentId) ImGui.TextWrapped(Loc.L("キャラが変わりました。", "Character changed."));
                else
                {
                    if (ImGui.BeginChild("##sale-preview", new Vector2(0, 160)))
                        foreach (var line in preview.Items)
                            ImGui.TextUnformatted($"{line.Name}{(line.Hq ? "" : " NQ")} × {line.Quantity}");
                    ImGui.EndChild();
                }
                if (preview != null && preview.Owner == currentId && ImGui.Button(Loc.L("売却する", "Sell items")))
                {
                    ImGui.CloseCurrentPopup();
                    Plugin.Framework.RunOnFrameworkThread(() => cycle.StartSaleOnly(preview));
                }
                ImGui.SameLine();
                if (ImGui.Button(Loc.L("キャンセル", "Cancel")))
                    ImGui.CloseCurrentPopup();
                ImGui.EndPopup();
            }
        }
        if (cycle.RestorePending) ImGui.TextWrapped(Loc.L("AutoRetainerの復元を再試行中です。", "Retrying AutoRetainer restore."));
        if (cycle.Status.Length > 0) ImGui.TextWrapped(cycle.Status);
        ImGui.TextWrapped(Loc.L(
            "青燐水バレル・魔導機械修理材は、各キャラの所持品でどちらかが100個未満なら一時停止します。",
            "The cycle pauses if either Ceruleum Tanks or Magitek Repair Materials falls below 100 in the current character's bags."));
        ImGui.Spacing();
        ImGui.TextWrapped(Loc.L("周回するキャラ・売却リストは同じPCで共通。航行後の残数はキャラ別に保存します。",
            "The cycle roster and sale list are shared on this PC. Post-dispatch supply counts are saved separately per character."));
        DrawSubmarineCycleRoster(characters, selection, cycle.Running);

        ImGui.Spacing();
        var saleTitle = Loc.L($"売却アイテム設定（{config.SubmarineCycleSellItems.Count}種）",
            $"Sale items ({config.SubmarineCycleSellItems.Count})");
        if (ImGui.CollapsingHeader($"{saleTitle}###subcycle-sell-items"))
        {
            ImGui.BeginDisabled(cycle.Running);
            DrawSubmarineSaleItems();
            ImGui.EndDisabled();
        }

        var report = cycle.Running ? cycle.History : config.SubmarineCycleLastReport;
        if (report.Count > 0 && ImGui.CollapsingHeader(cycle.Running
            ? Loc.L("今回の実行結果###subcycle-report", "Current run details###subcycle-report")
            : Loc.L("前回の実行結果###subcycle-report", "Previous run details###subcycle-report")))
        {
            foreach (var entry in report)
                ImGui.TextWrapped(entry);
        }

        if (ImGui.CollapsingHeader(Loc.L("利用条件・調査ログ", "Requirements and diagnostics")))
        {
            ImGui.TextWrapped(Loc.L("帰還済みの潜水艦がいるキャラだけ処理します。未帰還や時刻未記録のキャラはスキップします。",
                "Only characters with returned submarines are processed. Characters without a returned voyage or recorded return times are skipped."));
            ImGui.TextWrapped(Loc.L(
                "AutoRetainerで潜水艦の自動再出航をオン、マルチモードと航海後の自動売却・破棄をオフにしてください。FC宅への遠距離移動にはLifestreamのFC宅登録を使用します。",
                "Enable submarine auto-resend in AutoRetainer and turn off Multi Mode and automatic selling/discarding after voyages. Remote FC travel uses the Lifestream estate registration."));
            if (ImGui.Checkbox(Loc.L("短い移動・旋回の調査ログ（周回終了後も継続）", "Trace brief movement and turns after cycle"), ref cycle.TraceMovement))
                Plugin.Log.Information($"[AM-Drift] enabled={cycle.TraceMovement}");
            if (cycle.TraceMovement)
            {
                ImGui.SameLine();
                if (ImGui.Button(Loc.L("今の状態を記録", "Log current state")))
                    cycle.TraceSnapshot("manual");
            }
        }
    }

    private void DrawSubmarineCycleRoster(SubmarineCycle.Character[] characters, ulong[] selection, bool running)
    {
        ImGui.TextUnformatted(Loc.L($"周回対象（{selection.Length}人）", $"Cycle roster ({selection.Length})"));
        ImGui.TextDisabled(Loc.L("前回の出航直後の所持数を表示しています。補充後の現在数とは異なる場合があります。",
            "Bag counts from the last dispatch. They may differ from current counts after restocking."));
        if (submarineRosterError.Length > 0)
            ImGui.TextWrapped(submarineRosterError);
        else if (characters.Length == 0)
            ImGui.TextDisabled(Loc.L("AutoRetainerで確認済みの同一アカウントのキャラがいません。",
                "No characters on this service account have been confirmed in AutoRetainer."));
        else if (selection.Length == 0)
            ImGui.TextDisabled(Loc.L("下の「未設定キャラ」から選んでください。", "Choose a character under Unselected characters."));

        var chosen = characters.Where(c => selection.Contains(c.Id))
            .OrderBy(c => Array.IndexOf(selection, c.Id)).ToArray();
        DrawSubmarineCycleRosterTable("subcycle-selected", chosen, selectedGroup: true, running);

        var unselected = characters.Where(c => !selection.Contains(c.Id)).ToArray();
        if (unselected.Length > 0 && ImGui.CollapsingHeader(Loc.L(
            $"未設定キャラ（{unselected.Length}人）###subcycle-roster-unselected",
            $"Unselected characters ({unselected.Length})###subcycle-roster-unselected")))
            DrawSubmarineCycleRosterTable("subcycle-unselected", unselected, selectedGroup: false, running);
    }

    private void DrawSubmarineCycleRosterTable(string tableId, SubmarineCycle.Character[] characters,
        bool selectedGroup, bool running)
    {
        if (characters.Length == 0 || !ImGui.BeginTable(tableId, 4,
            ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp)) return;
        ImGui.TableSetupColumn(Loc.L("キャラ", "Character"), ImGuiTableColumnFlags.WidthStretch, 2.1f);
        ImGui.TableSetupColumn(Loc.L("バレル", "Fuel"), ImGuiTableColumnFlags.WidthStretch, 0.66f);
        ImGui.TableSetupColumn(Loc.L("修理材", "Repair"), ImGuiTableColumnFlags.WidthStretch, 0.66f);
        ImGui.TableSetupColumn(Loc.L("記録日時", "Recorded"), ImGuiTableColumnFlags.WidthStretch, 1f);
        ImGui.TableHeadersRow();
        var config = plugin.Configuration;
        for (var i = 0; i < characters.Length; i++)
        {
            var character = characters[i];
            var id = character.Id;
            var selected = selectedGroup;
            var label = selectedGroup ? $"{i + 1}. {character.Name}" : character.Name;
            ImGui.TableNextRow();
            if (ImGui.TableSetColumnIndex(0))
            {
                ImGui.BeginDisabled(running);
                if (ImGui.Checkbox($"{label}##subcycle-{id}", ref selected))
                {
                    if (selected) config.SubmarineCycleCharacters.Add(id);
                    else config.SubmarineCycleCharacters.Remove(id);
                    plugin.SaveSharedSettings();
                }
                ImGui.EndDisabled();
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(character.Name);
            }

            var hasStock = config.SubmarineCycleSupplySnapshots.TryGetValue(id, out var stock);
            if (ImGui.TableSetColumnIndex(1)) DrawSubmarineStockCount(hasStock ? stock.Fuel : null);
            if (ImGui.TableSetColumnIndex(2)) DrawSubmarineStockCount(hasStock ? stock.Repair : null);
            if (ImGui.TableSetColumnIndex(3))
                ImGui.TextDisabled(hasStock ? stock.ObservedAtUtc.ToLocalTime().ToString("MM/dd HH:mm")
                    : Loc.L("未記録", "No record"));
        }
        ImGui.EndTable();
    }

    private static void DrawSubmarineStockCount(int? quantity)
    {
        if (quantity is not { } count) ImGui.TextDisabled("—");
        else if (count < SubmarineSupplyCounts.Minimum)
            ImGui.TextColored(new Vector4(1f, 0.46f, 0.42f, 1f), count.ToString("N0"));
        else ImGui.TextUnformatted(count.ToString("N0"));
    }

    private void DrawSubmarineSaleItems()
    {
        var config = plugin.Configuration;
        ImGui.SetNextItemWidth(280);
        var itemSheet = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>();
        if (ImGui.InputTextWithHint("##subcycle-sale-name", Loc.L("アイテム名で検索", "Search by item name"),
            ref submarineSaleSearch, 120))
        {
            var query = submarineSaleSearch.Trim();
            submarineSaleMatches = query.Length == 0 ? [] : itemSheet
                .Where(item => item.PriceLow > 0)
                .Select(item => (Id: item.RowId, Name: item.Name.ToString()))
                .Where(item => item.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(item => item.Name.Equals(query, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(item => item.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                .ThenBy(item => item.Name)
                .Take(21).ToArray();
        }
        if (submarineSaleSearch.Trim().Length > 0 && submarineSaleMatches.Length == 0)
            ImGui.TextDisabled(Loc.L("該当する売却可能アイテムがありません。", "No matching sellable items."));
        foreach (var (id, name) in submarineSaleMatches.Take(20))
        {
            ImGui.PushID($"subcycle-search-{id}");
            if (config.SubmarineCycleSellItems.Contains(id))
                ImGui.TextDisabled(Loc.L("追加済み", "Added"));
            else if (ImGui.SmallButton(Loc.L("追加", "Add")) && config.SubmarineCycleSellItems.Add(id))
                plugin.SaveSharedSettings();
            ImGui.SameLine();
            ImGui.TextUnformatted(name);
            ImGui.PopID();
        }
        if (submarineSaleMatches.Length > 20)
            ImGui.TextDisabled(Loc.L("検索語を追加して絞り込めます。", "Enter more of the name to narrow the results."));
        foreach (var id in config.SubmarineCycleSellItems.Order().ToArray())
        {
            ImGui.TextUnformatted(itemSheet.GetRowOrDefault(id)?.Name.ToString() ?? id.ToString());
            ImGui.SameLine();
            if (ImGui.SmallButton(Loc.L($"削除##subcycle-{id}", $"Remove##subcycle-{id}")))
            {
                config.SubmarineCycleSellItems.Remove(id);
                plugin.SaveSharedSettings();
            }
        }
        ImGui.TextWrapped(Loc.L("自動周回では、地下工房のリテイナーベルで今回の帰還で回収した数量だけ売却します。",
            "The automatic cycle sells only quantities recovered during that run through the workshop summoning bell."));
    }
}
