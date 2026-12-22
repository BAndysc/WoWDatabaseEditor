namespace TheEngine.Resources
{
    public enum TextureFormat
    {
        R8G8B8A8,
        R32f,
        R32ui,
        DepthComponent,
        /// <summary>Half floats, for colors brighter than white</summary>
        R16G16B16A16f,
        /// <summary>Compressed 4x4 blocks: DXT1, DXT3 and DXT5</summary>
        BC1,
        BC2,
        BC3
    }
    
    public enum FilteringMode
    {
        Linear,
        Nearest
    }
    
    public enum WrapMode
    {
        ClampToEdge,
        ClampToBorder,
        Repeat,
        MirroredRepeat
    }

    public interface INativeTexture : IDisposable
    {
        int Width { get; }
        int Height { get; }
        int NativeHandle { get; }

        void Activate(int slot);
        void SetFiltering(FilteringMode mode);
        void SetWrapping(WrapMode mode);
        int SizeInBytes { get; }
    }
}
