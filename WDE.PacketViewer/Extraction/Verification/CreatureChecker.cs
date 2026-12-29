using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>What the creatures of some sniffs did, to check scripts with it.</summary>
public sealed class CreatureChecker
{
    private readonly IReadOnlyDictionary<uint, CombatRecord> fights;
    private readonly IReadOnlyDictionary<uint, AmbientRecord> ambient;
    private readonly ISniffScriptReader reader;
    private readonly IDatabaseProvider database;
    private readonly IDbcSpellService spells;
    private readonly EmoteNames emotes;
    /// <summary>By the ones of the other difficulties.</summary>
    private readonly IReadOnlyDictionary<uint, uint> normalSpells;

    private CreatureChecker(IReadOnlyDictionary<uint, CombatRecord> fights, IReadOnlyDictionary<uint, AmbientRecord> ambient, ISniffScriptReader reader,
        IDatabaseProvider database, IDbcSpellService spells, EmoteNames emotes, IReadOnlyDictionary<uint, uint> normalSpells)
    {
        this.normalSpells = normalSpells;
        this.fights = fights;
        this.ambient = ambient;
        this.reader = reader;
        this.database = database;
        this.spells = spells;
        this.emotes = emotes;
    }

    public static Task<CreatureChecker> Create(IReadOnlyList<SniffEventCollector> sniffs, uint? onlyEntry, ICachedDatabaseProvider database,
        IDbcSpellService spells, EmoteNames emotes, ISniffScriptReader reader, CancellationToken token) =>
        Task.Run(async () =>
        {
            var fights = new CombatObserver(database, spells).Observe(sniffs, onlyEntry, token).ToDictionary(r => r.Entry);
            var ambient = new AmbientObserver(spells).Observe(sniffs, onlyEntry);
            await CoreSpellScripts.TakeOut(ambient, database);
            return new CreatureChecker(fights, ambient.ToDictionary(r => r.Entry), reader, database, spells, emotes,
                SpellsOfDifficulties.NormalOf([.. spells.SpellDifficulties, .. await database.GetSpellDifficultiesAsync()]));
        }, token);

    /// <summary>The ones which fought, spoke or died.</summary>
    public IEnumerable<uint> Entries => fights.Keys.Order();

    public bool WasSeen(uint entry) => ambient.ContainsKey(entry);

    /// <summary>What the creatures say in fights.</summary>
    public IReadOnlyCollection<string> LinesOf(IEnumerable<uint> entries) =>
        entries.Select(e => fights.GetValueOrDefault(e)).OfType<CombatRecord>().SelectMany(r => r.Said.Keys).ToHashSet();

    public async Task<ScriptedCreature> Read(uint entry, uint? spawnGuid, ScriptDrafts drafts)
    {
        var script = await reader.ReadCreature(ScriptIdOf(entry, spawnGuid), entry, drafts);
        // the auras which it has always are cast when it appears
        script.Auras.UnionWith((await database.GetCreatureTemplateAddon(entry)).AuraSpells());
        if (ServerScript.NoteOf(await database.GetCreatureTemplate(entry), !script.IsEmpty) is { } note)
            script.Notes.Add(note);
        if (fights.TryGetValue(entry, out var seen))
            script.UseNormalSpells(normalSpells, seen.Spells);
        return script;
    }

    /// <summary>Without the events for the other difficulties of dungeons: the sniffs tell nothing about them.</summary>
    public ScriptedCreature OfSeenDifficulties(uint entry, ScriptedCreature script) => script.In(fights.GetValueOrDefault(entry)?.Modes);

    public CreatureVerification Verify(uint entry, ScriptedCreature script) =>
        CreatureVerifier.Verify(script, fights.GetValueOrDefault(entry) ?? new CombatRecord { Entry = entry }, ambient.GetValueOrDefault(entry), spells, emotes);

    /// <summary>The scripts of spawns have negative ids.</summary>
    public static long ScriptIdOf(uint entry, uint? spawnGuid) => spawnGuid is { } guid ? -(long)guid : entry;
}
