using System;
using AltMate;
using static AltMate.SubmarineSupplyDecision;

static void Check(bool ok, string name)
{
    if (!ok) throw new Exception(name);
    Console.WriteLine("PASS " + name);
}

var gate = new SubmarineSupplyGate();
var enough = new SubmarineSupplyCounts(100, 100);
var lowFuel = new SubmarineSupplyCounts(99, 150);
var lowRepair = new SubmarineSupplyCounts(150, 99);
Check(gate.Check(null, false) == WaitForInventory && gate.Held is null && gate.AfterDispatch is null,
    "unloaded inventory does not become zero or start work");
Check(gate.Check(enough, false) == Ready && gate.AfterDispatch is null, "100 exactly allows work");
Check(gate.Check(lowFuel, false) == Refill && gate.Held == lowFuel, "fuel at 99 pauses before work");
Check(gate.Check(enough, false) == Refill, "a refill alone cannot resume");
Check(gate.Resume(null) == WaitForInventory && gate.Held == lowFuel, "unavailable counts keep the hold");
Check(gate.Resume(lowRepair) == Refill && gate.Held == lowRepair, "one remaining shortage prevents resuming");
Check(gate.Resume(enough) == Ready && gate.Held is null, "both at 100 allow explicit resume");
Check(gate.Check(lowRepair, true) == Refill && gate.AfterDispatch == lowRepair,
    "repair at 99 after dispatch pauses and records actual balance");
Check(gate.Resume(enough) == Ready && gate.Check(enough, true) == Ready && gate.AfterDispatch == lowRepair,
    "after-dispatch balance is not overwritten by refill");
gate.Clear();
Check(gate.Held is null && gate.AfterDispatch is null && gate.Check(enough, true) == Ready &&
    gate.AfterDispatch == enough, "next character starts with no stale balance");
