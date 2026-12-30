using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Test.Extraction;

public class SceneSpawnFlagsTests
{
    private const uint QuestGiver = 2;

    [TestCase(QuestGiver, 0L, null, true)]
    [TestCase(QuestGiver, null, 7u, true, Description = "its spawn starts the scene")]
    [TestCase(0u, 0L, null, false, Description = "the template has no flags")]
    [TestCase(QuestGiver, null, null, false, Description = "it was there before the scene")]
    public void WhoGetsItsFlagsLaterLosesThemFirst(uint ofTemplate, long? appearedAt, uint? spawned, bool losesThem)
    {
        List<SceneStep> steps =
        [
            new() { Kind = SceneStepKind.Talk, Entry = 7, Actor = "doc", Time = 0, Text = "Clear!", AppearedAt = appearedAt },
            new() { Kind = SceneStepKind.AddNpcFlags, Entry = 7, Actor = "doc", Time = 5000, Id = QuestGiver, AppearedAt = appearedAt }
        ];
        Assert.That(SceneSpawnFlags.Add(steps, spawned, _ => (GameDefines.NpcFlags)ofTemplate).Count(), Is.EqualTo(losesThem ? 1 : 0));
        Assert.That(steps.Select(s => s.Kind), Is.EqualTo(losesThem ? new[] { SceneStepKind.RemoveNpcFlags, SceneStepKind.Talk, SceneStepKind.AddNpcFlags } : [SceneStepKind.Talk, SceneStepKind.AddNpcFlags]));
    }
}
