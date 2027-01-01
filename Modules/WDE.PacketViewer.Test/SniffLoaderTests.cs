using System.IO;
using NUnit.Framework;
using WDE.PacketViewer.PacketParserIntegration;

namespace WDE.PacketViewer.Test;

public class SniffLoaderTests
{
    [TestCase(FileAccess.Read, FileShare.Read, false, Description = "the same sniff is opened twice at once")]
    [TestCase(FileAccess.Write, FileShare.None, true, Description = "the parser writes it")]
    public void OnlyAWriterHoldsTheParsedFile(FileAccess access, FileShare share, bool isBeingWritten)
    {
        var path = Path.GetTempFileName();
        try
        {
            using (File.Open(path, FileMode.Open, access, share))
                Assert.That(SniffLoader.IsBeingWritten(path), Is.EqualTo(isBeingWritten));
            Assert.That(SniffLoader.IsBeingWritten(path), Is.False);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
