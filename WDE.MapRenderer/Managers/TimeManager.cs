using Hexa.NET.ImGui;
using TheEngine;
using TheEngine.Interfaces;
using TheEngine.Utils.ImGuiHelper;
using TheMaths;
using WDE.MpqReader.DBC;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers
{
    public class TimeManager
    {
        private readonly IUIManager uiManager;
        private readonly IGameProperties gameProperties;
        private static float[] Speeds = new float[] { 0.125f, 0.25f, 0.5f, 1, 2, 4, 8 };

        private int timeSpeedMultiplier = 3;
        private float minutes = 0;
        
        public Time Time { get; private set; }
        public float MinuteFraction => minutes - Time.TotalMinutes;

        /// <summary>The time of the day which is shown instead of the one of the settings, as long as it is set.
        /// The settings keep the time which the user chose.</summary>
        public Time? Override { get; set; }

        public TimeManager(Engine engine,
            IUIManager uiManager,
            IGameProperties gameProperties)
        {
            this.uiManager = uiManager;
            this.gameProperties = gameProperties;
        }
        
        private int TimeSpeedMultiplier
        {
            get => timeSpeedMultiplier;
            set
            {
                if (value >= 0 && value < Speeds.Length)
                    timeSpeedMultiplier = value;
            }
        }

        public void Update(float delta)
        {
            if (Override is { } shown)
            {
                minutes = shown.TotalMinutes;
                Time = shown;
                return;
            }

            if (gameProperties.CurrentTime.TotalMinutes != Time.TotalMinutes)
            {
                minutes = gameProperties.CurrentTime.TotalMinutes;
                Time = Time.FromMinutes((int)minutes);
            }

            if (gameProperties.DisableTimeFlow)
                return;

            TimeSpeedMultiplier = gameProperties.TimeSpeedMultiplier;
            
            minutes += delta / 60 * Speeds[timeSpeedMultiplier];
            if (minutes > 1440)
                minutes -= 1440;
            
            Time = Time.FromMinutes((int)minutes);
            gameProperties.CurrentTime = Time;
        }

    }
}