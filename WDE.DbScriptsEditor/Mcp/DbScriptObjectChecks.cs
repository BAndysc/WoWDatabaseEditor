using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.DbScriptsEditor.Models;
using WDE.SqlInterpreter.Changes;

namespace WDE.DbScriptsEditor.Mcp;

/// <summary>Creatures, objects, quests and records of the client which a script uses and which don't exist: the server skips these rows at load.</summary>
/// <param name="database">of the world</param>
/// <param name="added">rows which SQL will add, null = none</param>
internal sealed class DbScriptObjectChecks(IDatabaseProvider database, SqlChanges? added)
{
    private const string Creature = "CreatureParameter", Quest = "QuestParameter", Emote = "EmoteParameter";

    /// <summary>Of files of the client: their names are known only when the client is.</summary>
    private static readonly HashSet<string> ClientTypes = [Emote, "SoundParameter", "SpellParameter", "FactionTemplateParameter", "MovieParameter", "TaxiPathParameter", "MailTemplateParameter", "MapParameter"];

    public async Task<IReadOnlyList<string>> ProblemsOf(EditableDbScriptStep step)
    {
        List<string> problems = [];
        if (step.Command is not { } command)
            return problems;
        var line = step.ToLine();
        var buddy = DbScriptFlagsCodec.Decode(line.DataFlags, line.BuddyEntry, line.SearchRadius, step.BuddyCapability).Buddy;
        if (buddy is { Mode: BuddyFindMode.NearestByEntry or BuddyFindMode.Pet or BuddyFindMode.ByPool, Entry: > 0 } && !await (buddy.IsGameObject ? GameObjectExists(buddy.Entry) : CreatureExists(buddy.Entry)))
            problems.Add(Missing("Buddy", buddy.IsGameObject ? "gameobject" : "creature", buddy.Entry));
        foreach (var parameter in command.Resolve(line).parameters.Where(p => !DbScriptDestinations.IsFloat(p.Destination)))
        {
            var column = step.GetLongColumn(parameter.Destination);
            if (column.Value == 0)
                continue;
            if (parameter.Type == Creature && !await CreatureExists(column.Value))
                problems.Add(Missing(parameter.Name, "creature", column.Value));
            else if (parameter.Type == Quest && !await QuestExists(column.Value))
                problems.Add(Missing(parameter.Name, "quest", column.Value));
            // (a random emote which is missing is only ignored)
            else if (ClientTypes.Contains(parameter.Type) && (parameter.Type != Emote || parameter.Destination == DbScriptDestination.DataLong) &&
                     column.Parameter is { HasItems: true, AllowUnknownItems: false, Items: { Count: > 0 } known } && !known.ContainsKey(column.Value))
                problems.Add(Missing(parameter.Name, "client record", column.Value));
        }
        return problems;
    }

    private static string Missing(string name, string what, long id) => $"{name}: the {what} {id} does not exist; the server skips this row at load.";

    private bool IsAdded(string table, long entry) => added?.RowsOf(table).Any(row => row.Number("entry") == entry) == true;

    private async Task<bool> CreatureExists(long entry) => IsAdded("creature_template", entry) || IsId(entry) && await database.GetCreatureTemplate((uint)entry) != null;

    private async Task<bool> GameObjectExists(long entry) => IsAdded("gameobject_template", entry) || IsId(entry) && await database.GetGameObjectTemplate((uint)entry) != null;

    private async Task<bool> QuestExists(long entry) => IsAdded("quest_template", entry) || IsId(entry) && await database.GetQuestTemplate((uint)entry) != null;

    private static bool IsId(long entry) => entry is > 0 and <= uint.MaxValue;
}
