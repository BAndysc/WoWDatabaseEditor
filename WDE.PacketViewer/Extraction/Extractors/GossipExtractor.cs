using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Utils;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Gossip menus, their texts and options, and which menu a creature opens with. Only adds what is missing: the
/// conditions, scripts and the options which this player could not see stay.</summary>
[AutoRegister]
[SingleInstance]
public class GossipExtractor : ISniffCandidateExtractor
{
    private readonly ICachedDatabaseProvider database;
    private readonly IQueryGenerator<IGossipMenuLine> menuGenerator;
    private readonly IQueryGenerator<IGossipMenuOption> optionGenerator;
    private readonly IQueryGenerator<INpcTextFull> textGenerator;
    private readonly IQueryGenerator<INpcText> textDeleteGenerator;
    private readonly IQueryGenerator<CreatureGossipUpdate> creatureGenerator;
    private readonly IQueryGenerator<GossipOptionLinkUpdate> linkGenerator;
    private readonly ICreatureGossipMenusProvider? creatureMenus;
    private readonly IQueryGenerator<CreatureTemplateUpdate> templateGenerator;
    private readonly IGossipOptionConditionProvider? conditions;

    public GossipExtractor(ICachedDatabaseProvider database,
        IQueryGenerator<IGossipMenuLine> menuGenerator,
        IQueryGenerator<IGossipMenuOption> optionGenerator,
        IQueryGenerator<INpcTextFull> textGenerator,
        IQueryGenerator<INpcText> textDeleteGenerator,
        IQueryGenerator<CreatureGossipUpdate> creatureGenerator,
        IQueryGenerator<GossipOptionLinkUpdate> linkGenerator,
        IQueryGenerator<CreatureTemplateUpdate> templateGenerator,
        IEnumerable<ICreatureGossipMenusProvider> creatureMenus,
        IEnumerable<IGossipOptionConditionProvider> conditions)
    {
        this.conditions = conditions.FirstOrDefault();
        this.templateGenerator = templateGenerator;
        this.database = database;
        this.menuGenerator = menuGenerator;
        this.optionGenerator = optionGenerator;
        this.textGenerator = textGenerator;
        this.textDeleteGenerator = textDeleteGenerator;
        this.creatureGenerator = creatureGenerator;
        this.linkGenerator = linkGenerator;
        this.creatureMenus = creatureMenus.FirstOrDefault();
    }

    public string Kind => "gossip";
    public string Description => "Gossip menus, texts and options which are not in the database, creatures which open with another menu than in the database or miss the npc flag of it, " +
        "and options which only came while a quest was in some state, though the database shows them always";

    /// <summary>Since Mists of Pandaria stable masters heal them.</summary>
    private const string BattlePets = "battle pet";
    private const uint BattlePetsSince = 5;

    public sealed class Menu
    {
        public uint Id { get; init; }
        public List<int> Packets { get; } = new();
        public SortedSet<uint> Entries { get; } = new();
        public SortedSet<uint> Texts { get; } = new();
        public SortedDictionary<uint, GossipWindowOption> Options { get; } = new();
        /// <summary>The menus which options open</summary>
        public Dictionary<uint, uint> Links { get; } = new();
        /// <summary>Options which had another text another time</summary>
        public SortedSet<uint> Changing { get; } = new();
    }

    public static Dictionary<uint, Menu> Find(IEnumerable<IReadOnlyList<GossipWindow>> sniffs)
    {
        var result = new Dictionary<uint, Menu>();
        Menu Get(uint id) => result.TryGetValue(id, out var menu) ? menu : result[id] = new Menu { Id = id };
        foreach (var windows in sniffs)
            foreach (var window in windows)
            {
                // the menu 0 is made by a script, or it only lists quests
                if (window.OpenedBy is { Menu: not 0 } by && window.Menu != 0)
                    Get(by.Menu).Links.TryAdd(by.Option, window.Menu);
                if (window.Menu == 0)
                    continue;
                var menu = Get(window.Menu);
                menu.Packets.Add(window.Packet);
                menu.Entries.Add(window.Entry);
                if (window.Text != 0)
                    menu.Texts.Add(window.Text);
                foreach (var option in window.Options)
                    if (!menu.Options.TryAdd(option.Index, option) && menu.Options[option.Index].Text != option.Text)
                        menu.Changing.Add(option.Index);
            }
        return result;
    }

    /// <summary>The options without one with the same text or the same number. The latter has another text (conflict).</summary>
    public static (List<GossipWindowOption> Missing, List<(GossipWindowOption Sniff, IGossipMenuOption Database)> Conflicts) Compare(
        IEnumerable<GossipWindowOption> sniffed, IReadOnlyList<IGossipMenuOption> known)
    {
        var missing = new List<GossipWindowOption>();
        var conflicts = new List<(GossipWindowOption, IGossipMenuOption)>();
        foreach (var option in sniffed)
        {
            if (known.Any(k => SceneText.Same(k.Text, option.Text)))
                continue;
            if (known.FirstOrDefault(k => k.OptionIndex == option.Index) is { } other)
                conflicts.Add((option, other));
            else
                missing.Add(option);
        }
        return (missing, conflicts);
    }

    // what the icon of the old clients is for; new cores have only the icon
    private static (GossipOption Type, GameDefines.NpcFlags Flag) TypeOf(GossipOptionIcon icon, string text) => icon switch
    {
        GossipOptionIcon.Vendor => (GossipOption.Vendor, GameDefines.NpcFlags.Vendor),
        GossipOptionIcon.Taxi => (GossipOption.TaxiVendor, GameDefines.NpcFlags.FlightMaster),
        GossipOptionIcon.Trainer => (GossipOption.Trainer, GameDefines.NpcFlags.Trainer),
        GossipOptionIcon.Interact1 => (GossipOption.SpiritHealer, GameDefines.NpcFlags.SpiritHealer),
        GossipOptionIcon.Interact2 => (GossipOption.Innkeeper, GameDefines.NpcFlags.Innkeeper),
        GossipOptionIcon.MoneyBag when text.Contains("auction", StringComparison.OrdinalIgnoreCase) => (GossipOption.Auctioneer, GameDefines.NpcFlags.Auctioneer),
        GossipOptionIcon.MoneyBag => (GossipOption.Banker, GameDefines.NpcFlags.Banker),
        GossipOptionIcon.Talk => (GossipOption.Petitioner, GameDefines.NpcFlags.Petitioner),
        GossipOptionIcon.Tabard => (GossipOption.TabardDesigner, GameDefines.NpcFlags.TabardDesigner),
        GossipOptionIcon.Battle => (GossipOption.Battlefield, GameDefines.NpcFlags.BattleMaster),
        _ => (GossipOption.Gossip, GameDefines.NpcFlags.Gossip)
    };

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        var menus = Find(context.Sniffs.Select(s => s.GossipWindows));
        var npcTexts = new Dictionary<uint, IReadOnlyList<NpcTextOption>>();
        foreach (var sniff in context.Sniffs)
            foreach (var (id, texts) in sniff.NpcTexts)
                npcTexts.TryAdd(id, texts);
        foreach (var menu in menus.Values.OrderBy(m => m.Id))
        {
            token.ThrowIfCancellationRequested();
            // only opened by an option: seen in another sniff maybe
            if (menu.Packets.Count > 0 && (context.OnlyEntry is not { } only || menu.Entries.Contains(only)) && menu.Entries.Any(Exists))
            {
                await ExtractMenu(context, menu, npcTexts, result);
                await ExtractConditions(context, menu, result);
            }
        }
        var withMenu = await ExtractCreatures(context, menus, result, token);
        await ExtractFlags(context, withMenu, result);
    }

    /// <summary>Later clients have others: nobody in the database opens their menus.</summary>
    private bool Exists(uint entry) => database.GetCachedCreatureTemplate(entry) != null || database.GetCachedGameObjectTemplate(entry) != null;

    private string NameOf(uint entry) => database.GetCachedCreatureTemplate(entry)?.Name ?? database.GetCachedGameObjectTemplate(entry)?.Name ?? entry.ToString();

    private string NamesOf(Menu menu) => menu.Entries.DistinctBy(NameOf).ToList().First(ShownItems.InTitle, NameOf);

    private async Task ExtractMenu(SniffExtractionContext context, Menu menu, Dictionary<uint, IReadOnlyList<NpcTextOption>> npcTexts, List<SniffCandidate> result)
    {
        var knownTexts = (await database.GetGossipMenuAsync(menu.Id))?.Text.Select(t => t.Id).ToHashSet() ?? new HashSet<uint>();
        var knownOptions = await database.GetGossipMenuOptionsAsync(menu.Id);
        var texts = menu.Texts.Where(t => !knownTexts.Contains(t)).ToList();
        var (options, conflicts) = Compare(menu.Options.Values, knownOptions);
        var notes = new List<string>();
        if (context.CoreMajorVersion is > 0 and < BattlePetsSince && options.RemoveAll(o => o.Text.Contains(BattlePets, StringComparison.OrdinalIgnoreCase)) > 0)
            notes.Add("Left out: the option for battle pets, the core has none");
        var services = context.HasNewerClient ? WithoutService(options, menu.Entries.Aggregate((GameDefines.NpcFlags)0, (all, entry) => all | (database.GetCachedCreatureTemplate(entry)?.NpcFlags ?? 0))) : [];
        if (options.RemoveAll(services.Contains) > 0)
            notes.Add($"Left out: {string.Join(", ", services.Select(o => $"\"{o.Text}\""))}. The creature offers that only in the newer client, in the database it has no npc flag for it and nobody would see the option");
        var links = new List<(uint Option, uint Menu)>();
        foreach (var (index, opened) in menu.Links)
            if (menu.Options.TryGetValue(index, out var option) && knownOptions.FirstOrDefault(k => SceneText.Same(k.Text, option.Text)) is { } known && known.ActionMenuId != opened)
            {
                if (known.ActionMenuId == 0)
                {
                    links.Add((known.OptionIndex, opened));
                    notes.Add($"Option {known.OptionIndex} \"{known.Text}\" opened the menu {opened}, nothing in the database: check that a script doesn't do it");
                }
                else
                    notes.Add($"Option {known.OptionIndex} \"{known.Text}\" opened the menu {opened}, {known.ActionMenuId} in the database");
            }
        var renumbered = context.HasNewerClient ? await FindSameMenu(menu) : null;
        if ((texts.Count == 0 && options.Count == 0 && links.Count == 0 || renumbered is { ShowsAll: true }) && !context.IncludeExisting)
            return;

        var newNpcTexts = new List<uint>();
        foreach (var text in texts)
        {
            if (await database.GetNpcText(text) != null)
                continue;
            if (npcTexts.ContainsKey(text))
                newNpcTexts.Add(text);
            else
                notes.Add($"Neither the database nor the sniff has the npc_text {text}");
        }
        if (knownTexts.Count > 0 && texts.Count > 0)
            notes.Add($"The menu has other texts in the database ({string.Join(", ", knownTexts)}): which one is shown needs conditions");
        foreach (var (sniff, other) in conflicts)
            notes.Add($"Option {sniff.Index} is \"{sniff.Text}\" in the sniff, \"{other.Text}\" in the database: left out");
        foreach (var index in menu.Changing)
            notes.Add($"Option {index} had different texts in the sniff, the first one is taken");

        var conditions = new List<string>();
        foreach (var option in options)
            foreach (var sniff in context.Sniffs)
                foreach (var needed in OptionQuests.Find(sniff.GossipWindows, sniff.Events, menu.Id, option.Index))
                    conditions.Add(DraftQuestion.Of(needed.Describe(option.Text, await database.NamedQuest(needed.Quest))));
        notes.InsertRange(0, conditions.Distinct());

        if (renumbered is { } same)
            notes.Insert(0, $"In the database the creature has the same text in the menu {same.Id}: probably only the number is another one in the newer client");

        var names = NamesOf(menu);
        static string Many(int count, string what) => count == 1 ? $"1 {what}" : $"{count} {what}s";
        var missing = string.Join(" and ", new[] { texts.Count > 0 ? Many(texts.Count, "text") : null, options.Count > 0 ? Many(options.Count, "option") : null,
            links.Count > 0 ? Many(links.Count, "link") + " to another menu" : null }.Where(x => x != null));
        result.Add(new SniffCandidate
        {
            Id = $"gossip:menu:{menu.Id}", Kind = Kind, Entry = menu.Entries.Min, Notes = notes, Packets = menu.Packets.Take(SniffCandidate.MaxPackets).ToList(),
            Confidence = renumbered != null ? ExtractionConfidence.Low : conflicts.Count > 0 || links.Count > 0 || menu.Changing.Count > 0 || conditions.Count > 0 || knownTexts.Count > 0 && texts.Count > 0 ? ExtractionConfidence.Medium : ExtractionConfidence.High,
            Title = missing.Length == 0 ? $"Gossip menu {menu.Id} of {names} is in the database" : $"Gossip menu {menu.Id} of {names}: {missing} not in the database",
            Details = new
            {
                menu = menu.Id, creatures = menu.Entries, texts = menu.Texts, missingTexts = texts, newNpcTexts,
                options = menu.Options.Values.Select(o => new { index = o.Index, icon = ((GossipOptionIcon)o.Npc).ToString(), text = o.Text,
                    opensMenu = menu.Links.TryGetValue(o.Index, out var opened) ? opened : (uint?)null, isMissing = options.Contains(o) }).ToList()
            },
            CreateQuery = missing.Length == 0 ? null : _ => CreateQuery(context, menu, texts, newNpcTexts, options, links, npcTexts, names)
        });
    }

    /// <summary>The options of the database which everybody sees, though the sniff has the same menu without them.</summary>
    private async Task ExtractConditions(SniffExtractionContext context, Menu menu, List<SniffCandidate> result)
    {
        if (conditions == null)
            return;
        IReadOnlyList<IGossipMenuOption>? known = null;
        foreach (var option in menu.Options.Values)
        {
            var needed = context.Sniffs.SelectMany(sniff => OptionQuests.Find(sniff.GossipWindows, sniff.Events, menu.Id, option.Index)).DistinctBy(n => n.Quest).ToList();
            if (needed.Count == 0)
                continue;
            known ??= await database.GetGossipMenuOptionsAsync(menu.Id);
            if (known.FirstOrDefault(k => SceneText.Same(k.Text, option.Text)) is not { } row || await conditions.HasConditions(menu.Id, row.OptionIndex))
                continue;
            var notes = new List<string>();
            foreach (var one in needed)
                notes.Add(one.Describe(option.Text, await database.NamedQuest(one.Quest)));
            // (which of them is it?)
            var only = needed.Count == 1 ? needed[0] : null;
            if (only == null)
                notes = [.. notes.Select(DraftQuestion.Of)];
            var names = NamesOf(menu);
            var added = only == null ? null : await conditions.Add(menu.Id, row.OptionIndex, only.Quest, only.States, $"{names} - Show gossip option if quest {only.Quest} is {only.States}");
            if (added is { NewRow: { } newRow })
                notes.Add($"The query adds the row {newRow} to the conditions. The session of the editor can't keep it: keep the SQL when you need it later");
            result.Add(new SniffCandidate
            {
                Id = $"gossip:condition:{menu.Id}:{row.OptionIndex}", Kind = Kind, Entry = menu.Entries.Min, Quest = only?.Quest, Notes = notes, Packets = [.. needed.SelectMany(n => new[] { n.HiddenAt, n.ShownAt }).Distinct().Take(SniffCandidate.MaxPackets)],
                Confidence = only == null ? ExtractionConfidence.Low : ExtractionConfidence.Medium,
                Title = $"Gossip option \"{option.Text}\" of {names} ({menu.Entries.Min}): everybody sees it in the database, in the sniff it depends on {(only == null ? "a quest" : await database.NamedQuest(only.Quest))}",
                Details = new { menu = menu.Id, option = row.OptionIndex, quests = needed },
                CreateQuery = added is { Query: var query } ? _ => Task.FromResult<IQuery?>(query) : null
            });
        }
    }

    /// <summary>A menu of the database which is probably the one of the sniff: newer clients gave many menus another number.</summary>
    /// <param name="Id">in the database</param>
    /// <param name="ShowsAll">it has all texts and all options</param>
    private readonly record struct SameMenu(uint Id, bool ShowsAll);

    /// <summary>A menu of one of its creatures which shows the same text. null = there is none.</summary>
    private async Task<SameMenu?> FindSameMenu(Menu menu)
    {
        foreach (var entry in menu.Entries)
            if (database.GetCachedCreatureTemplate(entry) is { } template)
                foreach (var other in await GetMenus(template))
                    if (other != menu.Id && await Compare(menu, other) is { } same)
                        return same;
        return null;
    }

    /// <returns>null = they have no text in common</returns>
    private async Task<SameMenu?> Compare(Menu menu, uint other)
    {
        var texts = (await database.GetGossipMenuAsync(other))?.Text.Select(t => t.Id).ToHashSet();
        if (texts == null || !menu.Texts.Overlaps(texts))
            return null;
        var (missing, conflicts) = Compare(menu.Options.Values, await database.GetGossipMenuOptionsAsync(other));
        return new SameMenu(other, menu.Texts.IsSubsetOf(texts) && missing.Count == 0 && conflicts.Count == 0);
    }

    private async Task<bool> IsAnyOf(IEnumerable<uint> known, Menu menu)
    {
        foreach (var id in known)
            if (await Compare(menu, id) is { ShowsAll: true })
                return true;
        return false;
    }

    private async Task<bool> HaveOptions(IEnumerable<uint> menus)
    {
        foreach (var id in menus)
            if ((await database.GetGossipMenuOptionsAsync(id)).Count > 0)
                return true;
        return false;
    }

    private async Task<IQuery?> CreateQuery(SniffExtractionContext context, Menu menu, List<uint> texts, List<uint> newNpcTexts, List<GossipWindowOption> options, List<(uint Option, uint Menu)> links,
        Dictionary<uint, IReadOnlyList<NpcTextOption>> npcTexts, string names)
    {
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        if (newNpcTexts.Count > 0)
        {
            var rows = new List<INpcTextFull>();
            foreach (var text in newNpcTexts)
            {
                // several menus can have the same new text and all of them can be applied together
                transaction.Add(textDeleteGenerator.Delete(new AbstractNpcText { Id = text }));
                rows.Add(await SniffNpcText.Create(text, npcTexts[text], id => GetBroadcastText(context, id)));
            }
            transaction.Add(textGenerator.BulkInsert(rows));
        }
        if (texts.Count > 0)
            transaction.Add(menuGenerator.TryBulkReplace(texts.Select(t => (IGossipMenuLine)new AbstractGossipMenuLine { MenuId = menu.Id, TextId = t, __comment = names }).ToList()));
        if (options.Count > 0)
        {
            var rows = new List<IGossipMenuOption>();
            foreach (var option in options)
            {
                var icon = (GossipOptionIcon)option.Npc;
                var (type, flag) = TypeOf(icon, option.Text);
                rows.Add(new AbstractGossipMenuOption
                {
                    MenuId = menu.Id, OptionIndex = option.Index, GossipOptionId = option.GossipOptionId, Icon = icon, OptionType = type, NpcFlag = (uint)flag,
                    Text = option.Text, BroadcastTextId = await FindBroadcastText(option.Text),
                    ActionMenuId = menu.Links.TryGetValue(option.Index, out var opened) ? (int)opened : 0,
                    BoxCoded = option.Coded ? 1u : 0, BoxMoney = option.Money, BoxText = option.BoxText,
                    BoxBroadcastTextId = option.BoxText == null ? 0 : await FindBroadcastText(option.BoxText)
                });
            }
            transaction.Add(optionGenerator.TryBulkReplace(rows));
        }
        foreach (var (option, opened) in links)
            transaction.Add(linkGenerator.Update(new GossipOptionLinkUpdate { MenuId = menu.Id, OptionIndex = option, ActionMenuId = opened }));
        return transaction.Close();
    }

    private async Task<int> FindBroadcastText(string text) => (int?)(await database.GetBroadcastTextByTextAsync(text))?.Id ?? 0;

    private async Task<IBroadcastText?> GetBroadcastText(SniffExtractionContext context, uint id)
    {
        if (id == 0)
            return null;
        foreach (var sniff in context.Sniffs)
            if (sniff.BroadcastTexts.TryGetValue(id, out var text))
                return text;
        return await database.GetBroadcastTextByIdAsync(id);
    }

    // several are possible only where they have a table
    private async Task<IReadOnlyList<uint>> GetMenus(ICreatureTemplate template) =>
        creatureMenus != null ? await creatureMenus.GetMenus(template.Entry) : template.GossipMenuId == 0 ? Array.Empty<uint>() : new[] { template.GossipMenuId };

    /// <param name="options">of a menu</param>
    /// <param name="flags">of all creatures with the menu</param>
    /// <returns>the ones for what none of the creatures does</returns>
    internal static List<GossipWindowOption> WithoutService(IEnumerable<GossipWindowOption> options, GameDefines.NpcFlags flags) =>
        [.. options.Where(o => TypeOf((GossipOptionIcon)o.Npc, o.Text) is { Type: not GossipOption.Gossip, Flag: var flag } && (flags & flag) == 0)];

    private static bool HasFlag(ICreatureTemplate template) => (template.NpcFlags & GameDefines.NpcFlags.Gossip) != 0;

    private IQuery AddFlag(ICreatureTemplate template) =>
        templateGenerator.Update(new CreatureTemplateUpdate { Entry = template.Entry, AddNpcFlags = (uint)GameDefines.NpcFlags.Gossip, Comment = template.Name });

    /// <returns>the creatures whose menu was seen</returns>
    private async Task<HashSet<uint>> ExtractCreatures(SniffExtractionContext context, IReadOnlyDictionary<uint, Menu> menus, List<SniffCandidate> result, CancellationToken token)
    {
        var withMenu = new HashSet<uint>();
        var opened = context.Sniffs.SelectMany(s => s.GossipWindows).Where(w => w is { IsFirst: true, IsCreature: true, Menu: not 0 }).ToList();
        foreach (var windows in opened.GroupBy(w => (w.Entry, w.Menu)))
        {
            token.ThrowIfCancellationRequested();
            var (entry, menu) = windows.Key;
            if (context.OnlyEntry is { } only && entry != only || database.GetCachedCreatureTemplate(entry) is not { } template)
                continue;
            var known = await GetMenus(template);
            withMenu.Add(entry);
            bool exists = known.Contains(menu);
            bool addFlag = !HasFlag(template);
            if (exists && !addFlag && !context.IncludeExisting)
                continue;
            // (only the number is another one, or the newer game took the options away)
            if (!exists && !addFlag && context.HasNewerClient && !context.IncludeExisting && (await IsAnyOf(known, menus[menu]) || menus[menu].Options.Count == 0 && await HaveOptions(known)))
                continue;
            var notes = new List<string>();
            // the row has place for one, and that one was there as well
            var usual = exists || creatureMenus != null ? null : opened.Find(w => w.Entry == entry && known.Contains(w.Menu));
            if (usual != null)
                notes.Add($"It also opened with the menu {usual.Menu} of the database (packet {usual.Packet}): that one stays, and a script or a condition shows this one, e.g. as long as the player has a quest");
            else if (!exists && known.Count > 0)
                notes.Add($"In the database it opens with {string.Join(", ", known)}. A script can show another menu, e.g. after a quest" + (creatureMenus == null ? "; the SQL replaces it" : ""));
            if (addFlag)
                notes.Add("The creature has no gossip npc flag in the database: without it nobody can talk to it");
            var title = $"{template.Name} ({entry}): opens with the gossip menu {menu}" + (exists ? ", as in the database" : "") + (addFlag ? exists
                ? ", but has no gossip npc flag there" : ", has no gossip npc flag" : "");
            result.Add(new SniffCandidate
            {
                Id = $"gossip:creature:{entry}:{menu}", Kind = Kind, Entry = entry, Notes = notes, Packets = windows.Select(w => w.Packet).Take(SniffCandidate.MaxPackets).ToList(),
                Confidence = known.Count == 0 || exists ? ExtractionConfidence.High : ExtractionConfidence.Low,
                Title = title,
                Details = new { menu, inDatabase = known, addGossipFlag = addFlag },
                CreateQuery = (exists || usual != null) && !addFlag ? null : _ =>
                {
                    var transaction = Queries.BeginTransaction(DataDatabaseType.World);
                    if (!exists && usual == null)
                        transaction.Add(creatureGenerator.Update(new CreatureGossipUpdate { Entry = entry, GossipMenuId = menu, __comment = template.Name }));
                    if (addFlag)
                        transaction.Add(AddFlag(template));
                    return Task.FromResult<IQuery?>(transaction.Close());
                }
            });
        }
        return withMenu;
    }

    /// <summary>Creatures one can talk to, but nobody did: the menu is not known.</summary>
    private async Task ExtractFlags(SniffExtractionContext context, HashSet<uint> withMenu, List<SniffCandidate> result)
    {
        foreach (var units in context.Creatures.Where(c => !c.First.SummonedByPlayer && ((c.First.Look?.NpcFlags ?? 0) & (uint)GameDefines.NpcFlags.Gossip) != 0).GroupBy(c => c.Entry))
        {
            var entry = units.Key;
            if (withMenu.Contains(entry) || database.GetCachedCreatureTemplate(entry) is not { } template || HasFlag(template) || context.PlayerSummons.Of(entry) != null)
                continue;
            var menus = await GetMenus(template);
            var hasMenu = menus.Count > 0;
            result.Add(new SniffCandidate
            {
                Id = $"gossip:flag:{entry}", Kind = Kind, Entry = entry, Packets = units.Select(u => u.First.FirstPacket).Order().Take(SniffCandidate.MaxPackets).ToList(),
                SniffGuids = units.Select(u => u.GuidString).Take(SniffCandidate.MaxGuids).ToList(),
                Confidence = hasMenu ? ExtractionConfidence.High : ExtractionConfidence.Medium,
                Notes = new List<string> { hasMenu ? $"It has the gossip menu {string.Join(", ", menus)} in the database"
                    : "Nobody opened its gossip in the sniff and the database has none: the menu is not known" },
                Title = $"{template.Name} ({entry}): can be talked to, but has no gossip npc flag in the database",
                Details = new { addGossipFlag = true, inDatabase = menus },
                CreateQuery = _ => Task.FromResult<IQuery?>(AddFlag(template))
            });
        }
    }
}
