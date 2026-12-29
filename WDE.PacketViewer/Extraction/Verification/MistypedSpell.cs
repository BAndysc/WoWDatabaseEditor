namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>Numbers of spells which somebody typed wrong.</summary>
internal static class MistypedSpell
{
    /// <summary>Shorter numbers are close to each other by accident.</summary>
    private const uint LeastNumber = 1000;
    private const uint Base = 10;

    /// <returns>true = only one digit is another one, or two digits next to each other are swapped</returns>
    public static bool IsLike(uint typed, uint right)
    {
        if (typed == right || typed < LeastNumber || right < LeastNumber)
            return false;
        var (different, isSwap) = (0, false);
        var (typedBefore, rightBefore) = (0u, 0u);
        for (var wasDifferent = false; typed > 0 || right > 0; typed /= Base, right /= Base)
        {
            // one has more digits
            if (typed == 0 || right == 0)
                return false;
            var (typedDigit, rightDigit) = (typed % Base, right % Base);
            var isDifferent = typedDigit != rightDigit;
            if (isDifferent)
            {
                ++different;
                isSwap = wasDifferent && typedDigit == rightBefore && rightDigit == typedBefore;
            }
            (typedBefore, rightBefore, wasDifferent) = (typedDigit, rightDigit, isDifferent);
        }
        return different == 1 || different == 2 && isSwap;
    }
}
