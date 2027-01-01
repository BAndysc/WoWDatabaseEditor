using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>An event in one line, for readers who pay for every character.</summary>
public static class SniffEventLine
{
    /// <summary>Enough for most sniffs.</summary>
    private const int FewestDigits = 6;
    private const double MsPerSecond = 1000;
    private const int MaxTargets = 5;

    /// <summary>What the columns mean.</summary>
    public const string Legend = "packet, seconds since the start of the sniff, type, name, entry#last digits of the guid (the guid arguments take this), then only what is known";

    /// <summary>One line per event. The guids are as short as the objects of the whole sniff can still be told apart.</summary>
    /// <param name="events">with their names</param>
    /// <param name="entries">of all creatures and objects of the sniff, by the guid</param>
    public static IReadOnlyList<string> Of(IReadOnlyList<SniffEventDto> events, IReadOnlyDictionary<string, uint> entries)
    {
        var guids = new ShortGuids(events.SelectMany(e => (e.Event.Targets ?? []).Append(e.Event.Guid).Append(e.Event.Target)).OfType<string>().Concat(entries.Keys).ToHashSet(), entries);
        return [.. events.Select(e => Of(e, guids))];
    }

    /// <summary>The entry and the last digits, e.g. 27741#3D397F.</summary>
    private sealed class ShortGuids
    {
        private readonly IReadOnlyDictionary<string, uint> entries;
        private readonly int digits = FewestDigits;

        public ShortGuids(IReadOnlySet<string> guids, IReadOnlyDictionary<string, uint> entries)
        {
            this.entries = entries;
            while (guids.Any(guid => guid.Length > digits) && guids.Select(Of).Distinct().Count() < guids.Count)
                ++digits;
        }

        public string Of(string guid) => $"{(entries.TryGetValue(guid, out var entry) && entry != 0 ? entry : "")}{SniffQueryHelpers.EntrySeparator}{(guid.Length > digits ? guid[^digits..] : guid)}";
    }

    private static string Of(SniffEventDto dto, ShortGuids guids)
    {
        var e = dto.Event;
        var line = new StringBuilder();
        line.Append(CultureInfo.InvariantCulture, $"{e.Packet} {e.TimeMs / MsPerSecond:0.000} {e.Type.ToName()}");
        if (dto.Name != null)
            line.Append(' ').Append(dto.Name);
        if (e.Guid != null)
            line.Append(' ').Append(guids.Of(e.Guid));
        if (e.Spell is { } spell)
            line.Append(CultureInfo.InvariantCulture, $" spell {spell}").Append(dto.SpellName is { } name ? $" ({name})" : "");
        Add(line, "in this difficulty it is", e.SpellOfDifficulty);
        if (e.Target != null)
            line.Append(" -> ").Append(e.Target == e.Guid ? "itself" : (dto.TargetName is { } target ? target + " " : "") + guids.Of(e.Target));
        if (e.Targets is { Count: > 0 } targets && !(targets.Count == 1 && targets[0] == e.Target))
            line.Append(" hits ").AppendJoin(' ', targets.Take(MaxTargets).Select(t => t == e.Guid ? "itself" : guids.Of(t))).Append(targets.Count > MaxTargets ? $" +{targets.Count - MaxTargets}" : "");
        Add(line, "cast time", e.CastTimeMs, "ms");
        Add(line, "health", e.HealthPct, "%");
        Add(line, "health of the target", e.TargetHealthPct, "%");
        Flag(line, "triggered", e.Triggered);
        Add(line, "triggered by", e.TriggeredBy);
        Flag(line, "in combat", e.InCombat);
        Flag(line, "by the player", e.ByPlayer);
        Flag(line, "while controlled", e.WhileControlled);
        Flag(line, "hits nobody", e.HitNobody);
        if ((e.Text ?? e.UnclearText) is { } text)
            line.Append(e.Text == null ? " unclear '" : " '").Append(text).Append('\'');
        Add(line, "chat type", e.ChatType);
        Add(line, "emote", e.Emote);
        Add(line, "sound", e.Sound);
        Add(line, "quest", e.Quest);
        if (dto.QuestName != null)
            line.Append(" (").Append(dto.QuestName).Append(')');
        AddAll(line, "quests", e.Quests);
        Add(line, "id", e.Id);
        Add(line, "text id", e.TextId);
        Add(line, "option", e.OptionId);
        AddAll(line, "options", e.Options);
        Flag(line, "closes the window", e.ClosesWindow);
        Add(line, "count", e.Count);
        Add(line, "of", e.Required);
        Add(line, "from", e.OldValue);
        Add(line, "value", e.Value);
        AddAll(line, "phases", e.Phases);
        AddAll(line, "added", e.PhasesAdded);
        AddAll(line, "removed", e.PhasesRemoved);
        if (e.Channels is { } channel)
            line.Append(CultureInfo.InvariantCulture, $" channels {channel.Spell}").Append(channel.Target is > 0 ? $" on {channel.Target}" : "");
        if (e.Equipment is { } items)
            line.Append(" holds ").Append(items);
        AddPlace(line, "from", e.From);
        AddPlace(line, "at", e.Position);
        Add(line, "facing", e.Orientation);
        if (e.Points is { Count: > 0 } points)
            line.Append(CultureInfo.InvariantCulture, $" over {points.Count} points");
        AddAll(line, "waits", e.Waits);
        Add(line, "for", e.DurationMs, "ms");
        // (the next order of the server always comes some milliseconds late)
        if (e.PausesMs >= SceneBuilder.SameMomentMs)
            Add(line, "with pauses of", e.PausesMs, "ms");
        if (e.Transport is { } transport)
            line.Append(", in the coordinates of its transport ").Append(guids.Of(transport));
        Flag(line, "smooth", e.Smooth);
        Flag(line, "falls", e.Falls);
        return line.ToString();
    }

    private static void Flag(StringBuilder line, string name, bool? value)
    {
        if (value == true)
            line.Append(", ").Append(name);
    }

    private static void Add<T>(StringBuilder line, string name, T? value, string unit = "") where T : struct, IFormattable
    {
        if (value is { } known)
            line.Append(", ").Append(name).Append(' ').Append(known.ToString(known is float or double ? "0.##" : null, CultureInfo.InvariantCulture)).Append(unit);
    }

    private static void AddAll<T>(StringBuilder line, string name, IReadOnlyCollection<T>? values)
    {
        if (values is { Count: > 0 })
            line.Append(", ").Append(name).Append(' ').AppendJoin(" | ", values);
    }

    private static void AddPlace(StringBuilder line, string name, float[]? place)
    {
        if (place != null)
            line.Append(' ').Append(name).Append(" [").AppendJoin(' ', place.Select(p => p.ToString("0.#", CultureInfo.InvariantCulture))).Append(']');
    }
}
