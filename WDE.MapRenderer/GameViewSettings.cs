using System.ComponentModel;
using Newtonsoft.Json;
using WDE.Common.Services;
using WDE.Module.Attributes;

namespace WDE.MapRenderer
{
    [UniqueProvider]
    [SingleInstance]
    public class GameViewSettings
    {
        private readonly IUserSettings settings;
        private Data current;

        public GameViewSettings(IUserSettings settings)
        {
            this.settings = settings;
            current = settings.Get<Data>(new Data()
            {
                OverrideLighting = false,
                DisableTimeFlow = false,
                TimeSpeedMultiplier = 3,
                ShowGrid = true,
                CurrentTime = 360,
                ViewDistanceModifier = 32
            });
        }
        
        public bool OverrideLighting
        {
            get => current.OverrideLighting;
            set
            {
                current.OverrideLighting = value;
                settings.Update(current);
            }
        }

        public bool DisableShadows
        {
            get => current.DisableShadows;
            set
            {
                current.DisableShadows = value;
                settings.Update(current);
            }
        }

        public bool DisableFog
        {
            get => current.DisableFog;
            set
            {
                current.DisableFog = value;
                settings.Update(current);
            }
        }

        public bool DisableAmbientOcclusion
        {
            get => current.DisableAmbientOcclusion;
            set
            {
                current.DisableAmbientOcclusion = value;
                settings.Update(current);
            }
        }

        public bool DisableAntiAliasing
        {
            get => current.DisableAntiAliasing;
            set
            {
                current.DisableAntiAliasing = value;
                settings.Update(current);
            }
        }

        public bool DisableHdr
        {
            get => current.DisableHdr;
            set
            {
                current.DisableHdr = value;
                settings.Update(current);
            }
        }

        public bool DisableGroundClutter
        {
            get => current.DisableGroundClutter;
            set
            {
                current.DisableGroundClutter = value;
                settings.Update(current);
            }
        }

        public bool DontLoadDoodads
        {
            get => current.DontLoadDoodads;
            set
            {
                current.DontLoadDoodads = value;
                settings.Update(current);
            }
        }
        
        public bool DisableTimeFlow
        {
            get => current.DisableTimeFlow;
            set
            {
                current.DisableTimeFlow = value;
                settings.Update(current);
            }
        }

        public bool ShowAreaTriggers
        {
            get => current.ShowAreaTriggers;
            set
            {
                current.ShowAreaTriggers = value;
                settings.Update(current);
            }
        }
        
        public int TimeSpeedMultiplier
        {
            get => current.TimeSpeedMultiplier;
            set
            {
                current.TimeSpeedMultiplier = value;
                settings.Update(current);
            }
        }
        
        public int CurrentTime
        {
            get => current.CurrentTime;
            set
            {
                current.CurrentTime = value;
                settings.Update(current);
            }
        }
        
        public bool ShowGrid
        {
            get => current.ShowGrid;
            set
            {
                current.ShowGrid = value;
                settings.Update(current);
            }
        }

        public int TextureQuality
        {
            get => current.TextureQuality;
            set
            {
                current.TextureQuality = value;
                settings.Update(current);
            }
        }
        
        public float ViewDistanceModifier
        {
            get => current.ViewDistanceModifier;
            set
            {
                current.ViewDistanceModifier = value;
                settings.Update(current);
            }
        }

        public bool ShowStatusIcons
        {
            get => current.ShowStatusIcons;
            set
            {
                current.ShowStatusIcons = value;
                settings.Update(current);
            }
        }

        public uint StatusIconsHiddenMask
        {
            get => current.StatusIconsHiddenMask;
            set
            {
                current.StatusIconsHiddenMask = value;
                settings.Update(current);
            }
        }

        public bool VSync
        {
            get => current.VSync;
            set
            {
                current.VSync = value;
                settings.Update(current);
            }
        }

        public int UnfocusedFpsLimit
        {
            get => current.UnfocusedFpsLimit;
            set
            {
                current.UnfocusedFpsLimit = value;
                settings.Update(current);
            }
        }

        public int ObjectCulling
        {
            get => current.ObjectCulling;
            set
            {
                current.ObjectCulling = value;
                settings.Update(current);
            }
        }

        /// <summary>true = ProperTheEnginePanel (renders through the Avalonia compositor);
        /// false = NativeTheEnginePanel (a native child window). Read when a 3D view opens.</summary>
        public bool UseCompositionPanel
        {
            get => current.UseCompositionPanel;
            set
            {
                current.UseCompositionPanel = value;
                settings.Update(current);
            }
        }

        public struct Data : ISettings
        {
            public bool OverrideLighting;
            public bool DisableShadows;
            public bool DisableFog;
            public bool DisableAmbientOcclusion;
            public bool DisableAntiAliasing;
            public bool DisableHdr;
            public bool DisableGroundClutter;
            // skip loading WMO interior doodads (applied when a 3D view opens)
            public bool DontLoadDoodads;
            public bool DisableTimeFlow;
            public int TimeSpeedMultiplier;
            public bool ShowGrid;
            public int TextureQuality;
            public int CurrentTime;
            public float ViewDistanceModifier;

            [DefaultValue(true)]
            [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate)]
            public bool ShowAreaTriggers;

            [DefaultValue(true)]
            [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate)]
            public bool ShowStatusIcons;

            // the HIDDEN icon set (default 0 = everything visible, incl. icons added in the future)
            public uint StatusIconsHiddenMask;

            public bool UseCompositionPanel;

            // only honored by the native panel (a real Vulkan swapchain: Fifo vs Immediate);
            // the composition panel is compositor-paced, i.e. always vsynced
            public bool VSync;

            // frame cap while the editor window is in the background (0 = off)
            public int UnfocusedFpsLimit;

            // TheEngine.ObjectCullingMode: 0 = auto, 1 = CPU, 2 = GPU
            public int ObjectCulling;
        }
    }
}