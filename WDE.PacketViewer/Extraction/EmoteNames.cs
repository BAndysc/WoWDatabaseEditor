using System.Collections.Generic;
using System.Linq;
using WDE.Common.Parameters;
using WDE.Module.Attributes;

namespace WDE.PacketViewer.Extraction;

/// <summary>Names of emotes in descriptions: "ONESHOT_TALK (1)".</summary>
[AutoRegister]
[SingleInstance]
public sealed class EmoteNames(IParameterFactory parameters)
{
    public string Of(uint emote) => parameters.Named("EmoteParameter", emote);

    public string Of(IEnumerable<uint> emotes) => string.Join(", ", emotes.Select(Of));
}
