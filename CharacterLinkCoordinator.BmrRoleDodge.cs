using System;
using System.Collections.Generic;
using System.Linq;

namespace AltMate;

public sealed partial class CharacterLinkCoordinator
{
    private const string BmrMovementModule = "BossMod.Autorotation.MiscAI.NormalMovement";
    private const string BmrCushionTrack = "ForbiddenZoneCushion";
    private readonly Dictionary<string, string> bmrDodgeOverrides = new(StringComparer.Ordinal);
    private long nextBmrDodgeUpdateAt;
    public string BmrRoleDodgeStatus { get; private set; } = "";

    private void UpdateBmrRoleDodge(bool eligible, LinkedCharacterState? leader = null)
    {
        UpdateBmrCombatDistance(eligible, leader);
        var shouldApply = eligible && plugin.Configuration.BmrRoleDodgeEnabled;
        if (!shouldApply && bmrDodgeOverrides.Count == 0)
        {
            BmrRoleDodgeStatus = "";
            nextBmrDodgeUpdateAt = 0;
            return;
        }
        var now = Environment.TickCount64;
        if (now < nextBmrDodgeUpdateAt) return;
        nextBmrDodgeUpdateAt = now + 500;
        if (!IsPluginLoaded("BossModReborn"))
        {
            bmrDodgeOverrides.Clear();
            BmrRoleDodgeStatus = "";
            return;
        }
        // These public IPC names are also used by upstream BossMod.
        if (IsPluginLoaded("BossMod")) return;
        // A matching territory ID alone does not prove these clients share an instance.
        shouldApply = shouldApply && leader is { PlayerObjectId: not 0 } &&
            Plugin.ObjectTable.PlayerObjects.Any(x => x.GameObjectId == leader.PlayerObjectId &&
                x.Name.TextValue.Equals(leader.CharacterName, StringComparison.OrdinalIgnoreCase));
        var option = shouldApply ? BmrRoleDodgePolicy.ForJob(Plugin.PlayerState.ClassJob.RowId) : null;
        var desired = new HashSet<string>(StringComparer.Ordinal);
        if (option is not null)
        {
            try
            {
                var ipc = Plugin.PluginInterface;
                if (ipc.GetIpcSubscriber<bool>("BossMod.Presets.GetForceDisabled").InvokeFunc())
                    option = null;
                else
                {
                    AddPreset(ipc.GetIpcSubscriber<string?>("BossMod.Presets.GetActive").InvokeFunc());
                    // Older versions may expose only the active rotation preset.
                    try { AddPreset(ipc.GetIpcSubscriber<string?>("BossMod.AI.GetPreset").InvokeFunc()); }
                    catch (Exception) { }
                }
            }
            catch (Exception)
            {
                // Do not write to arbitrary presets if we cannot establish the current state.
                option = null;
                desired.Clear();
            }
        }
        void AddPreset(string? name)
        {
            if (!string.IsNullOrWhiteSpace(name)) desired.Add(name);
        }

        foreach (var name in new List<string>(bmrDodgeOverrides.Keys))
            if (!desired.Contains(name)) ClearBmrDodgeOverride(name);

        if (option is not null)
        {
            foreach (var name in desired)
            {
                if (bmrDodgeOverrides.TryGetValue(name, out var current) && current == option) continue;
                try
                {
                    var applied = Plugin.PluginInterface
                        .GetIpcSubscriber<string, string, string, string, bool>("BossMod.Presets.AddTransientStrategy")
                        .InvokeFunc(name, BmrMovementModule, BmrCushionTrack, option);
                    if (applied) bmrDodgeOverrides[name] = option;
                }
                catch (Exception) { /* Keep combat running on incompatible BMR versions. */ }
            }
        }
        BmrRoleDodgeStatus = option is null ? "" : bmrDodgeOverrides.Count > 0
            ? $"BMR Overdodge: {option}"
            : Loc.L("BMRのAutomatic movementプリセットを確認してください。",
                  "Check the BMR Automatic movement preset.");
    }

    private void ClearBmrDodgeOverride(string name)
    {
        try
        {
            // This endpoint removes only the named track. A false response also covers an already absent track.
            Plugin.PluginInterface
                .GetIpcSubscriber<string, string, string, bool>("BossMod.Presets.ClearTransientStrategy")
                .InvokeFunc(name, BmrMovementModule, BmrCushionTrack);
            bmrDodgeOverrides.Remove(name);
        }
        catch (Exception) { /* Retry while the provider can still be reached. */ }
    }

    private void DisposeBmrRoleDodge()
    {
        if (bmrDodgeOverrides.Count == 0 || !IsPluginLoaded("BossModReborn") || IsPluginLoaded("BossMod")) return;
        foreach (var name in new List<string>(bmrDodgeOverrides.Keys))
            ClearBmrDodgeOverride(name);
    }
}
