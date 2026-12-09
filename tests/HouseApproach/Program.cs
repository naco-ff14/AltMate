using System;
using System.Numerics;
using AltMate;
using static AltMate.SubmarineHouseApproach;

static void Check(bool ok, string name)
{
    if (!ok) throw new Exception(name);
    Console.WriteLine("PASS " + name);
}

var door = new Vector3(0f, 4f, 0f);
var player = new Vector3(15f, 2f, 4f);
var near = door + new Vector3(3, 0, 0);
var staging = door + new Vector3(7, 0, 0);
var goals = GetGoals(player, door, (_, xz, _) => xz > 2 ? staging : near);
Check(goals.Count == 2 && goals[0] == near && goals[1] == staging, "prefer and deduplicate in-range floor");
goals = GetGoals(player, door, (_, xz, _) => xz > 2 ? staging : null);
Check(goals.Count == 1 && goals[0] == staging, "walkable staging when door is off mesh");
Check(GetGoals(player, door, (_, _, _) => null).Count == 0, "no path is invented without mesh");
Check(GetGoals(player, door, (_, _, _) => player).Count == 0, "no meaningless retry at current location");
Check(GetGoals(player, door, (_, _, _) => door + new Vector3(14, 0, 0)).Count == 0, "reject unrelated distant ground");
Check(!AcceptRoute([], near, door) && !AcceptRoute([player], near, door), "reject empty and partial routes");
Check(AcceptRoute([player, near], near, door) && AcceptRoute([player, staging], staging, door),
    "accept routes reaching in-range ground and staging");
