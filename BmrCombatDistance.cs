using System;

namespace AltMate;

internal readonly record struct BmrDistance(float Min, float Max)
{
    internal bool IsValid => float.IsFinite(Min) && float.IsFinite(Max) && Min >= 0 && Max >= 0 &&
        Min <= 25 && Max <= 30;
}

internal static class BmrCombatDistance
{
    internal static BmrDistance? ForJob(Configuration settings, uint id) => id switch
    {
        1 or 3 or 19 or 21 or 32 or 37 => Around(settings.BmrTankCombatDistance, 1.5f, 2.5f),
        6 or 24 or 28 or 33 or 40 => Around(settings.BmrHealerCombatDistance, 6f, 18f),
        2 or 4 or 20 or 22 or 29 or 30 or 34 or 39 or 41 => Around(settings.BmrMeleeCombatDistance, 2f, 2.5f),
        5 or 7 or 23 or 25 or 26 or 27 or 31 or 35 or 36 or 38 or 42 => Around(settings.BmrRangedCombatDistance, 10f, 22f),
        _ => null,
    };

    private static BmrDistance Around(float configured, float fallback, float upper)
    {
        var x = float.IsFinite(configured) ? Math.Clamp(configured, 0.5f, upper) : fallback;
        return new(MathF.Round(Math.Max(0, x - 0.5f), 1), MathF.Round(x + 0.5f, 1));
    }
}

// Own only the two fields we changed. Release a field only while it still has our exact value.
internal sealed class BmrDistanceLease
{
    private BmrDistance? baseline;
    internal BmrDistance? Applied { get; private set; }

    internal bool Acquire(BmrDistance desired, Func<BmrDistance?> read, Func<bool, float, bool, bool> write)
    {
        if (!desired.IsValid || desired.Min > desired.Max || baseline.HasValue || read() is not { IsValid: true } before)
            return false;

        baseline = before;
        Applied = desired;
        if (Change(before, desired, true, write) && read() == desired)
            return true;
        Release(read, write);
        return false;
    }

    internal bool Release(Func<BmrDistance?> read, Func<bool, float, bool, bool> write)
    {
        if (baseline is not { } before || Applied is not { } written)
            return true;
        if (read() is not { IsValid: true } current)
            return false;

        var restore = new BmrDistance(current.Min == written.Min ? before.Min : current.Min,
            current.Max == written.Max ? before.Max : current.Max);
        if (!Change(current, restore, false, write) || read() != restore)
            return false;
        Forget();
        return true;
    }

    internal void Forget()
    {
        baseline = null;
        Applied = null;
    }

    private static bool Change(BmrDistance from, BmrDistance to, bool transient, Func<bool, float, bool, bool> write)
    {
        // Increase the outer bound before increasing the inner one to avoid transient inversion.
        if (to.Min > from.Max)
            return (from.Max == to.Max || write(false, to.Max, transient)) &&
                   (from.Min == to.Min || write(true, to.Min, transient));
        return (from.Min == to.Min || write(true, to.Min, transient)) &&
               (from.Max == to.Max || write(false, to.Max, transient));
    }
}
