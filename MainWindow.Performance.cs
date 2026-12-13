using Dalamud.Bindings.ImGui;
using System;
using System.Globalization;
using System.Text;

namespace AltMate;

public sealed partial class MainWindow
{
    private static readonly AltMatePerfStage[] PerformanceStages = Enum.GetValues<AltMatePerfStage>();

    private static void DrawPerformanceDiagnostics()
    {
        if (!ImGui.TreeNode(Loc.L("カクつき計測（このクライアントのみ）", "Performance capture (this client only)")))
            return;

        ImGui.TextWrapped(Loc.L("30秒だけ計測します。キャラ名や座標は記録せず、結果はこの画面だけに表示します。",
            "Capture 30 seconds. No names or coordinates are collected; results stay in this view."));
        var capture = AltMatePerf.Current;
        if (capture is { Running: true })
        {
            ImGui.TextDisabled(Loc.L("計測中。画面を閉じても30秒で停止します。", "Recording; it stops after 30 seconds even if this view is closed."));
            if (ImGui.Button(Loc.L("計測を終了", "Stop capture")))
                capture.Stop();
        }
        else if (ImGui.Button(Loc.L("30秒計測する", "Capture 30 seconds")))
        {
            AltMatePerf.Start(30);
            capture = AltMatePerf.Current;
        }
        if (capture?.Summary() is { } stats)
        {
            ImGui.TextWrapped(Loc.L("p95／p99は遅い側の目安（ミリ秒）。更新間隔はゲーム全体の待ちを含み、処理時間の行どうしは重なる場合があります。",
                "p95 and p99 show slow-side thresholds in milliseconds. Framework gaps include other game work; component times can overlap."));
            var export = ImGui.Button(Loc.L("計測結果をコピー", "Copy capture results")) ? new StringBuilder("AltMate performance (ms)\n") : null;
            foreach (var stage in PerformanceStages)
            {
                var row = stats[(int)stage];
                if (row.Retained == 0)
                    continue;
                var label = stage switch
                {
                    AltMatePerfStage.FrameworkGap => Loc.L("ゲーム更新の間隔", "Game update interval"),
                    AltMatePerfStage.LinkUpdate => Loc.L("連携全体", "Linked update"),
                    AltMatePerfStage.LinkMessages => Loc.L("連携の受信処理", "Incoming link messages"),
                    AltMatePerfStage.SharedReload => Loc.L("共有設定の再読み込み", "Shared configuration reload"),
                    AltMatePerfStage.SharedSave => Loc.L("共有設定の保存", "Shared configuration save"),
                    AltMatePerfStage.InventoryScan => Loc.L("所持品スキャン", "Inventory scan"),
                    _ => Loc.L("AltMateの画面描画", "AltMate window draw"),
                };
                var line = string.Create(CultureInfo.InvariantCulture,
                    $"{label}: p95 {row.P95Ms:F2} / p99 {row.P99Ms:F2} / max {row.MaxMs:F2} ms ({row.Retained}/{row.Total})");
                ImGui.TextWrapped(line);
                export?.AppendLine(line);
            }
            if (export is not null)
                ImGui.SetClipboardText(export.ToString());
        }
        ImGui.TreePop();
    }
}
