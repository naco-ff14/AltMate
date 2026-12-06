using System;
using System.Linq;
using Dalamud.Bindings.ImGui;

namespace AltMate;

public sealed partial class MainWindow
{
    private int submarineSaleItemId;

    private void DrawSubmarineCycle()
    {
        var cycle = plugin.SubmarineCycle;
        var config = plugin.Configuration;
        ImGui.TextWrapped(Loc.L(
            "AutoRetainerで潜水艦の自動再出航をオン、マルチモードと航海後の自動売却・破棄をオフにしてください。FC宅への遠距離移動にはLifestreamのFC宅登録を使用します。",
            "Enable submarine auto-resend in AutoRetainer and turn off Multi Mode and automatic selling/discarding after voyages. Remote FC travel uses the Lifestream estate registration."));
        ImGui.BeginDisabled(cycle.Running);
        foreach (var character in OrderedCharacters())
        {
            var id = character.ContentId;
            var order = config.SubmarineCycleCharacters.IndexOf(id);
            var selected = order >= 0;
            var label = selected ? $"{order + 1}. {character.CharacterName}" : character.CharacterName;
            if (ImGui.Checkbox($"{label} @ {character.WorldName}##subcycle-{id}", ref selected))
            {
                if (selected) config.SubmarineCycleCharacters.Add(id);
                else config.SubmarineCycleCharacters.Remove(id);
                plugin.SaveSharedSettings();
            }
        }

        ImGui.Spacing();
        ImGui.SetNextItemWidth(125);
        ImGui.InputInt(Loc.L("売却アイテムID", "Sale item ID"), ref submarineSaleItemId, 0);
        ImGui.SameLine();
        if (ImGui.Button(Loc.L("追加##subcycle-sale", "Add##subcycle-sale")) && submarineSaleItemId > 0 &&
            Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault((uint)submarineSaleItemId)
                is { PriceLow: > 0 } && config.SubmarineCycleSellItems.Add((uint)submarineSaleItemId))
        {
            plugin.SaveSharedSettings();
            submarineSaleItemId = 0;
        }
        var itemSheet = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>();
        foreach (var id in config.SubmarineCycleSellItems.Order().ToArray())
        {
            ImGui.TextUnformatted($"{itemSheet.GetRowOrDefault(id)?.Name.ToString() ?? id.ToString()} ({id})");
            ImGui.SameLine();
            if (ImGui.SmallButton(Loc.L($"削除##subcycle-{id}", $"Remove##subcycle-{id}")))
            {
                config.SubmarineCycleSellItems.Remove(id);
                plugin.SaveSharedSettings();
            }
        }
        ImGui.TextWrapped(Loc.L("売却リストを指定した場合、地下工房のリテイナーベルで、今回の帰還で回収した数量だけ売却します。",
            "If a sale list is configured, only quantities recovered during this run are sold through the workshop summoning bell."));
        if (ImGui.Button(Loc.L("選択したキャラで周回開始", "Start cycle for selected characters")))
        {
            var selection = config.SubmarineCycleCharacters.ToArray();
            Plugin.Framework.RunOnFrameworkThread(() => cycle.Start(selection));
        }
        ImGui.EndDisabled();
        if (cycle.Running && ImGui.Button(Loc.L("周回停止", "Stop cycle")))
            Plugin.Framework.RunOnFrameworkThread(() => cycle.Stop());
        if (cycle.Status.Length > 0) ImGui.TextWrapped(cycle.Status);
        foreach (var entry in cycle.Running ? cycle.History : config.SubmarineCycleLastReport)
            ImGui.TextWrapped(entry);
    }
}
