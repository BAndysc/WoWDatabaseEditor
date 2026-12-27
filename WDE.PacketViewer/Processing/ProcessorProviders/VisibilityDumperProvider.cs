using System;
using System.Threading.Tasks;
using WDE.Common.Types;
using WDE.Module.Attributes;
using WDE.PacketViewer.Processing.Processors;

namespace WDE.PacketViewer.Processing.ProcessorProviders
{
    [AutoRegister]
    public class VisibilityDumperProvider : ITextPacketDumperProvider
    {
        private readonly Func<VisibilityDumper> dumper;
        public string Name => "Visibility range";
        public string Description => "From how far the player saw others, and what it saw from further away than the rest";
        public ImageUri? Image { get; } = new ImageUri("Icons/document_creature.png");
        public string Extension => "txt";
        public bool CanProcessMultipleFiles => true;

        public VisibilityDumperProvider(Func<VisibilityDumper> dumper)
        {
            this.dumper = dumper;
        }

        public Task<IPacketTextDumper> CreateDumper(IParsingSettings settings)
        {
            return Task.FromResult<IPacketTextDumper>(dumper());
        }
    }
}
