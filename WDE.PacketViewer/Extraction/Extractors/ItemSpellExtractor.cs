using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Movement;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Quest items whose spell is only a signal for a script which the database doesn't have: without it the quest can't be done.</summary>
[AutoRegister]
[SingleInstance]
public class ItemSpellExtractor : ISniffCandidateExtractor
{
    public const string CandidateKind = "itemspell";
    /// <summary>What was seen once can be something else of the same moment.</summary>
    private const int EnoughUses = 2;

    private readonly ICachedDatabaseProvider database;
    private readonly IDbcSpellService spells;
    private readonly SpellsWithoutScript scripts;

    public ItemSpellExtractor(ICachedDatabaseProvider database, IDbcSpellService spells, SpellsWithoutScript scripts)
    {
        this.database = database;
        this.spells = spells;
        this.scripts = scripts;
    }

    public string Kind => CandidateKind;
    public string Description => "Items which the player used and whose spell does nothing on its own: what came with it in the sniff, when no script of the database answers the spell (nothing to apply, the script has to be written)";

    /// <summary>For the reader of the suggestion.</summary>
    private readonly record struct SeenItemSpell(uint Spell, int Uses, IReadOnlyList<ItemSpellResult> Results);

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        foreach (var item in ItemSpellFinder.Find(context.Sniffs, IsExpected))
        {
            token.ThrowIfCancellationRequested();
            var results = item.Results.Where(r => r.Count >= EnoughUses || r.Credits.Count > 0).ToList();
            if (results.Count == 0 || !spells.IsOnlyForScripts(item.Spell) || await scripts.HasScript(item.Spell))
                continue;
            var awaiting = await scripts.WaitingFor(item.Spell);
            var targets = results.SelectMany(r => r.Targets).Distinct().Where(t => !awaiting.Contains(t)).ToList();
            // (a script of one of them can do it for all, but who has no target at all is answered by nobody else)
            if (awaiting.Count > 0 && targets.Count == 0 || context.OnlyEntry is { } only && !targets.Contains(only))
                continue;
            var quest = results.SelectMany(r => r.Credits).Select(c => c.Quest).FirstOrDefault(q => q != null);
            var notes = new List<string>();
            foreach (var one in results)
                notes.Add($"In {one.Count} of {item.Uses} uses: {await Describe(one)}");
            var hasChoice = results.SelectMany(r => r.Targets).GroupBy(t => t).Any(t => t.Count() > 1);
            if (targets.Where(t => context.HitScenes.Of(t)?.Lines.To == item.Spell).ToList() is [var actor, ..])
                notes.Add($"The suggestion {HitSceneReader.IdOf(actor, item.Spell)} has all what {actor} does then, also the credit: begin with the draft of that scene");
            notes.Add(DraftQuestion.Of((awaiting.Count > 0 ? "Only scripts of other creatures answer it" : "Neither a script of the spell nor one of who is hit answers it")
                + ", a script written in the code of the server isn't seen here" + (hasChoice ? ". Its script has to choose between the results: two scripts for the same hit would do both" : "")));
            // (the player gets the same whoever is hit: the others need the same script)
            var play = hasChoice || awaiting.Count > 0 ? null : results.SelectMany(r => r.Plays).Where(p => context.OnlyEntry is not { } wanted || p.Entry == wanted)
                .Select(p => (ItemSpellPlay?)p).FirstOrDefault();
            if (play is { } played && targets.Count > 1)
                notes.Insert(0, $"The scene is of {played.Entry}: {string.Join(", ", targets.Where(t => t != played.Entry))} need a script of their own, too");
            result.Add(new SniffCandidate
            {
                Scene = play?.Range,
                Id = $"{CandidateKind}:{item.Spell}", Kind = Kind, Entry = targets is [var target, ..] ? target : null, Quest = quest, Notes = notes,
                Packets = [.. results.SelectMany(r => r.Packets).Order().Take(SniffCandidate.MaxPackets)],
                Confidence = results.Sum(r => r.Count) * 2 >= item.Uses ? ExtractionConfidence.Medium : ExtractionConfidence.Low,
                Title = $"Item spell {spells.Named(item.Spell)}{(quest is { } q ? $" of {await database.NamedQuest(q)}" : "")}: nothing in the database answers it",
                Details = new SeenItemSpell(item.Spell, item.Uses, results)
            });
        }
    }

    private async Task<string> Describe(ItemSpellResult result)
    {
        var parts = new List<string>();
        if (result.Casts.Count > 0)
            parts.Add($"the player casts {spells.Named(result.Casts)}");
        if (result.Credits.Count > 0)
            parts.Add($"credit {string.Join(", ", result.Credits.Select(c => c.Id))}");
        var targets = new List<string>();
        foreach (var target in result.Targets)
            targets.Add(await database.GetCreatureTemplate(target) is { } creature ? $"{creature.Name} ({target})" : target.ToString());
        return string.Join(" and ", parts) + (targets.Count > 0 ? $", hits {targets.First(ShownItems.InNote)}" : "");
    }

    /// <summary>The client data tells that it comes along, or it is a talent of the player.</summary>
    private bool IsExpected(uint item, uint other) => spells.TriggeredSpells(item).Any(t => t == other || spells.TriggeredSpells(t).Contains(other)) || spells.GetSpellFamily(other).IsOfClass();
}
