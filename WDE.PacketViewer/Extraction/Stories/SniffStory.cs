using System.Collections.Generic;

namespace WDE.PacketViewer.Extraction.Stories;

/// <summary>What a story is about, in the order in which they are shown</summary>
public enum StoryKind
{
    Quest,
    /// <summary>A scene which doesn't belong to a quest</summary>
    Scene,
    /// <summary>What is left of a creature</summary>
    Creature,
    /// <summary>What is left: objects, areas...</summary>
    World
}

/// <summary>A suggestion in a story.</summary>
/// <param name="Candidate">the suggestion</param>
/// <param name="Why">it belongs there</param>
public sealed record StoryPart(SniffCandidate Candidate, string Why);

/// <summary>A step of a story, e.g. what comes after the player accepts the quest.</summary>
/// <param name="Title">what the player does</param>
/// <param name="Facts">what was seen in it, also what no suggestion has</param>
/// <param name="Parts">the suggestions</param>
public sealed record StoryChapter(string Title, IReadOnlyList<string> Facts, IReadOnlyList<StoryPart> Parts)
{
    /// <summary>Where it begins, null = it is no moment</summary>
    public PacketOfSniff? At { get; init; }
    /// <summary>What was seen of the first time, null = nobody did anything</summary>
    public SniffSceneRange? Seen { get; init; }
}

/// <param name="Stories">with suggestions</param>
/// <param name="Known">quests where something was seen, but without any suggestion: the database has scripts for it, which can still do something else</param>
public sealed record StoriesOfSniffs(List<SniffStory> Stories, List<SniffStory> Known);

/// <summary>Suggestions which only make sense together, in the order in which the player sees them happen.</summary>
/// <param name="Kind">what it is about</param>
/// <param name="Id">the same in every run</param>
/// <param name="Name">for people</param>
/// <param name="Chapters">never empty</param>
public sealed record SniffStory(StoryKind Kind, string Id, string Name, IReadOnlyList<StoryChapter> Chapters)
{
    /// <summary>null = it is of none</summary>
    public uint? Quest { get; init; }
}

/// <summary>What the stories need to know from the database.</summary>
public interface IStoryDatabase
{
    string Quest(uint quest);
    string Object(uint entry, bool isGameObject);
    string Spell(uint spell);
    string Item(uint item);
    /// <summary>Of a kind of suggestions</summary>
    string Kind(string kind);
    /// <summary>A script of the database says the line already.</summary>
    bool IsScripted(LineOfCreature line);
}
