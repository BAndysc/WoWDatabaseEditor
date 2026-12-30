using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>The lines which the database has, but with another emote or without the voice.</summary>
[AutoRegister]
[SingleInstance]
public class CreatureTextExtractor : ISniffCandidateExtractor
{
    public const string CandidateKind = "creaturetext";

    /// <summary>A line said that often with the same emote has it for sure.</summary>
    private const int SureTimes = 2;

    private readonly ICachedDatabaseProvider database;
    private readonly ICreatureTextChangeProvider? changes;
    private readonly EmoteNames emotes;
    private readonly SmartScriptsInUse scripts;

    public CreatureTextExtractor(ICachedDatabaseProvider database, IEnumerable<ICreatureTextChangeProvider> changes, EmoteNames emotes, IMcpToolCaller tools)
    {
        this.database = database;
        this.changes = changes.FirstOrDefault();
        this.emotes = emotes;
        scripts = new SmartScriptsInUse(database, tools);
    }

    public string Kind => CandidateKind;
    public string Description => "Emotes and voices of lines which creature_text has without them, or with another emote";

    /// <summary>What a line lacks.</summary>
    /// <param name="Line">of the database</param>
    /// <param name="Emote">of the sniff, null = it is right</param>
    /// <param name="Sound">of the sniff, null = it is right</param>
    /// <param name="Times">it was said</param>
    /// <param name="Packet">of the first time</param>
    public readonly record struct Difference(ICreatureText Line, uint? Emote, uint? Sound, int Times, int Packet);

    /// <param name="lines">what the creature said</param>
    /// <param name="known">its texts in the database</param>
    /// <param name="ofScript">emotes which its script plays on its own: with the line they would be played twice</param>
    /// <param name="hasOwnVoice">the broadcast text of the line can have the voice, or it is not known: nothing is missing</param>
    public static List<Difference> Compare(IReadOnlyList<SniffEvent> lines, IReadOnlyList<ICreatureText> known, IReadOnlySet<uint> ofScript, Func<ICreatureText, bool> hasOwnVoice)
    {
        var result = new List<Difference>();
        foreach (var text in known)
        {
            // (the same words can be there twice: nobody knows which of them it was)
            if (known.Any(other => other != text && SceneText.Same(other.Text, text.Text)))
                continue;
            List<SniffEvent> said = [.. lines.Where(l => SceneText.IsSameLine(text.Text, l.Text))];
            if (said.Count == 0)
                continue;
            // an emote of something else can come at the same time: only what is always there belongs to the line
            uint? emote = said[0].Emote is > 0 and var seen && seen != text.Emote && !ofScript.Contains((uint)seen) && said.TrueForAll(l => l.Emote == seen) ? (uint)seen : null;
            uint? sound = text.Sound == 0 && said[0].Sound is > 0 and var voice && said.TrueForAll(l => l.Sound == voice) && !hasOwnVoice(text) ? voice : null;
            if (emote != null || sound != null)
                result.Add(new Difference(text, emote, sound, said.Count, said[0].Packet));
        }
        return result;
    }

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        if (changes == null)
            return;
        foreach (var lines in context.EmotesAndLines.SelectMany(e => e).Where(e => e is { Type: SniffEventType.Chat, Text: not null, Entry: not null }).GroupBy(e => e.Entry!.Value))
        {
            token.ThrowIfCancellationRequested();
            var entry = lines.Key;
            if (context.OnlyEntry is { } only && only != entry || await database.GetCreatureTemplate(entry) is not { } template)
                continue;
            var known = await database.GetCreatureTextsByEntryAsync(entry);
            if (known.Count == 0)
                continue;
            List<SniffEvent> said = [.. lines];
            if (Compare(said, known, new HashSet<uint>(), _ => false).Count == 0)
                continue;
            var withVoice = new HashSet<uint>();
            foreach (var id in known.Select(t => t.BroadcastTextId).Where(id => id != 0).Distinct())
                if (changes.PlaysVoiceOfBroadcastText && await database.GetBroadcastTextByIdAsync(id) is null or { SoundEntriesId: not 0 })
                    withVoice.Add(id);
            var different = Compare(said, known, await scripts.EmotesOf(entry), text => withVoice.Contains(text.BroadcastTextId));
            if (different.Count > 0)
                result.Add(Suggest(template, different));
        }
    }

    private SniffCandidate Suggest(ICreatureTemplate template, List<Difference> different)
    {
        var replaces = different.Exists(d => d is { Emote: not null, Line.Emote: not 0 });
        var what = !different.Exists(d => d.Sound != null) ? "emotes" : different.Exists(d => d.Emote != null) ? "emotes and voices" : "voices";
        return new SniffCandidate
        {
            Id = $"{CandidateKind}:{template.Entry}", Kind = Kind, Entry = template.Entry, Packets = [.. different.Select(d => d.Packet).Take(SniffCandidate.MaxPackets)],
            Confidence = !replaces && different.TrueForAll(d => d.Times >= SureTimes) ? ExtractionConfidence.High : ExtractionConfidence.Medium,
            Title = $"{template.Name} ({template.Entry}): {what} of {different.Count} {(different.Count == 1 ? "line" : "lines")}",
            Summary = [.. different.Select(Describe)],
            Details = different.ConvertAll(d => new { group = d.Line.GroupId, id = d.Line.Id, text = d.Line.Text, emote = d.Emote, emoteInDatabase = d.Line.Emote, sound = d.Sound, times = d.Times }),
            CreateQuery = _ => Task.FromResult<IQuery?>(changes!.Change(different.ConvertAll(d => new CreatureTextChange(d.Line.CreatureId, d.Line.GroupId, d.Line.Id, d.Emote, d.Sound, d.Line.Text))))
        };
    }

    private string Describe(Difference line)
    {
        var parts = new List<string>(2);
        if (line.Emote is { } emote)
            parts.Add($"emote {emotes.Of(emote)}" + (line.Line.Emote != 0 ? $" instead of {emotes.Of(line.Line.Emote)}" : ""));
        if (line.Sound is { } sound)
            parts.Add($"voice {sound}");
        return $"Group {line.Line.GroupId}, line {line.Line.Id} \"{SceneText.Shorten(line.Line.Text ?? "")}\": {string.Join(", ", parts)}" + (line.Times > 1 ? $" (said {line.Times} times)" : "");
    }
}
