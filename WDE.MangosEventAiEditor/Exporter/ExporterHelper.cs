using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.Common.Solution;
using WDE.EventAiEditor.Editor.UserControls;
using WDE.EventAiEditor.Models;
using WDE.SqlQueryGenerator;

namespace WDE.MangosEventAiEditor.Exporter
{
    public class ExporterHelper
    {
        private readonly EventAiScript script;
        private readonly IDatabaseProvider databaseProvider;
        private readonly IEventAiSolutionItem item;
        private readonly IEventAiExporter scriptExporter;
        private readonly ICurrentCoreVersion currentCoreVersion;
        private readonly ISolutionItemNameRegistry nameProvider;
        private readonly IMySqlExecutor? mySqlExecutor;

        private DatabaseTable EventAiTableName => DatabaseTable.WorldTable("creature_ai_scripts");
        
        public ExporterHelper(EventAiScript script, 
            IDatabaseProvider databaseProvider,
            IEventAiSolutionItem item,
            IEventAiExporter scriptExporter,
            ICurrentCoreVersion currentCoreVersion,
            ISolutionItemNameRegistry nameProvider,
            IMySqlExecutor? mySqlExecutor = null)
        {
            this.mySqlExecutor = mySqlExecutor;
            this.script = script;
            this.databaseProvider = databaseProvider;
            this.item = item;
            this.scriptExporter = scriptExporter;
            this.currentCoreVersion = currentCoreVersion;
            this.nameProvider = nameProvider;
        }

        public async Task<IEventAiLine[]> GetLines()
        {
            var lines = scriptExporter.ToDatabaseCompatibleEventAi(script);
            await AssignIds(lines);
            return lines;
        }

        public async Task<IQuery> GetSql()
        {
            var query = Queries.BeginTransaction(DataDatabaseType.World);
            query.Comment(nameProvider.GetName(item));
            var serializedScript = scriptExporter.ToDatabaseCompatibleEventAi(script);
            await AssignIds(serializedScript);
            BuildDelete(query, item.EntryOrGuid, serializedScript);
            await BuildUpdate(query);
            BuildInsert(query, serializedScript);
            return query.Close();
        }
        
        // Rows were numbered |entryOrGuid| * 100 + n. A per-spawn script got the ids of the creature with the same
        // number (spawn 3336 -> creature 3336's ids: duplicate key, and on cmangos - no transactions - the DELETE had
        // already removed the spawn's rows), and a creature whose block also holds spawn rows (creature 4062:
        // 406201, 406206, spawns in between) collided with them. The database numbers rows in the block of the
        // creature entry: keep the ids the script has, then free ids of that block, then above the table's maximum
        // (a normally numbered script gets exactly the ids it had before).
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<uint, (int creature, DateTime when)> RecentlyAssigned = new();

        private async Task AssignIds(IEventAiLine[] lines)
        {
            if (lines.Length == 0 || mySqlExecutor == null)
                return;
            try
            {
                var candidates = new List<uint>();
                bool IsFree(uint id) => !RecentlyAssigned.TryGetValue(id, out var owner) ||
                                        owner.creature == item.EntryOrGuid || DateTime.UtcNow - owner.when > TimeSpan.FromMinutes(5);
                var own = await mySqlExecutor.ExecuteSelectSql(
                    $"SELECT `id` FROM `creature_ai_scripts` WHERE `creature_id` = {item.EntryOrGuid} ORDER BY `id`");
                for (int i = 0; i < own.Rows; ++i)
                    candidates.Add(Convert.ToUInt32(own.Value(i, 0)));

                var entry = item.EntryOrGuid > 0
                    ? (uint)item.EntryOrGuid
                    : (await databaseProvider.GetCreatureByGuidAsync(0, (uint)-item.EntryOrGuid))?.Entry;
                if (entry is > 0 && candidates.Count < lines.Length)
                {
                    uint first = entry.Value * 100 + 1, last = entry.Value * 100 + 99;
                    var used = new HashSet<uint>();
                    var block = await mySqlExecutor.ExecuteSelectSql(
                        $"SELECT `id` FROM `creature_ai_scripts` WHERE `id` BETWEEN {first} AND {last}");
                    for (int i = 0; i < block.Rows; ++i)
                        used.Add(Convert.ToUInt32(block.Value(i, 0)));
                    for (uint id = first; id <= last && candidates.Count < lines.Length; ++id)
                        if (!used.Contains(id) && IsFree(id))
                            candidates.Add(id);
                }

                if (candidates.Count < lines.Length)
                {
                    var max = await mySqlExecutor.ExecuteSelectSql("SELECT IFNULL(MAX(`id`), 0) FROM `creature_ai_scripts`");
                    if (max.Rows == 0) // not connected (the executor answers an empty result): keep the default numbering
                        return;
                    uint next = Convert.ToUInt32(max.Value(0, 0)) + 1;
                    while (candidates.Count < lines.Length)
                    {
                        if (IsFree(next))
                            candidates.Add(next);
                        next++;
                    }
                }

                var ids = candidates.Take(lines.Length).OrderBy(x => x).ToList();
                for (int i = 0; i < lines.Length; ++i)
                    if (lines[i] is AbstractEventAiLine line)
                        line.Id = ids[i];
                // two scripts exported together (a session, several documents) read the same free ids before either
                // is saved: remember what this one took for a while
                foreach (var id in ids)
                    RecentlyAssigned[id] = (item.EntryOrGuid, DateTime.UtcNow);
            }
            catch (IMySqlExecutor.CannotConnectToDatabaseException)
            {
                // no database: the numbering can't be checked, keep the default one
            }
        }

        private void BuildInsert(IMultiQuery query, IEventAiLine[] serializedScript)
        {
            if (serializedScript.Length == 0)
                return;

            var lines = serializedScript.Select(s => GenerateSingleEventAi(query, s));

            query.Table(EventAiTableName).BulkInsert(lines);
        }

        private object GenerateSingleEventAi(IMultiQuery query, IEventAiLine line)
        {
            return new
            {
                id = line.Id,	
                creature_id = line.CreatureIdOrGuid,
                event_type = line.EventType,
                event_inverse_phase_mask = line.EventInversePhaseMask,
                event_chance = line.EventChance,
                event_flags = line.EventFlags,
                event_param1 = line.EventParam1,
                event_param2 = line.EventParam2,
                event_param3 = line.EventParam3,
                event_param4 = line.EventParam4,
                event_param5 = line.EventParam5,
                event_param6 = line.EventParam6,
                action1_type = line.Action1Type,
                action1_param1 = line.Action1Param1,
                action1_param2 = line.Action1Param2,
                action1_param3 = line.Action1Param3,
                action2_type = line.Action2Type,
                action2_param1 = line.Action2Param1,
                action2_param2 = line.Action2Param2,
                action2_param3 = line.Action2Param3,
                action3_type = line.Action3Type,
                action3_param1 = line.Action3Param1,
                action3_param2 = line.Action3Param2,
                action3_param3 = line.Action3Param3,
                comment = line.Comment,
            };
        }

        private async Task BuildUpdate(IMultiQuery query)
        {
            uint? entry;
            if (script.EntryOrGuid >= 0)
                entry = (uint)script.EntryOrGuid;
            else
                entry = (await databaseProvider.GetCreatureByGuidAsync(0, (uint)-script.EntryOrGuid))?.Entry;

            if (entry.HasValue)
            {
                query
                    .Table(DatabaseTable.WorldTable("creature_template"))
                    .Where(t => t.Column<int>("Entry") == (int)entry.Value)
                    .Set("AIName", "EventAI")
                    .Set("ScriptName", "")
                    .Update();
            }
            else
                query.Comment("[WARNING] cannot set creature AI to EventAI, because guid not found in `creature` table!");
        }

        private void BuildDelete(IMultiQuery query, int entryOrGuid, IEventAiLine[] serializedLines)
        {
            query.Table(EventAiTableName).Where(r => r.Column<int>("creature_id") == entryOrGuid).Delete();
        }
    }
}