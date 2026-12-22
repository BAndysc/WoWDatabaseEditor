using Hexa.NET.ImGui;
using TheEngine.ECS;
using TheEngine.Utils;
using WDE.MpqReader.DBC;

namespace WDE.MapRenderer.Managers.Sky;

public class SkyInspector : IRefInspectorDrawer<Sky>
{
    private readonly LightSkyboxStore skyboxes;

    public SkyInspector(LightSkyboxStore skyboxes)
    {
        this.skyboxes = skyboxes;
    }

    public void Draw(Entity entity, ref Sky sky)
    {
        ImGui.Checkbox("Set colors by hand"u8, ref sky.ManualColors);
        ImGui.BeginDisabled(!sky.ManualColors);
        ImGui.ColorEdit4("Top", ref sky.Top);
        ImGui.ColorEdit4("Middle", ref sky.Middle);
        ImGui.ColorEdit4("Towards horizon", ref sky.TowardsHorizon);
        ImGui.ColorEdit4("Horizon", ref sky.Horizon);
        ImGui.ColorEdit4("Just above horizon", ref sky.JustAboveHorizon);
        ImGui.ColorEdit4("Sun", ref sky.Sun);
        ImGui.ColorEdit4("Clouds", ref sky.Clouds);
        ImGui.SliderFloat("Clouds density"u8, ref sky.CloudsDensity, 0, 1);
        ImGui.EndDisabled();

        ImGui.Separator();
        ImGui.Checkbox("Choose the skybox by hand"u8, ref sky.ManualSkyboxes);
        ImGui.BeginDisabled(!sky.ManualSkyboxes);
        var current = skyboxes.TryGetValue((uint)sky.ManualSkybox, out var chosen) ? chosen.Name : "None";
        if (ImGui.BeginCombo("Skybox"u8, current))
        {
            if (ImGui.Selectable("None"u8, sky.ManualSkybox == 0))
                sky.ManualSkybox = 0;
            foreach (var skybox in skyboxes)
            {
                if (ImGui.Selectable(skybox.Id + ": " + skybox.Name, sky.ManualSkybox == skybox.Id))
                    sky.ManualSkybox = (int)skybox.Id;
            }
            ImGui.EndCombo();
        }
        ImGui.EndDisabled();

        if (sky.IsCovered)
            ImGui.TextUnformatted("Hidden by a skybox, see the children of this entity"u8);
    }
}

public class SkyboxInspector : IInspectorDrawer<Skybox>
{
    public void Draw(Skybox skybox)
    {
        ImGui.TextUnformatted($"LightSkybox {skybox.Definition.Id}");
        ImGui.TextUnformatted(skybox.Definition.Name);
        ImGui.TextUnformatted($"Flags: {skybox.Definition.Flags}");
        ImGui.TextUnformatted($"Parts: {skybox.Batches.Length}");

        bool manual = skybox.ManualWeight.HasValue;
        if (ImGui.Checkbox("Set opacity by hand"u8, ref manual))
            skybox.ManualWeight = manual ? skybox.Weight : null;
        float opacity = skybox.Opacity;
        ImGui.BeginDisabled(!manual);
        if (ImGui.SliderFloat("Opacity"u8, ref opacity, 0, 1))
            skybox.ManualWeight = opacity;
        ImGui.EndDisabled();
        ImGui.Checkbox("Usual sky behind it"u8, ref skybox.CombineWithSky);
        ImGui.Checkbox("Animation follows the time of the day"u8, ref skybox.FullDayAnimation);
    }
}
