using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>Drafts which have the events of the scripts that exist already.</summary>
/// <param name="Drafts">all of them</param>
/// <param name="Kept">of the creatures which had events</param>
/// <param name="Replaced">the events which are not in the drafts, because those do the same</param>
public readonly record struct ExtendedDrafts(IReadOnlyList<SniffScriptDraft> Drafts, IReadOnlyList<KeptEvents> Kept, IReadOnlyList<ReplacedEvent> Replaced);

/// <param name="EntryOrGuid">the creature</param>
/// <param name="Event">its place in the script now</param>
public readonly record struct ReplacedEvent(long EntryOrGuid, int Event);

/// <param name="Entry">of the creature</param>
/// <param name="HasScript">the creature has a script already, which the draft replaces</param>
/// <param name="IgnoresTables">as if these tables had nothing of the creature</param>
/// <param name="Changed">the events of the script which are new or corrected, null = all of them. Without one there is no reason to take anything out</param>
public readonly record struct NativeRequest(uint Entry, bool HasScript, bool IgnoresTables = false, IReadOnlySet<int>? Changed = null)
{
    /// <summary>The spells which hit creatures in the sniff, null = nobody knows of any.</summary>
    public IReadOnlySet<uint>? SpellsOnCreatures { get; init; }
}

/// <param name="Drafts">all of them</param>
/// <param name="Places">where the events of the script are now, by their index before. null = where they were</param>
/// <param name="Notes">what was moved</param>
public readonly record struct NativeDrafts(IReadOnlyList<SniffScriptDraft> Drafts, IReadOnlyList<ScriptPlace>? Places, IReadOnlyList<string> Notes)
{
    public static NativeDrafts Same(IReadOnlyList<SniffScriptDraft> drafts) => new(drafts, null, []);
    public ScriptPlace PlaceOf(int index) => Places?[index] ?? new ScriptPlace(ScriptPart.Event, index);
}

/// <summary>Puts scripts together for the update tool of the core. The events are not read into the typed models: they
/// can have things which the models don't know, and nothing of the script of the user can be lost.</summary>
[NonUniqueProvider]
public interface ISniffScriptComposer
{
    /// <summary>One draft per script instead of several which would replace each other.</summary>
    IReadOnlyList<SniffScriptDraft> Join(IReadOnlyList<SniffScriptDraft> drafts);

    /// <summary>The update tools replace whole scripts: the events which the creatures have already come before the ones of the drafts.</summary>
    Task<ExtendedDrafts> KeepExisting(IReadOnlyList<SniffScriptDraft> drafts);

    /// <summary>What the server can do on its own is taken out of the script, into the tables which are meant for it.</summary>
    /// <param name="request">for which creature</param>
    /// <param name="drafts">with its script</param>
    Task<NativeDrafts> UseNative(NativeRequest request, IReadOnlyList<SniffScriptDraft> drafts);

    /// <summary>The script of the creature with the planned events of the draft. Other drafts (texts) are kept.</summary>
    Task<IReadOnlyList<SniffScriptDraft>> Merge(long entryOrGuid, IReadOnlyList<SniffScriptDraft> joined, MergePlan plan);

    /// <summary>An existing list with the waits of the sniff, nothing else in it changes.</summary>
    /// <returns>null = no wait can be corrected</returns>
    Task<CorrectedList?> WithWaits(SeenList list);
}

/// <param name="Script">the name of the list</param>
/// <param name="Draft">all of the list</param>
/// <param name="Waits">what is another one in the draft</param>
/// <param name="Pauses">of the path, which became too short for the list</param>
public sealed record CorrectedList(string Script, SniffScriptDraft Draft, IReadOnlyList<CorrectedWait> Waits, IReadOnlyList<CorrectedWait> Pauses);

/// <summary>What a creature does itself in a script, without the time.</summary>
/// <param name="Kind">of the step</param>
/// <param name="Id">the text or the creature of the credit, 0 = the kind tells enough</param>
public readonly record struct SceneDeed(SceneStepKind Kind, long Id = 0);

/// <summary>So many events of the script of a creature were put before a draft.</summary>
/// <param name="EntryOrGuid">the creature</param>
/// <param name="Count">of the events, 0 = it has none, or all of them were replaced</param>
/// <param name="Replaced">the others: they only do what the draft does as well, when the same happens</param>
public readonly record struct KeptEvents(long EntryOrGuid, int Count, int Replaced = 0)
{
    /// <summary>The place of the first kept one which runs in the same moment as an event of the draft, null = none does.</summary>
    public int? InSameMoment { get; init; }
}
