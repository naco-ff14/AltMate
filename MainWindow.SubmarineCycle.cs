using System;
using System.Linq;
using Dalamud.Bindings.ImGui;

namespace AltMate;

public sealed partial class MainWindow
{
    private string submarineSaleSearch = "";
    private (uint Id, string Name)[] submarineSaleMatches = [];
    private SubmarineCycle.Character[] submarineConfirmedCharacters = [];
    private string submarineRosterError = "";
    private ulong submarineRosterOwner;
    private long submarineRosterRefreshAt;

    private void DrawSubmarineCycle()
    {
        var cycle = plugin.SubmarineCycle;
        if (ImGui.Checkbox(Loc.L("短い移動・旋回の調査ログ（周回終了後も継続）", "Trace brief movement and turns after cycle"), ref cycle.TraceMovement))
            Plugin.Log.Information($"[AM-Drift] enabled={cycle.TraceMovement}");
        if (cycle.TraceMovement)
        {
            ImGui.SameLine();
            if (ImGui.Button(Loc.L("今の状態を記録", "Log current state")))
                cycle.TraceSnapshot("manual");
        }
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
                ImGui.OpenPopup("##subcycle-sell-only-confirm");
            ImGui.EndDisabled();
            if (ImGui.BeginPopup("##subcycle-sell-only-confirm"))
            {
                ImGui.TextWrapped(Loc.L(
                    "地下工房のリテイナーベルで、現在のキャラの所持品にあるリスト登録品をHQ・NQともに売却します。周回前から持っていた分も対象です。",
                    "Sell listed items from the current character’s bags through the workshop summoning bell. This includes both HQ and NQ and items already in your bags before the cycle."));
                if (ImGui.Button(Loc.L("売却する", "Sell items")))
                {
                    ImGui.CloseCurrentPopup();
                    Plugin.Framework.RunOnFrameworkThread(() => cycle.StartSaleOnly(currentId));
                }
                ImGui.SameLine();
                if (ImGui.Button(Loc.L("キャンセル", "Cancel")))
                    ImGui.CloseCurrentPopup();
                ImGui.EndPopup();
            }
        }
        if (cycle.Status.Length > 0) ImGui.TextWrapped(cycle.Status);
        if (cycle.AfterDispatchSupplyStatus is { } suppliesStatus) ImGui.TextWrapped(suppliesStatus);
        ImGui.TextWrapped(Loc.L(
            "青燐水バレル・魔導機械修理材は、各キャラの所持品でどちらかが100個未満なら一時停止します。",
            "The cycle pauses if either Ceruleum Tanks or Magitek Repair Materials falls below 100 in the current character's bags."));
        ImGui.TextWrapped(Loc.L("帰還済みの潜水艦がいるキャラだけ処理します。未帰還や時刻未記録のキャラはスキップします。",
            "Only characters with returned submarines are processed. Characters without a returned voyage or recorded return times are skipped."));
        ImGui.TextWrapped(Loc.L(
            "AutoRetainerで潜水艦の自動再出航をオン、マルチモードと航海後の自動売却・破棄をオフにしてください。FC宅への遠距離移動にはLifestreamのFC宅登録を使用します。",
            "Enable submarine auto-resend in AutoRetainer and turn off Multi Mode and automatic selling/discarding after voyages. Remote FC travel uses the Lifestream estate registration."));
        ImGui.BeginDisabled(cycle.Running);
        if (submarineRosterError.Length > 0)
            ImGui.TextWrapped(submarineRosterError);
        else if (characters.Length == 0)
            ImGui.TextDisabled(Loc.L("AutoRetainerで確認済みの同一アカウントのキャラがいません。",
                "No characters on this service account have been confirmed in AutoRetainer."));
        foreach (var character in characters)
        {
            var id = character.Id;
            var order = Array.IndexOf(selection, id);
            var selected = order >= 0;
            var label = selected ? $"{order + 1}. {character.Name}" : character.Name;
            if (ImGui.Checkbox($"{label}##subcycle-{id}", ref selected))
            {
                if (selected) config.SubmarineCycleCharacters.Add(id);
                else config.SubmarineCycleCharacters.Remove(id);
                plugin.SaveSharedSettings();
            }
        }

        ImGui.Spacing();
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
        ImGui.EndDisabled();
        foreach (var entry in cycle.Running ? cycle.History : config.SubmarineCycleLastReport)
            ImGui.TextWrapped(entry);
    }
}
