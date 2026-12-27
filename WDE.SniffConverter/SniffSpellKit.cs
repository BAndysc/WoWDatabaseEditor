using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>A visual which the server showed on a unit without any spell, e.g. in a scripted scene.</summary>
/// <param name="Time">milliseconds since the start of the sniff</param>
/// <param name="Unit">who it is shown on</param>
/// <param name="Kit">SpellVisualKit</param>
/// <param name="Duration">in milliseconds, 0 = it is shown once</param>
public readonly record struct SniffSpellKit(long Time, UniversalGuid Unit, uint Kit, uint Duration);
