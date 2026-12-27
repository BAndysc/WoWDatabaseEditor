using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.MySqlDatabaseCommon.Database.World;

namespace WDE.Common.Test.Database;

public class BroadcastTextIndexTests
{
    private static IBroadcastText Text(uint id, string? male, string? female = null)
    {
        var text = Substitute.For<IBroadcastText>();
        text.Id.Returns(id);
        text.Text.Returns(male);
        text.Text1.Returns(female);
        return text;
    }

    [Test]
    public void FindsAllWithTheTextAndAnyLineEnds()
    {
        var index = new BroadcastTextIndex(new[] { Text(1, "Hi", "Hi"), Text(2, "One\nTwo\n"), Text(3, "", "Hi"), Text(4, null, "Bye"), Text(5, "Hi there") });
        uint[] Find(string text) => index.Find(text).Select(t => t.Id).ToArray();

        Assert.That(Find("Hi"), Is.EqualTo(new uint[] { 1, 3 }));
        Assert.That(Find("One\r\nTwo\r\n"), Is.EqualTo(new uint[] { 2 }));
        Assert.That(Find("One\r\nTwo"), Is.EqualTo(new uint[] { 2 }));
        Assert.That(Find("Bye"), Is.EqualTo(new uint[] { 4 }));
        Assert.That(Find("One Two"), Is.Empty);
        Assert.That(Find(""), Is.Empty);
    }
}
