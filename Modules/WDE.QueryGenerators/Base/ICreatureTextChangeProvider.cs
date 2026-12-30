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

/// <summary>A line of the database whose words are wrong.</summary>
/// <param name="Entry">of the creature</param>
/// <param name="Group">of the line</param>
/// <param name="Id">of the line in the group</param>
/// <param name="Text">the right words</param>
/// <param name="BroadcastText">their id</param>
/// <param name="Wrong">what is there now, for the reader of the query</param>
public readonly record struct CreatureTextCorrection(uint Entry, uint Group, uint Id, string Text, uint BroadcastText, string? Wrong);

[NonUniqueProvider]
public interface ICreatureTextChangeProvider
{
    /// <summary>The core takes the voice of the broadcast text when it has one.</summary>
    bool PlaysVoiceOfBroadcastText { get; }
    IQuery Change(IReadOnlyList<CreatureTextChange> lines);
    IQuery Correct(IReadOnlyList<CreatureTextCorrection> lines);
}
