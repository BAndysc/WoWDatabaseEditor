using System.Diagnostics;
using TheMaths;
using WDE.Common.MPQ;
using WDE.MpqReader.DBC;
using WDE.MpqReader.Readers;

namespace WDE.MpqReader.Structures
{
    public readonly struct WmoId : IEquatable<WmoId>
    {
        public bool Equals(WmoId other) => id == other.id;

        public override bool Equals(object? obj) => obj is WmoId other && Equals(other);

        public override int GetHashCode() => id;

        public static bool operator ==(WmoId left, WmoId right) => left.Equals(right);

        public static bool operator !=(WmoId left, WmoId right) => !left.Equals(right);

        private readonly int id;

        public WmoId(int id) => this.id = id;

        public override string ToString()
        {
            return $"WMO[{id}]";
        }
    }

    public readonly struct WorldMapObjectPlacementData
    {
        public readonly FileId WmoPath;
        public readonly Vector3 AbsolutePosition;
        public readonly Vector3 Rotation;
        public readonly CAaBox Bounds;
        public readonly WmoId Id;
        /// <summary>Which of the sets of doodads of the building this one has, on top of the first set which every one has</summary>
        public readonly ushort DoodadSet;
        /// <summary>Which of the sets of names of areas of the building this one uses</summary>
        public readonly ushort NameSet;

        public WorldMapObjectPlacementData(IBinaryReader reader, string[]? names)
        {
            var entry = reader.ReadUInt32();
            Id = new WmoId(reader.ReadInt32());
            AbsolutePosition = reader.ReadVector3();
            Rotation = reader.ReadVector3();
            Bounds = CAaBox.Read(reader);
            var flags = (MODFFlags)reader.ReadUInt16();
            // (the clients whose files have no names have no list of names at all)
            if (flags.HasFlagFast(MODFFlags.modf_entry_is_filedata_id) || names == null)
                WmoPath = entry;
            else
                WmoPath = names[entry];
            DoodadSet = reader.ReadUInt16();
            NameSet = reader.ReadUInt16();
            reader.Offset += 2; // scale, in newer clients
        }
    }
    
    public enum MDDFFlags {
        mddf_biodome = 1,                     // this sets internal flags to | 0x800 (WDOODADDEF.var0xC).
        mddf_shrubbery = 2,                   // the actual meaning of these is unknown to me. maybe biodome is for really big M2s. 6.0.1.18179 seems 
        // not to check  for this flag
        mddf_unk_4 = 0x4,                     // Legion+ᵘ
        mddf_unk_8 = 0x8,                     // Legion+ᵘ
        mddf_liquidKnown = 0x20, // Legion+ᵘ
        mddf_entry_is_filedata_id = 0x40,     // Legion+ᵘ nameId is a file data id to directly load
        mddf_unk_100 = 0x100,                 // Legion+ᵘ
    }

    public readonly struct M2Id : IEquatable<M2Id>
    {
        public bool Equals(M2Id other) => id == other.id;

        public override bool Equals(object? obj) => obj is M2Id other && Equals(other);

        public override int GetHashCode() => id;

        public static bool operator ==(M2Id left, M2Id right) => left.Equals(right);

        public static bool operator !=(M2Id left, M2Id right) => !left.Equals(right);

        private readonly int id;

        public M2Id(int id) => this.id = id;

        public override string ToString()
        {
            return $"M2[{id}]";
        }
    }

    public readonly struct M2PlacementData
    {
        public readonly FileId M2Path;
        public readonly Vector3 AbsolutePosition;
        public readonly Vector3 Rotation;
        public readonly float Scale;
        public readonly MDDFFlags Flags;
        public readonly M2Id Id;

        public M2PlacementData(IBinaryReader reader, string[]? names)
        {
            var entry = reader.ReadUInt32();
            Id = new M2Id(reader.ReadInt32());
            AbsolutePosition = reader.ReadVector3();
            Rotation = reader.ReadVector3();
            Scale = reader.ReadUInt16() / 1024.0f;
            Flags = (MDDFFlags)reader.ReadUInt16();
            if (Flags.HasFlagFast(MDDFFlags.mddf_entry_is_filedata_id) || names == null)
                M2Path = entry;
            else
                M2Path = names[entry];
        }
    }

    public readonly struct ADTSplat
    {
        public readonly uint TextureId { get; }
        public readonly uint Flags { get; }
        public readonly uint Offset { get; }
        public readonly uint Effect { get; } 

        public bool UseAlphamap => (Flags & 256) > 0;
        public bool UseAlphamapCompression => (Flags & 512) > 0;

        public ADTSplat(IBinaryReader reader)
        {
            TextureId = reader.ReadUInt32();
            Flags = reader.ReadUInt32();
            Offset = reader.ReadUInt32();
            Effect = reader.ReadUInt32();
        }
    }

    public enum AdtFlags
    {
        has_mcsh = 1,
        impass = 2,
        lq_river = 4,
        lq_ocean  = 8,
        lq_magma  = 16,
        lq_slime  = 32,
        has_mccv  = 64,
        unknown_0x80 = 128,
        do_not_fix_alpha_map = 32768,                    // "fix" alpha maps in MCAL and MCSH (4 bit alpha maps are 63*63 instead of 64*64).
        // If this flag is not set, the MCAL format *has* to be unfixed4444, otherwise UnpackAlphaShadowBits will assert.
        high_res_holes = 65536,                          // Since ~5.3 WoW uses full 64-bit to store holes for each tile if this flag is set.
    }
    
    public class AdtChunk
    {
        private readonly WdtFlags wdtFlags;
        public Vector3 BasePosition { get; }
        public float[] Heights { get; } = new float[9 * 9 + 8 * 8];
        public Vector3[] Normals { get; } = new Vector3[9 * 9 + 8 * 8];
        /// <summary>Colors painted on the ground, one for a vertex: blue, green, red and a byte which is not used.
        /// <see cref="NeutralVertexColor"/> changes nothing, brighter ones make the ground brighter. null = not painted.</summary>
        public byte[]? VertexColors { get; private set; }
        public const byte NeutralVertexColor = 127;
        private const int HasVertexColorsFlag = 0x40;
        /// <summary>The squares of a side of a chunk which can be holes</summary>
        public const int HolesInChunk = 8;
        /// <summary>Where the ground of the chunk is cut out, null when nowhere</summary>
        public bool[,]? Holes { get; } = null;
        public byte[,,]? SplatMap { get; private set; }
        public ShadowMap? ShadowMap { get; private set; } = null;
        public ADTSplat[] Splats { get; } = new ADTSplat[4];
        public uint AreaId { get; }
    
        // which layer decides what grows in each of 8x8 squares (2 bits each) and where nothing grows
        private readonly ulong groundEffectLayersLow;
        private readonly ulong groundEffectLayersHigh;
        private readonly Bitset64 groundEffectDisabled;

        private readonly int chunkFlags;
        private int nLayers;
        
        public AdtChunk(IBinaryReader reader, WdtFlags? wdtFlags, GameFilesVersion gameFilesVersion)
        {
            this.wdtFlags = wdtFlags ?? 0;
            chunkFlags = reader.ReadInt32();
            var ix = reader.ReadInt32();
            var iy = reader.ReadInt32();
            nLayers = reader.ReadInt32();
            var nDoodadRefs = reader.ReadInt32();
            var offsMCVT = 0;
            var offsMCNR = 0;
            ulong holesHighRes = 0;
            if (gameFilesVersion <= GameFilesVersion.Cataclysm_4_3_4)
            {
                offsMCVT = reader.ReadInt32();
                offsMCNR = reader.ReadInt32();                
            }
            else
            {
                holesHighRes = reader.ReadUInt64();
            }
            var offsMCLY = reader.ReadInt32();
            var offsMCRF = reader.ReadInt32();
            var offsMCAL = reader.ReadInt32();
            var sizeMCAL = reader.ReadInt32();
            var offsMCSH = reader.ReadInt32();
            var sizeMCSH = reader.ReadInt32();
            AreaId = reader.ReadUInt32();
            var nMapObjRefs = reader.ReadInt32();
            var holesLowRes = reader.ReadUInt16();

            reader.Offset += 2;
            groundEffectLayersLow = reader.ReadUInt64();
            groundEffectLayersHigh = reader.ReadUInt64();
            groundEffectDisabled = new Bitset64(reader.ReadUInt64());
            reader.Offset += 16; // skip rest of the header
            BasePosition = reader.ReadVector3();
            var offsMCCV = reader.ReadInt32();
            reader.Offset += 8; // skip rest of the header
            
            if (gameFilesVersion > GameFilesVersion.Cataclysm_4_3_4)
            {
                while (!reader.IsFinished())
                {
                    var chunkName = reader.ReadChunkName();
                    var size = reader.ReadInt32();

                    var offset = reader.Offset;

                    if (chunkName == "MCVT")
                    {
                        var partialReader = new LimitedReader(reader, size);
                        for (int i = 0; i < 9 * 9 + 8 * 8; ++i)
                            Heights[i] = partialReader.ReadFloat();   
                    }
                    else if (chunkName == "MCNR")
                    {
                        var partialReader = new LimitedReader(reader, size);
                        for (int i = 0; i < 9 * 9 + 8 * 8; ++i)
                        {
                            var x = (sbyte)partialReader.ReadByte();
                            var y = (sbyte)partialReader.ReadByte();
                            var z = (sbyte)partialReader.ReadByte();
                            Normals[i] = new Vector3(x / 127.0f, y / 127.0f, z / 127.0f);
                        }
                    }
                    else if (chunkName == "MCCV" && size >= Heights.Length * 4)
                        VertexColors = new LimitedReader(reader, size).ReadBytes(Heights.Length * 4).ToArray();

                    reader.Offset = offset + size;
                }
            }
            
            if (offsMCVT > 0)
            {
                reader.Offset = offsMCVT;
                for (int i = 0; i < 9 * 9 + 8 * 8; ++i)
                    Heights[i] = reader.ReadFloat();   
            }

            if (offsMCNR > 0)
            {
                reader.Offset = offsMCNR;
                for (int i = 0; i < 9 * 9 + 8 * 8; ++i)
                {
                    var x = (sbyte)reader.ReadByte();
                    var y = (sbyte)reader.ReadByte();
                    var z = (sbyte)reader.ReadByte();
                    Normals[i] = new Vector3(x / 127.0f, y / 127.0f, z / 127.0f);
                }
            }

            if (offsMCCV > 0 && (chunkFlags & HasVertexColorsFlag) != 0 && gameFilesVersion <= GameFilesVersion.Cataclysm_4_3_4)
            {
                reader.Offset = offsMCCV;
                VertexColors = reader.ReadBytes(Heights.Length * 4).ToArray();
            }

            if (offsMCLY > 0)
            {
                reader.Offset = offsMCLY - 4;
                int sizeMcly = reader.ReadInt32();
                LoadMCLY(new LimitedReader(reader, sizeMcly));   
            }
        
            // 8x8 squares of a chunk either way: the older chunks tell their holes by 4x4 bigger squares
            const int highResolutionHoles = 0x10000;
            if ((chunkFlags & highResolutionHoles) != 0)
            {
                if (holesHighRes != 0)
                {
                    Holes = new bool[HolesInChunk, HolesInChunk];
                    for (int hole = 0; hole < HolesInChunk * HolesInChunk; ++hole)
                        Holes[hole % HolesInChunk, hole / HolesInChunk] = (holesHighRes & (1UL << hole)) != 0;
                }
            }
            else if (holesLowRes != 0)
            {
                Holes = new bool[HolesInChunk, HolesInChunk];
                for (int hole = 0; hole < HolesInChunk * HolesInChunk; ++hole)
                {
                    int x = hole % HolesInChunk / 2, y = hole / HolesInChunk / 2;
                    Holes[hole % HolesInChunk, hole / HolesInChunk] = (holesLowRes & (1 << (y * 4 + x))) != 0;
                }
            }

            if (offsMCAL > 0)
            {
                LoadMCAL(reader, offsMCAL, sizeMCAL);
            }

            if (offsMCSH > 0 && sizeMCSH > 0)
            {
                reader.Offset = offsMCSH;
                LoadMCSH(new LimitedReader(reader, sizeMCSH));
            }
        }

        /// <summary>GroundEffectTexture of one of 8x8 squares, 0 = nothing grows there. Rows go along X, columns along Y.</summary>
        public uint GetGroundEffect(int row, int column)
        {
            int index = row * 8 + column;
            if (groundEffectDisabled[index] || Holes != null && Holes[column / 2, row / 2])
                return 0;
            int layer = (int)((index < 32 ? groundEffectLayersLow >> (index * 2) : groundEffectLayersHigh >> ((index - 32) * 2)) & 3);
            uint effect = layer < nLayers ? Splats[layer].Effect : 0;
            return effect == uint.MaxValue ? 0 : effect;
        }

        private void LoadMCSH(IBinaryReader reader)
        {
            ShadowMap = new ShadowMap();
            for (int y = 0; y < 64; ++y)
            {
                for (int x = 0; x < 64; x += 8)
                {
                    var b = reader.ReadByte();
                    ShadowMap[x + 0, y] = (b & 0b00000001) != 0;
                    ShadowMap[x + 1, y] = (b & 0b00000010) != 0;
                    ShadowMap[x + 2, y] = (b & 0b00000100) != 0;
                    ShadowMap[x + 3, y] = (b & 0b00001000) != 0;
                    ShadowMap[x + 4, y] = (b & 0b00010000) != 0;
                    ShadowMap[x + 5, y] = (b & 0b00100000) != 0;
                    ShadowMap[x + 6, y] = (b & 0b01000000) != 0;
                    ShadowMap[x + 7, y] = (b & 0b10000000) != 0;
                }
            }
        }
        
        private void LoadMCLY(IBinaryReader reader)
        {
            int splatId = 0;
            while (!reader.IsFinished())
            {
                Splats[splatId++] = new ADTSplat(reader);
            }
            nLayers = splatId;
        }
        
        private void LoadMCAL(IBinaryReader reader, int offsMCAL, int sizeMCAL)
        {
            SplatMap = new byte[64, 64, nLayers];
            int k = 0;
            for (int i = 0; i < nLayers; ++i)
            {
                if (!Splats[i].UseAlphamap)
                    continue;

                reader.Offset = offsMCAL + (int)Splats[i].Offset;
                uint length = i < nLayers - 1 ? Splats[i + 1].Offset - Splats[i].Offset : (uint)sizeMCAL - Splats[i].Offset;

                if (Splats[i].UseAlphamapCompression)
                {
                    int offO = 0;

                    while (offO < 4096)
                    {
                        // fill or copy mode
                        byte b = reader.ReadByte();
                    
                        bool fill = (b & 0x80) > 0;
                        int n = b & 0x7F;
                        if (n == 0)
                            break;
                        
                        b = reader.ReadByte();
                    
                        for (int kk = 0; kk < n && offO < 4096; kk++)
                        {
                            SplatMap[offO % 64, offO / 64, k] = b;
                            offO++;
                            if (!fill)
                            {
                                if (kk < n - 1)
                                    b = reader.ReadByte();
                            }
                        }
                    }
                }
                else if (wdtFlags.HasFlagFast(WdtFlags.AdtHasBigAlpha) || wdtFlags.HasFlagFast(WdtFlags.AdtHasHeightTexturing)) // 4096 uncompressed mode
                {
                    for (int y = 0; y < 64; ++y)
                    {
                        for (int x = 0; x < 64; ++x)
                        {
                            SplatMap[x, y, k] = reader.ReadByte();
                        }
                    }
                }
                else //if (length != 4096) // if 2048 uncompressed mode
                {
                    for (int y = 0; y < 64; ++y)
                    {
                        for (int x = 0; x < 64; x += 2)
                        {
                            var val = reader.ReadByte();
                            SplatMap[x, y, k] = (byte)((val & 0xF) * 0x10);
                            SplatMap[x + 1, y, k] = (byte)(((val >> 4) & 0xF) * 0x10);
                        }
                    }

                    if ((chunkFlags & 0x8000) == 0) // Do not fix alpha map flag
                    {
                        for (int j = 0; j < 64; ++j)
                        {
                            SplatMap[j, 63, k] = SplatMap[j, 62, k];
                            SplatMap[63, j, k] = SplatMap[62, j, k];
                        }
                        SplatMap[63, 63, k] = SplatMap[62, 62, k];
                    }
                }

                ++k;
            }
        }

        public void LoadObjPart(IBinaryReader reader)
        {
            while (!reader.IsFinished())
            {
                var chunkName = reader.ReadChunkName();
                var size = reader.ReadInt32();

                var offset = reader.Offset;

                var partialReader = new LimitedReader(reader, size);

                if (chunkName == "MCSH")
                {
                    LoadMCSH(partialReader);
                }
                else if (chunkName == "MCAL")
                {
                    LoadMCAL(partialReader, 0, partialReader.Size);
                }
                else if (chunkName == "MCLY")
                {
                    LoadMCLY(partialReader);
                }
                
                reader.Offset = offset + size;
            }
        }
        
        public void LoadTexPart(IBinaryReader reader)
        {
            while (!reader.IsFinished())
            {
                var chunkName = reader.ReadChunkName();
                var size = reader.ReadInt32();

                var offset = reader.Offset;

                var partialReader = new LimitedReader(reader, size);

                if (chunkName == "MCSH")
                {
                    LoadMCSH(partialReader);
                }
                else if (chunkName == "MCAL")
                {
                    LoadMCAL(partialReader, 0, partialReader.Size);
                }
                else if (chunkName == "MCLY")
                {
                    LoadMCLY(partialReader);
                }
                
                reader.Offset = offset + size;
            }
        }
    }

    public struct FastAdtAreaTable
    {
        public ushort[,] AreaIds { get; } = new ushort[16, 16];
        public bool AllAreasAreSame { get; } = true; 
        public FastAdtAreaTable(IBinaryReader reader)
        {
            int y = 0;
            int x = 0;
            ushort? prevArea = null;
            while (!reader.IsFinished())
            {
                var chunkName = reader.ReadChunkName();
                var size = reader.ReadInt32();

                var offset = reader.Offset;

                if (chunkName == "MCNK")
                {
                    AreaIds[y, x] = ReadChunkAreaId(reader);
                    if (prevArea.HasValue && prevArea != AreaIds[y, x])
                        AllAreasAreSame = false;
                    prevArea = AreaIds[y, x];

                    x++;
                    if (x == 16)
                    {
                        x = 0;
                        y++;
                    }
                }
            
                reader.Offset = offset + size;
            }
        }

        private ushort ReadChunkAreaId(IBinaryReader reader)
        {
            reader.Offset += 0x34; // skip part of the header
            return (ushort)reader.ReadUInt32(); // ushort is enough even in 9.X
        }
    }

    // memory optimized storage for wow shadow map (64 x 64 bits)
    public class ShadowMap
    {
        private ulong[] rows = new ulong[64];

        public bool this[int y, int x]
        {
            get
            {
                var row = rows[y];
                return (row & ((ulong)1 << x)) > 0;
            }
            set
            {
                var row = rows[y];
                if (value)
                    row |= (ulong)1 << x;
                else
                    row &= ~((ulong)1 << x);
                rows[y] = row;
            }
        }
    }

    // optimized bitset
    public struct Bitset64
    {
        private ulong b0;
        public bool this[int v] => (b0 & (1UL << v)) != 0;

        public Bitset64(ulong val)
        {
            b0 = val;
        }
        
        internal void SetByte(byte b, int index)
        {
            b0 &= ~(0b11111111UL << (index * 8));
            b0 |= (ulong)(b) << (index * 8);
        }
        
        public bool Equals(Bitset64 other)
        {
            return b0 == other.b0;
        }

        public override bool Equals(object? obj)
        {
            return obj is Bitset64 other && Equals(other);
        }

        public override int GetHashCode()
        {
            return b0.GetHashCode();
        }

        public static bool operator ==(Bitset64 left, Bitset64 right)
        {
            return left.Equals(right);
        }

        public static bool operator !=(Bitset64 left, Bitset64 right)
        {
            return !left.Equals(right);
        }

        public static Bitset64 Empty { get; } = new() { b0 = 0 };
        public static Bitset64 Full { get; } = new() { b0 = 0xFFFFFFFFFFFFFFFFUL };
    }

    public class MH2OLiquidChunk
    {
        public bool IsActive => LayerCount > 0;
        public uint LayerCount { get; }
        public MH2OLiquidInstance[]? LiquidInstances { get; }
        public MH2OChunkAttributes[]? ChunkAttributes { get; }

        public MH2OLiquidChunk(IBinaryReader reader, LiquidObjectStore liquidObjectStore, LiquidTypeStore liquidTypeStore, LiquidMaterialStore liquidMaterialStore)
        {
            var offsetInstances = reader.ReadInt32();
            LayerCount = reader.ReadUInt32();
            var offsetAttributes = reader.ReadInt32();

            if (LayerCount > 0)
            {
                Debug.Assert(offsetInstances > 0);

                reader.Offset = offsetInstances;
                LiquidInstances = new MH2OLiquidInstance[LayerCount];
                for (int i = 0; i < LayerCount; i++)
                    LiquidInstances[i] = new MH2OLiquidInstance(reader, liquidObjectStore, liquidTypeStore, liquidMaterialStore);

                if (offsetAttributes > 0)
                {
                    reader.Offset = offsetAttributes;
                    ChunkAttributes = new MH2OChunkAttributes[LayerCount]; // not 1 per layer ?
                    for (int i = 0; i < LayerCount; i++)
                        ChunkAttributes[i] = new MH2OChunkAttributes(reader);
                }
            }
        }
    }

    public readonly struct MH2OLiquidInstance
    {
        public readonly ushort LiquidTypeId; // LiquidType.dbc
        public readonly ushort LiquidVertexFormat; // LiquidVertexFormat if wrath, liquid_object_or_lvf if cata+
        public readonly float MinHeightLevel;
        public readonly float MaxHeightLevel;
        public readonly byte X_Offset;
        public readonly byte Y_Offset;
        public readonly byte Width;
        public readonly byte Height;
        private readonly int OffsetExistsBitmap;
        private readonly int OffsetVertexData;
        public readonly Bitset64 RenderBitArray;

        public int X_Vertices => Width + 1;
        public int Y_Vertices => Height + 1;
        public bool IsSingleHeight => Math.Abs(MinHeightLevel - MaxHeightLevel) < float.Epsilon;

        public readonly float[]? HeightMap; // = new float[9 * 9];
        // not used yet
        // public readonly float[] Depth = new float[9 * 9];
        // public readonly Vector2[] TexCoords = new Vector2[9 * 9];

        public unsafe MH2OLiquidInstance(IBinaryReader reader, LiquidObjectStore liquidObjectStore, LiquidTypeStore liquidTypeStore, LiquidMaterialStore liquidMaterialStore)
        {
            LiquidTypeId = reader.ReadUInt16();
            LiquidVertexFormat = reader.ReadUInt16();
            MinHeightLevel = reader.ReadFloat();
            MaxHeightLevel = reader.ReadFloat();
            X_Offset = reader.ReadByte();
            Y_Offset = reader.ReadByte();
            Width = reader.ReadByte();
            Height = reader.ReadByte();
            OffsetExistsBitmap = reader.ReadInt32();
            OffsetVertexData = reader.ReadInt32();
            HeightMap = null;

            if (LiquidVertexFormat > 42)
            {
                if (!liquidObjectStore.TryGetValue(LiquidVertexFormat, out var liquidObject))
                {
                    throw new Exception("Unknown water format: " + LiquidVertexFormat);
                }

                if (!liquidTypeStore.TryGetValue(liquidObject->LiquidTypeId, out var liquidType))
                {
                    throw new Exception("Unknown liquid type id: " + liquidObject->LiquidTypeId);
                }

                if (!liquidMaterialStore.TryGetValue((int)liquidType.MaterialId, out var liquidMaterial))
                {
                    throw new Exception("Unknown liquid material id: " + liquidType.MaterialId);
                }

                LiquidVertexFormat = (ushort)liquidMaterial->LVF;
            }
            else if (LiquidVertexFormat == 42)
                LiquidVertexFormat = 2;

            var oldOffset = reader.Offset;

            RenderBitArray = Bitset64.Full;
            if (OffsetExistsBitmap > 0) 
            {
                RenderBitArray = Bitset64.Empty;
                
                var bytesCount = (Width * Height + 7) / 8;
                reader.Offset = OffsetExistsBitmap;
                for (int i = 0; i < bytesCount; i++)
                    RenderBitArray.SetByte(reader.ReadByte(), i);
            }

            if (OffsetVertexData == 0 && LiquidTypeId != 2) // if offset = 0 and liquidType ≠ 2, then let LVF = 2, i.e. some ocean shit
                LiquidVertexFormat = 2;

            if (OffsetVertexData > 0)
            {
                reader.Offset = OffsetVertexData;

                if (LiquidVertexFormat == 0 || LiquidVertexFormat == 1 || LiquidVertexFormat == 3)
                {
                    HeightMap = new float[X_Vertices * Y_Vertices];
                    for (int y = 0; y < Y_Vertices; ++y)
                        for (int x = 0; x < X_Vertices; ++x)
                            HeightMap[y * X_Vertices + x] = reader.ReadFloat();
                }

                // not used yet
                // if (LiquidVertexFormat == 1 || LiquidVertexFormat == 3)
                // {
                //     for (int z = 0; z < Y_Vertices; ++z)
                //         for (int x = 0; x < X_Vertices; ++x)
                //         {
                //             TexCoords[z * X_Vertices + x].X = reader.ReadUInt16() / 255;
                //             TexCoords[z * X_Vertices + x].Y = reader.ReadUInt16() / 255;
                //         }
                // }
                //
                // if (LiquidVertexFormat == 0 || LiquidVertexFormat == 2 || LiquidVertexFormat == 3)
                // {
                //     for (int z = 0; z < Y_Vertices; ++z)
                //         for (int x = 0; x < X_Vertices; ++x)
                //             Depth[z * X_Vertices + x] = reader.ReadByte() / 255;
                // }
            }

            reader.Offset = oldOffset;
        }

        public readonly struct UvMapEntry
        {
            public readonly ushort X;
            public readonly ushort Y;

            public UvMapEntry(IBinaryReader reader)
            {
                X = reader.ReadUInt16();
                Y = reader.ReadUInt16();
            }
        }
    }
    
    public readonly struct MH2OChunkAttributes
    {
        public readonly Bitset64 Fishable;
        public readonly Bitset64 Deep;

        public MH2OChunkAttributes(IBinaryReader reader)
        {
            Fishable = new Bitset64(reader.ReadUInt64());
            Deep = new Bitset64(reader.ReadUInt64());
        }
    }    

    public struct SMChunkInfo
    {
        public uint Offset { get; set; }
        public uint Size { get; set; }

        public SMChunkInfo(IBinaryReader reader)
        {
            Offset = reader.ReadUInt32();
            Size = reader.ReadUInt32();
            reader.ReadUInt32(); // flags always 0
            reader.ReadUInt32(); // padding
        }
    }

    public readonly struct AdtTextureHeight
    {
        public const int SizeInFile = 16;

        public readonly uint Flags;
        public readonly float Scale;
        public readonly float Offset;

        public AdtTextureHeight(IBinaryReader reader)
        {
            Flags = reader.ReadUInt32();
            Scale = reader.ReadFloat();
            Offset = reader.ReadFloat();
            reader.ReadUInt32();
        }
    }

    public class ADT
    {
        public FileId[] Textures { get; private set; } = Array.Empty<FileId>();
        /// <summary>The height texture of each of <see cref="Textures"/> where the client names it (the clients whose
        /// files have no names; an empty one = none), null = it is found by the name of the texture.</summary>
        public FileId[]? HeightTextures { get; private set; }
        /// <summary>How the height of each of <see cref="Textures"/> counts where the layers of the ground meet (since
        /// Mists of Pandaria), null = the layers just fade one into another.</summary>
        public AdtTextureHeight[]? TextureHeights { get; }
        public WorldMapObjectPlacementData[] WorldMapObjects { get; }
        public M2PlacementData[] M2Objects { get; }
        public SMChunkInfo[] ChunkInfo { get; } = new SMChunkInfo[16 * 16];
        public AdtChunk[] Chunks { get; } = new AdtChunk[16 * 16];
        public bool HasLiquid { get; } = false;
        public MH2OLiquidChunk[] MH2OLiquidChunks { get; } = new MH2OLiquidChunk[16 * 16];

        public ADT(GameFilesVersion version, IBinaryReader reader, IBinaryReader? readerTex, IBinaryReader? readerObj, IBinaryReader? readerLod, WdtFlags? wdtFlags,
            LiquidObjectStore liquidObjectStore, LiquidTypeStore liquidTypeStore, LiquidMaterialStore liquidMaterialStore)
        {
            string[]? worldMapObjectsIds = null;
            string[]? m2Ids = null;
            Dictionary<int, string>? wmosNameOffsets = null;
            Dictionary<int, string>? m2NameOffsets = null;
            int chunkId = 0;
            while (!reader.IsFinished())
            {
                var chunkName = reader.ReadChunkName();
                var size = reader.ReadInt32();

                var offset = reader.Offset;

                var partialReader = new LimitedReader(reader, size);

                if (chunkName == "MTEX")
                    Textures = ToFiles(ChunkedUtils.ReadZeroTerminatedStringArrays(partialReader, false, out _));
                else if (chunkName == "MCIN")
                {
                    for (int i = 0; i < 16 * 16; ++i)
                        ChunkInfo[i] = new SMChunkInfo(partialReader);
                    Debug.Assert(partialReader.IsFinished());
                }
                else if (chunkName == "MWMO")
                    ChunkedUtils.ReadZeroTerminatedStringArrays(partialReader, true, out wmosNameOffsets);
                else if (chunkName == "MWID")
                    worldMapObjectsIds = ReadNameOffsets(partialReader, wmosNameOffsets);
                else if (chunkName == "MODF")
                    WorldMapObjects = ReadWorldMapObjectPlacementData(partialReader, worldMapObjectsIds);
                else if (chunkName == "MMDX")
                    ChunkedUtils.ReadZeroTerminatedStringArrays(partialReader, true, out m2NameOffsets);
                else if (chunkName == "MMID")
                    m2Ids = ReadNameOffsets(partialReader, m2NameOffsets);
                else if (chunkName == "MDDF")
                    M2Objects = ReadM2PlacementData(partialReader, m2Ids);
                else if (chunkName == "MH2O")
                {
                    HasLiquid = true;
                    for (int i = 0; i < 16 * 16; ++i)
                    {
                        partialReader.Offset = 12 * i;
                        MH2OLiquidChunks[i] = new MH2OLiquidChunk(partialReader, liquidObjectStore, liquidTypeStore, liquidMaterialStore);
                    }
                    // MH2OLiquidChunks[LiquidChunkId++] = new MH2OLiquidChunk(partialReader);
                }
                else if (chunkName == "MCNK")
                {
                    if (version == GameFilesVersion.Wrath_3_3_5a)
                    {
                        Debug.Assert(ChunkInfo[chunkId].Offset == offset - 8);
                        Debug.Assert(ChunkInfo[chunkId].Size == size + 8);
                    }
                    Chunks[chunkId++] = new AdtChunk(partialReader, wdtFlags, version);
                }
            
                reader.Offset = offset + size;
            }

            if (readerLod != null)
            {
                while (!readerLod.IsFinished())
                {
                    var chunkName = readerLod.ReadChunkName();
                    var size = readerLod.ReadInt32();

                    var offset = readerLod.Offset;
                    var partialReader = new LimitedReader(readerLod, size);

                    if (chunkName == "MLVH")
                    {
                        float[] heights = new float[129 * 129 + 128 * 128];
                        for (int i = 0; i < 129 * 129 + 128 * 128; ++i)
                            heights[i] = partialReader.ReadFloat();

                        for (int chunkY = 0; chunkY < 16; ++chunkY)
                        {
                            for (int chunkX = 0; chunkX < 16; ++chunkX)
                            {
                                chunkId = chunkY * 16 + chunkX;
                                float baseHeight = Chunks[chunkId].BasePosition.Z;
                                for (int i = 0; i < 9; ++i)
                                {
                                    int globalY = chunkY * 8 + i;
                                    for (int j = 0; j < 9; ++j)
                                    {
                                        int globalX = chunkX * 8 + j;

                                        int globalIndex = globalY * 129 + globalX;
                                        Chunks[chunkId].Heights[i * (9 + 8) + j] = heights[globalIndex] - baseHeight;
                                    }
                                }
                                
                                // inside
                                for (int i = 0; i < 8; ++i)
                                {
                                    int globalY = chunkY * 8 + i;
                                    for (int j = 0; j < 8; ++j)
                                    {
                                        int globalX = chunkX * 8 + j;

                                        int globalIndex = 129 * 129 + globalY * 128 + globalX;
                                        Chunks[chunkId].Heights[9 + i * (9 + 8) + j] = heights[globalIndex] - baseHeight;
                                    }
                                }
                            }
                        }
                    }
                    
                    readerLod.Offset = offset + size;
                }
            }
            
            if (readerTex != null)
            {
                chunkId = 0;
                while (!readerTex.IsFinished())
                {
                    var chunkName = readerTex.ReadChunkName();
                    var size = readerTex.ReadInt32();

                    var offset = readerTex.Offset;

                    var partialReader = new LimitedReader(readerTex, size);

                    if (chunkName == "MTEX")
                        Textures = ToFiles(ChunkedUtils.ReadZeroTerminatedStringArrays(partialReader, false, out _));
                    else if (chunkName == "MDID")
                        Textures = ReadFiles(partialReader);
                    else if (chunkName == "MHID")
                        HeightTextures = ReadFiles(partialReader);
                    else if (chunkName == "MTXP")
                    {
                        TextureHeights = new AdtTextureHeight[size / AdtTextureHeight.SizeInFile];
                        for (int i = 0; i < TextureHeights.Length; ++i)
                            TextureHeights[i] = new AdtTextureHeight(partialReader);
                    }
                    else if (chunkName == "MCNK")
                        Chunks[chunkId++].LoadTexPart(partialReader);
            
                    readerTex.Offset = offset + size;
                }
            }

            if (readerObj != null)
            {
                chunkId = 0;
                while (!readerObj.IsFinished())
                {
                    var chunkName = readerObj.ReadChunkName();
                    var size = readerObj.ReadInt32();

                    var offset = readerObj.Offset;

                    var partialReader = new LimitedReader(readerObj, size);

                    if (chunkName == "MWMO")
                        ChunkedUtils.ReadZeroTerminatedStringArrays(partialReader, true, out wmosNameOffsets);
                    else if (chunkName == "MWID")
                        worldMapObjectsIds = ReadNameOffsets(partialReader, wmosNameOffsets);
                    else if (chunkName == "MODF")
                        WorldMapObjects = ReadWorldMapObjectPlacementData(partialReader, worldMapObjectsIds);
                    else if (chunkName == "MMDX")
                        ChunkedUtils.ReadZeroTerminatedStringArrays(partialReader, true, out m2NameOffsets);
                    else if (chunkName == "MMID")
                        m2Ids = ReadNameOffsets(partialReader, m2NameOffsets);
                    else if (chunkName == "MDDF")
                        M2Objects = ReadM2PlacementData(partialReader, m2Ids);
            
                    readerObj.Offset = offset + size;
                }
            }
        }

        private static FileId[] ToFiles(string[] names)
        {
            var files = new FileId[names.Length];
            for (int i = 0; i < names.Length; ++i)
                files[i] = names[i];
            return files;
        }

        // a list of numbers of files: 0 = none
        private static FileId[] ReadFiles(LimitedReader reader)
        {
            var files = new FileId[reader.Size / 4];
            for (int i = 0; i < files.Length; ++i)
                files[i] = reader.ReadUInt32() is var file && file != 0 ? new FileId(file) : new FileId("");
            return files;
        }

        private M2PlacementData[] ReadM2PlacementData(LimitedReader reader, string[]? names)
        {
            int i = 0;
            M2PlacementData[] data = new M2PlacementData[reader.Size / 0x24];
            while (!reader.IsFinished())
            {
                data[i++] = new M2PlacementData(reader, names);
            }
            return data;
        }
    
        private WorldMapObjectPlacementData[] ReadWorldMapObjectPlacementData(LimitedReader reader, string[]? names)
        {
            int i = 0;
            WorldMapObjectPlacementData[] data = new WorldMapObjectPlacementData[reader.Size / 0x40];
            while (!reader.IsFinished())
            {
                data[i++] = new WorldMapObjectPlacementData(reader, names);
            }
            return data;
        }

        private string[] ReadNameOffsets(LimitedReader reader, Dictionary<int,string>? wmosNameOffsets)
        {
            Debug.Assert(wmosNameOffsets != null);
            int i = 0;
            string[] names = new string[reader.Size / 4];
            while (!reader.IsFinished())
            {
                names[i++] = wmosNameOffsets[reader.ReadInt32()];
            }

            return names;
        }
    }
}
