namespace WDE.MpqReader.DBC;

public enum LightFloatParamType
{
    FogDistance = 0,
    FogMultiplier = 1,
    SunGodRays = 2,
    CloudDensity = 3,
    Unk1 = 4,
    Unk2 = 5,
    // of the clients which have the light of a moment in one row (LightData)
    /// <summary>How fast the fog gets thicker with the distance; 0 = the fog is told by its start and its end</summary>
    FogDensity = 6,
    /// <summary>The top of the lower fog</summary>
    FogHeight = 7,
    /// <summary>1 / how many yards above it only the other fog is left</summary>
    FogHeightScaler = 8,
    /// <summary>The density above it</summary>
    FogHeightDensity = 9,
    /// <summary>Where the fog has <see cref="LightIntParamType.EndFog"/></summary>
    EndFogColorDistance = 10
}