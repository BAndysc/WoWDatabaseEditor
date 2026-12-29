using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Movement;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>What a quest giver says when the reward is taken, and its emotes in the windows of quests.</summary>
[AutoRegister]
[SingleInstance]
public class QuestTextExtractor : ISniffCandidateExtractor
{
    private readonly ICachedDatabaseProvider database;
    private readonly IQuestTextProvider? texts;

    public QuestTextExtractor(ICachedDatabaseProvider database, IEnumerable<IQuestTextProvider> texts)
    {
        this.database = database;
        this.texts = texts.FirstOrDefault();
    }

    public string Kind => "questtext";
    public string Description => "Texts of the reward window of quests, and emotes of quest givers in the windows of quests, which the database does not have";

    /// <summary>What to write, null = it is the same.</summary>
    public readonly record struct Changes(string? Text, IReadOnlyList<QuestTextEmote>? Emotes);

    /// <summary>No emotes in the sniff say nothing: they are not taken away.</summary>
    public static Changes Difference(QuestTextRow sniffed, QuestTextRow? known)
    {
        var text = string.IsNullOrWhiteSpace(sniffed.Text) || SceneText.Same(known?.Text, sniffed.Text) ? null : sniffed.Text;
        var emotes = sniffed.Emotes.Count == 0 || known != null && known.Emotes.SequenceEqual(sniffed.Emotes) ? null : sniffed.Emotes;
        return new Changes(text, emotes);
    }

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        if (texts == null || context.OnlyEntry != null)
            return;
        var isNewer = context.Sniffs.Any(s => new SniffAge(s.ClientMajorVersion, context.CoreMajorVersion).IsNewer);
        foreach (var windows in context.Sniffs.SelectMany(s => s.QuestWindows).GroupBy(w => (w.Kind, w.Quest)))
        {
            token.ThrowIfCancellationRequested();
            var (kind, questId) = windows.Key;
            if (await database.GetQuestTemplate(questId) is not { } quest)
                continue;
            var sniffed = windows.First().Row;
            var known = await texts.Get(kind, questId);
            var (text, emotes) = Difference(sniffed, known);
            if (text == null && emotes == null)
                continue;
            var replaces = text != null && !string.IsNullOrWhiteSpace(known?.Text);
            var notes = new List<string>();
            if (replaces)
                notes.Add($"In the database: {known!.Text}");
            if (text != null)
                notes.Add("Check that the text has no name, class or race of the player: $n, $c and $r stand for them");
            if (emotes != null && known is { Emotes.Count: > 0 })
                notes.Add($"Emotes in the database: {string.Join(", ", known.Emotes.Select(e => e.Emote))}");
            var changes = replaces || emotes != null && known is { Emotes.Count: > 0 };
            // what the database has was seen later than the sniff
            var isOutdated = changes && known!.Build > sniffed.Build && sniffed.Build > 0;
            // or it was seen with the client of the core
            var isOfCore = changes && isNewer && known!.Build > 0 && known.Build < sniffed.Build;
            if (isOutdated)
                notes.Insert(0, $"The database has it from a newer client ({known!.Build}) than the sniff ({sniffed.Build}): most likely it was changed since then");
            else if (isOfCore)
                notes.Insert(0, $"The database has it from an older client ({known!.Build}) than the sniff ({sniffed.Build}), like the core: most likely it was changed later");
            var window = kind == QuestTextKind.Details ? "details" : "reward";
            var what = text == null ? "emotes" : emotes == null ? "text" : "text and emotes";
            result.Add(new SniffCandidate
            {
                Id = $"questtext:{window}:{questId}", Kind = Kind, Notes = notes, Packets = windows.Select(w => w.Packet).Take(SniffCandidate.MaxPackets).ToList(),
                Confidence = isOutdated || isOfCore ? ExtractionConfidence.Low : changes ? ExtractionConfidence.Medium : ExtractionConfidence.High,
                Title = $"\"{quest.Name}\" ({questId}): {what} of the {window} window",
                Details = new { quest = questId, text, emotes = emotes?.Select(e => new { emote = e.Emote, delay = e.DelayMs }).ToList() },
                CreateQuery = _ => Task.FromResult<IQuery?>(texts.Update(kind, questId, text, emotes, known == null, quest.Name))
            });
        }
    }
}
