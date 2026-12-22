using Hexa.NET.ImGui;
using TheEngine.Utils;

namespace WDE.MapRenderer.Managers.Effects;

public class M2EffectsInspector : IInspectorDrawer<M2EffectInstance>
{
    public void Draw(M2EffectInstance effects)
    {
        ImGui.Checkbox("Emitting"u8, ref effects.Emitting);
        ImGui.SameLine();
        if (ImGui.Button("Clear"u8))
            effects.Clear();

        for (int i = 0; i < effects.Particles.Length; ++i)
        {
            var particles = effects.Particles[i];
            ImGui.TextUnformatted($"Particles {i}: {particles.Count} alive, bone {particles.Emitter.Bone}, blending {particles.Emitter.BlendingType}" +
                                  (effects.ParticleTextures[i] < 0 ? ", no texture" : ""));
        }
        for (int i = 0; i < effects.Ribbons.Length; ++i)
        {
            var ribbon = effects.Ribbons[i];
            ImGui.TextUnformatted($"Ribbon {i}: {ribbon.Count} edges, bone {ribbon.Emitter.Bone}" +
                                  (effects.RibbonTextures[i] < 0 ? ", no texture" : ""));
        }
    }
}
