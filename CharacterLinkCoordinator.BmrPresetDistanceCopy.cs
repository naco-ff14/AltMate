using System;
using Dalamud.Game.ClientState.Conditions;

namespace AltMate;

public sealed partial class CharacterLinkCoordinator
{
    internal string BmrPresetDistanceCopyStatus { get; private set; } = string.Empty;

    internal void CreateBmrPresetDistanceCopy()
    {
        if (!IsLocalCharacterReady() || Plugin.ClientState.IsPvP || Plugin.Condition[ConditionFlag.InCombat])
        {
            BmrPresetDistanceCopyStatus = Loc.L("ログイン中かつ戦闘外で作成してください。",
                "Create the copy while logged in and out of combat.");
            return;
        }
        if (!IsPluginLoaded("BossModReborn") || IsPluginLoaded("BossMod"))
        {
            BmrPresetDistanceCopyStatus = Loc.L("BossMod Rebornのみが有効な状態で使えます。",
                "Enable BossMod Reborn without the other BossMod provider.");
            return;
        }
        if (BmrCombatDistance.ProfileForJob(plugin.Configuration, Plugin.PlayerState.ClassJob.RowId) is not { } profile)
        {
            BmrPresetDistanceCopyStatus = Loc.L("対応する戦闘ジョブに変更してください。", "Switch to a supported combat job.");
            return;
        }
        try
        {
            var ipc = Plugin.PluginInterface;
            var sourceName = ipc.GetIpcSubscriber<string?>("BossMod.AI.GetPreset").InvokeFunc();
            if (string.IsNullOrWhiteSpace(sourceName) || sourceName.StartsWith(BmrPresetDistanceCopy.NamePrefix, StringComparison.Ordinal))
            {
                BmrPresetDistanceCopyStatus = Loc.L("BMRでコピー元のAIプリセットを選んでください。",
                    "Select the original AI preset in BMR first.");
                return;
            }

            var getPreset = ipc.GetIpcSubscriber<string, string?>("BossMod.Presets.Get");
            if (getPreset.InvokeFunc(sourceName) is not { } json ||
                BmrPresetDistanceCopy.Build(sourceName, json, profile) is not { } copy)
            {
                BmrPresetDistanceCopyStatus = Loc.L("コピー元のプリセット形式を確認できません。何も変更していません。",
                    "Could not verify the source preset format. Nothing was changed.");
                return;
            }

            var existing = getPreset.InvokeFunc(copy.Name);
            if (existing is not null && !copy.Matches(existing))
            {
                BmrPresetDistanceCopyStatus = Loc.L("同名で内容が異なるプリセットがあります。上書きしません。",
                    "A preset with this name has different settings. It was not overwritten.");
                return;
            }

            if (existing is null)
            {
                // Only called on the user's explicit copy request; never overwrite or select a preset here.
                var created = ipc.GetIpcSubscriber<string, bool, bool>("BossMod.Presets.Create").InvokeFunc(copy.Json, false);
                if (!copy.Matches(getPreset.InvokeFunc(copy.Name)))
                {
                    BmrPresetDistanceCopyStatus = created
                        ? Loc.L("コピーの設定を確認できません。新しいコピーは使わず、BMRで内容を確認してください。",
                            "The new copy could not be verified. Check it in BMR before using it.")
                        : Loc.L("BMRがコピーを受け付けませんでした。", "BMR did not accept the copy.");
                    return;
                }
            }
            BmrPresetDistanceCopyStatus = Loc.L($"BMRで「{copy.Name}」を選ぶと {copy.Range}y 以内を優先します。元のプリセットと選択状態は変更していません。",
                $"Choose '{copy.Name}' in BMR to prefer staying within {copy.Range}y. The original and selection are unchanged.");
        }
        catch (Exception error)
        {
            Plugin.Log.Verbose(error, "Could not create or verify the BMR distance preset copy.");
            BmrPresetDistanceCopyStatus = Loc.L("BMRとの連携を完了できませんでした。元のプリセットと選択状態は変更していません。",
                "Could not finish with BMR. The original preset and selection were not changed.");
        }
    }
}
