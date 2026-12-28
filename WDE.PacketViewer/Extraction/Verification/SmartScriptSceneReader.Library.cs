using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Verification;

public partial class SmartScriptSceneReader
{
    /// <summary>The scripts and the texts, of the drafts before the ones of the editor.</summary>
    private sealed class Library(SmartScriptSceneReader reader, ScriptDrafts drafts, IDbcSpellService? spells, SpellHits hits, uint mainEntry)
    {
        /// <returns>null = it has another entry than the creature with the script, or it can be any spawn</returns>
        public bool? IsByAnother(SmartActor actor) => actor.Entry == mainEntry && (actor.IsAnother || actor.Spawn == null) ? actor.IsAnother : null;

        /// <summary>The ones which it hit in the sniff, when the script doesn't name them.</summary>
        public IEnumerable<SmartActor> HitBy(uint caster, uint spell) => hits.By(caster, spell).Select(entry => new SmartActor(entry));

        public int CastTimeOf(uint spell) => spells.CastTimeOf(spell);

        public IEnumerable<uint> SummonedBy(uint spell) => spells?.SummonedBy(spell).Distinct() ?? [];

        private readonly Dictionary<SmartScriptReference, (IReadOnlyList<SmartEvent> events, ScriptOrigin origin)> scripts = new();
        private readonly Dictionary<uint, ILookup<long, string>> texts = new();

        public async Task<(IReadOnlyList<SmartEvent> events, ScriptOrigin origin)> EventsOf(SmartScriptReference script)
        {
            if (scripts.TryGetValue(script, out var known))
                return known;
            if (drafts.Of<SmartScriptDraft>(ScriptTools.SmartScriptUpdate).FirstOrDefault(d => d.EntryOrGuid == script.EntryOrGuid && d.ScriptType == script.ScriptType) is { } draft)
                return scripts[script] = (draft.Script.Events, ScriptOrigin.Draft);
            var current = await reader.tools.TryRead<SmartScriptContent>(ScriptTools.SmartScriptGet, script);
            return scripts[script] = (current?.Events ?? [], current?.FromOpenDocument == true ? ScriptOrigin.OpenDocument : ScriptOrigin.Database);
        }

        /// <param name="events">of the script of a creature</param>
        public async Task<Dictionary<int, DeadEventReason>> DeadEventsOf(IReadOnlyList<SmartEvent> events) =>
            SmartScriptReader.DeadEventsOf(events, await SmartScriptReader.ActionsOfLists(events,
                async list => (await EventsOf(new SmartScriptReference(list, SmartScriptType.TimedActionList))).events))
                .ToDictionary(e => e.Index, e => e.Reason);

        public JumpSpeed? SpeedOfJump(SmartAction jump) => reader.dialect.SpeedOfJump(jump.Params);
        public bool? RunsOnPath(SmartAction start) => reader.dialect.RunsOnPath(start.Params);

        /// <summary>A spawn can have its own script instead of the one of its entry.</summary>
        public async Task<(IReadOnlyList<SmartEvent> events, long entryOrGuid)> EventsOf(SmartActor actor)
        {
            if (actor.Spawn is { } guid && (await EventsOf(new SmartScriptReference(-(long)guid, SmartScriptType.Creature))).events is { Count: > 0 } own)
                return (own, -(long)guid);
            return ((await EventsOf(new SmartScriptReference(actor.Entry, SmartScriptType.Creature))).events, actor.Entry);
        }

        public async Task<IReadOnlyList<SmartPathPoint>> PathOf(uint path) =>
            reader.dialect.PathOf(drafts, path) is { Count: > 0 } drafted ? drafted : await reader.dialect.PathOf(reader.database, path);
        public async Task<IReadOnlyList<SmartPathPoint>> MovementPathOf(uint path) =>
            reader.dialect.MovementPathOf(drafts, path) is { Count: > 0 } drafted ? drafted : await reader.dialect.MovementPathOf(reader.database, path);
        public Task<ScenePosition?> SpawnOf(uint entry, ScenePosition firstPoint) => PathTravel.SpawnOf(reader.database, entry, firstPoint);
        public Task<ICreatureTemplate?> TemplateOf(uint entry) => reader.database.GetCreatureTemplate(entry);

        public async Task<IReadOnlyList<string>> TextsOf(uint entry, long group)
        {
            if (!texts.TryGetValue(entry, out var groups))
                groups = texts[entry] = await SmartTexts.Of(reader.database, entry, drafts);
            return groups[group].ToList();
        }
    }
}
