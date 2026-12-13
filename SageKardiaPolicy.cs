using System.Collections.Generic;

namespace AltMate;

internal readonly record struct KardiaTank(
    ulong ContentId, ulong TargetId, uint JobId, bool Alive, bool Reachable, bool HasOwnKardion, bool HasTankStance);

internal static class SageKardiaPolicy
{
    internal const uint SageJob = 40;
    internal const float Range = 30f;

    internal static bool CanRun(bool enabled, bool linked, bool stopped, uint job, ulong leaderId, bool pvp) =>
        enabled && linked && !stopped && job == SageJob && leaderId != 0 && !pvp;

    internal static uint TankStanceStatus(uint job) => job switch
    {
        1 or 19 => 79,   // Gladiator / Paladin
        3 or 21 => 91,   // Marauder / Warrior
        32 => 743,      // Dark Knight
        37 => 1833,     // Gunbreaker
        _ => 0,
    };

    internal static ulong SelectTarget(ulong leaderId, IEnumerable<KardiaTank> members)
    {
        if (leaderId == 0)
            return 0;

        var leaderInParty = false;
        ulong target = 0;
        var priority = 0;
        foreach (var member in members)
        {
            leaderInParty |= member.ContentId == leaderId;
            if (member.ContentId == 0 || !member.Alive || TankStanceStatus(member.JobId) == 0)
                continue;
            // Preserve an existing link even if that tank is temporarily out of range.
            if (member.HasOwnKardion)
                return 0;
            if (!member.Reachable || member.TargetId == 0)
                continue;

            var score = member.ContentId == leaderId ? 3 : member.HasTankStance ? 2 : 1;
            if (score > priority)
            {
                target = member.TargetId;
                priority = score;
            }
        }
        return leaderInParty ? target : 0;
    }
}
