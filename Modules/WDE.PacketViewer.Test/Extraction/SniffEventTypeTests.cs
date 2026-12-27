using System;
using System.Text.Json;
using NUnit.Framework;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class SniffEventTypeTests
{
    [TestCase(SniffEventType.Chat, "chat")]
    [TestCase(SniffEventType.SpellCastStart, "spell_cast_start")]
    [TestCase(SniffEventType.PlayerUseGameobject, "player_use_gameobject")]
    [TestCase(SniffEventType.AnimKitOneshot, "anim_kit_oneshot")]
    public void Name(SniffEventType type, string name) => Assert.AreEqual(name, type.ToName());

    [Test]
    public void JsonUsesTheSameNames()
    {
        foreach (var type in Enum.GetValues<SniffEventType>())
            Assert.AreEqual($"\"{type.ToName()}\"", JsonSerializer.Serialize(type));
    }

    [Test]
    public void CountsAreWrittenByName()
    {
        var counts = new SniffEventCounts();
        counts.Increase(SniffEventType.SpellCast);
        counts.Increase(SniffEventType.SpellCast, 2);
        Assert.AreEqual("""{"spell_cast":3}""", JsonSerializer.Serialize(counts));
    }
}
