using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>The drafts of a scene.</summary>
/// <param name="Drafts">with the events which the creatures have already</param>
/// <param name="Verification">of the drafts, null = nothing reads the scripts of the core</param>
internal readonly record struct WrittenScene(IReadOnlyList<SniffScriptDraft> Drafts, SceneVerification? Verification);

/// <summary>Writes the drafts of a scene for the core and compares them with the sniff.</summary>
internal sealed class SceneScriptWriter(ISniffScriptDraftWriter writer, ISniffScriptComposer? composer, ISniffSceneReader? sceneReader, ISniffScriptReader? creatureReader, IDbcSpellService spells)
{
    /// <summary>See <see cref="ISniffScriptDraftWriter.TellsDeaths"/>.</summary>
    public bool TellsDeaths => writer.TellsDeaths;
    /// <summary>See <see cref="ISniffScriptDraftWriter.TellsDeathsOfSummons"/>.</summary>
    public bool TellsDeathsOfSummons => writer.TellsDeathsOfSummons;
    /// <summary>See <see cref="ISniffScriptDraftWriter.HasEventInQuestFlags"/>.</summary>
    public bool HasEventInQuestFlags => writer.HasEventInQuestFlags;

    /// <param name="scene">its notes get what the draft lacks</param>
    /// <param name="repeat">null = it is played once</param>
    /// <param name="trigger">null = not known</param>
    /// <param name="severalActors">the entries with more than one actor</param>
    public async Task<WrittenScene> Write(DraftedScene scene, SceneRepeat? repeat, SceneTrigger? trigger, IReadOnlySet<uint> severalActors)
    {
        var (steps, notes) = (scene.Steps, scene.Notes);
        notes.AddRange(SceneNotes.OfOtherPlaces(scene.Sniff.Events, [.. steps.Where(s => s is { ToPlayer: false, Goal: null, ToHome: false } && !(writer.CanWalkAhead && s.NeedsNoPlace))], scene.Content.Objects));
        List<string> notesOfScene = [.. notes];
        var written = await WriteSteps(scene, steps, repeat, trigger);
        // the creatures keep the events which they have: what those do in the scene is not written once more
        if (!scene.Input.IgnoreExisting && written.Verification?.Steps.Select(s => s.Repeats).OfType<RepeatedStep>().Where(r => !scene.IsNew(r.By)).ToList() is { Count: > 0 } repeated &&
            steps.Where(s => !repeated.Any(r => r.Kind == s.Kind && r.Packet == s.Packet)).ToList() is { Count: > 0 } others)
        {
            notes.Clear();
            notes.AddRange(notesOfScene);
            notes.AddRange(steps.Except(others).Select(s => $"Left out, an event which the creature has already does it: {s.Describe(severalActors.Contains(s.Entry), spells).Trim()}"));
            written = await WriteSteps(scene, others, repeat, trigger);
        }
        // all steps of the draft are from the sniff: what did not happen there are events which the creatures had before
        if (written.Verification?.Steps.Where(s => s.Result == VerificationResult.NotSeen && steps
            .Any(step => s.Place.Script == ScriptedScene.NameOfCreature(step.Entry))).ToList() is { Count: > 0 } kept)
            notes.Insert(0, "The creatures have events in the database which did not happen in this scene: " +
                $"{string.Join("; ", kept.Select(s => $"{s.Place.Script}, event {s.Place.Row}: {s.What}"))}. " +
                            "They are no part of the draft, but they lower the score of the verification: check if they are wrong");
        return written;
    }

    private async Task<WrittenScene> WriteSteps(DraftedScene scene, IReadOnlyList<SceneStep> steps, SceneRepeat? repeat, SceneTrigger? trigger)
    {
        var drafts = await writer.Scene(scene.MainEntry, SceneTimes.Round(steps, -(trigger?.DelayMs ?? 0)), repeat, SceneTimes.Round(trigger), scene.Notes);
        // (its notes are about the start, and the one of the scene has them already)
        if (composer != null && scene.Earlier is { } earlier)
            drafts = composer.Join([.. drafts, .. await writer.Scene(scene.MainEntry, SceneTimes.Round(earlier.Steps, -earlier.Trigger.DelayMs), null, earlier.Trigger, [], drafts)]);
        if (composer != null && scene.Summons is { } summons)
            drafts = composer.Join([.. drafts, .. await writer.Scene(scene.MainEntry, [summons.StepOf(scene.MainEntry, scene.MainActor)], null, SceneTrigger.OfDatabaseSpawn(scene.MainEntry), [], drafts)]);
        if (!scene.Input.IgnoreExisting)
            drafts = await KeepExisting(drafts, scene);
        return new WrittenScene(drafts, await Verify(scene, drafts));
    }

    private async Task<SceneVerification?> Verify(DraftedScene scene, IReadOnlyList<SniffScriptDraft> drafts) =>
        sceneReader == null ? null : (await scene.Content.Compare(sceneReader, creatureReader, new SceneScripts(null, null, ScriptDrafts.Of(drafts, scene.Input.IgnoreExisting)), spells)).FirstOrDefault();

    /// <summary>The drafts with the events which the creatures have already.</summary>
    private async Task<IReadOnlyList<SniffScriptDraft>> KeepExisting(IReadOnlyList<SniffScriptDraft> written, DraftedScene scene)
    {
        if (composer == null)
            return written;
        var notes = scene.Notes;
        var (drafts, kept, gone) = await composer.KeepExisting(written);
        scene.Replaced.Clear();
        scene.Replaced.UnionWith(gone.Select(e => ScriptedScene.NameOfEvent(e.EntryOrGuid, e.Event)));
        scene.Kept.Clear();
        foreach (var same in kept)
        {
            var (entry, count, replaced) = same;
            if (same.InSameMoment is { } rival)
                notes.Add(DraftQuestion.Of($"Event {rival} of {entry}, which it has already, starts when the scene does or with a part of it: both would run. When it is an older script of this scene, leave it and what it starts out, or don't use the draft. When it does something else, keep it"));
            scene.Kept[ScriptedScene.NameOfCreature(entry)] = count;
            if (count > 0)
                notes.Add($"The draft of {entry} begins with the {(count == 1 ? "event" : $"{count} events")} which it has already: an update replaces the whole script");
            if (replaced > 0)
                notes.Add($"The draft of {entry} lacks {replaced} of the events which it has now: they only do what the scene does as well, when the same happens");
        }
        return drafts;
    }
}
