using TheEngine;
using WDE.Common.Tasks;
using WDE.Module.Attributes;
using WDE.MpqReader.DBC;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers;

[UniqueProvider]
public interface IGameProperties
{
    bool OverrideLighting { get; set; }
    /// <summary>Turns off the directional-light cascaded shadow maps (LightingManager pushes this
    /// into the CascadeShadowMap entity's Disabled flag).</summary>
    bool DisableShadows { get; set; }
    bool DisableFog { get; set; }
    bool DisableAmbientOcclusion { get; set; }
    bool DisableAntiAliasing { get; set; }
    bool DisableHdr { get; set; }
    /// <summary>Grass, flowers and pebbles near the camera</summary>
    bool DisableGroundClutter { get; set; }
    /// <summary>Skip loading WMO interior doodads (ADT M2 placements always load). ChunkManager
    /// snapshots this when a 3D view opens, so changing it requires reopening the view.</summary>
    bool DontLoadDoodads { get; set; }
    bool DisableTimeFlow { get; set;}
    int TimeSpeedMultiplier { get; set; }
    bool ShowGrid { get; set; }
    Time CurrentTime { get; set; }
    float ViewDistanceModifier { get; set;}
    bool ShowAreaTriggers { get; set; }
    bool ShowStatusIcons { get; set; }
    /// <summary>Bitmask of hidden <see cref="StatusIconsManager.StatusIcon"/> bits. Stored as the
    /// HIDDEN set (not the shown one) so icon kinds added later default to visible.</summary>
    uint StatusIconsHiddenMask { get; set; }
    int TextureQuality { get; set; }
    /// <summary>Persisted vsync wish. Only effective when the engine's present target supports
    /// control (the native panel / standalone window); the composition panel is always vsynced.</summary>
    bool VSync { get; set; }
    /// <summary>Frame-rate cap applied while the editor window is in the background (0 = off).
    /// Saves energy when the 3D view keeps running unattended.</summary>
    int UnfocusedFpsLimit { get; set; }
    /// <summary>How objects are culled (TheEngine.ObjectCullingMode); applied live.</summary>
    ObjectCullingMode ObjectCulling { get; set; }
    float DynamicResolution { get; set; }
    bool RenderGui { get; set; }
    bool LoadWorld { get; }
}

[AutoRegister]
[SingleInstance]
public class GameProperties : IGameProperties
{
    private readonly GameViewSettings settings;
    private readonly IMainThread mainThread;

    private bool overrideLighting;
    private bool disableShadows;
    private bool disableFog;
    private bool disableAmbientOcclusion;
    private bool disableAntiAliasing;
    private bool disableHdr;
    private bool disableGroundClutter;
    private bool dontLoadDoodads;
    private bool disableTimeFlow;
    private int timeSpeedMultiplier;
    private bool showGrid;
    private Time currentTime;
    private float viewDistanceModifier;
    private int textureQuality;
    private bool showAreaTriggers;
    private bool showStatusIcons;
    private uint statusIconsHiddenMask;
    private bool vSync;
    private int unfocusedFpsLimit;
    private ObjectCullingMode objectCulling;

    public GameProperties(GameViewSettings settings, IMainThread mainThread)
    {
        this.settings = settings;
        this.mainThread = mainThread;
        overrideLighting = settings.OverrideLighting;
        disableShadows = settings.DisableShadows;
        disableFog = settings.DisableFog;
        disableAmbientOcclusion = settings.DisableAmbientOcclusion;
        disableAntiAliasing = settings.DisableAntiAliasing;
        disableHdr = settings.DisableHdr;
        disableGroundClutter = settings.DisableGroundClutter;
        dontLoadDoodads = settings.DontLoadDoodads;
        disableTimeFlow = settings.DisableTimeFlow;
        timeSpeedMultiplier = settings.TimeSpeedMultiplier;
        showGrid = settings.ShowGrid;
        currentTime = Time.FromMinutes(settings.CurrentTime);
        viewDistanceModifier = settings.ViewDistanceModifier;
        textureQuality = settings.TextureQuality;
        showAreaTriggers = settings.ShowAreaTriggers;
        showStatusIcons = settings.ShowStatusIcons;
        statusIconsHiddenMask = settings.StatusIconsHiddenMask;
        vSync = settings.VSync;
        unfocusedFpsLimit = settings.UnfocusedFpsLimit;
        objectCulling = (ObjectCullingMode)settings.ObjectCulling;
    }

    // setters run on the game thread (the in-view ImGui toolbar); the settings file write must
    // happen on the main thread (IUserSettings is not thread safe)
    private void Persist(Action save) => mainThread.Dispatch(save);

    public bool OverrideLighting
    {
        get => overrideLighting;
        set
        {
            overrideLighting = value;
            Persist(() => settings.OverrideLighting = value);
        }
    }

    public bool DisableShadows
    {
        get => disableShadows;
        set
        {
            disableShadows = value;
            Persist(() => settings.DisableShadows = value);
        }
    }

    public bool DisableFog
    {
        get => disableFog;
        set
        {
            disableFog = value;
            Persist(() => settings.DisableFog = value);
        }
    }

    public bool DisableAmbientOcclusion
    {
        get => disableAmbientOcclusion;
        set
        {
            disableAmbientOcclusion = value;
            Persist(() => settings.DisableAmbientOcclusion = value);
        }
    }

    public bool DisableAntiAliasing
    {
        get => disableAntiAliasing;
        set
        {
            disableAntiAliasing = value;
            Persist(() => settings.DisableAntiAliasing = value);
        }
    }

    public bool DisableHdr
    {
        get => disableHdr;
        set
        {
            disableHdr = value;
            Persist(() => settings.DisableHdr = value);
        }
    }

    public bool DisableGroundClutter
    {
        get => disableGroundClutter;
        set
        {
            disableGroundClutter = value;
            Persist(() => settings.DisableGroundClutter = value);
        }
    }

    public bool DontLoadDoodads
    {
        get => dontLoadDoodads;
        set
        {
            dontLoadDoodads = value;
            Persist(() => settings.DontLoadDoodads = value);
        }
    }

    public bool DisableTimeFlow
    {
        get => disableTimeFlow;
        set
        {
            disableTimeFlow = value;
            Persist(() => settings.DisableTimeFlow = value);
        }
    }

    public int TimeSpeedMultiplier
    {
        get => timeSpeedMultiplier;
        set
        {
            timeSpeedMultiplier = value;
            Persist(() => settings.TimeSpeedMultiplier = value);
        }
    }

    public bool ShowGrid
    {
        get => showGrid;
        set
        {
            showGrid = value;
            Persist(() => settings.ShowGrid = value);
        }
    }

    public Time CurrentTime
    {
        get => currentTime;
        set
        {
            currentTime = value;
            var minutes = value.TotalMinutes;
            Persist(() => settings.CurrentTime = minutes);
        }
    }

    public float ViewDistanceModifier
    {
        get => viewDistanceModifier;
        set
        {
            viewDistanceModifier = value;
            Persist(() => settings.ViewDistanceModifier = value);
        }
    }

    public int TextureQuality
    {
        get => textureQuality;
        set
        {
            textureQuality = value;
            Persist(() => settings.TextureQuality = value);
        }
    }

    public bool ShowAreaTriggers
    {
        get => showAreaTriggers;
        set
        {
            showAreaTriggers = value;
            Persist(() => settings.ShowAreaTriggers = value);
        }
    }

    public bool ShowStatusIcons
    {
        get => showStatusIcons;
        set
        {
            showStatusIcons = value;
            Persist(() => settings.ShowStatusIcons = value);
        }
    }

    public uint StatusIconsHiddenMask
    {
        get => statusIconsHiddenMask;
        set
        {
            statusIconsHiddenMask = value;
            Persist(() => settings.StatusIconsHiddenMask = value);
        }
    }

    public bool VSync
    {
        get => vSync;
        set
        {
            vSync = value;
            Persist(() => settings.VSync = value);
        }
    }

    public int UnfocusedFpsLimit
    {
        get => unfocusedFpsLimit;
        set
        {
            unfocusedFpsLimit = value;
            Persist(() => settings.UnfocusedFpsLimit = value);
        }
    }

    public ObjectCullingMode ObjectCulling
    {
        get => objectCulling;
        set
        {
            objectCulling = value;
            int stored = (int)value;
            Persist(() => settings.ObjectCulling = stored);
        }
    }

    public float DynamicResolution { get; set; } = 1;
    public bool RenderGui { get; set; } = true;
    public bool LoadWorld => true;
}
