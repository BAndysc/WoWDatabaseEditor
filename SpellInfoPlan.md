# Spell info page + on-demand client data

Goal: a SpellWork-like spell info page (and the same data for MCP `spell_info`), built on a new on-demand
client data reader instead of SpellWork's / the current loaders' "materialize every row" design, with one
expansion-agnostic code path. The existing per-expansion spell services migrate onto it.

## Design

### 1. On-demand reader (`WoWDatabaseEditor.Common/WDE.ClientData`)
- Files are memory-mapped; nothing is copied per row. A table keeps only compact indexes:
  `int[]` id per record (+ dense or sorted id -> record lookup), relationship ids, pallet/common data on first use.
- Decoders: WDBC (Classic/TBC/WotLK/Cata/MoP .dbc), WDC1 (Legion), WDC3/WDC4/WDC5 (Shadowlands..Retail).
  Fields are decoded on access straight from the mapped bytes (bit-packed, pallet, pallet array, common, signed).
- Columns are resolved by name from WoWDBDefs `.dbd` (version picked by layout hash, or by build for WDBC),
  so a new build is a definition change, not code. `ClientRow` is a struct handle (table + record index).
- Secondary indexes (e.g. SpellEffect by SpellID) are built on first use as two sorted `int[]` arrays.

### 2. Spell model
- Logical spell fields mapped to (table, column) with fallbacks across expansions
  (pre-Cata `Spell.dbc` with `Effect_1..3` vs split SpellEffect/SpellMisc/... tables) - data, not branches.
- Output: sections -> rows (label, raw value, decoded value: enum/flag names via the parameter system,
  spell/item/area references). Rendered by the Avalonia page and returned as JSON by MCP `spell_info`.

### 3. Page
- Document with search + navigation history; clickable spell links; same content as SpellWork's info view
  plus description variable substitution (`$s1`, `$d`, `$o1`, ...), which SpellWork does not do.

### 4. Migration
- One spell service on the new reader replaces Tbc/Wrath/Cata/Mop/Legion/Retail spell services
  (and fixes their known bugs: inverted GetAttributes checks, missing target flags/aura types/durations).

## Phases
1. Reader + `.dbd` binding, verified field-by-field against DBCD on real files of every build
   (2.4.3, 3.3.5, 4.3.4, 5.4.8, 7.3.5, retail); open time + memory measured.
2. Spell model + MCP `spell_info` on it.
3. Spell info page.
4. Description substitution, reverse indexes (triggered by, modified by, items using).
5. Migrate the spell services; measure startup time/memory before vs after.

## Rules (all phases)
- Close to zero allocation: the only big allocations are the per-table indexes (one `int[]` id per record, the
  id lookup, secondary indexes as sorted `int[]` + `int[]`, offsets only for sparse files); everything on the
  read path (row lookup, field decode, strings as UTF-8 spans, index lookups, row enumeration) allocates nothing.
  No per-row objects, no LINQ/iterators/closures/boxing in hot paths; `string` is created only when a caller asks
  for one (`GetString`), search uses `StringContains`/`GetUtf8`.
- `WDE.ClientData.Test/LookupsDoNotAllocate` enforces it; new read APIs get the same check.

## Status
### Phase 1 - DONE (2026-12-18)
- Formats: WDBC, WDB2 (Cata/MoP .db2), WDC1, WDC3/4/5 (encrypted sections, copy table, sparse, relations,
  secondary keys). Values are narrowed to the size the .dbd declares (wider pallet/field storage) and WDC1
  signed bit-packed columns (meta flag 0x1) are sign extended.
- Oracle: `WDE.ClientData.Verifier` (console, not in CI - client files can't be in the repository) compares every
  table with DBCD and reads known spells: `dotnet run --project WoWDatabaseEditor.Common/WDE.ClientData.Verifier --
  <WoWDBDefs definitions> <client folder>[@build] ...`. 0 mismatches on 2.4.3 (185 tables), 3.3.5 (245), 4.3.4 (331),
  5.4.8 (407), 7.3.5 (610), retail WDC5 (1031). Unit tests use synthetic client data (`SyntheticClient`).
- Retail, 9 spell tables (SpellName, Spell, SpellEffect, SpellMisc, ...): open 133 ms, +35 MB managed,
  145 MB working set; DBCD 3848 ms, +998 MB, 1233 MB. SpellEffect-by-SpellID index 32 ms;
  100k spell + effects lookups 64 ms with 304 bytes allocated in total (the JIT's, not per call).
- 3.3.5: open 121 ms, ~0 MB managed vs DBCD 502 ms / +242 MB.
- Tables WoWDBDefs has no exact build for (5.4.8.18414: SpellMisc and others) use the nearest build's
  definition that matches the file's record layout.

### Phase 2 - DONE (2026-12-18)
- `WDE.ClientData/Spells`: `SpellField` (logical fields: column choices tried in order, `Named(...)` for the old
  one-column-per-element style) + `SpellSchema` (finds the spell part tables of the build: Spell foreign key,
  SpellID index or ID = spell id; resolves every field once; effects = SpellEffect rows of the base difficulty or
  Spell.dbc arrays; SpellPower rows). Zero allocation reads (`SpellReadsDoNotAllocate`); both layouts tested on
  synthetic clients (`SpellSchemaTests`), known spells on real clients by the verifier.
- `WDE.DbcStore/Providers/ClientDatabaseProvider` (`IClientDatabaseProvider`): the DBC settings' folder + locale,
  definitions from the editor's WoWDBDefs cache (DBDProvider).
- `Modules/WDE.SpellInfo`: `SpellInfoBuilder` -> `SpellInfoDocument` (sections of decoded lines + effects, links
  to spells/items/creatures/gameobjects/quests/factions), names from the editor parameters; `ISpellInfoService`.
- MCP `spell_info` moved there (out of WDE.Mcp LookupTools), same database part (script names, conditions,
  SmartScripts casting it); client data opened off the main thread.

### Phase 3 - DONE (2026-12-18)
- Page = SpellWork's spell info box: one selectable text block (Inter 13, padding 5, #10000000 background), same
  lines / separators / styles (`SpellTextWriter`, styled runs; bold, blue bold, blue/red, purple), colors per theme.
  Spell names in it are links (hit test on the text layout; hand cursor); search by id / name (UTF-8 contains on the
  mapped names, results by id), back / forward history, Copy as text, Ctrl+A.
- SpellWork's reverse lookups from `SpellSchema.Reverse` (built once: trigger -> spells, family -> spells):
  "Triggered by spell", "Modified by" (family flags vs effect class masks), affected spells per effect (+ with a
  skill, - without), plus skill line, allowed areas (AreaGroupMember / pre-Legion AreaGroup chain), items using the
  spell (ItemEffect + ItemXItemEffect / ParentItemID).
- Open: Tools > Spell info, `ISpellInfoPageService.Open(spellId)`, MCP `spell_info_open`.
- MCP `spell_info` keeps the structured document (`SpellInfoBuilder`); both share `SpellNames`.

### Phase 4 - DONE (2026-12-19)
- `WDE.ClientData/Spells/SpellDescriptionRenderer`: $s/$m/$M/$w/$o/$t/$a/$A/$b/$e/$q/$x/$d/$r/$R/$n/$u/$h/$i/$v/$z
  (+ other spells: $12345s1), $/N; and $*N;, ${expr}.N (+ - * / ( ), max/min/floor/ceil/abs/round/cond/gt/...),
  $<variables> (SpellDescriptionVariables, chains like genesis1..5), $@spelldesc/spelltooltip/auradesc/spellname,
  $l/$g forms, UI markup stripped. Conditions $?..[..][..]: in text every branch, marked (‹if has aura X (name)› ..
  ‹else› .. ‹end›); inside values the base branch. Run time values stay symbolic: [x% of Spell Power],
  [scales with level, xN] (Cata/MoP SpellScaling, retail Coefficient). Span parsing straight into the output
  builder: rendering into a reused builder allocates nothing; descriptions pinned on a synthetic client
  (`SpellDescriptionRendererTests`).
- Page: the substituted text in purple under SpellWork's raw description / tooltip / trigger spell lines.
  MCP `spell_info`: `descriptionText`, `auraDescriptionText`.
- Reverse indexes (triggered by, modified by, affected spells, items) were done in Phase 3.

### Page UI changes (2026-12-19, user requests)
- Several spell info tabs: Tools > Spell info = new tab; `ISpellInfoPageService.Open(id)` reuses the tab showing
  the spell, `OpenNew`; Ctrl/Cmd+click or middle click on a spell name = new tab. Tab title "Name (id)".
- No left list: toolbar search box with a results popup (id, name, rank; Up/Down/PageUp/PageDown, Enter opens,
  Ctrl/Cmd+Enter new tab, Esc closes; click / middle click); the text has the full width.

### Next: Phase 5 - one spell service on the reader replacing the six per-expansion ones.
