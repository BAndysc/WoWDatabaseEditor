using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WoWDatabaseEditorCore.Services.AnalyticsUsage;

namespace WoWDatabaseEditorCore.Test.Services;

public class UsageConfigServiceTests
{
    private static UsageConfigService With(bool? choice)
    {
        var settings = Substitute.For<IUserSettings>();
        settings.Get<UsageConfigService.Config>().ReturnsForAnyArgs(new UsageConfigService.Config() { Enabled = choice });
        return new UsageConfigService(settings);
    }

    [Test]
    public void IsOnByDefault() => Assert.IsTrue(With(null).Enabled);

    [Test]
    public void KeepsTheChoiceOfTheUser()
    {
        Assert.IsFalse(With(false).Enabled);
        Assert.IsTrue(With(true).Enabled);
    }

    [Test]
    public void CanBeTurnedOff()
    {
        var service = With(null);
        service.Enabled = false;
        Assert.IsFalse(service.Enabled);
    }
}
