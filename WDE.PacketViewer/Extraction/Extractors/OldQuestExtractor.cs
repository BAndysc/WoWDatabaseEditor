using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.SqlQueryGenerator;
using static WDE.PacketViewer.Extraction.Drafts.SmartDrafts;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Scripts which wait for the old version of a quest, while the player had the new one of the same title.</summary>
[AutoRegister]
[SingleInstance]
public class OldQuestExtractor(ICachedDatabaseProvider database, ScriptToolClient client, IEnumerable<ISniffScriptComposer> composers) : ISniffCandidateExtractor
{
    public const string CandidateKind = "oldquest";

    private readonly ISniffScriptComposer? composer = composers.FirstOrDefault();

    public string Kind => CandidateKind;
    public string Description => "Scripts of creatures which wait for a quest that the creature does not have any more, though it has a newer one with the same title: they never run";

    /// <param name="Type">accepted or rewarded</param>
    /// <param name="Entry">of the creature</param>
    /// <param name="Quest">of the player</param>
    private readonly record struct Moment(SmartEventType Type, uint Entry, uint Quest);

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        if (composer == null || await OldQuestEvents.Load(database) is not { } quests)
            return;
        var moments = context.Sniffs.SelectMany(s => s.Events).Where(e => e is { Type: SniffEventType.QuestAccept or SniffEventType.QuestReward, Entry: not null, Quest: not null, IsOfCreature: true })
            .ToLookup(e => new Moment(e.Type == SniffEventType.QuestAccept ? SmartEventType.AcceptedQuest : SmartEventType.RewardQuest, e.Entry!.Value, e.Quest!.Value), e => e.Packet);
        foreach (var creatures in context.Creatures.GroupBy(c => c.Entry))
        {
            token.ThrowIfCancellationRequested();
            var entry = creatures.Key;
            if (context.OnlyEntry is { } only && only != entry || database.GetCachedCreatureTemplate(entry) is not { } template)
                continue;
            var old = (await quests.Of(entry)).Where(e => e.NewQuest != null).ToList();
            if (old.Count == 0)
                continue;
            var packets = old.SelectMany(e => moments[new Moment(e.Type, entry, e.NewQuest!.Value)]).Order().ToList();
            var drafts = await Correct(entry, old);
            var before = client.CanMakeSql(drafts) ? await client.ScriptsOf(drafts) : null;
            var notes = old.Select(e => $"The script waits until a player {e.Moment}, but {e.Why}: it never runs. The creature has the quest {e.NewQuest} with the same title").ToList();
            notes.Add("Only the quest is exchanged. Compare what the script does with the sniff afterwards (sniff_verify_scene): the new quest can have another scene");
            result.Add(new SniffCandidate
            {
                Id = $"{Kind}:{entry}", Kind = Kind, Entry = entry, Quest = old[0].NewQuest, Notes = notes, Drafts = drafts, HasWholeScripts = true,
                Confidence = packets.Count > 0 ? ExtractionConfidence.High : ExtractionConfidence.Medium,
                Packets = [.. packets.Take(SniffCandidate.MaxPackets)], SniffGuids = [.. creatures.Select(c => c.GuidString).Take(SniffCandidate.MaxGuids)],
                Title = $"{template.Name} ({entry}): the script waits for {old.First(ShownItems.InTitle, e => $"the old quest {e.Quest} \"{e.Title}\", now it is {e.NewQuest}")}",
                Details = old.Select(e => new { on = e.Type == SmartEventType.AcceptedQuest ? "accept" : "reward", e.Quest, e.Title, e.NewQuest }).ToList(),
                CreateQuery = before == null ? null : async isExecuted =>
                {
                    if (isExecuted && await client.ScriptsOf(drafts) != before)
                        throw new McpToolException($"The script of {template.Name} ({entry}) was changed in the meantime, and this would replace it. Look for suggestions again first.");
                    return Queries.Raw(DataDatabaseType.World, await client.SqlOf(drafts));
                }
            });
        }
    }

    /// <summary>The script as it is, with the new quests.</summary>
    /// <returns>empty = nothing reads it</returns>
    private async Task<IReadOnlyList<SniffScriptDraft>> Correct(uint entry, IReadOnlyList<OldQuestEvent> old)
    {
        var newQuests = old.ToDictionary(e => ((long)e.Type, (long)e.Quest), e => (long)e.NewQuest!.Value);
        if ((await composer!.KeepExisting([Draft(entry, [])])).Drafts is not [var draft])
            return [];
        var arguments = draft.ToJson();
        var isChanged = false;
        foreach (var e in ScriptToolClient.LinesOf(arguments) ?? [])
            if (e is JsonObject o && o[ScriptJson.Params] is { } values && DraftJson.Read<ScriptParameters>(values.ToJsonString()) is var parameters &&
                newQuests.TryGetValue(((long)o[ScriptJson.Id]!, parameters[0]), out var quest))
            {
                o[ScriptJson.Params] = parameters.With(0, quest).ToIndexedJson();
                isChanged = true;
            }
        return isChanged ? [new SniffScriptDraft { Tool = draft.Tool, Arguments = arguments }] : [];
    }
}
