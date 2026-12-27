using WDE.Common.DBC;

namespace WDE.MpqReader.DBC;

public class TextureFileDataStore : NativeBaseDbcStore<int, TextureFileData>
{
    public TextureFileDataStore() : base(0)
    {

    }

    public TextureFileDataStore(IWDC dbcIterator) : base(dbcIterator.RecordCount)
    {
        int index = 0;
        foreach (var i in dbcIterator)
        {
            ref var o = ref this.ElementAt(index++);
            o = new TextureFileData(i);
            // A material can have a few files: the one which is asked for by the material is its picture, not the
            // glow or the shine which go with it (a glow painted as the skin is a black body with bright lines).
            unsafe
            {
                if (!TryGetValue(o.MaterialId, out var known) || o.UsageType < known->UsageType)
                    Set(o.MaterialId, ref o);
            }
        }
    }
}