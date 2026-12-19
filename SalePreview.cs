using System.Linq;

namespace AltMate;

internal readonly record struct SaleLine(uint Id, bool Hq, string Name, int Quantity);

internal sealed record SalePreview(ulong Owner, SaleLine[] Items)
{
    internal bool Matches(SalePreview current) =>
        Owner != 0 && Owner == current.Owner && Items.Length > 0 && Items.SequenceEqual(current.Items);
}
