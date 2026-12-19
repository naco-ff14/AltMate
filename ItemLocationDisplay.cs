using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using Dalamud.Bindings.ImGui;

namespace AltMate;

internal static class ItemLocationDisplay
{
    private static readonly ConditionalWeakTable<IReadOnlyList<StoredItemRecord>, StoredItemRecord[][]> Groups = new();

    internal static void Draw(IReadOnlyList<StoredItemRecord> locations)
    {
        var owners = Groups.GetValue(locations, static rows => rows.GroupBy(r => r.OwnerKey)
            .OrderBy(g => g.First().OwnerName, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => g.ToArray()).ToArray());
        var player = Plugin.PlayerState;
        if (!player.IsLoaded || player.ContentId == 0)
        {
            ImGui.TextWrapped(ItemLocationFormatter.FormatGrouped(locations));
            return;
        }

        var key = $"character:{player.ContentId}";
        var retainerPrefix = player.CharacterName + " / ";
        var world = player.HomeWorld.Value.Name.ToString();
        for (int pass = 0; pass < 2; pass++)
        foreach (var group in owners)
        {
            var owner = group[0];
            bool mine = owner.OwnerKey == key || (owner.StorageKind == ItemStorageKind.Retainer &&
                owner.WorldName == world && owner.OwnerName.StartsWith(retainerPrefix, StringComparison.Ordinal));
            if (mine != (pass == 0)) continue;
            var label = ItemLocationFormatter.FormatGrouped(group);
            if (!mine) { ImGui.TextWrapped(label); continue; }
            int split = label.IndexOf('\n');
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, .72f, .84f, 1f));
            ImGui.TextWrapped(Loc.L("【自分】", "[You] ") + (split < 0 ? label : label[..split].TrimEnd()));
            ImGui.PopStyleColor();
            if (split >= 0) ImGui.TextWrapped(label[(split + 1)..]);
        }
    }
}
