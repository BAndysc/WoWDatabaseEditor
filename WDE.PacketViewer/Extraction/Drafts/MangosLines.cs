using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>The random templates of a creature have ids from its entry * 100. Its drafts are made apart from each other, so each kind begins at another one.</summary>
internal enum MangosTemplateIds
{
    Fights = 1,
    Ambient = 30,
    Scenes = 60
}

/// <summary>Writes lines for the scripts of CMaNGOS. More lines than fit into an action are a random template.</summary>
/// <param name="database">with the names</param>
/// <param name="texts">of the lines</param>
/// <param name="freeIds">for the templates</param>
/// <param name="ids">where they begin</param>
/// <param name="notes">gets what the database lacks</param>
internal sealed class MangosLines(IDatabaseProvider database, SceneBroadcastTexts texts, MangosFreeIds freeIds, MangosTemplateIds ids, List<string> notes)
{
    private const int MaxTextsOfEvent = 3;

    private readonly record struct Template(uint Entry, long Id, IReadOnlyList<uint> Texts);

    private readonly List<Template> templates = [];
    private readonly List<SniffScriptDraft> drafts = [];

    /// <summary>The templates, which have to be there before the scripts.</summary>
    public IReadOnlyList<SniffScriptDraft> Templates => drafts;

    public SceneBroadcastTexts Texts => texts;

    /// <param name="line">one or several, a random one is said</param>
    /// <param name="target">to whom, when there are many</param>
    /// <returns>null = the database knows none of the texts</returns>
    public async Task<EventAiAction?> Say(SceneStep line, EventAiTarget target)
    {
        var known = Known(line);
        return known.Count switch
        {
            0 => null,
            <= MaxTextsOfEvent => new EventAiAction(EventAiActionType.Text, [.. known.Select(t => (long)t.Id)]),
            _ => new EventAiAction(EventAiActionType.TextOfTemplate, [0, (long)target, await TemplateOf(line.Entry, known)])
        };
    }

    /// <summary>The same for a dbscript.</summary>
    /// <returns>null = the database knows none of the texts</returns>
    public async Task<IReadOnlyList<DbScriptParameter>?> ParametersOf(SceneStep line)
    {
        var known = Known(line);
        return known.Count switch
        {
            0 => null,
            <= DbScriptParameters.MaxTexts => [new(DbScriptParameters.Text, known[0].Id), .. known.Skip(1).Select((text, i) => new DbScriptParameter(DbScriptParameters.RandomText(i + 2), text.Id))],
            _ => [new(DbScriptParameters.RandomTemplate, await TemplateOf(line.Entry, known))]
        };
    }

    private List<IBroadcastText> Known(SceneStep line)
    {
        var known = new List<IBroadcastText>();
        foreach (var said in line.Texts)
            if (texts.Of(said) is not { } text)
                notes.Add($"broadcast_text has no '{said}': add it and then the text to the script");
            else if (!known.Exists(t => t.Id == text.Id))
            {
                known.Add(text);
                NoteOtherChatType(said, line.ChatType, text);
            }
        return known;
    }

    /// <summary>The core says a text in the way of its broadcast text, a script can't change that.</summary>
    private void NoteOtherChatType(string said, int? chatType, IBroadcastText text)
    {
        if (((MangosChatType)text.ChatTypeId).InPackets is { } usual && chatType is { } heard && (CreatureTextType)heard != usual)
            notes.Add($"'{said}' is a {(CreatureTextType)heard} in the sniff, but the broadcast text {text.Id} is a {usual}: change its ChatTypeID");
    }

    private async Task<long> TemplateOf(uint entry, List<IBroadcastText> known)
    {
        uint[] said = [.. known.Select(t => t.Id).Order()];
        if (templates.Find(t => t.Entry == entry && t.Texts.SequenceEqual(said)) is { Id: > 0 } same)
            return same.Id;
        var last = templates.Where(t => t.Entry == entry).Select(t => t.Id).DefaultIfEmpty(MangosFreeIds.FirstOf(entry) + (int)ids - 1).Max();
        var id = await freeIds.FindTemplate(last + 1);
        templates.Add(new Template(entry, id, said));
        var comment = $"{(await database.GetCreatureTemplate(entry))?.Name ?? entry.ToString()} - random say";
        drafts.Add(SniffScriptDraft.Insert(MangosRandomTemplateRow.Table, said.Select(text => new MangosRandomTemplateRow { Id = id, Type = RandomTemplate.Text, Target = text, Comment = comment }).ToList()));
        return id;
    }
}
