namespace WDE.Common.Services;

public static class SpellTargetExtensions
{
    /// <summary>The closest one of an entry: which entry is only in the database.</summary>
    public static bool IsNearbyEntry(this SpellTarget target) => target is SpellTarget.UnitNearbyEntry or SpellTarget.GameobjectNearbyEntry
        or SpellTarget.DestNearbyEntry or SpellTarget.DestNearbyEntryOrSelfPos;
}
