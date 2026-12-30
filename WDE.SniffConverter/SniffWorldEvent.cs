using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

public enum SniffWorldEventKind
{
    /// <summary>Id = the sound, Source = whose it is, if anybody's</summary>
    Sound,
    /// <summary>Id = the sound</summary>
    Music,
    /// <summary>Id = the state, Value = what it is from now on</summary>
    WorldState,
    AreaTriggerEntered,
    AreaTriggerLeft,
    /// <summary>Id = the scene, or its package when it has no id of its own (Value = the package)</summary>
    SceneStarted,
    /// <summary>The scene told the server that something happened in it: Id = the scene, Text = what</summary>
    SceneTrigger,
    SceneEnded,
    Movie,
    Cinematic
}

/// <summary>Something which nobody in the world does, or which can only be heard</summary>
/// <param name="Packet">which tells it</param>
/// <param name="Kind">what it is, which also says what the numbers are</param>
/// <param name="Id">of the sound, the world state, the scene...</param>
/// <param name="Value">see the kinds</param>
/// <param name="Source">who makes the sound</param>
/// <param name="Text">see the kinds</param>
public readonly record struct SniffWorldEvent(int Packet, SniffWorldEventKind Kind, uint Id, int Value = 0, UniversalGuid Source = default, string? Text = null);
