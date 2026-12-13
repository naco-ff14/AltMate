using System;
using System.Linq;

namespace AltMate;

internal static class SealedAreaTransferPolicy
{
    internal static bool MatchesPrompt(string? expected, string? actual)
    {
        if (string.IsNullOrWhiteSpace(expected) || string.IsNullOrWhiteSpace(actual))
            return false;

        return string.Concat(expected.Where(c => !char.IsWhiteSpace(c)))
            .Equals(string.Concat(actual.Where(c => !char.IsWhiteSpace(c))), StringComparison.Ordinal);
    }
}
