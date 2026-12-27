namespace WDE.MpqReader.Structures;

/// <summary>The skins of a model with fewer triangles: they are made of the vertices of the first skin.</summary>
public static class SimplerSkin
{
    /// <summary>The triangles of the parts of the first skin in a simpler one, as indices to the vertices of the first
    /// skin. A part which the simpler skin leaves out has none. Null if the skin has something which the first has not.</summary>
    public static ushort[][]? TryMatch(in M2Skin first, in M2Skin simpler)
    {
        var places = new Dictionary<ushort, ushort>(first.Vertices.Length);
        for (int i = 0; i < first.Vertices.Length; ++i)
            places.TryAdd(first.Vertices[i], (ushort)i);

        var parts = new ushort[first.SubMeshes.Length][];
        var used = new HashSet<int>();
        for (int part = 0; part < parts.Length; ++part)
        {
            int other = PartDrawnLike(in first, part, in simpler);
            if (other < 0)
            {
                parts[part] = Array.Empty<ushort>();
                continue;
            }

            var section = simpler.SubMeshes[other];
            int start = section.indexStart | (section.Level << 16);
            int count = Math.Min(section.indexCount, simpler.Indices.Length - start);
            if (count <= 0)
                return null;
            var indices = new ushort[count];
            for (int i = 0; i < count; ++i)
            {
                if (!places.TryGetValue(simpler.Vertices[simpler.Indices[start + i]], out indices[i]))
                    return null;
            }
            parts[part] = indices;
            used.Add(other);
        }

        // something which would be missing from afar
        for (int i = 0; i < simpler.Batches.Length; ++i)
            if (!used.Contains(simpler.Batches[i].skinSectionIndex))
                return null;
        return used.Count == 0 ? null : parts;
    }

    // the parts can be in another order: the same one is what is drawn with the same material and textures
    private static int PartDrawnLike(in M2Skin first, int part, in M2Skin simpler)
    {
        for (int i = 0; i < first.Batches.Length; ++i)
        {
            if (first.Batches[i].skinSectionIndex != part)
                continue;
            int found = -1;
            for (int j = 0; j < simpler.Batches.Length; ++j)
            {
                if (simpler.Batches[j].skinSectionIndex >= simpler.SubMeshes.Length ||
                    simpler.Batches[j].materialIndex != first.Batches[i].materialIndex ||
                    simpler.Batches[j].textureLookupId != first.Batches[i].textureLookupId ||
                    simpler.SubMeshes[simpler.Batches[j].skinSectionIndex].skinSectionId != first.SubMeshes[part].skinSectionId)
                    continue;
                // of several which are drawn alike it is the one at the same place
                if (found < 0 || simpler.Batches[j].skinSectionIndex == part)
                    found = simpler.Batches[j].skinSectionIndex;
            }
            return found;
        }
        return -1;
    }
}
