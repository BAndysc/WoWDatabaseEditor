using System;
using WDE.Common.Services;
using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>An event of a SmartScript, null = each of them.</summary>
public sealed record SmartSceneReference(long EntryOrGuid, SmartScriptType ScriptType, int? Event = null);

/// <summary>Which scripts to read. Neither = the ones of the drafts, or the ones which can be the scene.</summary>
public sealed record SceneScripts(DbScriptReference? DbScript, SmartSceneReference? SmartScript, ScriptDrafts Drafts);

/// <summary>The scene of the sniff.</summary>
/// <param name="MainEntry">who the script belongs to</param>
/// <param name="Entries">all actors</param>
/// <param name="Texts">what they say</param>
public sealed record SceneContent(uint MainEntry, IReadOnlyCollection<uint> Entries, IReadOnlyCollection<string> Texts)
{
    /// <summary>They tell which creatures a cast summons, null = not known.</summary>
    public IDbcSpellService? Spells { get; init; }
    /// <summary>For the spells which choose their targets on their own.</summary>
    public SpellHits Hits { get; init; } = SpellHits.None;
    /// <summary>Where the actors are in the sniff, null = not known.</summary>
    public ActorPlaces? Places { get; init; }
    /// <summary>What the actors do in the sniff: only that tells how long some of their ways take.</summary>
    public IReadOnlyList<SceneStep> Steps { get; init; } = [];
    /// <summary>What the players of the sniff send.</summary>
    public PlayerEvents Events { get; init; } = PlayerEvents.None;
    /// <summary>Who summoned the main creature, null = nobody, a player, or not known.</summary>
    public uint? SummonerEntry { get; init; }
    /// <summary>The other creatures which spells summoned in the moment in which the main one came: nothing in its script brings them, but their own events run.</summary>
    public IReadOnlyCollection<uint> SummonedTogether { get; init; } = [];
    /// <summary>When a script starts, from the start of the scene: its steps tell it.</summary>
    public Func<ScriptedScene, long> StartOf { get; init; } = static _ => 0;
    /// <summary>The main creature was never seen in a fight.</summary>
    public bool NeverFights { get; init; }
}

/// <summary>Reads the scripts of the core as scenes: with the scripts which they start, and the times of all steps.</summary>
[NonUniqueProvider]
public interface ISniffSceneReader
{
    Task<IReadOnlyList<ScriptedScene>> Read(SceneScripts scripts, SceneContent content);
}
