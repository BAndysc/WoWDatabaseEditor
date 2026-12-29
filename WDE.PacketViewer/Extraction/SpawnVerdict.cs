using System;
using System.Collections.Generic;
using WDE.PacketViewer.Extraction.Movement;

namespace WDE.PacketViewer.Extraction;

/// <summary>How likely something which was seen is a spawn, and why. It is one until something speaks against it.</summary>
internal sealed class SpawnVerdict
{
    public ExtractionConfidence Confidence { get; private set; } = ExtractionConfidence.High;
    /// <summary>For the reader.</summary>
    public List<string> Notes { get; } = [];
    /// <summary>One more reason would change nothing.</summary>
    public bool IsDoubtful => Confidence == ExtractionConfidence.Low;

    /// <summary>A new spawn at the place would be wrong: it is only told.</summary>
    public bool IsOnlyTold { get; private set; }

    /// <summary>It is probably a spawn of the database, or of another suggestion: a new one would double it.</summary>
    public void IsKnown(string reason) => OnlyTell(reason);

    /// <summary>Its home is somewhere else, and nothing tells where.</summary>
    public void HasNoHome(string reason) => OnlyTell($"{reason}. Nothing is written for it, a spawn would stand on a random point of its way");

    private void OnlyTell(string reason)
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
