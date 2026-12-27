using WDE.Common.DBC;

namespace WDE.MpqReader.DBC;

public class LightDataStore : BaseDbcStore<uint, LightData>
{
    private readonly Dictionary<ushort, List<LightData>> storeByLightParamId = new Dictionary<ushort, List<LightData>>();
    public LightDataStore(IEnumerable<IWdcIterator> wdcIterators)
    {
        foreach (var iterator in wdcIterators)
        {
            var data = new LightData(iterator);
            Set(data.Id, data);
            if (!storeByLightParamId.TryGetValue(data.LightParamID, out var list))
                list = storeByLightParamId[data.LightParamID] = new List<LightData>();
            list.Add(data);
        }
        SortByTime();
    }
    public LightDataStore(IEnumerable<IDbcIterator> iterators)
    {
        foreach (var row in iterators)
        {
            var data = new LightData(row);
            Set(data.Id, data);
            if (!storeByLightParamId.TryGetValue(data.LightParamID, out var list))
                list = storeByLightParamId[data.LightParamID] = new List<LightData>();
            list.Add(data);
        }
        SortByTime();
    }

    // Who reads the lights of a moment looks for the two rows around it: the rows of a light have to be in the order
    // of their times, and the newer clients keep them in the order in which they were added.
    private void SortByTime()
    {
        foreach (var list in storeByLightParamId.Values)
            list.Sort(static (a, b) => a.Time.CompareTo(b.Time));
    }

    public IReadOnlyList<LightData>? GetDataByLight(ushort lightId)
    {
        if (storeByLightParamId.TryGetValue(lightId, out var list))
            return list;
        return null;
    }

    public LightDataStore()
    {
        
    }
}