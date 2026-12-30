using System.Collections.Generic;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Base;

/// <summary>What a creature does while it says a line of the database.</summary>
/// <param name="Entry">of the creature</param>
/// <param name="Group">of the line</param>
/// <param name="Id">of the line in the group</param>
/// <param name="Emote">null = it stays</param>
/// <param name="Sound">null = it stays</param>
/// <param name="Text">the line, for the reader of the query</param>
public readonly record struct CreatureTextChange(uint Entry, uint Group, uint Id, uint? Emote, uint? Sound, string? Text);

[NonUniqueProvider]
public interface ICreatureTextChangeProvider
{
    /// <summary>The core takes the voice of the broadcast text when it has one.</summary>
    bool PlaysVoiceOfBroadcastText { get; }
    IQuery Change(IReadOnlyList<CreatureTextChange> lines);
}
