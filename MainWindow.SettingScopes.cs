using Dalamud.Bindings.ImGui;

namespace AltMate;

public sealed partial class MainWindow
{
    private enum SettingScope { SharedOnPc, LocalClient, CharacterOnPc, PairOnPc, SageOnPc }

    private static void DrawSettingScope(SettingScope scope) =>
        ImGui.TextDisabled(scope switch
        {
            SettingScope.LocalClient => Loc.L("保存：このクライアントだけ", "Saved for this client only"),
            SettingScope.CharacterOnPc => Loc.L("保存：このキャラ専用／同じPCで共有", "Saved for this character; shared on this PC"),
            SettingScope.PairOnPc => Loc.L("保存：このペア専用／同じPCで共有", "Saved for this pair; shared on this PC"),
            SettingScope.SageOnPc => Loc.L("保存：このPCの賢者すべてに共通", "Saved for all Sages on this PC"),
            _ => Loc.L("保存：同じPCのクライアントで共通", "Saved across clients on this PC"),
        });
}
