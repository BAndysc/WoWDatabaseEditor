using TheEngine.Handles;
using Veldrid;
using Pipeline = TheEngine.Resources.Pipeline;

namespace TheEngine.Interfaces;

public interface IPipelineManager
{
    /// <summary>The pipeline which draws this way. All who ask for the same get the same one: who is created again and
    /// again (a view which is opened anew) doesn't have to give it back.</summary>
    /// <param name="shaderHandle">what draws</param>
    /// <param name="topology">what the indices make</param>
    /// <param name="description">blending, depth and rasterizer state</param>
    /// <param name="smallLayout">vertices of the gui instead of those of meshes</param>
    /// <param name="outputDescription">into what it draws, null = the default</param>
    /// <param name="solid">see <see cref="Pipeline.Solid"/></param>
    Pipeline CreatePipeline(ShaderHandle shaderHandle, PrimitiveTopology topology, GraphicsPipelineDescription description, bool smallLayout, OutputDescription? outputDescription = null, bool solid = false);
    internal Pipeline GetPipelineByHandle(PipelineHandle pipelineHandle);
}