using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>Whether the events can run at all, and what they do besides spells and lines.</summary>
internal sealed class EventVerifier(CreatureComparison comparison)
{
    private const int AtOnceMs = 100;
    /// <summary>The network and the steps of the server.</summary>
    private const int EndToleranceMs = 1000;

    private readonly ScriptedCreature script = comparison.Script;
    private readonly CombatRecord fights = comparison.Fights;
    private readonly IDbcSpellService spells = comparison.Spells;
    /// <summary>The events which only end the creature, and give the credit for it: all of them is compared.</summary>
    private readonly HashSet<ScriptPlace> endsWithHit = [];

    public void VerifyDifficulties()
    {
        VerifyOtherDifficulties();
        TellSpellsOfOneDifficulty();
    }

    /// <summary>The events which can't run in the fights of the sniffs are not compared.</summary>
    private void VerifyOtherDifficulties()
    {
        foreach (var (index, modes) in script.EventModes)
        {
            var place = new ScriptPlace(ScriptPart.Event, index);
            if (script.EventsWhichNeverRun.ContainsKey(index))
                continue;
            if (!script.RunsIn(place, fights.Modes))
            {
                var part = comparison.Part(place, "the event");
                if (fights.Modes == DungeonModes.Outside)
                    part.Differ($"It runs only in {modes.Describe()}, but the creature fights in places which are no dungeons: it never runs there");
                else
                    part.CantTell($"It runs only in {modes.Describe()}, the fights were in {fights.Modes!.Value.Describe()}");
            }
            else if (fights.Modes == null && !modes.HasFlag(DungeonModesExtensions.Everywhere))
                comparison.AddNote($"Event {index} runs only in {modes.Describe()}: the difficulty of the fights is not known, check on your own that it is right");
        }
    }

    /// <summary>In easier dungeons the creature can have another spell of the same name.</summary>
    private void TellSpellsOfOneDifficulty()
    {
        if (fights.Modes is not { } modes || modes.Overlaps(DungeonModes.Normal | DungeonModes.Outside))
            return;
        var everywhere = script.Casts.Where(c => c.Place.Part == ScriptPart.Event && !script.EventModes.ContainsKey(c.Place.Index) && fights.AllCasts.Contains(c.Spell))
            .ToLookup(c => c.Spell, c => c.Place.Index);
        var alone = spells.WithoutNamesake([.. everywhere.Select(c => c.Key)]);
        foreach (var cast in everywhere.Where(c => !alone.Contains(c.Key)))
            comparison.AddNote($"{spells.Named(cast.Key)} was seen only in {modes.Describe()}, " +
                $"but event {string.Join(", ", cast.Distinct())} casts it in all difficulties, and other spells have the same name. " +
                               "Find out which one belongs to the easier dungeon (spell_info), and limit the event when it is another one");
    }

    /// <summary>The scripts which it starts: only whether the sniff has something of them.</summary>
    public void VerifyStarted()
    {
        foreach (var (place, started) in script.Started)
        {
            if (started.IsEmpty)
                continue;
            List<string> seen = [], unseen = [];
            foreach (var spell in started.Casts)
                // (somebody can come with the aura of a cast which nobody saw)
                (fights.AllCasts.Contains(spell) || fights.AllCasts.Spells.Any(cast => spells.CastsAgainAndAgain(spell, cast)) || fights.Auras.Contains(spell) || comparison.Ambient?.EndlessChannels.Any(c => c.Spell == spell) == true ? seen : unseen).Add(spells.Named(spell));
            foreach (var emote in started.Emotes)
                (WasPlayed(emote) ? seen : unseen).Add($"emote {comparison.Emotes.Of(emote)}");
            foreach (var text in started.Lines)
                (fights.Said.Keys.Any(said => SceneText.Same(text, said)) ? seen : unseen).Add($"'{text}'");

            var why = (seen.Count > 0 ? $"Seen: {string.Join(", ", seen)}. " : "") + (unseen.Count > 0 ? $"Not seen: {string.Join(", ", unseen)}. " : "") +
                      (started is { AfterSpawn: not null, Casts.Count: 1 } && FirstAfterSpawn(started.Casts.First()) is { } first ? $"It came {first} after the spawn" : "The times are not compared, see sniff_verify_scene");
            var part = comparison.Part(place, started.AfterSpawn is { } after ? $"once {after} after its spawn does something" : "starts other scripts");
            // (one emote of a long list confirms nothing)
            if (seen.Count > 0 && seen.Count >= unseen.Count)
                part.Confirm(why, started.Casts.SelectMany(spell => fights.AllCasts.Of(spell) ?? []));
            else
                part.CantTell(why);
        }
    }

    /// <summary>A spell of the creature can give the credit already: then the player gets it twice, or the event has to cast the spell.</summary>
    public void VerifyCredits()
    {
        foreach (var credit in script.Credits)
            foreach (var spell in fights.AllCasts.Spells)
                if (spells.LeadsToCredit(spell, credit.Creature))
                {
                    var isCast = script.AllCasts.Contains(spell);
                    comparison.Part(credit.Place, $"gives the credit for {credit.Creature}").Differ(
                        $"{spells.Named(spell)}, which it cast {fights.AllCasts.Of(spell)!.Count} times, leads to this credit: " +
                        (isCast ? "the script casts it as well, so the player gets it twice" : "the event has to cast it instead"),
                        fights.AllCasts.Of(spell), faults: ScriptFaults.Action, rightSpell: isCast ? null : spell);
                    break;
                }
    }

    private TimeRange? FirstAfterSpawn(uint spell) => comparison.Ambient?.Actions.GetValueOrDefault(AmbientKey.Of(spell))?.FirstAfterSpawn;

    private bool WasPlayed(uint emote) => comparison.Ambient?.Actions.Any(a => a.Key.Kind == AmbientKind.Emotes && a.Value.Emotes.ContainsKey(emote)) == true
                                             || comparison.Ambient?.EmotesOfHits?.Seen.Emotes.ContainsKey(emote) == true;

    private void VerifyHitEnds()
    {
        var seen = comparison.Ambient?.EndsOfHits ?? [];
        foreach (var end in script.EndsOfHits)
        {
            if (seen.FirstOrDefault(s => s.Hit == end.Hit) is not { } found)
                continue;
            var credits = script.Credits.Where(c => c.Place == end.Place).Select(c => c.Creature).ToList();
            var part = comparison.Part(end.Place, $"{(credits.Count > 0 ? $"gives the credit for {string.Join(", ", credits)} and " : "")}goes away when {spells.Named(end.Hit)} hits it");
            if (end.AfterMs < found.After.Min - EndToleranceMs || end.AfterMs > found.After.Max + EndToleranceMs)
                part.Differ($"It despawned {found.After} after the hit, the script lets it despawn after {end.AfterMs.Seconds()}", found.Packets);
            else if (found.Credit is { } credit && !credits.Contains(credit) && !script.Casts.Where(c => c.Place == end.Place).Select(c => c.Spell).Prepend(end.Hit).Any(spell => spells.LeadsToCredit(spell, credit)))
                part.Differ($"The player got the credit for {credit} in the same moment, the event does not give it", found.Packets);
            else
                part.Confirm(packets: found.Packets);
            if (script.Others.Count(o => o.Place == end.Place) == credits.Count + 1)
                endsWithHit.Add(end.Place);
        }
        foreach (var end in seen.Where(s => !script.AwaitedHits.ContainsValue(s.Hit)))
            comparison.AddMissing(new MissingInScript { What = $"goes away {end.After} after {spells.Named(end.Hit)} hits it{(end.Credit is { } credit ? $", with the credit for {credit}" : "")}" }, end.Packets);
    }

    public void VerifyOthers()
    {
        foreach (var (index, why) in script.EventsWhichNeverRun)
            comparison.AddNeverRun(index, why);
        VerifyHitEnds();
        foreach (var others in script.Others.GroupBy(o => o.Place).Where(o => !endsWithHit.Contains(o.Key)))
        {
            foreach (var other in others)
                if (other.EndsFightAfterMs is { } end && fights.Fights.Count(f => f.StartMs is { } start && TimerComparison.IsOver(f.EndMs - start, end)) is > 0 and var longer)
                    comparison.Part(other.Place, other.Name)
                        .Differ($"It would end every fight {(end < AtOnceMs ? "at once" : $"after {end.Seconds()}")}, but {longer} of {fights.Fights.Count} went on");
            if (others.Where(o => o.EndsFightAfterMs == null).Select(o => o.Name).Distinct().ToList() is { Count: > 0 } names)
                comparison.Part(others.Key, $"does {string.Join(", ", names)}").CantTell("Such actions are not compared");
        }
    }
}
