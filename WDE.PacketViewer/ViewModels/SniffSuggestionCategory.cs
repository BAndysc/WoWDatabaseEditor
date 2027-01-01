using System;
using System.Collections.Generic;
using System.Linq;
using PropertyChanged.SourceGenerator;
using WDE.Common.Types;
using WDE.MVVM;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Stories;

namespace WDE.PacketViewer.ViewModels;

/// <summary>A kind of suggestions, as the user sees it in the list on the left.</summary>
public partial class SniffSuggestionCategory : ObservableBase
{
    // in the order in which it makes sense to look at them: a path needs a spawn, a script needs both
    private static readonly (string Kind, string Name, string Icon)[] Known =
    {
        ("spawn", "Spawns", "document_creatures"),
        ("double", "Doubled spawns", "document_pool_creature"),
        (RespawnExtractor.CandidateKind, "Respawn times", "icon_timer"),
        ("formation", "Walking together", "document_creature_summon_groups"),
        ("patrol", "Patrol paths", "document_waypoints"),
        ("pathscript", "Scripts of paths", "document_waypoints2"),
        ("wander", "Random movement", "document_dice"),
        ("addon", "Emotes, poses, auras", "document_aura"),
        ("equipment", "Equipment", "document_sword"),
        ("template", "Creature templates", "document_creature_template"),
        (CreatureMoveExtractor.CandidateKind, "Flying and rooted", "document_creature_template"),
        ("model", "Model sizes", "document_creature_model_info"),
        ("vehicle", "Vehicle riders", "document_seat"),
        (BarSpellExtractor.CandidateKind, "Vehicle spells", "document_creature_spell"),
        ("visibility", "Visibility", "document_gpssignal"),
        ("questgiver", "Quest givers", "document_queststarter"),
        ("questtext", "Quest texts", "document_quest"),
        (CreatureTextExtractor.CandidateKind, "Emotes of lines", "chat"),
        (MissingLineExtractor.CandidateKind, "Missing lines", "document_npc_text"),
        ("questspell", "Quest spells", "document_spell_special"),
        (ItemSpellExtractor.CandidateKind, "Quest items", "document_spell_special"),
        (KillCreditExtractor.CandidateKind, "Kills for quests", "document_quest"),
        ("gossip", "Gossip", "document_gossip"),
        ("vendor", "Vendors", "document_dollar"),
        ("loot", "Loot", "document_loot"),
        ("spellclick", "Spell clicks", "document_npc_spellclick_spell"),
        ("spelltarget", "Spell targets", "document_spell_conditions"),
        (SpellPlaceExtractor.CandidateKind, "Spell destinations", "document_spell_target_position"),
        ("phase", "Phase auras", "document_spell_phase"),
        ("areaphase", "Area phases", "document_phasing"),
        ("scene", "Scenes", "document_movie"),
        ("ambient", "Idle scripts", "document_creature_ai"),
        ("combat", "Combat scripts", "document_fight"),
        (ScriptSuggestions.NewScript, "New scripts", "document_creature_ai"),
        (ScriptSuggestions.Correction, "Scripts to improve", "document_fight"),
        (OldQuestExtractor.CandidateKind, "Scripts of old quests", "document_quest"),
        ("coverage", "Without a script", "document_code")
    };

    /// <summary>What is there without any scene: the scripts of a quest don't need it.</summary>
    private static readonly IReadOnlySet<string> OfWorld = new HashSet<string>
        { "spawn", "double", RespawnExtractor.CandidateKind, "formation", "patrol", "wander", "addon", "equipment", "template", CreatureMoveExtractor.CandidateKind, "model", "visibility", "loot", "vendor" };

    /// <summary>A place, a look, loot: it has nothing to do with what is played.</summary>
    internal static bool IsOfWorld(string kind) => OfWorld.Contains(kind);

    /// <summary>The kinds which have a name for people.</summary>
    internal static IEnumerable<string> KnownKinds => Known.Select(k => k.Kind);

    /// <summary>The name for people</summary>
    internal static string NameOf(string kind) => Array.Find(Known, k => k.Kind == kind).Name ?? kind;

    [Notify] private int count;

    public SniffSuggestionCategory(string? kind, string? description)
    {
        Kind = kind;
        Order = kind == null ? -1 : Array.FindIndex(Known, k => k.Kind == kind) is var i and >= 0 ? i : Known.Length;
        (Name, var icon) = kind == null ? ("Everything", "document_star") : Order < Known.Length ? (Known[Order].Name, Known[Order].Icon) : (kind, "document");
        Icon = new ImageUri($"Icons/{icon}.png");
        Description = description;
    }

    /// <summary>Stories about the same kind of thing</summary>
    public SniffSuggestionCategory(StoryKind stories)
    {
        Kind = $"story:{stories}";
        Order = (int)stories;
        (Name, var icon, Description) = stories switch
        {
            StoryKind.Quest => ("Quests", "document_quest", "What happens when the player takes a quest, does it and turns it in, with all suggestions which it needs"),
            StoryKind.Scene => ("Other scenes", "document_movie", "Scenes which do not belong to a quest of the sniff"),
            StoryKind.Creature => ("Creatures", "document_creatures", "What is left of each creature"),
            _ => ("World", "document_gameobjects", "What is left: objects, phases, areas")
        };
        Icon = new ImageUri($"Icons/{icon}.png");
    }

    /// <summary>null = all kinds</summary>
    public string? Kind { get; }
    public string Name { get; }
    public ImageUri Icon { get; }
    public string? Description { get; }
    public int Order { get; }
}
