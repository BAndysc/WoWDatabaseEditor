using System;
using System.Collections.Generic;
using WDE.PacketViewer.Extraction.Movement;

namespace WDE.PacketViewer.Extraction;

/// <summary>How sure a suggestion is, e.g. that something which was seen is a spawn, and why. It is right until something speaks against it.</summary>
internal sealed class SuggestionVerdict
{
    public ExtractionConfidence Confidence { get; private set; } = ExtractionConfidence.High;
    /// <summary>For the reader.</summary>
    public List<string> Notes { get; } = [];
    /// <summary>One more reason would change nothing.</summary>
    public bool IsDoubtful => Confidence == ExtractionConfidence.Low;

    /// <summary>Writing it would be wrong, e.g. a new spawn at the place: it is only told.</summary>
    public bool IsOnlyTold { get; private set; }

    /// <summary>Why it is no new spawn, null = it can be one, or the reason is a special one.</summary>
    public NoNewSpawn? NoNewSpawn { get; private set; }

    /// <summary>It is probably a spawn of the database, or of another suggestion: a new one would double it.</summary>
    public void IsKnown(string reason) => OnlyTell(reason);

    /// <summary>It is no new spawn, like many others are not.</summary>
    public void IsKnown(NoNewSpawn why, string reason)
    {
        // (a special reason tells more)
        NoNewSpawn ??= IsOnlyTold ? null : why;
        OnlyTell(reason);
    }

    /// <summary>Its home is somewhere else, and nothing tells where.</summary>
    public void HasNoHome(NoNewSpawn why, string reason)
    {
        NoNewSpawn ??= IsOnlyTold ? null : why;
        HasNoHome(reason);
    }

    /// <summary>Its home is somewhere else, and nothing tells where.</summary>
    public void HasNoHome(string reason) => OnlyTell($"{reason}. Nothing is written for it, a spawn would stand on a random point of its way");

    public void OnlyTell(string reason)
    {
        IsOnlyTold = true;
        AtMost(ExtractionConfidence.Low, reason);
    }

    public void AtMost(ExtractionConfidence confidence) => Confidence = (ExtractionConfidence)Math.Min((int)Confidence, (int)confidence);

    public void AtMost(ExtractionConfidence confidence, string reason)
    {
        AtMost(confidence);
        Notes.Add(reason);
    }

    /// <summary>One step less than before.</summary>
    public void Lower(string reason) => AtMost(Confidence == ExtractionConfidence.High ? ExtractionConfidence.Medium : ExtractionConfidence.Low, reason);
}
