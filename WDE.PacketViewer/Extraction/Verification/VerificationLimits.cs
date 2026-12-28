namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>How much has to be seen before a script can be called right or wrong.</summary>
internal static class VerificationLimits
{
    /// <summary>With less occasions nothing can be told.</summary>
    public const int EnoughOccasions = 3;
    /// <returns>null = there are enough of them, or none to compare</returns>
    public static string? FewPauses(int pauses) => pauses is > 0 and < EnoughOccasions
        ? $"Only {pauses} pause{(pauses == 1 ? " was" : "s were")} seen: nothing is against the times, but they can be other ones" : null;

    public const int HealthTolerance = 5;
    /// <summary>What happens at the beginning of a fight comes in this time.</summary>
    public const int AggroMs = 2500;
    /// <summary>In milliseconds: the pauses of a list are exact.</summary>
    public const int ListTolerance = 1500;
    /// <summary>In texts, the rest is left out.</summary>
    public const int ShownHealth = 10, ShownTexts = 3;
}
