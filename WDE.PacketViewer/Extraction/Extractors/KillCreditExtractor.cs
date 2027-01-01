using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Creatures which count for a quest under another entry when they die, and nothing in the database says so: nobody can finish the quest there.</summary>
[AutoRegister]
[SingleInstance]
public class KillCreditExtractor(ICachedDatabaseProvider database, IQueryGenerator<CreatureTemplateUpdate> templates, IEnumerable<ISniffScriptReader> readers,
    IEnumerable<ISniffScriptUsageProvider> usages) : ISniffCandidateExtractor
{
    public const string CandidateKind = "killcredit";

    /// <summary>So many are no chance.</summary>
    private const int ManyDeaths = 5;
    private const int NearlyAll = 80;
    /// <summary>From the hit of a spell to the death which a script makes of it.</summary>
    private const int DeathAfterHitMs = 1000;

    private readonly ISniffScriptReader? reader = readers.FirstOrDefault();
    private readonly ISniffScriptUsageProvider? usage = usages.FirstOrDefault();

    public string Kind => CandidateKind;
    public string Description => "Creatures whose death counts for a quest as one of another entry, but the database has neither a KillCredit nor a script for it";

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        var events = context.Sniffs.Select(s => s.Events).ToList();
        var found = new DeathCredits(events, (sniff, credit) => KillCredits.IsOfSpell(credit, events[sniff], context.Spells),
            (entry, credit) => database.GetCachedCreatureTemplate(entry) is { } template && (template.KillCredit1 == credit || template.KillCredit2 == credit)).Find();
        foreach (var death in found)
        {
            token.ThrowIfCancellationRequested();
            if (context.OnlyEntry is { } only && only != death.Entry || database.GetCachedCreatureTemplate(death.Entry) is not { } template || database.GetCachedCreatureTemplate(death.Credit) is not { } counted
                || IsKilledByScript(context, death) || await GivesIt(template, death.Credit, context.Spells))
                continue;
            result.Add(Suggest(context, template, counted, death));
        }
    }

    /// <summary>A spell only for scripts hits it each time, and then it dies: nobody kills it, so the core gives no credit for it.</summary>
    private static bool IsKilledByScript(SniffExtractionContext context, DeathCredit death) =>
        death.Deaths.Count(d => context.Hits.SpellsBefore(d.Sniff, d.Guid, d.TimeMs, DeathAfterHitMs).Any(context.Spells.IsOnlyForScripts)) * 2 > death.Deaths.Count;

    /// <summary>A script gives the credit, its own one or the one of a creature which its death summons.</summary>
    private async Task<bool> GivesIt(ICreatureTemplate template, uint credit, IDbcSpellService spells)
    {
        // (nobody knows what the core does)
        if (!string.IsNullOrEmpty(template.ScriptName))
            return true;
        if ((await database.FindSmartScriptLinesBy([(IDatabaseProvider.SmartLinePropertyType.Action, (int)SmartActionType.CallKilledMonster, 1, credit)])).Count > 0)
            return true;
        if (usage != null && await usage.FindCredit(credit) != null)
            return true;
        if (string.IsNullOrEmpty(template.AIName) || reader == null)
            return false;
        var script = await reader.ReadCreature(template.Entry, template.Entry, ScriptDrafts.None);
        return script.Credits.Any(c => c.Creature == credit) || script.Casts.Any(c => spells.LeadsToCredit(c.Spell, credit));
    }

    private SniffCandidate Suggest(SniffExtractionContext context, ICreatureTemplate template, ICreatureTemplate counted, DeathCredit death)
    {
        var notes = new List<string>
        {
            $"{death.Deaths.Count} of {death.Credits} credits for {counted.Name} ({counted.Entry}){(death.Quest is { } quest ? $" of the quest {quest}" : "")} came in the moment in which one of these died{(death.IsNamed ? ", and the server named it as the one who was killed" : "")}. Nothing in the database gives them",
            "The core gives a KillCredit to whoever kills the creature, also with a vehicle. If a script kills it, or helpers do, its event 'on death' has to give the credit instead"
        };
        if (death.Uncredited > 0)
            notes.Add($"{death.Uncredited} more of them died in the time of these credits and gave none: somebody else killed them, or a script gives the credit only sometimes. Then a KillCredit is wrong, as it counts each time");
        var update = new CreatureTemplateUpdate { Entry = template.Entry, Comment = template.Name };
        if (template.KillCredit1 == 0)
            update = update with { KillCredit1 = counted.Entry };
        else if (template.KillCredit2 == 0)
            update = update with { KillCredit2 = counted.Entry };
        else
            notes.Add($"Nothing is written: the template has two other credits already ({template.KillCredit1}, {template.KillCredit2})");
        return new SniffCandidate
        {
            Id = $"{Kind}:{template.Entry}:{counted.Entry}", Kind = Kind, Entry = template.Entry, Quest = death.Quest, Notes = notes,
            Confidence = death.IsNamed || death.Uncredited == 0 && death.Deaths.Count >= ManyDeaths && Amounts.IsAtLeast(death.Deaths.Count, death.Credits, NearlyAll) ? ExtractionConfidence.High : ExtractionConfidence.Medium,
            SniffGuids = [.. death.Deaths.Select(d => d.Guid).Distinct().Take(SniffCandidate.MaxGuids)],
            Packets = [.. death.Deaths.Select(d => d.CreditPacket).Take(SniffCandidate.MaxPackets)],
            Title = $"{template.Name} ({template.Entry}): counts as {counted.Name} ({counted.Entry}) for the quest when it dies",
            Details = new { credit = counted.Entry, quest = death.Quest, deaths = death.Deaths.Count, deathsWithoutCredit = death.Uncredited, credits = death.Credits },
            CreateQuery = update.IsEmpty ? null : _ => Task.FromResult<IQuery?>(templates.Update(update))
        };
    }
}
