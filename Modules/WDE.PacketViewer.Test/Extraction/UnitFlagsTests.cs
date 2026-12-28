using System.Linq;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Test.Extraction;

public class UnitFlagsTests
{
    private const GameDefines.UnitFlags Immune = GameDefines.UnitFlags.ImmuneToPc | GameDefines.UnitFlags.ImmuneToNpc;

    private static string Changes(ISmartScriptDialect dialect, GameDefines.UnitFlags flags, bool adds) =>
        string.Join(" ", dialect.ChangeUnitFlags(flags, adds).Select(a => $"{(int)a.Id}({a.Params[0]})"));

    [Test]
    public void TrinityHasAnActionForEachFlag()
    {
        foreach (var dialect in new ISmartScriptDialect[] { new WrathSmartScriptDialect(), new MasterSmartScriptDialect() })
        {
            Assert.That(Changes(dialect, Immune, true), Is.EqualTo("144(1) 145(1)"));
            Assert.That(Changes(dialect, GameDefines.UnitFlags.Uninteractible, false), Is.EqualTo("146(0)"));
            Assert.That(Changes(dialect, GameDefines.UnitFlags.NonAttackable, true), Is.Empty, "no script can do it there");
        }
    }

    [Test]
    public void OtherCoresTakeAllFlagsAtOnce()
    {
        foreach (var dialect in new ISmartScriptDialect[] { new CataSmartScriptDialect(), new AzerothSmartScriptDialect() })
        {
            Assert.That(Changes(dialect, Immune, true), Is.EqualTo("18(768)"));
            Assert.That(Changes(dialect, Immune, false), Is.EqualTo("19(768)"));
        }
    }
}
