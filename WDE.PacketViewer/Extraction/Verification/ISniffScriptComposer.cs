using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>Drafts which have the events of the scripts that exist already.</summary>
/// <param name="Drafts">all of them</param>
/// <param name="Kept">of the creatures which had events</param>
public readonly record struct ExtendedDrafts(IReadOnlyList<SniffScriptDraft> Drafts, IReadOnlyList<KeptEvents> Kept);

/// <summary>Puts scripts together for the update tool of the core. The events are not read into the typed models: they
/// can have things which the models don't know, and nothing of the script of the user can be lost.</summary>
[NonUniqueProvider]
public interface ISniffScriptComposer
{
    /// <summary>One draft per script instead of several which would replace each other.</summary>
    IReadOnlyList<SniffScriptDraft> Join(IReadOnlyList<SniffScriptDraft> drafts);

    /// <summary>The update tools replace whole scripts: the events which the creatures have already come before the ones of the drafts.</summary>
    Task<ExtendedDrafts> KeepExisting(IReadOnlyList<SniffScriptDraft> drafts);

    /// <summary>The script of the creature with the planned events of the draft. Other drafts (texts) are kept.</summary>
    Task<IReadOnlyList<SniffScriptDraft>> Merge(long entryOrGuid, IReadOnlyList<SniffScriptDraft> joined, MergePlan plan);
}

/// <summary>What a creature does itself in a script, without the time.</summary>
/// <param name="Kind">of the step</param>
/// <param name="Id">the text or the creature of the credit, 0 = the kind tells enough</param>
public readonly record struct SceneDeed(SceneStepKind Kind, long Id = 0);

/// <summary>So many events of the script of a creature were put before a draft.</summary>
/// <param name="EntryOrGuid">the creature</param>
/// <param name="Count">of the events</param>
/// <param name="Replaced">the others: they only do what the draft does as well, when the same happens</param>
public readonly record struct KeptEvents(long EntryOrGuid, int Count, int Replaced = 0);
