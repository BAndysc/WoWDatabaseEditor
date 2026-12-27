using System.Runtime.CompilerServices;

namespace WDE.ClientData.Spells;

/// <summary>
/// Where a client build keeps spell data, worked out once from the tables it has - no per-expansion code:
/// <list type="bullet">
/// <item>every table holding a part of a spell (Spell, SpellName, SpellMisc, SpellCooldowns, ...) is found by name;
/// its row of a spell is the row the Spell table points to (Cata/MoP <c>*ID</c> foreign keys), the rows whose
/// SpellID is the spell (Legion+), or the row whose ID is the spell (Spell, SpellName, Cata SpellPower);</item>
/// <item>every <see cref="SpellField"/> is resolved to the first table + column of the build that has it;</item>
/// <item>effects are SpellEffect rows (Cata+) or the Effect*[3] arrays of Spell.dbc (up to WotLK).</item>
/// </list>
/// Reads go straight to the mapped files and allocate nothing.
/// </summary>
public sealed class SpellSchema
{
    private static readonly string[] PartTables =
    {
        "Spell", "SpellName", "SpellMisc", "SpellCategories", "SpellClassOptions", "SpellCooldowns", "SpellLevels",
        "SpellAuraOptions", "SpellAuraRestrictions", "SpellCastingRequirements", "SpellEquippedItems", "SpellInterrupts",
        "SpellReagents", "SpellTotems", "SpellShapeshift", "SpellTargetRestrictions", "SpellScaling", "SpellPower"
    };

    private enum Lookup : byte { ById, ByForeignKey, BySpellId }

    private sealed class Part
    {
        public required ClientTable Table;
        public Lookup Lookup;
        public ClientColumn ForeignKey;   // Spell column pointing at this table
        public ClientIndex? BySpell;      // index of the SpellID column
        public ClientColumn Difficulty;   // DifficultyID, if any
    }

    internal readonly struct Resolved
    {
        public readonly int Part;          // -1: unresolved; EffectPart: the effect source
        public readonly ClientColumn Column;
        public readonly int Element;
        public Resolved(int part, ClientColumn column, int element)
        {
            Part = part;
            Column = column;
            Element = element;
        }
        public bool IsValid => Part != Unresolved;
    }

    private const int Unresolved = -1;
    private const int EffectPart = -2;

    private readonly Part[] parts;
    private readonly int spellPart = -1;
    private readonly Resolved[][] fields;

    // effects: SpellEffect rows, or Spell's arrays
    private readonly ClientTable? effectTable;
    private readonly ClientIndex? effectsBySpell;
    private readonly ClientColumn effectIndexColumn;
    private readonly ClientColumn effectDifficulty;
    private readonly ClientColumn effectTypeColumn;
    /// <summary>Effects per spell in the Spell.dbc array layout (0 with SpellEffect rows).</summary>
    public int ArrayEffectCount { get; }

    // Legion+ SpellPower: several rows per spell, ordered by OrderIndex
    private readonly ClientIndex? powersBySpell;

    public ClientDatabase Database { get; }

    /// <summary>The table spell ids are listed in (SpellName on Legion+, else Spell) - for enumerating / searching spells.</summary>
    public ClientTable? NameTable { get; }
    public ClientColumn NameColumn { get; }

    public static SpellSchema? TryCreate(ClientDatabase database)
    {
        var spell = database["Spell"];
        var name = database["SpellName"] ?? spell;
        if (name == null)
            return null;
        return new SpellSchema(database);
    }

    private SpellSchema(ClientDatabase database)
    {
        Database = database;
        var found = new List<Part>(PartTables.Length);
        ClientTable? spell = database["Spell"];
        foreach (var name in PartTables)
        {
            var table = database[name];
            if (table == null)
                continue;
            var part = new Part { Table = table };
            if (name == "Spell")
            {
                part.Lookup = Lookup.ById;
                spellPart = found.Count;
            }
            else if (spell != null && FindForeignKey(spell, name, out var foreignKey))
            {
                part.Lookup = Lookup.ByForeignKey;
                part.ForeignKey = foreignKey;
            }
            else if (table.TryGetColumn("SpellID", out var spellId))
            {
                part.Lookup = Lookup.BySpellId;
                part.BySpell = table.Index(spellId);
            }
            else
                part.Lookup = Lookup.ById;
            table.TryGetColumn("DifficultyID", out part.Difficulty);
            found.Add(part);
        }
        parts = found.ToArray();

        NameTable = database["SpellName"] ?? spell;
        NameColumn = NameTable != null && NameTable.TryGetColumn("Name_lang", out var n) ? n : default;

        var effects = database["SpellEffect"];
        if (effects != null && effects.TryGetColumn("SpellID", out var effectSpell))
        {
            effectTable = effects;
            effectsBySpell = effects.Index(effectSpell);
            effects.TryGetColumn("EffectIndex", out effectIndexColumn);
            effects.TryGetColumn("DifficultyID", out effectDifficulty);
        }
        else if (spell != null && spell.TryGetColumn("Effect", out var arrayEffect))
        {
            effectTable = spell;
            ArrayEffectCount = arrayEffect.ArrayLength;
        }
        if (effectTable != null)
            effectTable.TryGetColumn("Effect", out effectTypeColumn);

        var powers = database["SpellPower"];
        if (powers != null && powers.TryGetColumn("SpellID", out var powerSpell))
            powersBySpell = powers.Index(powerSpell);

        // listing the fields runs SpellFields' initializer, so the count is known only after it
        var all = AllFields().ToList();
        fields = new Resolved[SpellField.Total][];
        foreach (var field in all)
            fields[field.Id] = Resolve(field);
    }

    private static IEnumerable<SpellField> AllFields()
    {
        foreach (var member in typeof(SpellFields).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
            if (member.GetValue(null) is SpellField field)
                yield return field;
    }

    private static bool FindForeignKey(ClientTable spell, string table, out ClientColumn column)
    {
        foreach (var candidate in spell.Columns)
        {
            if (candidate.ForeignTable == table && candidate.ArrayLength == 1)
            {
                column = candidate;
                return true;
            }
        }
        column = default;
        return false;
    }

    private Resolved[] Resolve(SpellField field)
    {
        var result = new Resolved[field.Count];
        for (int element = 0; element < field.Count; ++element)
        {
            result[element] = new Resolved(Unresolved, default, 0);
            foreach (var choice in field.Choices)
            {
                if (TryResolve(field, choice, element, out var resolved))
                {
                    result[element] = resolved;
                    break;
                }
            }
        }
        return result;
    }

    private bool TryResolve(SpellField field, in SpellColumnChoice choice, int element, out Resolved resolved)
    {
        resolved = default;
        string column;
        int columnElement;
        if (choice.PerElement)
        {
            if (element >= choice.Columns.Length)
                return false;
            column = choice.Columns[element];
            columnElement = 0;
        }
        else
        {
            column = choice.Columns[0];
            columnElement = element;
        }

        if (field.PerEffect)
        {
            if (effectTable == null || !effectTable.TryGetColumn(column, out var effectColumn))
                return false;
            if (ArrayEffectCount > 0)
            {
                // Spell.dbc arrays: the array dimension is the effect, so an array choice is the field's first element only
                if (!choice.PerElement && element > 0)
                    return false;
                resolved = new Resolved(EffectPart, effectColumn, 0);
                return true;
            }
            if (columnElement >= effectColumn.ArrayLength)
                return false;
            resolved = new Resolved(EffectPart, effectColumn, columnElement);
            return true;
        }

        for (int i = 0; i < parts.Length; ++i)
        {
            if (parts[i].Table.TryGetColumn(column, out var partColumn) && columnElement < partColumn.ArrayLength)
            {
                resolved = new Resolved(i, partColumn, columnElement);
                return true;
            }
        }
        return false;
    }

    // ---- spells ------------------------------------------------------------------------------------------

    public bool Exists(int spellId) => NameTable != null && NameTable.TryGetRow(spellId, out _);

    /// <summary>Whether the build has the field (element) at all - to leave out what a build doesn't know.</summary>
    public bool Has(SpellField field, int element = 0) => (uint)element < (uint)field.Count && fields[field.Id][element].IsValid;

    /// <summary>The type of the field's column in this build (e.g. EffectBasePoints is a float on retail).</summary>
    public ClientColumnType TypeOf(SpellField field, int element = 0) => Has(field, element) ? fields[field.Id][element].Column.Type : ClientColumnType.Int;

    /// <summary>The table the field comes from in this build, for showing where a value is.</summary>
    public string? TableOf(SpellField field, int element = 0)
    {
        if (!Has(field, element))
            return null;
        var resolved = fields[field.Id][element];
        return resolved.Part == EffectPart ? effectTable!.Name : parts[resolved.Part].Table.Name;
    }

    /// <summary>The row of a spell part table, honouring difficulty (the base difficulty row when there are several).</summary>
    private bool TryGetPartRow(int part, int spellId, out ClientRow row)
    {
        var p = parts[part];
        switch (p.Lookup)
        {
            case Lookup.ById:
                return p.Table.TryGetRow(spellId, out row);
            case Lookup.ByForeignKey:
            {
                row = default;
                if (spellPart < 0 || !parts[spellPart].Table.TryGetRow(spellId, out var spellRow))
                    return false;
                var id = spellRow.GetInt(p.ForeignKey);
                return id != 0 && p.Table.TryGetRow(id, out row);
            }
            default:
            {
                var rows = p.BySpell!.Get(spellId);
                row = default;
                if (rows.Count == 0)
                    return false;
                if (rows.Count == 1 || !p.Difficulty.IsValid)
                {
                    row = rows[0];
                    return true;
                }
                long best = long.MaxValue;
                foreach (var candidate in rows)
                {
                    var difficulty = candidate.GetLong(p.Difficulty);
                    if (difficulty < best)
                    {
                        best = difficulty;
                        row = candidate;
                    }
                }
                return true;
            }
        }
    }

    public bool TryGetLong(int spellId, SpellField field, int element, out long value)
    {
        value = 0;
        if (!Has(field, element) || field.PerEffect)
            return false;
        ref readonly var resolved = ref fields[field.Id][element];
        if (!TryGetPartRow(resolved.Part, spellId, out var row))
            return false;
        value = row.GetLong(resolved.Column, resolved.Element);
        return true;
    }

    /// <summary>In milliseconds. 0 = it has none, negative = until it is cancelled.</summary>
    public long DurationMs(int spellId)
    {
        var index = GetLong(spellId, SpellFields.DurationIndex);
        if (index == 0 || Database["SpellDuration"] is not { } table || !table.TryGetRow((int)index, out var row))
            return 0;
        return table.TryGetColumn("Duration", out var column) ? row.GetLong(column) : 0;
    }

    /// <summary>In yards, for enemies (element 0) or for friends (1).</summary>
    /// <returns>null = not known</returns>
    public (float min, float max)? RangeOf(int spellId, int element = 0)
    {
        var index = GetLong(spellId, SpellFields.RangeIndex);
        if (Database["SpellRange"] is not { } table || !table.TryGetRow((int)index, out var row) || !table.TryGetColumn("RangeMax", out var max))
            return null;
        float Element(ClientColumn column) => row.GetFloat(column, Math.Min(element, column.ArrayLength - 1));
        return (table.TryGetColumn("RangeMin", out var min) ? Element(min) : 0, Element(max));
    }

    public long GetLong(int spellId, SpellField field, int element = 0) => TryGetLong(spellId, field, element, out var value) ? value : 0;

    public double GetDouble(int spellId, SpellField field, int element = 0)
    {
        if (!Has(field, element) || field.PerEffect)
            return 0;
        ref readonly var resolved = ref fields[field.Id][element];
        if (!TryGetPartRow(resolved.Part, spellId, out var row))
            return 0;
        return resolved.Column.Type == ClientColumnType.Float ? row.GetFloat(resolved.Column, resolved.Element) : row.GetLong(resolved.Column, resolved.Element);
    }

    public string GetString(int spellId, SpellField field, int element = 0)
    {
        if (!Has(field, element) || field.PerEffect)
            return "";
        ref readonly var resolved = ref fields[field.Id][element];
        return TryGetPartRow(resolved.Part, spellId, out var row) ? row.GetString(resolved.Column, resolved.Element) : "";
    }

    /// <summary>The spell's name without allocating (UTF-8 bytes of the mapped file).</summary>
    public ReadOnlySpan<byte> GetNameUtf8(int spellId)
    {
        if (NameTable == null || !NameColumn.IsValid || !NameTable.TryGetRow(spellId, out var row))
            return ReadOnlySpan<byte>.Empty;
        return row.GetUtf8(NameColumn);
    }

    public string GetName(int spellId) => GetString(spellId, SpellFields.Name);

    /// <summary>A string field's UTF-8 bytes straight from the mapped file - no allocation.</summary>
    public ReadOnlySpan<byte> GetUtf8(int spellId, SpellField field, int element = 0)
    {
        if (!Has(field, element) || field.PerEffect)
            return ReadOnlySpan<byte>.Empty;
        ref readonly var resolved = ref fields[field.Id][element];
        return TryGetPartRow(resolved.Part, spellId, out var row) ? row.GetUtf8(resolved.Column, resolved.Element) : ReadOnlySpan<byte>.Empty;
    }

    // ---- effects -----------------------------------------------------------------------------------------

    /// <summary>The spell's effects of the base difficulty (difficulty 0, or the lowest the spell has), with a
    /// non-zero effect type, in file order - a struct enumerable, no allocation.</summary>
    public EffectList Effects(int spellId)
    {
        if (effectTable == null)
            return default;
        if (ArrayEffectCount > 0)
            return effectTable.TryGetRow(spellId, out var row) ? new EffectList(this, row, default, 0) : default;

        var rows = effectsBySpell!.Get(spellId);
        long difficulty = 0;
        if (effectDifficulty.IsValid && rows.Count > 0)
        {
            difficulty = long.MaxValue;
            foreach (var candidate in rows)
                difficulty = Math.Min(difficulty, candidate.GetLong(effectDifficulty));
        }
        return new EffectList(this, default, rows, difficulty);
    }

    /// <summary>The effects of one difficulty, for showing the difficulty overrides.</summary>
    public EffectList Effects(int spellId, long difficulty)
    {
        if (effectTable == null || ArrayEffectCount > 0)
            return difficulty == 0 ? Effects(spellId) : default;
        return new EffectList(this, default, effectsBySpell!.Get(spellId), difficulty);
    }

    /// <summary>Difficulties the spell has effect rows for (Legion+), written to the span; returns how many.</summary>
    public int EffectDifficulties(int spellId, Span<long> into)
    {
        if (effectsBySpell == null || !effectDifficulty.IsValid)
            return 0;
        int count = 0;
        foreach (var row in effectsBySpell.Get(spellId))
        {
            var difficulty = row.GetLong(effectDifficulty);
            if (into.Slice(0, count).IndexOf(difficulty) >= 0)
                continue;
            if (count == into.Length)
                break;
            into[count++] = difficulty;
        }
        into.Slice(0, count).Sort();
        return count;
    }

    public readonly struct EffectList
    {
        private readonly SpellSchema? schema;
        private readonly ClientRow arrayRow;
        private readonly ClientIndex.RowList rows;
        private readonly long difficulty;

        internal EffectList(SpellSchema schema, ClientRow arrayRow, ClientIndex.RowList rows, long difficulty)
        {
            this.schema = schema;
            this.arrayRow = arrayRow;
            this.rows = rows;
            this.difficulty = difficulty;
        }

        public Enumerator GetEnumerator() => new(this);

        /// <summary>Counts the effects (enumerates).</summary>
        public int Count()
        {
            int count = 0;
            foreach (var _ in this)
                count++;
            return count;
        }

        public struct Enumerator
        {
            private readonly EffectList list;
            private int index;

            internal Enumerator(EffectList list)
            {
                this.list = list;
                index = -1;
            }

            public bool MoveNext()
            {
                var schema = list.schema;
                if (schema == null)
                    return false;
                if (schema.ArrayEffectCount > 0)
                {
                    while (++index < schema.ArrayEffectCount)
                        if (list.arrayRow.GetLong(schema.effectTypeColumn, index) != 0)
                            return true;
                    return false;
                }
                while (++index < list.rows.Count)
                {
                    var row = list.rows[index];
                    if (schema.effectDifficulty.IsValid && row.GetLong(schema.effectDifficulty) != list.difficulty)
                        continue;
                    if (row.GetLong(schema.effectTypeColumn) != 0)
                        return true;
                }
                return false;
            }

            public SpellEffect Current => list.schema!.ArrayEffectCount > 0
                ? new SpellEffect(list.schema, list.arrayRow, index, index)
                : new SpellEffect(list.schema, list.rows[index], 0,
                    list.schema.effectIndexColumn.IsValid ? (int)list.rows[index].GetLong(list.schema.effectIndexColumn) : index);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryEffectColumn(SpellField field, int element, out Resolved resolved)
    {
        resolved = default;
        if (!field.PerEffect || (uint)element >= (uint)field.Count)
            return false;
        resolved = fields[field.Id][element];
        return resolved.IsValid;
    }

    // ---- powers (Legion+ SpellPower rows; older builds: the single row power fields) ------------------------

    /// <summary>SpellPower rows of the spell (Legion+); empty on older builds - read the power fields instead.</summary>
    public ClientIndex.RowList Powers(int spellId) => powersBySpell?.Get(spellId) ?? default;

    private SpellReverseIndex? reverse;

    /// <summary>Reverse lookups (triggered by, spells of a family) - built on the first call (all spells are read
    /// once, ~0.1-0.5 s on retail), then shared.</summary>
    public SpellReverseIndex Reverse
    {
        get
        {
            lock (sync)
                return reverse ??= new SpellReverseIndex(this);
        }
    }

    private readonly object sync = new();

    /// <summary>Spell ids in the table spells are listed in, in file order (struct enumerable).</summary>
    public ClientTable.RowRange AllSpells() => NameTable!.Rows();

    /// <summary>A part table's row of the spell, for reading columns the logical fields don't cover.</summary>
    public bool TryGetRow(string table, int spellId, out ClientRow row)
    {
        for (int i = 0; i < parts.Length; ++i)
            if (parts[i].Table.Name == table)
                return TryGetPartRow(i, spellId, out row);
        row = default;
        return false;
    }

    /// <summary>One effect: a SpellEffect row, or (pre-Cata) an element of Spell's effect arrays.</summary>
    public readonly struct SpellEffect
    {
        private readonly SpellSchema schema;
        public readonly ClientRow Row;
        private readonly int arrayElement;
        /// <summary>The effect's index (EffectIndex column, or the array element).</summary>
        public readonly int Index;

        internal SpellEffect(SpellSchema schema, ClientRow row, int arrayElement, int index)
        {
            this.schema = schema;
            Row = row;
            this.arrayElement = arrayElement;
            Index = index;
        }

        public bool Has(SpellField field, int element = 0) => schema.TryEffectColumn(field, element, out _);

        public long GetLong(SpellField field, int element = 0)
        {
            if (!schema.TryEffectColumn(field, element, out var resolved))
                return 0;
            return Row.GetLong(resolved.Column, resolved.Element + arrayElement);
        }

        public double GetDouble(SpellField field, int element = 0)
        {
            if (!schema.TryEffectColumn(field, element, out var resolved))
                return 0;
            return resolved.Column.Type == ClientColumnType.Float
                ? Row.GetFloat(resolved.Column, resolved.Element + arrayElement)
                : Row.GetLong(resolved.Column, resolved.Element + arrayElement);
        }

        public bool IsFloat(SpellField field, int element = 0) => schema.TryEffectColumn(field, element, out var resolved) && resolved.Column.Type == ClientColumnType.Float;
    }
}
