using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>What the creatures of some sniffs did, to check scripts with it.</summary>
public sealed class CreatureChecker
{
    private readonly IReadOnlyDictionary<uint, CombatRecord> fights;
    private readonly IReadOnlyDictionary<uint, AmbientRecord> ambient;
    private readonly ISniffScriptReader reader;
    private readonly ScriptsOfOthers others;
    private readonly IDatabaseProvider database;
    private readonly IDbcSpellService spells;
    private readonly EmoteNames emotes;
    private readonly ServerScripts serverScripts;
    private readonly bool hasNewerClient;
    /// <summary>By the ones of the other difficulties.</summary>
    private readonly IReadOnlyDictionary<uint, uint> normalSpells;

    private CreatureChecker(IReadOnlyDictionary<uint, CombatRecord> fights, IReadOnlyDictionary<uint, AmbientRecord> ambient, ISniffScriptReader reader,
        IDatabaseProvider database, IDbcSpellService spells, EmoteNames emotes, IReadOnlyDictionary<uint, uint> normalSpells, ScriptsOfOthers others, ServerScripts serverScripts, bool hasNewerClient)
    {
        this.serverScripts = serverScripts;
        this.hasNewerClient = hasNewerClient;
        this.others = others;
        this.normalSpells = normalSpells;
        this.fights = fights;
        this.ambient = ambient;
        this.reader = reader;
        this.database = database;
        this.spells = spells;
        this.emotes = emotes;
    }

    public static Task<CreatureChecker> Create(IReadOnlyList<SniffEventCollector> sniffs, uint? onlyEntry, ICachedDatabaseProvider database,
        IDbcSpellService spells, EmoteNames emotes, ISniffScriptReader reader, ISniffScriptUsageProvider? scriptUsage, ICurrentCoreVersion core, CancellationToken token) =>
        Task.Run(async () =>
        {
            var fights = new CombatObserver(database, spells).Observe(sniffs, onlyEntry, token).ToDictionary(r => r.Entry);
            var ambient = new AmbientObserver(spells).Observe(sniffs, onlyEntry);
            var ofArrivals = ArrivalDeeds.FindSpells(sniffs, onlyEntry);
            foreach (var record in ambient)
                record.SpellsOfArrivals = ofArrivals.GetValueOrDefault(record.Entry) ?? record.SpellsOfArrivals;
            await CoreSpellScripts.TakeOut(ambient, database);
            foreach (var record in fights.Values)
                record.LostEffects = await EffectsOfScripts.Find(record, async spell => (await database.GetSpellScriptNames((int)spell)).Count > 0, spells);
            return new CreatureChecker(fights, ambient.ToDictionary(r => r.Entry), reader, database, spells, emotes,
                SpellsOfDifficulties.NormalOf([.. spells.SpellDifficulties, .. await database.GetSpellDifficultiesAsync()]),
                await ScriptsOfOthers.Load(scriptUsage, ambient, fights.Values.SelectMany(r => r.Said.Keys)), new ServerScripts(sniffs, database),
                sniffs.Any(s => new SniffAge(s.ClientMajorVersion, (uint)core.Current.Version.Major).IsNewer));
        }, token);

    /// <summary>The ones which fought, spoke or died.</summary>
    public IEnumerable<uint> Entries => fights.Keys.Order();

    public bool WasSeen(uint entry) => ambient.ContainsKey(entry);

    public async Task<ScriptedCreature> Read(uint entry, uint? spawnGuid, ScriptDrafts drafts)
    {
        var script = await reader.ReadCreature(ScriptIdOf(entry, spawnGuid), entry, drafts);
        // the auras which it has always are cast when it appears
        script.Auras.UnionWith((await database.GetCreatureTemplateAddon(entry)).AuraSpells());
        // (a draft has the note already, and it is not in the database)
        if (script.Origin != ScriptOrigin.Draft && serverScripts.NoteOf(entry, !script.IsEmpty) is { } note)
            script.Notes.Add(note);
        AddOthers(entry, script);
        if (fights.TryGetValue(entry, out var seen))
            script.UseNormalSpells(normalSpells, seen.Spells);
        return script;
    }

    /// <summary>What other scripts make the creature do, of what was seen.</summary>
    private void AddOthers(uint entry, ScriptedCreature script)
    {
        var outside = ambient.GetValueOrDefault(entry);
        foreach (var text in (fights.GetValueOrDefault(entry)?.Said.Keys ?? Enumerable.Empty<string>()).Concat(outside?.Texts ?? []))
            if (others.LineOf(entry, text) is { } speaker)
                script.LinesOfOthers[text] = speaker;
        foreach (var spell in outside?.Spells ?? [])
            if (others.CastOf(outside!, spell) is { } caster)
                script.CastsOfOthers[spell] = caster;
    }

    /// <summary>Without the events for the other difficulties of dungeons: the sniffs tell nothing about them.</summary>
    public ScriptedCreature OfSeenDifficulties(uint entry, ScriptedCreature script) => script.In(fights.GetValueOrDefault(entry)?.Modes);

    public CreatureVerification Verify(uint entry, ScriptedCreature script) =>
        CreatureVerifier.Verify(script, fights.GetValueOrDefault(entry) ?? new CombatRecord { Entry = entry }, ambient.GetValueOrDefault(entry), spells, emotes, hasNewerClient);

    /// <summary>The scripts of spawns have negative ids.</summary>
    public static long ScriptIdOf(uint entry, uint? spawnGuid) => spawnGuid is { } guid ? -(long)guid : entry;
}
