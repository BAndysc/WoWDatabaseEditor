using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Stories;

namespace WDE.PacketViewer.ViewModels;

/// <summary>All suggestions of a quest, a scene or a creature.</summary>
public sealed class SniffStoryRow : SniffSuggestionParent
{
    private readonly SniffStory story;

    /// <param name="category">of stories</param>
    /// <param name="story">it is about</param>
    /// <param name="shown">the suggestions which the filters let through</param>
    /// <param name="hasEmptyChapters">true = also what happens without any suggestion</param>
    public SniffStoryRow(SniffSuggestionCategory category, SniffStory story, IReadOnlyDictionary<SniffCandidate, SniffSuggestionViewModel> shown, bool hasEmptyChapters)
        : base(category, [.. story.Chapters.SelectMany(c => c.Parts).Select(p => shown.GetValueOrDefault(p.Candidate)).OfType<SniffSuggestionViewModel>()])
    {
        this.story = story;
        var children = new List<SniffSuggestionRow>();
        // what is left of a creature happens at no moment: one chapter needs no title
        var isPlain = story.Kind is StoryKind.Creature or StoryKind.World or StoryKind.Scene;
        foreach (var (at, chapter) in story.Chapters.Index())
        {
            var parts = chapter.Parts.Where(p => shown.ContainsKey(p.Candidate)).OrderBy(p => shown[p.Candidate].Category.Order).ToList();
            if (parts.Count == 0 && !hasEmptyChapters)
                continue;
            var row = isPlain ? null : new SniffChapterRow(this, $"{story.Id}:{at}", chapter, [.. parts.Select(p => shown[p.Candidate])]);
            if (row != null)
                children.Add(row);
            foreach (var part in parts)
            {
                var item = shown[part.Candidate];
                item.SetStory((SniffSuggestionParent?)row ?? this, part.Why);
                children.Add(item);
            }
        }
        Children = children;
        // a quest of which only its texts are missing happens at no moment either
        var happens = !isPlain && story.Chapters.Any(c => c.At != null);
        Detail = happens ? string.Join(" → ", story.Chapters.Where(c => c.At != null).Select(c => c.Title)) : string.Join(", ", Items.Select(i => i.Category.Name).Distinct());
    }

    public override string Key => story.Id;
    public override string Name => story.Name;
    public override string Detail { get; }
    public override IReadOnlyList<SniffSuggestionRow> Children { get; }
    public override bool IsGroup => true;
    public override PacketOfSniff? At => story.Chapters.Select(c => c.At).FirstOrDefault(at => at != null);
    public override IReadOnlyList<string> Summary => [.. story.Chapters.Where(c => c.At != null && c.Facts.Count > 0).Select(c => $"{c.Title}\n{string.Join("\n", c.Facts.Select(f => $"• {f}"))}")];
    /// <summary>The moments of it</summary>
    public IEnumerable<PacketOfSniff> Moments => story.Chapters.Select(c => c.At).OfType<PacketOfSniff>();
}

/// <summary>A step of a story: the title above its suggestions.</summary>
public sealed class SniffChapterRow : SniffSuggestionParent
{
    private readonly StoryChapter chapter;

    public SniffChapterRow(SniffStoryRow story, string key, StoryChapter chapter, IReadOnlyList<SniffSuggestionViewModel> items) : base(story.Category, items)
    {
        this.chapter = chapter;
        Key = key;
        Parent = story;
        Detail = string.Join(". ", chapter.Facts);
    }

    public override string Key { get; }
    public override string Name => chapter.Title;
    public override string Detail { get; }
    public override IReadOnlyList<SniffSuggestionRow> Children => [];
    public override bool IsChild => true;
    public override bool IsTitle => true;
    public override PacketOfSniff? At => chapter.At;
    public override IReadOnlyList<string> Summary => chapter.Facts;
}
