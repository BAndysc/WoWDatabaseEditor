namespace TheEngine
{
    /// <summary>How the game camera and the shadow cascades cull and draw objects.</summary>
    public enum ObjectCullingMode
    {
        /// <summary>GPU when the device has drawIndirectCount (Windows/Linux drivers), CPU otherwise (MoltenVK),
        /// where drawing every indirect command, culled ones included, is far slower than CPU culling.</summary>
        Auto,
        /// <summary>Culled on the CPU, one draw per visible batch.</summary>
        Cpu,
        /// <summary>Culled on the GPU with indirect draws, whenever multi-draw indirect is available.</summary>
        Gpu
    }
}
