using WDE.Module.Attributes;

namespace WDE.Common.Services;

/// <summary>Tells the user that the anonymous usage statistics are on and where to turn them off: the first time wizard to new users,
/// a message after the update to everybody else.</summary>
[UniqueProvider]
public interface IUsageStatisticsNotice
{
    /// <summary>null = there is nothing to tell, the user turned them off</summary>
    string? Text { get; }

    /// <summary>The user was told, it isn't said again.</summary>
    void MarkAsSeen();
}

/// <summary>loaders without the usage statistics</summary>
[FallbackAutoRegister]
public class NoUsageStatisticsNotice : IUsageStatisticsNotice
{
    public string? Text => null;
    public void MarkAsSeen() { }
}
