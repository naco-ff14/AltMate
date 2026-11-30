namespace AltMate;

internal static class BmrRoleDodgePolicy
{
    // BMR option names, not literal distance values. Unlisted jobs and tanks are unchanged.
    internal static string? ForJob(uint jobId) => jobId switch
    {
        2 or 4 or 20 or 22 or 29 or 30 or 34 or 39 or 41 => "Small",
        6 or 24 or 28 or 33 or 40 => "Medium",
        5 or 7 or 23 or 25 or 26 or 27 or 31 or 35 or 36 or 38 or 42 => "Large",
        _ => null,
    };
}
