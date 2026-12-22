using System;
using System.Threading.Tasks;
using WDE.Common.Types;
using WDE.Module.Attributes;
using WDE.PacketViewer.Processing.Processors;

namespace WDE.PacketViewer.Processing.ProcessorProviders;

[AutoRegister]
[RequiresCore("TrinityWrath", "TrinityCata", "TrinityMaster", "Azeroth")]
public class SpellTargetsDumperProvider : ITextPacketDumperProvider
{
    private readonly Func<SpellTargetsDumper> creator;

    public SpellTargetsDumperProvider(Func<SpellTargetsDumper> creator)
    {
        this.creator = creator;
    }

    public string Name => "Spell targets";
    public string Description => "Generates spell_target_position (destinations of TARGET_DEST_DB spells) and the implicit target conditions (creatures hit by *_ENTRY target spells)";
    public string Extension => "sql";
    public bool CanProcessMultipleFiles => true;
    public ImageUri? Image { get; } = new ImageUri("Icons/document_spell_target_position_big.png");
    public Task<IPacketTextDumper> CreateDumper(IParsingSettings settings) =>
        Task.FromResult<IPacketTextDumper>(creator());
}
