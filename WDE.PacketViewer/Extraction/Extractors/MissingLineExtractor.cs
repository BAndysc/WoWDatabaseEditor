using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>The lines which creatures say, while the database has only others of them.</summary>
[AutoRegister]
[SingleInstance]
public class MissingLineExtractor : ISniffCandidateExtractor
{
    public const string CandidateKind = "missingtext";

    private readonly ICachedDatabaseProvider database;
    private readonly ICreatureTextChangeProvider? changes;
    private readonly IQueryGenerator<ICreatureText> rows;

    public MissingLineExtractor(ICachedDatabaseProvider database, IEnumerable<ICreatureTextChangeProvider> changes, IQueryGenerator<ICreatureText> rows)
    {
        this.database = database;
        this.changes = changes.FirstOrDefault();
        this.rows = rows;
    }

    public string Kind => CandidateKind;
    public string Description => "Lines of creatures which creature_text lacks, though it has others of them: more random ones, and the right words of wrong ones. (Who has none at all: see its scenes and 'coverage')";

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        if (changes == null)
            return;
        foreach (var ofEntry in context.EmotesAndLines.SelectMany(e => e).Where(e => e is { Type: SniffEventType.Chat, Text: not null, Entry: not null }).GroupBy(e => e.Entry!.Value))
        {
            token.ThrowIfCancellationRequested();
            if (context.OnlyEntry is { } only && only != ofEntry.Key || await database.GetCreatureTemplate(ofEntry.Key) is not { } template)
                continue;
            // (who has no line at all has no script either: that is told by other suggestions, but an answer about this creature must not look as if it had them)
            var known = await database.GetCreatureTextsByEntryAsync(ofEntry.Key);
            List<SniffEvent> lines = [.. ofEntry];
            if (known.Count == 0)
            {
                if (context.OnlyEntry != null)
                    result.Add(NoLines(template, lines));
                continue;
            }
            var missing = MissingLines.NotKnown(lines, known);
            if (missing.Count == 0)
                continue;
            var broadcastTexts = await SceneBroadcastTexts.Find(database, [.. missing.Select(l => StepOf(l.Text!, l.ChatType)), .. known.Where(k => k is { BroadcastTextId: 0, Text: not null }).Select(k => StepOf(k.Text!, (int)k.Type))]);
            if (MissingLines.Find(lines, known, text => broadcastTexts.Of(text)?.Id ?? 0) is { Count: > 0 } found)
                result.Add(Suggest(template, known, found));

            SceneStep StepOf(string text, int? type) => new() { Kind = SceneStepKind.Talk, Entry = ofEntry.Key, Time = 0, Text = text, ChatType = type };
        }
    }

    private SniffCandidate NoLines(ICreatureTemplate template, IReadOnlyList<SniffEvent> lines)
    {
        List<SniffEvent> said = [.. lines.DistinctBy(l => l.Text)];
        return new SniffCandidate
        {
            Id = $"{CandidateKind}:{template.Entry}", Kind = Kind, Entry = template.Entry, Confidence = ExtractionConfidence.Low,
            Title = $"{template.Name} ({template.Entry}): the database has no lines of it, it says {said.Count}",
            Notes = ["Nothing to write here: the drafts of its scenes and scripts add the lines which they need"],
            Packets = [.. said.Select(l => l.Packet).Take(SniffCandidate.MaxPackets)],
            Summary = [.. said.Select(l => $"\"{SceneText.Shorten(l.Text!)}\" (packet {l.Packet})")]
        };
    }

    private SniffCandidate Suggest(ICreatureTemplate template, IReadOnlyList<ICreatureText> known, MissingLines lines)
    {
        List<ICreatureText> variants = [.. lines.Variants.Select((line, i) => NewRow(line, known, i))];
        var notes = new List<string>();
        if (lines.Wrong.Count > 0)
            notes.Add("The wrong ones have no broadcast text and were never heard, but others with about the same words were: they look like a translation from another language. Their groups stay, so scripts say the right words then");
        if (variants.Count > 0)
            notes.Add($"All lines of the database are in the group {known[0].GroupId}, one of them is said at random: the new ones get into it");
        if (lines.Others.Count > 0)
            notes.Add($"{lines.Others.Count} without a place: something else than the known lines makes the creature say them. The scenes and scripts which are suggested for it add their lines on their own");
        var writes = lines.Wrong.Count + variants.Count;
        return new SniffCandidate
        {
            Id = $"{CandidateKind}:{template.Entry}", Kind = Kind, Entry = template.Entry, Notes = notes,
            Packets = [.. lines.Wrong.Select(w => w.Right).Concat(lines.Variants).Concat(lines.Others).Select(l => l.First.Packet).Take(SniffCandidate.MaxPackets)],
            Confidence = writes > 0 ? ExtractionConfidence.Medium : ExtractionConfidence.Low,
            Title = $"{template.Name} ({template.Entry}): {lines.Count} {(lines.Count == 1 ? "line" : "lines")} which the database lacks{(lines.Wrong.Count > 0 ? $", it has {lines.Wrong.Count} in other words" : "")}",
            Summary = [.. lines.Wrong.Select(w => $"Group {w.Wrong.GroupId}, line {w.Wrong.Id} \"{SceneText.Shorten(w.Wrong.Text ?? "")}\": the right words are \"{SceneText.Shorten(w.Right.Text)}\""),
                .. variants.Select(v => $"New in group {v.GroupId}: \"{SceneText.Shorten(v.Text ?? "")}\""), .. lines.Others.Select(o => $"Not in the database: \"{SceneText.Shorten(o.Text)}\" (packet {o.First.Packet})")],
            Details = new
            {
                wrong = lines.Wrong.Select(w => new { group = w.Wrong.GroupId, id = w.Wrong.Id, text = w.Wrong.Text, right = w.Right.Text, broadcastTextId = w.Right.BroadcastText, packet = w.Right.First.Packet }),
                variants = variants.Select(v => new { group = v.GroupId, id = v.Id, text = v.Text, broadcastTextId = v.BroadcastTextId }),
                others = lines.Others.Select(o => new { text = o.Text, broadcastTextId = o.BroadcastText, packet = o.First.Packet, times = o.Times })
            },
            CreateQuery = writes == 0 ? null : _ => Task.FromResult<IQuery?>(QueryOf(lines.Wrong, variants))
        };
    }

    private IQuery QueryOf(IReadOnlyList<WrongLine> wrong, List<ICreatureText> variants)
    {
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        if (wrong.Count > 0)
            transaction.Add(changes!.Correct([.. wrong.Select(w => new CreatureTextCorrection(w.Wrong.CreatureId, w.Wrong.GroupId, w.Wrong.Id, w.Right.Text, w.Right.BroadcastText, w.Wrong.Text))]));
        if (variants.Count > 0 && rows.BulkInsert(variants) is { } insert)
            transaction.Add(insert);
        return transaction.Close();
    }

    /// <summary>The others of the group tell how it is said.</summary>
    private static ICreatureText NewRow(MissingLine line, IReadOnlyList<ICreatureText> known, int index)
    {
        var like = known.First(k => k.Type == line.Type);
        return new AbstractCreatureText
        {
            CreatureId = like.CreatureId, GroupId = like.GroupId, Id = (byte)(known.Max(k => k.Id) + 1 + index), Text = line.Text, Type = line.Type, Language = (byte)(line.First.Language ?? like.Language),
            Probability = like.Probability, Emote = line.Emote ?? 0, Duration = like.Duration, Sound = line.Sound ?? 0, BroadcastTextId = line.BroadcastText, TextRange = like.TextRange, Comment = like.Comment
        };
    }
}
