using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Utils;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Spells which quest givers cast when their quest is accepted: the core does it without a script.</summary>
[AutoRegister]
[SingleInstance]
public class QuestSpellExtractor : ISniffCandidateExtractor
{
    public const string CandidateKind = "questspell";

    private readonly ICachedDatabaseProvider database;
    private readonly IDbcSpellService spells;
    private readonly IQuestSpellProvider? questSpells;

    public QuestSpellExtractor(ICachedDatabaseProvider database, IDbcSpellService spells, IEnumerable<IQuestSpellProvider> questSpells)
    {
        this.database = database;
        this.spells = spells;
        this.questSpells = questSpells.FirstOrDefault();
    }

    public string Kind => CandidateKind;
    public string Description => "Spells which a quest giver casts on the player in the moment in which the quest is accepted or which the player casts then (a field of the quest, no script)";

    /// <summary>For the reader of the suggestion.</summary>
    public readonly record struct SeenSpell(uint Quest, uint Spell, uint Database, int Times);

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        if (questSpells == null)
            return;
        var found = context.Sniffs.SelectMany(AcceptSpell.Find);
        foreach (var ofQuest in found.GroupBy(f => f.Quest))
        {
            token.ThrowIfCancellationRequested();
            var first = ofQuest.First();
            if (context.OnlyEntry is { } only && first.Accept.Entry != only || await database.GetQuestTemplate(first.Quest) is not { } quest)
                continue;
            var known = await questSpells.GetAcceptSpell(first.Quest);
            var isScripted = false;
            // (one which only makes the player cast another spell: scripts often cast that one themselves)
            foreach (var cast in known == first.Spell ? [] : spells.TriggeredSpells(first.Spell).Prepend(first.Spell))
                isScripted |= await questSpells.IsCastByScript(first.Quest, cast);
            var ofItem = first.IsByPlayer ? await questSpells.IsCastByStartItem(first.Quest, first.Spell) : false;
            var isMaybeOfItem = ofItem == null && ofQuest.All(cast => cast.ComesWithItem);
            if ((known == first.Spell || isScripted || ofItem == true) && !context.IncludeExisting)
                continue;
            var name = spells.Named(first.Spell);
            var (exists, times) = (spells.SpellCount == 0 || spells.Exists(first.Spell), ofQuest.Count());
            var notes = new List<string>();
            var onCaster = spells.SpellCount == 0 || spells.HasCasterAsTarget(first.Spell);
            if (first.IsByPlayer && exists && !onCaster)
                notes.Add("The player casts it, but the spell doesn't have the caster as a target: some cores let the quest giver cast such ones. It can also come from a script, or by chance");
            if (known != 0 && known != first.Spell)
                notes.Add($"In the database the quest casts {spells.Named(known)}");
            if (!exists)
                notes.Add("The client data has no such spell: it can be of a newer client");
            if (isScripted)
                notes.Add("A script casts it when the quest is accepted. The field of the quest does the same without a script: use only one of them");
            if (ofItem == true)
                notes.Add("The item which the quest gives has this spell, and the core casts it when the player gets the item: with the field of the quest it would be cast twice");
            if (isMaybeOfItem)
                notes.Add("The player gets an item with the quest: when this is a spell of the item, the server casts it already. Look at the item in the client data first");
            var isEmpty = first.IsByPlayer && exists && spells.DoesNothingAlone(first.Spell) && !spells.HasAura(first.Spell, a => a != SpellAuraType.None);
            if (isEmpty)
                notes.Add("The spell does nothing on its own: maybe the server only updates something with it");
            result.Add(new SniffCandidate
            {
                Id = $"{CandidateKind}:{first.Quest}", Kind = Kind, Quest = first.Quest, Notes = notes, Entry = first.Accept.IsOfCreature ? first.Accept.Entry : null,
                Packets = ofQuest.Select(f => f.Cast.Packet).Take(SniffCandidate.MaxPackets).ToList(),
                Confidence = !exists || isEmpty || isMaybeOfItem || first.IsByPlayer && !onCaster && times == 1 ? ExtractionConfidence.Low : known != 0 ? ExtractionConfidence.Medium : ExtractionConfidence.High,
                Title = $"\"{quest.Name}\" ({first.Quest}): {name} is cast on the player when it is accepted",
                Details = new SeenSpell(first.Quest, first.Spell, known, times),
                CreateQuery = !exists || isScripted || ofItem == true || known == first.Spell ? null : _ => Task.FromResult<IQuery?>(questSpells.SetAcceptSpell(first.Quest, first.Spell, quest.Name))
            });
        }
    }
}
