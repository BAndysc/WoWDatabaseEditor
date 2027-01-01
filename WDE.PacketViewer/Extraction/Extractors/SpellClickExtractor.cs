using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Parameters;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Utils;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Creatures which the player clicked, and the spell the click cast.</summary>
[AutoRegister]
[SingleInstance]
public class SpellClickExtractor : ISniffCandidateExtractor
{
    public const string CandidateKind = "spellclick";
    /// <summary>Of the suggestion.</summary>
    public static string IdOf(uint entry) => $"{CandidateKind}:{entry}";

    private readonly ICachedDatabaseProvider database;
    private readonly IParameterFactory parameters;
    private readonly ISpellClickProvider? spellClicks;

    public SpellClickExtractor(ICachedDatabaseProvider database, IParameterFactory parameters, IEnumerable<ISpellClickProvider> spellClicks)
    {
        this.database = database;
        this.parameters = parameters;
        this.spellClicks = spellClicks.FirstOrDefault();
    }

    public string Kind => CandidateKind;
    public string Description => "Creatures the player clicked in the sniff (vehicles, quest objects) and the spell it cast, when the database does not cast it or does not let anybody click them";

    private static List<ClickAftermath.Clicked> LastClicks(SniffExtractionContext context, uint entry) =>
        [.. context.Sniffs.SelectMany(s => s.Events.Where(e => e.Type == SniffEventType.PlayerSpellClick && e.Entry == entry && e.Guid != null).GroupBy(e => e.Guid!)
            .Select(ofOne => new ClickAftermath.Clicked([.. s.EventsByGuid[ofOne.Key]], ofOne.Max(e => e.Packet))))];

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        if (spellClicks == null)
            return;
        var spells = parameters.Factory("SpellParameter");
        foreach (var clicks in context.Sniffs.SelectMany(s => SpellClicks.Find(s.Events, s.PlayerGuid is { } player ? player.ToHexString() : null)).GroupBy(c => c.Entry))
        {
            token.ThrowIfCancellationRequested();
            var entry = clicks.Key;
            if (context.OnlyEntry is { } only && entry != only || database.GetCachedCreatureTemplate(entry) is not { } template)
                continue;
            var known = await spellClicks.GetSpells(entry);
            // the spell most of the clicks cast. What they cast on each other counts first
            var best = clicks.Where(c => c.Spell.HasValue).GroupBy(c => (Spell: c.Spell!.Value, c.Flags))
                .OrderByDescending(g => g.Any(c => c.BetweenBoth)).ThenByDescending(g => g.Count()).FirstOrDefault();
            // the database knows better which spell it is: any of the found ones is right
            var agrees = known.Any(k => clicks.Any(c => c.Spell == k.Spell));
            var letClick = known.Count > 0 && ClickCheck.LacksFlag(template) ? spellClicks.LetClick(entry, template.Name) : null;
            var quest = ClickQuest.Find(context.Sniffs.Select(s => s.Events), entry);
            var limit = known.Count > 0 && quest is { } limits ? await spellClicks.Limit(entry, limits.Quest, limits.States, template.Name) : null;
            if ((known.Count > 0 && letClick == null && limit == null || known.Count == 0 && best == null) && !context.IncludeExisting)
                continue;

            var name = best == null ? null : NameOf(spells, best.Key.Spell);
            bool IsKnown(uint spell) => spells.Items is not { Count: > 0 } all || all.ContainsKey(spell);
            bool exists = best != null && IsKnown(best.Key.Spell);
            bool between = best != null && best.Any(c => c.BetweenBoth);
            int times = best?.Count() ?? 0, total = clicks.Count();
            var spellsOfQuests = known.Count > 0 ? [] : ClickQuest.FindSpells(context.Sniffs.Select(s => s.Events), [.. clicks]);
            var notes = new List<string>();
            if (letClick != null)
                notes.Add("Its template lacks the npc flag for clicks, and this core does not add it: nobody can click it, and no script gets the click");
            if (known.Where(k => !IsKnown(k.Spell)).Select(k => k.Spell).ToList() is { Count: > 0 } skipped)
                notes.Add($"The client has no spell {string.Join(", ", skipped)}: a server of that version skips its row" + (skipped.Count == known.Count ? ", and with no other one the click does nothing, not even for a script" : ""));
            if (known.Count > 0)
                notes.Add($"The database casts {string.Join(", ", known.Select(k => NameOf(spells, k.Spell)))}{(agrees ? "" : ", which was not seen after the click")}");
            else if (spellsOfQuests.Count > 0)
                notes.Add("It casts another spell on each quest: " + string.Join("; ", spellsOfQuests.Select(s => $"{NameOf(spells, s.Spell)} on {string.Join(" and ", s.WhileOnQuests.Select(q => parameters.Named("QuestParameter", q)))}")));
            else if (times < total)
                notes.Add($"Seen after {times} of {total} clicks");
            if (best != null && !between)
                notes.Add("Not cast between the player and the creature: it was the first spell of the one after the click, it can be of something else");
            if (best != null && !exists)
                notes.Add("The editor does not have the spell");
            if (quest is { } needed)
                notes.Add($"Nobody can click it before the quest {parameters.Named("QuestParameter", needed.Quest)} is taken: it gets its npc flag right then, so only who is on the quest may click it" +
                    (needed.States == QuestStates.Taken ? ", also when the objectives are done" : "") + (limit != null ? ". The database lets everybody do it" : ""));
            if (ClickAftermath.Find(LastClicks(context, entry)) is { } aftermath)
                notes.Add(aftermath.Describe());
            result.Add(new SniffCandidate
            {
                Id = IdOf(entry), Kind = Kind, Entry = entry, Notes = notes,
                SniffGuids = clicks.Select(c => c.Guid).Distinct().Take(SniffCandidate.MaxGuids).ToList(),
                Packets = clicks.Select(c => c.Packet).Take(SniffCandidate.MaxPackets).ToList(),
                Confidence = letClick != null || limit != null ? ExtractionConfidence.High : between ? times >= 2 && times * 2 >= total ? ExtractionConfidence.High : ExtractionConfidence.Medium
                    : times > 0 && best!.Key.Flags.HasFlag(NpcSpellClickFlags.CasterClicker) && times * 2 >= total ? ExtractionConfidence.Medium : ExtractionConfidence.Low,
                Title = letClick != null ? $"{template.Name} ({entry}) can't be clicked: its template lacks the npc flag" : limit != null ? $"{template.Name} ({entry}): only players on the quest {parameters.Named("QuestParameter", quest!.Value.Quest)} can click it" : $"{template.Name} ({entry}): a click " + (best == null ? "cast nothing that was seen"
                    : $"casts {(spellsOfQuests.Count > 0 ? string.Join(" or ", spellsOfQuests.Select(s => NameOf(spells, s.Spell))) : name)}{(best.Key.Flags.HasFlag(NpcSpellClickFlags.CasterClicker) ? " by the player" : " by the creature")}" +
                      (!between ? "" : best.Key.Flags.HasFlag(NpcSpellClickFlags.TargetClicker) ? " on the player" : " on the creature")),
                Details = new { clicks = total, spell = best?.Key.Spell, castFlags = (int?)best?.Key.Flags, betweenBoth = between, agrees,
                    database = known.Select(k => new { spell = k.Spell, castFlags = (int)k.Flags }).ToList() },
                CreateQuery = letClick != null || limit != null ? _ => Task.FromResult<IQuery?>(Together(letClick, limit)) : best == null || !exists || known.Count > 0 ? null : _ => Task.FromResult<IQuery?>(spellClicks.Add(entry,
                    spellsOfQuests.Count > 0 ? spellsOfQuests : [new ClickedSpell(best.Key.Spell, best.Key.Flags, quest is { } onlyOn ? [onlyOn.Quest] : [], quest?.States ?? QuestStates.Incomplete)], template.Name))
            });
        }
    }

    private static IQuery? Together(IQuery? first, IQuery? second)
    {
        if (first == null || second == null)
            return first ?? second;
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        transaction.Add(first);
        transaction.Add(second);
        return transaction.Close();
    }

    /// <summary>With the number: some spells have an empty name.</summary>
    private static string NameOf(IParameter<long> spells, uint spell) => spells.ToString(spell) is var name && string.IsNullOrWhiteSpace(name) ? $"spell {spell}" : name;
}
