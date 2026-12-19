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

    private void DrawAccountDelivery()
    {
        if (!ImGui.CollapsingHeader("アカウント内アイテム受け渡し")) return;
        var service = plugin.AccountDelivery;
        var receive = service.ReceiveEnabled;
        if (ImGui.Checkbox("Bとして受け取りを確認する",ref receive)) service.ReceiveEnabled = receive;
        ImGui.TextWrapped("B側でDropboxの自動受取を設定し、受け取り確認を有効にしてください。送り元はAutoRetainer登録キャラのうち、ゲーム内のアカウント情報がAと一致したキャラです。初回は対象キャラごとに更新後一度ログインしてください。");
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
            if (ImGui.InputText("アイテム名またはID",ref deliveryQuery,100))
            {
                var query=deliveryQuery.Trim();
                deliveryMatches=query.Length==0 ? [] : Plugin.DataManager.GetExcelSheet<Item>()
                    .Where(i=>i.RowId>1 && !i.IsUntradable && (i.RowId.ToString()==query || i.Name.ToString().Contains(query,StringComparison.OrdinalIgnoreCase)))
                    .Take(15).Select(i=>(i.RowId,i.Name.ToString())).ToArray();
            }
            foreach (var item in deliveryMatches)
                if (!deliveryItems.ContainsKey(item.Id) && ImGui.SmallButton($"+ {item.Name}##{item.Id}")) deliveryItems[item.Id]=item.Name;
            foreach (var item in deliveryItems.ToArray())
                if (ImGui.SmallButton($"解除：{item.Value}##{item.Key}")) deliveryItems.Remove(item.Key);
            if (ImGui.Button("回収・受け渡し開始")) service.Start(deliveryTarget,deliveryItems.Keys);
        }
        else if (ImGui.Button("受け渡し停止")) service.Stop();
        ImGui.TextWrapped(service.Status);
        foreach (var line in service.Report) ImGui.TextWrapped(line);
        ImGui.Separator();
    }
}