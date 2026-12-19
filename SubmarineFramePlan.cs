using System;
using System.Collections.Generic;

namespace AltMate;

internal static class SubmarineFramePlan
{
    internal static readonly Dictionary<uint,(uint Item, uint Sequence)> Sources = new()
    {
        [26510] = (21794, 528), // シャーク級艦体フレーム
        [26511] = (21795, 529), // シャーク級艦尾フレーム
        [26508] = (21792, 530), // シャーク級艦首フレーム
        [26509] = (21793, 531), // シャーク級艦橋フレーム
        [26514] = (21798, 532), // ウンキウ級艦体フレーム
        [26515] = (21799, 533), // ウンキウ級艦尾フレーム
        [26512] = (21796, 534), // ウンキウ級艦首フレーム
        [26513] = (21797, 535), // ウンキウ級艦橋フレーム
        [26518] = (22528, 536), // ホエール級艦体フレーム
        [26519] = (22529, 537), // ホエール級艦尾フレーム
        [26516] = (22526, 538), // ホエール級艦首フレーム
        [26517] = (22527, 539), // ホエール級艦橋フレーム
        [26522] = (23905, 540), // シーラカンス級艦体フレーム
        [26523] = (23906, 541), // シーラカンス級艦尾フレーム
        [26520] = (23903, 542), // シーラカンス級艦首フレーム
        [26521] = (23904, 543), // シーラカンス級艦橋フレーム
        [26526] = (24346, 544), // シルドラ級艦体フレーム
        [26527] = (24347, 545), // シルドラ級艦尾フレーム
        [26524] = (24344, 546), // シルドラ級艦首フレーム
        [26525] = (24345, 547), // シルドラ級艦橋フレーム
    };

    internal static (int Exchange, int Craft) Quantities(int required, int ownedFrames, int reusable)
    {
        int exchange = Math.Max(0, required - ownedFrames);
        return (exchange, Math.Max(0, exchange - reusable));
    }

    internal static void Add(Dictionary<uint,int> totals, uint item, int quantity)
    {
        totals.TryGetValue(item, out var existing);
        totals[item] = checked(existing + quantity);
    }
}
