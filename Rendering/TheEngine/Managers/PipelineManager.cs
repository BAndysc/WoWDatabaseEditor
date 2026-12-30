using TheEngine.Handles;
using TheEngine.Interfaces;
using Veldrid;
using Pipeline = TheEngine.Resources.Pipeline;

namespace TheEngine.Managers;

public class PipelineManager : IPipelineManager
{
    /// <summary>All that makes a pipeline: what is the same in this is the same pipeline</summary>
    private readonly record struct PipelineKey(ShaderHandle Shader, PrimitiveTopology Topology, BlendStateDescription Blend,
        DepthStencilStateDescription DepthStencil, RasterizerStateDescription Rasterizer, bool SmallLayout, OutputDescription Output, bool Solid);

    private readonly Engine engine;
    private readonly List<Pipeline> pipelines = new();
    private readonly Dictionary<PipelineKey, Pipeline> pipelinesByKey = new();

    public PipelineManager(Engine engine)
    {
        this.engine = engine;
    }

    public Pipeline CreatePipeline(ShaderHandle shaderHandle, PrimitiveTopology topology,
        GraphicsPipelineDescription description, bool smallLayout, OutputDescription? outputDescription = null, bool solid = false)
    {
        var output = outputDescription ?? IRenderManager.DefaultOutput;
        var key = new PipelineKey(shaderHandle, topology, description.BlendState, description.DepthStencilState,
            description.RasterizerState, smallLayout, output, solid);
        if (pipelinesByKey.TryGetValue(key, out var pipeline))
            return pipeline;

        // the pipeline id is packed into a fixed-width field of the mesh renderer sort key (see SortKey).
        if (pipelines.Count >= SortKey.MaxPipelines)
            throw new InvalidOperationException($"More than {SortKey.MaxPipelines} pipelines are not supported: the pipeline id is packed into a fixed-width field of the mesh renderer sort key.");

        var handle = new PipelineHandle(pipelines.Count, shaderHandle.Handle);
        pipeline = new Pipeline(handle, output, shaderHandle, engine.shaderManager.GetShaderByHandle(shaderHandle), topology, description, smallLayout, solid);
        pipelines.Add(pipeline);
        pipelinesByKey.Add(key, pipeline);
        return pipeline;
    }

    public Pipeline GetPipelineByHandle(PipelineHandle handle) => pipelines[handle.Handle];

    public void Dispose()
    {
        foreach (var pipeline in pipelines)
            pipeline.Dispose();
        pipelines.Clear();
        pipelinesByKey.Clear();
    }
}
