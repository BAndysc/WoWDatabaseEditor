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
    private sealed class Library(SmartScriptSceneReader reader, ScriptDrafts drafts, IDbcSpellService? spells, SpellHits hits, ActorPlaces? seen, uint mainEntry, IReadOnlyList<SceneStep> steps)
    {
        /// <summary>A scene can be longer in the script than in the sniff.</summary>
        private const int MarginMs = 30_000;

        public IEnumerable<(uint Entry, long TimeMs)> Deaths => seen?.Deaths ?? [];

        /// <summary>Of the sniff.</summary>
        public IReadOnlyList<SceneStep> Steps => steps;

        /// <summary>The sniff can tell nothing about it.</summary>
        public bool IsAfterScene(TimeRange time) => steps.Count > 0 && time.Min > steps[^1].Time + MarginMs;

        /// <returns>null = it has another entry than the creature with the script, or it can be any spawn</returns>
        public bool? IsByAnother(SmartActor actor) => actor.Entry == mainEntry && (actor.IsAnother || actor.Spawn == null) ? actor.IsAnother : null;

        /// <summary>The ones which it hit in the sniff, when the script doesn't name them.</summary>
        public IEnumerable<SmartActor> HitBy(uint caster, uint spell) => hits.By(caster, spell).Select(entry => new SmartActor(entry));

        /// <summary>A script and where it is from.</summary>
        public readonly record struct LoadedScript(IReadOnlyList<SmartEvent> Events, ScriptOrigin Origin);

        /// <summary>The script which an actor runs, and whose it is: a negative one is the guid of its spawn.</summary>
        public readonly record struct ScriptOfActor(IReadOnlyList<SmartEvent> Events, long EntryOrGuid);

        public int CastTimeOf(uint spell) => spells.CastTimeOf(spell);

        public IEnumerable<uint> SummonedBy(uint spell) => spells?.SummonedBy(spell).Distinct() ?? [];

        private readonly Dictionary<SmartScriptReference, LoadedScript> scripts = new();
        private readonly Dictionary<uint, ILookup<long, SmartLine>> lines = new();

        public async Task<LoadedScript> EventsOf(SmartScriptReference script)
        {
            if (scripts.TryGetValue(script, out var known))
                return known;
            if (drafts.Of<SmartScriptDraft>(ScriptTools.SmartScriptUpdate).FirstOrDefault(d => d.EntryOrGuid == script.EntryOrGuid && d.ScriptType == script.ScriptType) is { } draft)
                return scripts[script] = new LoadedScript(draft.Script.Events, ScriptOrigin.Draft);
            var current = await reader.tools.TryReadExisting<SmartScriptContent>(drafts, ScriptTools.SmartScriptGet, script);
            return scripts[script] = new LoadedScript(current?.Events ?? [], current?.FromOpenDocument == true ? ScriptOrigin.OpenDocument : ScriptOrigin.Database);
        }

        /// <param name="events">of the script of a creature</param>
        public async Task<Dictionary<int, DeadEventReason>> DeadEventsOf(IReadOnlyList<SmartEvent> events) =>
            SmartScriptReader.DeadEventsOf(events, await SmartScriptReader.ActionsOfLists(events,
                async list => (await EventsOf(new SmartScriptReference(list, SmartScriptType.TimedActionList))).Events))
                .ToDictionary(e => e.Index, e => e.Reason);

        public long AnyPoint => reader.dialect.AnyPoint;
        public JumpSpeed? SpeedOfJump(SmartAction jump) => reader.dialect.SpeedOfJump(jump.Params);
        public float SpeedOf(SmartAction setSpeed) => reader.dialect.SpeedOf(setSpeed.Params);
        public RelativeMove? ReadRelativeMove(SmartAction action) => reader.dialect.ReadRelativeMove(action);
        public bool? RunsOnPath(SmartAction start) => reader.dialect.RunsOnPath(start.Params);

        /// <summary>A spawn can have its own script instead of the one of its entry.</summary>
        public async Task<ScriptOfActor> EventsOf(SmartActor actor)
        {
            if (actor.Spawn is { } guid && (await EventsOf(new SmartScriptReference(-(long)guid, SmartScriptType.Creature))).Events is { Count: > 0 } own)
                return new ScriptOfActor(own, -(long)guid);
            return new ScriptOfActor((await EventsOf(new SmartScriptReference(actor.Entry, SmartScriptType.Creature))).Events, actor.Entry);
        }

        public async Task<IReadOnlyList<SmartPathPoint>> PathOf(uint path) =>
            reader.dialect.PathOf(drafts, path) is { Count: > 0 } drafted ? drafted : await reader.dialect.PathOf(reader.database, path);
        public async Task<IReadOnlyList<SmartPathPoint>> MovementPathOf(uint path) =>
            reader.dialect.MovementPathOf(drafts, path) is { Count: > 0 } drafted ? drafted : await reader.dialect.MovementPathOf(reader.database, path);
        /// <summary>Where it stands before it goes: at its spawn, or where the sniff shows it.</summary>
        public Task<ScenePosition?> StartOf(uint entry, ScenePosition firstPoint) => PathTravel.StartOf(reader.database, seen, entry, firstPoint);

        public int? LifeOf(uint entry) => seen?.LifeOf(entry);
        public Task<ICreatureTemplate?> TemplateOf(uint entry) => reader.database.GetCreatureTemplate(entry);

        public async Task<IReadOnlyList<SmartLine>> LinesOf(uint entry, long group)
        {
            if (!lines.TryGetValue(entry, out var groups))
                groups = lines[entry] = await SmartTexts.LinesOf(reader.database, entry, drafts);
            return groups[group].ToList();
        }
    }
}
