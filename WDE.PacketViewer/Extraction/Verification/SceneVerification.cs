using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json.Serialization;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Extraction.Verification;

public sealed record SceneStepCheck
{
    [Description("Where it is in the script, from 0: rows[row] of a dbscript, or events[row].actions[action] of a SmartScript")]
    public required ScriptRow Place { get; init; }
    public required string What { get; init; }
    public required VerificationResult Result { get; init; }
    public string? Why { get; init; }
    [Description("When the script does it, in ms from its start")]
    public required TimeRange At { get; init; }
    [Description("When it was seen, in ms from the start of the scene in the sniff")]
    public long? SeenAt { get; init; }
    public int? Packet { get; init; }
    [JsonIgnore]
    public StepTiming Timing { get; init; }
    /// <summary>The script does it twice: the other step, and the packet where it happened once.</summary>
    [JsonIgnore]
    public RepeatedStep? Repeats { get; init; }
}

public readonly record struct RepeatedStep(ScriptRow By, SceneStepKind Kind, int Packet);

public sealed record MissingSceneStep
{
    public required string What { get; init; }
    [Description("In ms from the start of the scene in the sniff")]
    public required long SeenAt { get; init; }
    public int? Packet { get; init; }
    [Description("It happened so many times, this is the first one: rather one event which repeats, or an aura")]
    public int? Times { get; init; }
    [Description("Another script which does it: the scene is made of several scripts. Or the same script, when its timer runs again and again, or when another creature of the entry runs it, too")]
    public ScriptRow? DoneBy { get; init; }
    [JsonIgnore]
    public SceneStepKind? Kind { get; init; }
}

public sealed record SceneVerification
{
    public required string Script { get; init; }
    public required ScriptOrigin Origin { get; init; }
    [Description("How much of the script and the scene is the same, in percent. 0 = also when nothing starts the script. Omitted = nothing could be compared")]
    public int? Score => NeverStarts != null ? 0 : Amounts.Percent(Confirmed, Compared);
    [Description("Steps of the script which the sniff can't tell (CantTell): the score says nothing about them, check them on your own. Omitted = none")]
    public int? NotCompared
    {
        get => field ?? (Steps.Count(s => s.Result == VerificationResult.CantTell) is > 0 and var count ? count : null);
        init;
    }
    [JsonIgnore]
    public int Compared { get; init; }
    private const int EnoughCompared = 3, HalfScore = 50;
    /// <summary>Less than the half of a draft is what the sniff shows: it was put together wrongly.</summary>
    [JsonIgnore]
    public bool IsMostlyWrong => NeverStarts != null || Compared >= EnoughCompared && Score < HalfScore;
    [JsonIgnore]
    public int Confirmed { get; init; }
    [Description("When the script starts, in ms from the first step of the scene. Negative = before it, e.g. the script begins with a pause")]
    public required long StartsAt { get; init; }
    [Description("Whether the event which starts the script happened, the score counts it like a step. Omitted = it is nothing which a sniff shows, e.g. a relay or a signal of another script")]
    public TriggerCheck? Trigger { get; init; }
    public required IReadOnlyList<SceneStepCheck> Steps { get; init; }
    [Description("What happened in the sniff and the script does not do")]
    public required IReadOnlyList<MissingSceneStep> Missing { get; init; }
    public required IReadOnlyCollection<string> Notes { get; init; }

    public SceneVerification With(TriggerCheck trigger) => this with
    {
        Trigger = trigger, Compared = Compared + (trigger.Result == VerificationResult.CantTell ? 0 : 1), Confirmed = Confirmed + (trigger.Result == VerificationResult.Confirmed ? 1 : 0)
    };

    /// <summary>Without what is right.</summary>
    public SceneVerification OnlyProblems() => this with { NotCompared = NotCompared, Steps = [.. Steps.Where(s => s.Result is VerificationResult.Differs or VerificationResult.NotSeen
        || s is { Result: VerificationResult.Confirmed, Why: not null })] };

    /// <summary>What is wrong, what nobody knows, and what is right with a reservation.</summary>
    public SceneVerification OnlyDoubts() => this with { Steps = [.. Steps.Where(s => s.Result != VerificationResult.Confirmed || s.Why != null)] };

    /// <summary>The guid of the actor who has the script, null = the main one.</summary>
    [JsonIgnore]
    public string? Leader { get; init; }
    [JsonIgnore]
    public ScriptedTrigger? StartedBy { get; init; }
    /// <summary>The script which starts this one, null = not known</summary>
    [JsonIgnore]
    public string? StartedByScript { get; init; }
    /// <summary>How exact <see cref="StartsAt"/> is.</summary>
    [JsonIgnore]
    public int StartSlackMs { get; init; }
    [JsonIgnore]
    public ScriptedStart? StartEvent { get; init; }
    [JsonIgnore]
    public string? NeverStarts { get; init; }
    /// <summary>The entries which this script or the other ones summon.</summary>
    [JsonIgnore]
    public IReadOnlyCollection<uint> Summoned { get; init; } = [];
    /// <summary>How many steps of the script are in the scene.</summary>
    [JsonIgnore]
    public int Matched => Steps.Count(s => s.SeenAt.HasValue);
    /// <summary>A line tells for sure which scene it is, an emote can be the same by chance.</summary>
    [JsonIgnore]
    public bool SaysLine { get; init; }
}
