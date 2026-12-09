namespace AltMate;

internal readonly record struct SubmarineSupplyCounts(int Fuel, int Repair)
{
    internal const int Minimum = 100;
    internal bool IsLow => Fuel < Minimum || Repair < Minimum;
}

internal enum SubmarineSupplyDecision { Ready, WaitForInventory, Refill }

internal sealed class SubmarineSupplyGate
{
    internal SubmarineSupplyCounts? Held { get; private set; }
    internal SubmarineSupplyCounts? AfterDispatch { get; private set; }

    internal SubmarineSupplyDecision Check(SubmarineSupplyCounts? observed, bool afterDispatch)
    {
        if (Held.HasValue) return SubmarineSupplyDecision.Refill;
        if (observed is not { } stock) return SubmarineSupplyDecision.WaitForInventory;
        if (afterDispatch) AfterDispatch ??= stock;
        if (!stock.IsLow) return SubmarineSupplyDecision.Ready;
        Held = stock;
        return SubmarineSupplyDecision.Refill;
    }

    internal SubmarineSupplyDecision Resume(SubmarineSupplyCounts? observed)
    {
        if (!Held.HasValue) return SubmarineSupplyDecision.Ready;
        if (observed is not { } stock) return SubmarineSupplyDecision.WaitForInventory;
        Held = stock.IsLow ? stock : null;
        return stock.IsLow ? SubmarineSupplyDecision.Refill : SubmarineSupplyDecision.Ready;
    }

    internal void Clear()
    {
        Held = null;
        AfterDispatch = null;
    }
}
