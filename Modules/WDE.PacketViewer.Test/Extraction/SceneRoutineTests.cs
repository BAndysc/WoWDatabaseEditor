using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Test.Extraction;

public class SceneRoutineTests
{
    private const uint Guard = 45358;

    private static SceneStep Move(int number, float place) => new() { Kind = SceneStepKind.Move, Entry = Guard, Actor = "A", Time = number * 5000, Packet = number, Position = [place, 0, 0] };

    private static SceneStep Emote(int number, uint emote) => new() { Kind = SceneStepKind.Emote, Entry = Guard, Actor = "A", Time = number * 5000, Packet = number, Id = emote };

    [Test]
    public void LapsOfAPathAreNoScene()
    {
        var note = SceneRoutine.Find([.. Enumerable.Range(1, 12).Select(i => Move(i, i % 3 * 20))]);
        Assert.That(note, Does.Contain("12 of the 12 steps").And.Contain("60 s").And.Contain("'patrol'").And.Not.Contain("'ambient'"));
    }

    [Test]
    public void RandomGesturesAreNoScene() => Assert.That(SceneRoutine.Find([.. Enumerable.Range(1, 12).Select(i => Emote(i, (uint)(i % 4)))]), Does.Contain("'ambient'").And.Not.Contain("'patrol'"));

    [Test]
    public void AWayToNewPlacesIsAScene() => Assert.That(SceneRoutine.Find([.. Enumerable.Range(1, 12).Select(i => Move(i, i * 20))]), Is.Null);

    [TestCase(50_000, true)]
    [TestCase(200_000, false, Description = "e.g. of the fight which ends it")]
    public void ALineBetweenTheStepsIsOfAScene(int time, bool isScene) =>
        Assert.That(SceneRoutine.Find([.. Enumerable.Range(1, 20).Select(i => Emote(i, 1)), new SceneStep { Kind = SceneStepKind.Talk, Entry = Guard, Actor = "A", Text = "Halt!", Time = time }]) == null, Is.EqualTo(isScene));
}
