using System.Collections.Generic;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators;

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityWrath", "Azeroth")]
internal class CreatureTextChangeProvider : ICreatureTextChangeProvider
{
    public virtual bool PlaysVoiceOfBroadcastText => false;

    public IQuery Change(IReadOnlyList<CreatureTextChange> lines)
    {
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        var table = transaction.Table(DatabaseTable.WorldTable("creature_text"));
        foreach (var line in lines)
        {
            if (line.Text != null)
                transaction.Comment(line.Text);
            var row = table.Where(r => r.Column<uint>("CreatureID") == line.Entry && r.Column<uint>("GroupID") == line.Group && r.Column<uint>("ID") == line.Id);
            var update = (line.Emote, line.Sound) switch
            {
                ({ } emote, { } sound) => row.Set("Emote", emote).Set("Sound", sound),
                ({ } emote, null) => row.Set("Emote", emote),
                (null, { } sound) => row.Set("Sound", sound),
                _ => null
            };
            update?.Update();
        }
        return transaction.Close();
    }

    public IQuery Correct(IReadOnlyList<CreatureTextCorrection> lines)
    {
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        var table = transaction.Table(DatabaseTable.WorldTable("creature_text"));
        foreach (var line in lines)
        {
            if (line.Wrong != null)
                transaction.Comment(line.Wrong);
            table.Where(r => r.Column<uint>("CreatureID") == line.Entry && r.Column<uint>("GroupID") == line.Group && r.Column<uint>("ID") == line.Id)
                .Set("Text", line.Text).Set("BroadcastTextId", line.BroadcastText).Update();
        }
        return transaction.Close();
    }
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster", "TrinityCata")]
internal class VoicedCreatureTextChangeProvider : CreatureTextChangeProvider
{
    public override bool PlaysVoiceOfBroadcastText => true;
}
