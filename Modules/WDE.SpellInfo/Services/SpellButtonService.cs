using System;
using System.IO;
using WDE.ClientData.Spells;
using WDE.Common.Services;
using WDE.Module.Attributes;

namespace WDE.SpellInfo.Services;

[AutoRegister]
[SingleInstance]
public class SpellButtonService : ISpellButtonService
{
    private const string IconTable = "SpellIcon";
    private const string IconColumn = "TextureFilename";

    private readonly ISpellInfoService spells;

    public SpellButtonService(ISpellInfoService spells) => this.spells = spells;

    public SpellButton? Find(uint spellId)
    {
        var id = (int)spellId;
        if (spells.Schema is not { } schema || !schema.Exists(id))
            return null;

        // a row of SpellIcon.dbc, or the file itself, by the client
        var icon = schema.GetLong(id, SpellFields.SpellIconID);
        var file = FindIconFile(schema, (int)icon);
        return new SpellButton
        {
            IconFile = file,
            IconFileId = file == null ? (uint)icon : 0,
            Cooldown = Milliseconds(schema, id, SpellFields.RecoveryTime),
            Category = (uint)schema.GetLong(id, SpellFields.Category),
            CategoryCooldown = Milliseconds(schema, id, SpellFields.CategoryRecoveryTime),
            GlobalCooldown = Milliseconds(schema, id, SpellFields.StartRecoveryTime),
            GlobalCategory = (uint)schema.GetLong(id, SpellFields.StartRecoveryCategory),
            WaitsForEvent = ((SpellAttr0)(uint)schema.GetLong(id, SpellFields.Attributes)).HasFlag(SpellAttr0.CooldownOnEvent)
        };
    }

    private static TimeSpan Milliseconds(SpellSchema schema, int spell, SpellField field) =>
        TimeSpan.FromMilliseconds(schema.GetLong(spell, field));

    private static string? FindIconFile(SpellSchema schema, int icon)
    {
        if (schema.TableOf(SpellFields.SpellIconID) == null || schema.Database[IconTable] is not { } table ||
            !table.TryGetColumn(IconColumn, out var column) || !table.TryGetRow(icon, out var row))
            return null;
        var path = row.GetString(column);
        if (path.Length == 0)
            return null;
        return Path.HasExtension(path) ? path : path + ".blp";
    }
}
