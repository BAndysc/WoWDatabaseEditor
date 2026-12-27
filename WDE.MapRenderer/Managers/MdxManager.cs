using System.Collections;
using System.Runtime.InteropServices;
using System.Text;
using TheEngine.Resources;
using TheEngine;
using TheEngine.Coroutines;
using TheEngine.Data;
using TheEngine.Entities;
using TheEngine.Handles;
using TheEngine.Interfaces;
using TheMaths;
using Veldrid;
using WDE.Common.MPQ;
using WDE.MpqReader.DBC;
using WDE.MpqReader.Readers;
using WDE.MpqReader.Structures;
using IInputManager = TheEngine.Interfaces.IInputManager;
using Pipeline = TheEngine.Resources.Pipeline;

// ReSharper disable InconsistentNaming

namespace WDE.MapRenderer.Managers
{
    enum ModelVertexShader
    {
        Diffuse_T1,
        Diffuse_Env,
        Diffuse_T1_T2,
        Diffuse_T1_Env,
        Diffuse_Env_T1,
        Diffuse_Env_Env,
        Diffuse_T1_Env_T1,
        Diffuse_T1_T1,
        Diffuse_T1_T1_T1,
        Diffuse_EdgeFade_T1,
        Diffuse_T2,
        Diffuse_T1_Env_T2,
        Diffuse_EdgeFade_T1_T2,
        Diffuse_EdgeFade_Env,
        Diffuse_T1_T2_T1,
        Diffuse_T1_T2_T3,
        Color_T1_T2_T3,
        BW_Diffuse_T1,
        BW_Diffuse_T1_T2,
        
        Diffuse_T2_Wrath,
        Diffuse_Env_T2_Wrath,
    };
    
    enum ModelPixelShader
    {
        Opaque,
        Mod,
        Opaque_Mod,
        Opaque_Mod2x,
        Opaque_Mod2xNA,
        Opaque_Opaque,
        Mod_Mod,
        Mod_Mod2x,
        Mod_Add,
        Mod_Mod2xNA,
        Mod_AddNA,
        Mod_Opaque,
        Opaque_Mod2xNA_Alpha,
        Opaque_AddAlpha,
        Opaque_AddAlpha_Alpha,
        Opaque_Mod2xNA_Alpha_Add,
        Mod_AddAlpha,
        Mod_AddAlpha_Alpha,
        Opaque_Alpha_Alpha,
        Opaque_Mod2xNA_Alpha_3s,
        Opaque_AddAlpha_Wgt,
        Mod_Add_Alpha,
        Opaque_ModNA_Alpha,
        Mod_AddAlpha_Wgt,
        Opaque_Mod_Add_Wgt,
        Opaque_Mod2xNA_Alpha_UnshAlpha,
        Mod_Dual_Crossfade,
        Opaque_Mod2xNA_Alpha_Alpha,
        Mod_Masked_Dual_Crossfade,
        Opaque_Alpha,
        Guild,
        Guild_NoBorder,
        Guild_Opaque,
        Mod_Depth,
        Illum,
        Mod_Mod_Mod_Const,
        Mod_Mod_Depth,

        Wrath_Opaque = 50,
        Wrath_Opaque_Opaque,
        Wrath_Opaque_Mod,
        Wrath_Opaque_Mod2x,
        Wrath_Opaque_Mod2xNA,
        Wrath_Opaque_Add,
        Wrath_Opaque_AddNA,
        Wrath_Opaque_AddAlpha,
        Wrath_Opaque_AddAlpha_Alpha,
        Wrath_Opaque_Mod2xNA_Alpha,
        Wrath_Mod,
        Wrath_Mod_Opaque,
        Wrath_Mod_Mod,
        Wrath_Mod_Mod2x,
        Wrath_Mod_Mod2xNA,
        Wrath_Mod_Add,
        Wrath_Mod_AddNA,
        Wrath_Mod2x,
        Wrath_Mod2x_Mod,
        Wrath_Mod2x_Mod2x,
        Wrath_Add,
        Wrath_Add_Mod,
        Wrath_Fade,
        Wrath_Decal
    };

    public struct MdxBatchData
    {
        public int colorIndex;
        public int textureTransformIndex;
        public int textureTransformIndex2;
        public int geoset;
        public bool activeByDefault;
        public M2 model;
        public M2Blend blend;
        public bool twoSided;
        // order of the batches which are blended: lower planes are behind
        public int priorityPlane;
        public int layer;
        public bool unlit;
        /// <summary>Set when the batch is painted on the ground instead of being drawn</summary>
        public Effects.GroundPictureShape? groundPicture;
        public ITexture? groundTexture;
    }

    // where the texture coordinates of a batch's texture come from; same values as in m2.vert
    internal enum M2TexCoordSource
    {
        Uv1 = 0,
        Uv2 = 1,
        /// <summary>Reflection: depends on the angle the surface is seen at</summary>
        Environment = 2,
        /// <summary>The same coordinates as the first texture, with its movement</summary>
        First = 3
    }
    
    public partial class MdxManager : System.IDisposable
    {
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        public struct MdxMaterialData
        {
            // NOTE: field order MUST match struct MaterialData in m2.frag/m2.vert.
            // Under Vulkan the struct is uploaded as a raw byte blob, so the GPU reads
            // each field by byte offset, not by name. mesh_color (vec4) is declared LAST
            // in the shader, so it must be last here too.
            public float alphaTest;
            public float notSupported;
            public float highlight;
            public int unlit;
            public int pixel_shader;
            public int translucent;
            public BindlessTextureId texture1Index;
            public BindlessTextureId texture2Index;
            public BindlessTextureId texture3Index;
            public BindlessTextureId texture4Index;
            public int uvSources; // M2TexCoordSource of the textures 1-3, 2 bits each
            public int flags; // see MdxMaterialFlags; bits 8+: M2FogMode
            public Vector4 mesh_color;
        };

        // same values as in m2.frag / m2.vert
        [Flags]
        internal enum MdxMaterialFlags
        {
            None = 0,
            /// <summary>Not blended: a fade is drawn as a pattern of holes</summary>
            Solid = 1,
            /// <summary>Part of the sky: behind everything, neither lit nor in the fog</summary>
            Sky = 2,
            /// <summary>The color is already multiplied by the opacity</summary>
            Premultiplied = 4,
            /// <summary>Vanishes where the surface turns away from the camera</summary>
            EdgeFade = 8
        }

        // color which the fog adds, so that a blended surface vanishes in it
        internal enum M2FogMode
        {
            SceneColor = 0,
            Black = 1,
            White = 2,
            Gray = 3,
            None = 4,
            Premultiplied = 5
        }

        private const int MaxBatchTextures = 4;

        public class MdxInstance
        {
            public IMesh mesh;
            public (Material material, int submesh, MdxBatchData batch)[] materials;
            public M2 model;
            public float scale = 1;
            /// <summary>How many times the mesh has all of its parts once more, each time with fewer triangles: the part
            /// i of the n-th simpler look is the part i + n * <see cref="partsOfLook"/></summary>
            public int simplerLooks;
            public int partsOfLook;
            public FileId fileId;
            public uint displayId;
            private bool? hasAnimations;
            public List<(M2AttachmentType, MdxInstance)>? attachments;
            /// <summary>Not an item at a place of the body but a part of the body itself, which moves by its bones</summary>
            public bool skinnedByOwner;

            public bool HasAnimations
            {
                get
                {
                    if (hasAnimations.HasValue)
                        return hasAnimations.Value;
                    
                    if (model.sequences.Length == 0)
                        return false;

                    if (model.bones.Length == 0 && model.ColorSlotCount == 0 && model.texture_transforms.Length == 0)
                        return false;

                    model.bones.LoadAnimation(0);

                    bool anyHas = false;
                    for (int boneIndex = 0; boneIndex < model.bones.Length; ++boneIndex)
                    {
                        if (model.bones[boneIndex].translation.Length > 0 &&
                            model.bones[boneIndex].translation.Timestamps(0).Length > 0)
                        {
                            anyHas  = true;
                            break;
                        }
                        if (model.bones[boneIndex].rotation.Length > 0 &&
                            model.bones[boneIndex].rotation.Timestamps(0).Length > 0)
                        {
                            anyHas  = true;
                            break;
                        }
                        if (model.bones[boneIndex].scale.Length > 0 &&
                            model.bones[boneIndex].scale.Timestamps(0).Length > 0)
                        {
                            anyHas  = true;
                            break;
                        }
                    }

                    for (int colorIndex = 0; colorIndex < model.colors.Length; ++colorIndex)
                    {
                        if (model.colors[colorIndex].color.Length > 0 && model.colors[colorIndex].color.Timestamps(0).Length > 0)
                        {
                            anyHas = true;
                            break;
                        }
                        if (model.colors[colorIndex].alpha.Length > 0 && model.colors[colorIndex].alpha.Timestamps(0).Length > 0)
                        {
                            anyHas = true;
                            break;
                        }
                    }

                    // most models have only weights which are always 1
                    for (int weightIndex = 0; weightIndex < model.textureWeights.Length && !anyHas; ++weightIndex)
                    {
                        ref readonly var weight = ref model.textureWeights[weightIndex].weight;
                        if (weight.Length == 0)
                            continue;
                        ref readonly var keys = ref weight.Values(0);
                        for (int key = 0; key < keys.Length; ++key)
                            anyHas |= keys[key].Value < 0.999f;
                    }

                    for (int textureTransformIndex = 0; textureTransformIndex < model.texture_transforms.Length; ++textureTransformIndex)
                    {
                        if (model.texture_transforms[textureTransformIndex].translation.Length > 0 &&
                            model.texture_transforms[textureTransformIndex].translation.Timestamps(0).Length > 0)
                        {
                            anyHas = true;
                            break;
                        }
                        if (model.texture_transforms[textureTransformIndex].rotation.Length > 0 &&
                            model.texture_transforms[textureTransformIndex].rotation.Timestamps(0).Length > 0)
                        {
                            anyHas = true;
                            break;
                        }
                        if (model.texture_transforms[textureTransformIndex].scaling.Length > 0 &&
                            model.texture_transforms[textureTransformIndex].scaling.Timestamps(0).Length > 0)
                        {
                            anyHas = true;
                            break;
                        }
                    }

                    hasAnimations = anyHas;
                    return  anyHas;
                }
            }
        }

        private class M2WithSkin
        {
            public M2 m2;
            public M2Skin skin;
            public List<M2Skin> simplerSkins = new();
        }

        private class InternalMesh
        {
            public IMesh mesh;
            public M2 m2;
            public M2Skin skin;
            public int simplerLooks;
        }

        private Dictionary<FileId, WeakReference<M2WithSkin>?> m2s = new();
        private Dictionary<FileId, Task<M2WithSkin?>> m2sCurrentlyLoaded = new();
        
        private Dictionary<FileId, WeakReference<InternalMesh>?> internalMeshes = new();
        private Dictionary<FileId, Task<InternalMesh?>> internalMeshesCurrentlyLoaded = new();
        
        private Dictionary<FileId, WeakReference<MdxInstance>?> meshes = new();
        private Dictionary<FileId, Task<MdxInstance?>> meshesCurrentlyLoaded = new();
        private Dictionary<uint, WeakReference<MdxInstance>?> creaturemeshes = new();
        private Dictionary<uint, Task<(MdxInstance?, WmoManager.WmoInstance?)?>> gameObjectMeshesCurrentlyLoaded = new();
        private Dictionary<uint, (WeakReference<MdxInstance>?, WeakReference<WmoManager.WmoInstance>?)?> gameObjectmeshes = new();
        private Dictionary<uint, Task<MdxInstance?>> creatureMeshesCurrentlyLoaded = new();
        private Dictionary<(uint displayId, bool right, ushort raceGender), WeakReference<MdxInstance>?> itemMeshes = new();
        private Dictionary<(uint displayId, bool right, ushort raceGender), Task<MdxInstance?>> itemMeshesCurrentlyLoaded = new();
        private readonly IGameFiles gameFiles;
        private readonly IMeshManager meshManager;
        private readonly IMaterialManager materialManager;
        private readonly WoWTextureManager textureManager;
        private readonly WmoManager wmoManager;
        private readonly CreatureDisplayInfoStore creatureDisplayInfoStore;
        private readonly CreatureDisplayInfoExtraStore creatureDisplayInfoExtraStore;
        private readonly ItemDisplayInfoStore itemDisplayInfoStore;
        private readonly CharHairGeosetsStore charHairGeosetsStore;
        private readonly CharacterFacialHairStylesStore characterFacialHairStylesStore;
        private readonly CharSectionsStore charSectionsStore;
        private readonly HelmetGeosetVisDataStore helmetGeosetVisDataStore;
        private readonly CreatureModelDataStore creatureModelDataStore;
        private readonly GameObjectDisplayInfoStore gameObjectDisplayInfoStore;
        private readonly TextureFileDataStore textureFileDataStore;
        private readonly ChrRacesStore racesStore;
        private readonly Engine engine;
        private readonly IGameContext gameContext;
        private readonly IInputManager inputManager;
        private readonly IUIManager uiManager;
        private readonly IPipelineManager pipelineManager;

        private ShaderHandle m2shader;

        private Dictionary<(M2Blend, bool twoSided), Pipeline> pipelines = new Dictionary<(M2Blend, bool twoSided), Pipeline>();

        /// <summary>The models which the asynchronous work of the caller loads from here on are read ahead of the ones
        /// others asked for before.</summary>
        public void ReadAheadOfOthers() => gameFiles.ReadAheadOfOthers();

        /// <summary>What is shown in place of a model which can't be shown: a small box of the client. The clients
        /// whose files have no names know it by its number.</summary>
        public FileId PlaceholderModel => gameFiles.WoWVersion >= GameFilesVersion.Retail
            ? new FileId(189077)
            : new FileId("world\\arttest\\boxtest\\xyz.m2");

        public MdxManager(IGameFiles gameFiles, 
            IMeshManager meshManager, 
            IMaterialManager materialManager,
            WoWTextureManager textureManager,
            WmoManager wmoManager,
            CreatureDisplayInfoStore creatureDisplayInfoStore,
            CreatureDisplayInfoExtraStore creatureDisplayInfoExtraStore,
            ItemDisplayInfoStore itemDisplayInfoStore,
            CharHairGeosetsStore charHairGeosetsStore,
            CharacterFacialHairStylesStore characterFacialHairStylesStore,
            CharSectionsStore charSectionsStore,
            HelmetGeosetVisDataStore helmetGeosetVisDataStore,
            CreatureModelDataStore creatureModelDataStore,
            GameObjectDisplayInfoStore gameObjectDisplayInfoStore,
            TextureFileDataStore textureFileDataStore,
            ChrRacesStore racesStore,
            Engine engine,
            IGameContext gameContext,
            IInputManager inputManager,
            IUIManager uiManager,
            IPipelineManager pipelineManager)
        {
            this.gameFiles = gameFiles;
            this.meshManager = meshManager;
            this.materialManager = materialManager;
            this.textureManager = textureManager;
            this.wmoManager = wmoManager;
            this.creatureDisplayInfoStore = creatureDisplayInfoStore;
            this.creatureDisplayInfoExtraStore = creatureDisplayInfoExtraStore;
            this.itemDisplayInfoStore = itemDisplayInfoStore;
            this.charHairGeosetsStore = charHairGeosetsStore;
            this.characterFacialHairStylesStore = characterFacialHairStylesStore;
            this.charSectionsStore = charSectionsStore;
            this.helmetGeosetVisDataStore = helmetGeosetVisDataStore;
            this.creatureModelDataStore = creatureModelDataStore;
            this.gameObjectDisplayInfoStore = gameObjectDisplayInfoStore;
            this.textureFileDataStore = textureFileDataStore;
            this.racesStore = racesStore;
            this.engine = engine;
            this.gameContext = gameContext;
            this.inputManager = inputManager;
            this.uiManager = uiManager;
            this.pipelineManager = pipelineManager;
            m2shader = engine.ShaderManager.LoadShader("data/m2.json");
            foreach (var skinned in new[] { true, false })
            {
                foreach (var twoSided in new[] { true, false })
                {
                    foreach (var blend in Enum.GetValues<M2Blend>())
                    {
                        pipelines[(blend, twoSided)] = CreatePipeline(blend, twoSided, skinned);
                    }
                }
            }
        }

        // for what never lets anything be seen through it, by whether it is seen from both sides
        private readonly Dictionary<bool, Pipeline> solidPipelines = new();

        private Pipeline GetSolidPipeline(bool twoSided)
        {
            if (!solidPipelines.TryGetValue(twoSided, out var pipeline))
            {
                solidPipelines[twoSided] = pipeline = CreatePipeline(M2Blend.M2BlendOpaque, twoSided, true);
                pipeline.Solid = true;
            }
            return pipeline;
        }

        // which of the shaders of models write an alpha of 1 whatever the textures are (see m2.frag)
        private static bool IsAlphaOne(ModelPixelShader shader) => shader is ModelPixelShader.Opaque or ModelPixelShader.Opaque_Mod2xNA or
            ModelPixelShader.Opaque_Opaque or ModelPixelShader.Opaque_Mod2xNA_Alpha or ModelPixelShader.Opaque_AddAlpha or
            ModelPixelShader.Opaque_AddAlpha_Alpha or ModelPixelShader.Opaque_Mod2xNA_Alpha_Add or ModelPixelShader.Opaque_Alpha_Alpha or
            ModelPixelShader.Opaque_Mod2xNA_Alpha_3s or ModelPixelShader.Opaque_AddAlpha_Wgt or ModelPixelShader.Opaque_ModNA_Alpha or
            ModelPixelShader.Opaque_Mod_Add_Wgt or ModelPixelShader.Opaque_Mod2xNA_Alpha_UnshAlpha or
            ModelPixelShader.Opaque_Mod2xNA_Alpha_Alpha or ModelPixelShader.Opaque_Alpha or ModelPixelShader.Guild_Opaque or
            ModelPixelShader.Wrath_Opaque or ModelPixelShader.Wrath_Opaque_Opaque or ModelPixelShader.Wrath_Opaque_Mod2xNA or
            ModelPixelShader.Wrath_Opaque_AddNA or ModelPixelShader.Wrath_Opaque_AddAlpha or
            ModelPixelShader.Wrath_Opaque_AddAlpha_Alpha or ModelPixelShader.Wrath_Opaque_Mod2xNA_Alpha;

        private Pipeline GetPipeline(M2Blend blend, bool twoSided, bool skinned)
        {
            return pipelines[(blend, twoSided)];
        }

        private Pipeline CreatePipeline(M2Blend blend, bool twoSided, bool skinned)
        {
            var blending = new BlendAttachmentDescription() { };

            if (blend == M2Blend.M2BlendOpaque)
            {
                blending.BlendEnabled = false;
            }
            else if (blend == M2Blend.M2BlendAlphaKey)
            {
                blending.BlendEnabled = false;
                //blending.SourceColorFactor = BlendFactor.One;
                //blending.DestinationColorFactor = BlendFactor.Zero;
            }
            else if (blend == M2Blend.M2BlendAlpha)
            {
                blending.BlendEnabled = true;
                blending.SourceColorFactor = BlendFactor.SourceAlpha;
                blending.DestinationColorFactor = BlendFactor.InverseSourceAlpha;
            }
            else if (blend == M2Blend.M2BlendNoAlphaAdd)
            {
                blending.BlendEnabled = true;
                blending.SourceColorFactor = BlendFactor.One;
                blending.DestinationColorFactor = BlendFactor.One;
            }
            else if (blend == M2Blend.M2BlendAdd)
            {
                blending.BlendEnabled = true;
                blending.SourceColorFactor = BlendFactor.SourceAlpha;
                blending.DestinationColorFactor = BlendFactor.One;
            }
            else if (blend == M2Blend.M2BlendMod)
            {
                blending.BlendEnabled = true;
                blending.SourceColorFactor = BlendFactor.DestinationColor;
                blending.DestinationColorFactor = BlendFactor.Zero;
            }
            else if (blend == M2Blend.M2BlendMod2X)
            {
                blending.BlendEnabled = true;
                blending.SourceColorFactor = BlendFactor.DestinationColor;
                blending.DestinationColorFactor = BlendFactor.SourceColor;
            }
            else if (blend == M2Blend.M2BlendBlendAdd)
            {
                blending.BlendEnabled = true;
                blending.SourceColorFactor = BlendFactor.One;
                blending.DestinationColorFactor = BlendFactor.InverseSourceAlpha;
            }
            else
            {
                Console.WriteLine("Unspported blend mode " + blend);
            }

            // the alpha channel blends with the same factors as color (like the old glBlendFunc
            // did for both channels). Leaving the alpha factors at their default (Zero) writes
            // alpha = 0, and since the view texture is composited by ImGui with alpha blending,
            // that punches black holes into the presented image.
            blending.SourceAlphaFactor = blending.SourceColorFactor;
            blending.DestinationAlphaFactor = blending.DestinationColorFactor;

            return pipelineManager.CreatePipeline(m2shader, PrimitiveTopology.TriangleList, new GraphicsPipelineDescription()
            {
                BlendState = new BlendStateDescription(){AttachmentStates = new BlendAttachmentDescription[]{blending}},
                DepthStencilState = DepthStencilStateDescription.DepthOnlyLessEqual with { DepthWriteEnabled = !blending.BlendEnabled },
                RasterizerState = RasterizerStateDescription.Front with {CullMode = twoSided ? FaceCullMode.None : FaceCullMode.Front},
            }, false);
        }

        // Sources : wowdev.wiki/DB/ItemDisplayInfo#Geoset_Group_Field_Meaning and wowdev.wiki/Character_Customization#Geosets
        private readonly int geosetSkin = 0;
        private readonly int geosetHair = 1;
        private readonly int geosetFacial1 = 101;
        private readonly int geosetFacial2 = 201;
        private readonly int geosetFacial3 = 301;
        private readonly int geosetGlove = 401;  // {0: No Geoset; 1: Default; 2: Thin; 3: Folded; 4: Thick}
        private readonly int geosetBoots = 501; // {0: No Geoset; 1: Default; 2: High Boot; 3: Folded Boot; 4: Puffed; 5: Boot 4}
        private readonly int geosetTail = 600; 
        private readonly int geosetEars = 700;
        private readonly int geosetSleeves = 801; // {1: Default (No Geoset); 2: Flared Sleeve; 3: Puffy Sleeve; 4: Panda Collar Shirt}
        private readonly int geosetlegcuffs = 901; // {1: Default (No Geoset); 2: Flared Pant Cuff; 3: Knickers; 4: Panda Pants}
        private readonly int geosetChest = 1001; // {1: Default (No Geoset); 2: Doublet; 3: Body 2; 4: Body 3}
        private readonly int geosetpants = 1101; // {1: Default (No Geoset); 2: Mini Skirt; 4: Heavy}
        private readonly int geosetTabard = 1201; // {1: Default (No Geoset); 2: Tabard}
        private readonly int geosetTrousers = 1301; // {0: No Geoset; 1: Default; 2: Long Skirt}
        private readonly int geosetFemaleLoincloth = 1400; // DH/Pandaren female Loincloth
        private readonly int geosetCloak = 1501; // {1: Default (No Geoset); 2: Ankle Length; 3: Knee Length; 4: Split Banner; 5: Tapered Waist;
                                // 6: Notched Back; 7: Guild Cloak; 8: Split (Long); 9: Tapered (Long); 10: Notched (Long)}
        private readonly int geosetNoseEarrings = 1600; // geoset4 in CharacterFacialHairStyles ?
        private readonly int geosetEyeglows = 1700; // small\big ears for BloodElves
        private readonly int geosetBelt = 1801; // {0: No Geoset; 1: Default; 2: Heavy Belt; 3: Panda Cord Belt}
        private readonly int geosetBone = 1900; // ?
        private readonly int geosetFeet = 2001; // {0: No Geoset; 1: Default (Basic Shoes); 2: Toes}
        private readonly int geosetHead = 2101; // {0: No Geoset; 1: Show Head}. default = show head ?
        private readonly int geosetTorso = 2201;// {0: No Geoset; 1: Default; 2: Covered Torso}
        private readonly int geosetHandsAttachments = 2301;  // {0: No Geoset; 1: Default}
        private readonly int geosetHeadAttachments = 2400;
        private readonly int geosetBlindfolds = 2500;
        private readonly int geosetShoulders = 2600; // {0: No Geoset; 1: Show Shoulders, SL+ 2: Non-Mythic only; 3: Mythic}
        private readonly int geosetHelm = 2701; // {1: Default (No Geoset); 2: Helm 1; SL+ 3: Non-Mythic only; 4: Mythic}
        private readonly int geosetUNK28 = 2801; // {0: No Geoset; 1: Default}
        // BFA/SL+ geosets.

        public async ValueTask<MdxInstance?> LoadCreatureModel(uint displayid)
        {
            if (creaturemeshes.TryGetValue(displayid, out var loadedMeshInstance))
            {
                if (loadedMeshInstance == null)
                {
                    return null;
                }
                if (loadedMeshInstance.TryGetTarget(out var loadedMeshInstanceTarget))
                {
                    return loadedMeshInstanceTarget;
                }
                else
                {
                    creaturemeshes.Remove(displayid);
                }
            }
            if (creatureMeshesCurrentlyLoaded.TryGetValue(displayid, out var loadInProgress))
            {
                return await loadInProgress;
            }

            var completion = new TaskCompletionSource<MdxInstance?>();
            creatureMeshesCurrentlyLoaded[displayid] = completion.Task;
            MdxInstance? mdx;
            try
            {
                mdx = await BuildCreatureModel(displayid, null);
            }
            catch
            {
                creatureMeshesCurrentlyLoaded.Remove(displayid);
                completion.SetResult(null);
                throw;
            }
            creaturemeshes[displayid] = mdx == null ? null : new WeakReference<MdxInstance>(mdx);
            creatureMeshesCurrentlyLoaded.Remove(displayid);
            completion.SetResult(mdx);
            return mdx;
        }

        /// <summary>Builds the model of a creature display. With <paramref name="playerAppearance"/> the display
        /// is a character model dressed as given; otherwise a CreatureDisplayInfoExtra row (if any) says how
        /// the character looks.</summary>
        private async ValueTask<MdxInstance?> BuildCreatureModel(uint displayid, CharacterAppearance? playerAppearance)
        {
            FileId m2FilePath;
            uint extendedDisplayInfoId;
            float creatureModelScale;
            bool highResModel;
            bool newerModelTaken = false;
            ulong? shownParts = null;
            unsafe
            {
                if (!creatureDisplayInfoStore.TryGetValue(displayid, out var creatureDisplayInfo) ||
                    !creatureModelDataStore.TryGetValue((uint)creatureDisplayInfo->ModelId, out var modelData))
                {
                    // 0 = nothing to show, by design; other numbers are displays of a newer client or a broken row
                    if (displayid != 0)
                        Console.WriteLine("Cannot find the display of a creature " + displayid);
                    return null;
                }
                m2FilePath = modelData->ModelName;
                extendedDisplayInfoId = creatureDisplayInfo->ExtendedDisplayInfoID;
                if (modelData->CreatureGeosetDataId != 0)
                    shownParts = gameContext.DbcManager.CreatureGeosets.Get(displayid, creatureDisplayInfo->CreatureGeosetData);
                creatureModelScale = creatureDisplayInfo->CreatureModelScale;
                highResModel = false;
                if (TryGetHighResModel((uint)creatureDisplayInfo->ModelId, out var newerModel) &&
                    creatureModelDataStore.TryGetValue(newerModel, out var newerModelData))
                {
                    highResModel = true;
                    newerModelTaken = true;
                    m2FilePath = newerModelData->ModelName;
                }
                else // or the display already has the newer one
                    highResModel = IsHighResModel((uint)creatureDisplayInfo->ModelId);
            }
            var m2File = await InternalLoadM2Mesh(m2FilePath);

            if (m2File == null)
            {
                Console.WriteLine("Cannot find model " + displayid + " (" + m2FilePath + ")");
                return null;
            }

            var mesh = m2File.mesh;
            M2 m2 = m2File.m2;
            M2Skin skin = m2File.skin;

            CharacterModelData? character = null;
            if (!playerAppearance.HasValue && extendedDisplayInfoId == 0 && TryGetCharacterRace(displayid, out var race, out var sex))
            {
                // a playable model without a word about its look: its textures exist only as parts to paint together
                character = await PrepareCharacter(new CharacterAppearance { Race = race, Sex = sex, HairStyle = 1 }, null);
                if (character.Skin == null)
                    character = null;
            }
            else if (playerAppearance.HasValue)
            {
                character = await PrepareCharacter(playerAppearance.Value, null);
                if (character.Skin == null)
                    return null; // the client data has no skin for this race
            }
            else if (extendedDisplayInfoId > 0)
            {
                bool hasDisplayInfoExtra;
                CharacterAppearance appearance = default;
                FileId? bakedSkin = null;
                unsafe
                {
                    hasDisplayInfoExtra = creatureDisplayInfoExtraStore.TryGetValue(extendedDisplayInfoId, out var extra);
                    if (hasDisplayInfoExtra)
                    {
                        appearance = AppearanceOf(extra);
                        if (!gameContext.DbcManager.CharacterLookStore.IsEmpty)
                            appearance.Look = (uint)extendedDisplayInfoId;
                        bakedSkin = extra->Texture.FileType == FileId.Type.FileName
                            ? "textures\\BakedNpcTextures\\" + extra->Texture.FileName.ToString()
                            : textureFileDataStore.TryGetValue((int)extra->Texture.FileDataId, out var data) ? data->FileData : default(FileId);
                        // the newer model has its skin laid out in another way: it has a ready one of its own
                        if (highResModel)
                        {
                            if (extra->HighResTexture.FileType == FileId.Type.FileId &&
                                textureFileDataStore.TryGetValue((int)extra->HighResTexture.FileDataId, out var newer))
                                bakedSkin = newer->FileData;
                            // Without one it is painted as the one of a player; a race which has only one model has
                            // the usual skin made for it.
                            else if (newerModelTaken || gameFiles.WoWVersion < GameFilesVersion.Retail)
                                bakedSkin = default(FileId?);
                        }
                    }
                }
                if (hasDisplayInfoExtra)
                    character = await PrepareCharacter(appearance, bakedSkin);
            }

            bool isCharacterModel = character != null;
            if (character != null)
                CharacterGeosets.FitFace(character.Geosets, skin);
            if (character is { HasBaldCover: true })
                CharacterGeosets.UncoverWholeHead(character.Geosets, m2, skin);
            List<(M2AttachmentType, MdxInstance)>? attachments = character?.Attachments;

            var materials = await CreateMaterials(m2, skin, m2FilePath.ToString(), character, true,
                type => GetCreatureSkin(displayid, m2FilePath, type), shownParts: shownParts);
            // nothing to draw, e.g. an invisible trigger: it can still have particles, and who shows it decides what to show instead
            materials ??= [];

            return new MdxInstance
            {
                mesh = mesh,
                materials = materials,
                model = m2,
                attachments = attachments,
                scale = creatureModelScale,
                fileId = m2FilePath,
                displayId = displayid
            };
        }

        /// <summary>The materials of everything the model draws, null when it draws nothing.</summary>
        /// <param name="name">of the model, for the log</param>
        /// <param name="character">set = a character: only the chosen parts of the model (hair, sleeves...) are taken</param>
        /// <param name="keepGeosets">the batches remember which part of the model they are</param>
        /// <param name="getReplaceableTexture">the file of a texture which the model leaves to who uses it, e.g. the skin of a creature</param>
        /// <param name="m2">the model</param>
        /// <param name="skin">which parts of the model are drawn and with which materials</param>
        /// <param name="shownParts">which of its optional parts a creature shows, see <see cref="CreatureGeosets"/>; null = all</param>
        /// <param name="neverFades">for what stands in the world as it is: objects which come, go and become see-through are not such</param>
        private async ValueTask<(Material material, int submesh, MdxBatchData batch)[]?> CreateMaterials(M2 m2, M2Skin skin, string name,
            CharacterModelData? character, bool keepGeosets, Func<M2Texture.TextureType, FileId?>? getReplaceableTexture, bool neverFades = false, ulong? shownParts = null)
        {
            var materials = new (Material, int, MdxBatchData)[skin.Batches.Length];
            // the textures of all the parts are loaded side by side
            var parts = new (int geoset, ITexture?[]? textures)[skin.Batches.Length];
            var loads = new ValueTask<ITexture>[skin.Batches.Length * MaxBatchTextures];
            int count = 0;
            int invisible = 0;
            for (int b = 0; b < skin.Batches.Length; ++b)
            {
                var batch = skin.Batches[b];
                if (batch.skinSectionIndex == ushort.MaxValue ||
                    batch.materialIndex >= m2.materials.Length ||
                    batch.skinSectionIndex >= skin.SubMeshes.Length)
                {
                    Console.WriteLine("Model " + name + " has a batch of a part or a material it doesn't have");
                    continue;
                }

                if (IsBatchAlwaysInvisible(m2, in batch))
                {
                    invisible++;
                    continue;
                }

                int geoset = keepGeosets ? skin.SubMeshes[batch.skinSectionIndex].skinSectionId : -1;
                if (character == null && shownParts is { } shown && !CreatureGeosets.IsShown(shown, geoset))
                    continue;
                if (character != null && !CharacterGeosets.IsActive(character.Geosets, geoset))
                    continue;

                var textures = new ITexture?[MaxBatchTextures];
                for (int i = 0; i < (batch.textureCount > MaxBatchTextures ? 1 : batch.textureCount); ++i)
                {
                    int lookup = batch.textureLookupId + i;
                    int textureId = lookup < m2.texture_lookup_table.Length ? m2.texture_lookup_table[lookup] : -1;
                    if (textureId < 0 || textureId >= m2.textures.Length)
                    {
                        textures[i] = textureManager.EmptyTexture;
                        continue;
                    }

                    var type = m2.textures[textureId].type;
                    FileId? file = null;
                    ITexture? texture = null;
                    if (type == M2Texture.TextureType.None)
                        file = m2.GetTextureFile(textureId);
                    else if (character != null)
                        (file, texture) = character.GetTexture(type, geoset);
                    else if (getReplaceableTexture != null)
                        file = getReplaceableTexture(type);

                    if (file == null && texture == null)
                        Console.WriteLine("Model " + name + " has no texture of type " + type);
                    if (texture != null)
                        textures[i] = texture;
                    else
                        loads[b * MaxBatchTextures + i] = textureManager.GetTexture(file);
                }
                parts[b] = (geoset, textures);
            }

            for (int b = 0; b < skin.Batches.Length; ++b)
            {
                var (geoset, textures) = parts[b];
                if (textures == null)
                    continue;
                var batch = skin.Batches[b];
                for (int i = 0; i < (batch.textureCount > MaxBatchTextures ? 1 : batch.textureCount); ++i)
                    textures[i] ??= await loads[b * MaxBatchTextures + i];

                materials[count++] = (CreateMaterial(m2, in batch, textures, neverFades), batch.skinSectionIndex,
                    CreateBatchData(m2, in skin, in batch, textures, geoset, true));
            }

            if (count == 0)
            {
                // a model of only smoke, sparks or the like has nothing to draw as a mesh, or only parts which are
                // never seen: that is not worth a line
                if (skin.Batches.Length > invisible)
                    Console.WriteLine("Model " + name + " has 0 materials");
                return null;
            }
            return materials.AsSpan(0, count).ToArray();
        }

        /// <summary>The file of one of the skins of a creature, null when the display doesn't have it.</summary>
        private unsafe FileId? GetCreatureSkin(uint displayId, FileId modelPath, M2Texture.TextureType type)
        {
            if (!creatureDisplayInfoStore.TryGetValue(displayId, out var display))
                return null;
            FileId skin;
            switch (type)
            {
                case M2Texture.TextureType.TEX_COMPONENT_MONSTER_1:
                    skin = display->TextureVariation1;
                    break;
                case M2Texture.TextureType.TEX_COMPONENT_MONSTER_2:
                    skin = display->TextureVariation2;
                    break;
                case M2Texture.TextureType.TEX_COMPONENT_MONSTER_3:
                    skin = display->TextureVariation3;
                    break;
                default:
                    return null;
            }
            if (skin.FileType == FileId.Type.FileId)
                return skin;
            // older clients have only the name, the file is next to the model
            if (string.IsNullOrEmpty((string)skin.FileName))
                return null; // the display doesn't give this texture
            var path = (string)modelPath.FileName;
            return path.Substring(0, path.LastIndexOf('\\') + 1) + skin.FileName + ".blp";
        }

        /// <summary>Whether the batch's texture weight (opacity) is zero in every animation. The game never
        /// draws such batches, regardless of the blend mode - e.g. particle-only models contain a dummy
        /// opaque box hidden this way.</summary>
        private static bool IsBatchAlwaysInvisible(M2 m2, in M2Batch batch)
        {
            if (batch.textureTransparencyLookupId < 0 || batch.textureTransparencyLookupId >= m2.transparency_lookup_table.Length)
                return false;

            var weightIndex = m2.transparency_lookup_table[batch.textureTransparencyLookupId];
            if (weightIndex < 0 || weightIndex >= m2.textureWeights.Length)
                return false;

            ref readonly var weight = ref m2.textureWeights[weightIndex].weight;
            bool usesGlobalSequence = weight.global_sequence != ushort.MaxValue;
            bool anyKey = false;
            for (int i = 0; i < weight.Length; ++i)
            {
                // keys stored in an external .anim file are not loaded here, so the batch may become visible
                if (!usesGlobalSequence && i < m2.sequences.Length &&
                    !m2.sequences[i].flags.HasFlagFast(M2SequenceFlags.HasEmbeddedAnimationData))
                    return false;

                ref readonly var keys = ref weight.Values(i);
                for (int k = 0; k < keys.Length; ++k)
                {
                    if (keys[k].Value > 0)
                        return false;
                    anyKey = true;
                }
            }

            return anyKey;
        }

        private static MdxBatchData CreateBatchData(M2 m2, in M2Skin skin, in M2Batch batch, ITexture?[] textures, int geoset, bool active)
        {
            ref readonly var material = ref m2.materials[batch.materialIndex];
            return new MdxBatchData
            {
                activeByDefault = active,
                // two values in the color buffer: the tint and the weights of the textures
                colorIndex = m2.GetColorSlotIndex(in batch) * AnimationSystem.VectorsPerColorSlot,
                geoset = geoset,
                textureTransformIndex = GetTextureTransform(m2, in batch, 0),
                textureTransformIndex2 = GetTextureTransform(m2, in batch, batch.textureCount == 4 ? 3 : 1), // the 4th one is a mask with its own movement
                model = m2,
                blend = material.blending_mode,
                twoSided = material.flags.HasFlagFast(M2MaterialFlags.TwoSided),
                priorityPlane = batch.priorityPlane,
                layer = batch.materialLayer,
                unlit = material.flags.HasFlagFast(M2MaterialFlags.Unlit),
                groundPicture = Effects.GroundPictureShape.TryCreate(m2, in skin, in batch),
                groundTexture = textures[0]
            };
        }

        private static int GetTextureTransform(M2 m2, in M2Batch batch, int texture)
        {
            int index = batch.textureUVAnimationLookupId + texture;
            if (texture >= batch.textureCount || batch.textureUVAnimationLookupId < 0 || index >= m2.texture_transforms_lookup_table.Length)
                return -1;
            return m2.texture_transforms_lookup_table[index];
        }

        private int GetTextureIndex(M2 m2, in M2Batch batch, int texture, ITexture loaded)
        {
            int lookup = batch.textureLookupId + texture;
            int index = texture < batch.textureCount && lookup < m2.texture_lookup_table.Length ? m2.texture_lookup_table[lookup] : -1;
            return index >= 0 && index < m2.textures.Length
                ? textureManager.GetBindlessIndex(loaded, m2.textures[index].flags)
                : engine.TextureManager.GetBindlessIndex(loaded);
        }

        private Material<MdxMaterialData> CreateMaterial(M2 m2, in M2Batch batch, ITexture?[] textures, bool neverFades)
        {
            ref readonly var materialDef = ref m2.materials[batch.materialIndex];
            var skinned = !(m2.bones.Length == 0 || m2.bones.Length == 1 && m2.bones[0].flags == 0);
            // @TODO, overriding skinned to true, because in order to render attachments, we need to have bones
            //        this is poor way, there should be a way to dynamcially set skinned or not, but atm there is not, so this is a workaround
            skinned = true;
            // textures are sampled bindlessly (texture1Index..texture4Index below); keep them alive only
            var tex1 = textures[0] ?? textureManager.EmptyTexture;
            var tex2 = textures[1] ?? textureManager.EmptyTexture;
            var tex3 = textures[2] ?? textureManager.EmptyTexture;
            var tex4 = textures[3] ?? textureManager.EmptyTexture;

            MdxMaterialData data = default;

            data.mesh_color = Vector4.One;
            data.texture1Index = GetTextureIndex(m2, in batch, 0, tex1);
            data.texture2Index = GetTextureIndex(m2, in batch, 1, tex2);
            data.texture3Index = GetTextureIndex(m2, in batch, 2, tex3);
            data.texture4Index = GetTextureIndex(m2, in batch, 3, tex4);
            data.translucent = 0;
            bool edgeFade = false;
            if (gameFiles.WoWVersion == GameFilesVersion.Wrath_3_3_5a)
            {
                var shaderId = ResolveShaderID1(batch.shaderId, m2, in batch, (m2.global_flags & M2Flags.FLAG_USE_TEXTURE_COMBINER_COMBOS) != 0, (int)materialDef.blending_mode);
                var shaders = ConvertShaderIDs(m2, in batch, shaderId);
                data.pixel_shader = (int)shaders.Item2;
                data.uvSources = GetTexCoordSources(shaders.Item1);
            }
            else
            {
                data.pixel_shader = (int)GetNewPixelShaderID((short)batch.shaderId, batch.textureCount);
                var vertexShader = GetNewVertexShaderID((short)batch.shaderId, batch.textureCount);
                data.uvSources = GetTexCoordSources(vertexShader);
                edgeFade = vertexShader is ModelVertexShader.Diffuse_EdgeFade_T1 or ModelVertexShader.Diffuse_EdgeFade_T1_T2 or ModelVertexShader.Diffuse_EdgeFade_Env;
            }

            bool twoSided = materialDef.flags.HasFlagFast(M2MaterialFlags.TwoSided);
            bool solid = neverFades && materialDef.blending_mode == M2Blend.M2BlendOpaque && !edgeFade &&
                         IsAlphaOne((ModelPixelShader)data.pixel_shader) && m2.IsAlwaysOpaque(in batch);
            var material = materialManager.CreateMaterial<MdxMaterialData>(solid ? GetSolidPipeline(twoSided) : GetPipeline(materialDef.blending_mode, twoSided, skinned));
            material.KeepAlive(tex1);
            material.KeepAlive(tex2);
            material.KeepAlive(tex3);
            material.KeepAlive(tex4);
            //Console.WriteLine(path + " INDEX: " + j + " Pixel shader: " + M2GetPixelShaderID(batch.textureCount, batch.shader_id) + " tex count: " + batch.textureCount + " shader id: " + batch.shader_id + " blend: " + materialDef.blending_mode + " priority " + batch.priorityPlane + " start ");

            data.highlight = 0;
            data.notSupported = 0;
            if (materialDef.blending_mode == M2Blend.M2BlendOpaque)
            {
                data.alphaTest = 1.0f / 255.0f;
            }
            else if (materialDef.blending_mode == M2Blend.M2BlendAlphaKey)
            {
                data.alphaTest = 224.0f / 255.0f;
            }
            else if (materialDef.blending_mode == M2Blend.M2BlendAlpha)
            {
                data.alphaTest = 1.0f / 255.0f;
            }
            else if (materialDef.blending_mode == M2Blend.M2BlendNoAlphaAdd)
            {
                data.alphaTest = 1.0f / 255.0f;
            }
            else if (materialDef.blending_mode == M2Blend.M2BlendAdd)
            {
                data.alphaTest = 1.0f / 255.0f;
            }
            else if (materialDef.blending_mode == M2Blend.M2BlendMod)
            {
                data.alphaTest = 1.0f / 255.0f;
            }
            else if (materialDef.blending_mode == M2Blend.M2BlendMod2X)
            {
                data.alphaTest = 1.0f / 255.0f;
            }
            else if (materialDef.blending_mode == M2Blend.M2BlendBlendAdd)
            {
                data.alphaTest = 1.0f / 255.0f;
            }
            else
            {
                Console.WriteLine("Unspported blend mode " + materialDef.blending_mode);
                data.notSupported= 1;
            }

            //material.DepthTesting = materialDef.flags.HasFlagFast(M2MaterialFlags.DepthTest); // produces wrong results :thonk:

            // surfaces which multiply what is behind them are never lit
            data.unlit = materialDef.flags.HasFlagFast(M2MaterialFlags.Unlit) ||
                         materialDef.blending_mode is M2Blend.M2BlendMod or M2Blend.M2BlendMod2X ? 1 : 0;
            var fogMode = materialDef.flags.HasFlagFast(M2MaterialFlags.Unfogged)
                ? M2FogMode.None
                : materialDef.blending_mode switch
                {
                    M2Blend.M2BlendNoAlphaAdd or M2Blend.M2BlendAdd => M2FogMode.Black,
                    M2Blend.M2BlendMod => M2FogMode.White,
                    M2Blend.M2BlendMod2X => M2FogMode.Gray,
                    M2Blend.M2BlendBlendAdd => M2FogMode.Premultiplied,
                    _ => M2FogMode.SceneColor
                };
            var materialFlags = materialDef.blending_mode is M2Blend.M2BlendOpaque or M2Blend.M2BlendAlphaKey
                ? MdxMaterialFlags.Solid
                : materialDef.blending_mode == M2Blend.M2BlendBlendAdd ? MdxMaterialFlags.Premultiplied : MdxMaterialFlags.None;
            if (edgeFade)
                materialFlags |= MdxMaterialFlags.EdgeFade;
            data.flags = (int)materialFlags | (int)fogMode << 8;
            material.SetMaterialData(ref data);
            return material;
        }

        public async ValueTask<MdxInstance?> LoadItemMesh(uint displayid, bool right, uint race, uint gender)
        {
            ushort raceGenderKey = (ushort)(race << 1 | gender);
            var key = (displayid, right, raceGenderKey);
            if (itemMeshes.TryGetValue(key, out var itemMeshInstance))
            {
                if (itemMeshInstance == null)
                {
                    return null;
                }
                if (itemMeshInstance.TryGetTarget(out var itemMeshInstanceTarget))
                {
                    return itemMeshInstanceTarget;
                }
                else
                {
                    itemMeshes.Remove(key);
                }
            }

            if (itemMeshesCurrentlyLoaded.TryGetValue(key, out var loadInProgress))
            {
                return await loadInProgress;
            }

            var completion = new TaskCompletionSource<MdxInstance?>();
            itemMeshesCurrentlyLoaded[key] = completion.Task;
            using var guard = new LoadInProgress<(uint displayId, bool right, ushort raceGender), MdxInstance>(itemMeshesCurrentlyLoaded, key, completion);

            FileId model, texture;
            unsafe
            {
                if (!itemDisplayInfoStore.TryGetValue(displayid, out var displayInfo))
                {
                    Console.WriteLine("Cannot find item display id " + displayid);
                    itemMeshes[key] = null;
                    completion.SetResult(null);
                    itemMeshesCurrentlyLoaded.Remove(key);
                    return null;
                }

                if ((displayInfo->LeftModel == default && !right) ||
                    (displayInfo->RightModel == default && right))
                {
                    itemMeshes[key] = null;
                    completion.SetResult(null);
                    itemMeshesCurrentlyLoaded.Remove(key);
                    return null;
                }

                model = (right ? displayInfo->RightModel : displayInfo->LeftModel);
                texture = right ? displayInfo->RightModelTexture : displayInfo->LeftModelTexture;
                // newer clients: the file of the model which is for this race and sex (a helm) or this side (a shoulder)
                var resource = right ? displayInfo->RightModelResource : displayInfo->LeftModelResource;
                if (resource != 0 && gameContext.DbcManager.ItemModelFileStore.GetFile((int)resource, (int)race, (int)gender, race != 0 ? -1 : right ? 1 : 0) is > 0 and var file)
                    model = (uint)file;
            }

            if (model.FileType == FileId.Type.FileName && string.IsNullOrEmpty((string)model.FileName))
            {
                // an item which has only a texture, e.g. a part of an armor: nothing to hold
                itemMeshes[key] = null;
                completion.SetResult(null);
                itemMeshesCurrentlyLoaded.Remove(key);
                return null;
            }

            if (model.FileType == FileId.Type.FileName)
            {
                // don't know what is the right way to determine the folder name
                // that works for 3.3.5 tho
                var folderPath = "ITEM\\OBJECTCOMPONENTS\\";
                string? helmOfOtherRace = null;
                var modelFileName = ((string)model.FileName).ToLower();
                if (modelFileName.StartsWith("arrow") || modelFileName.StartsWith("bullet"))
                    folderPath += "AMMO\\";
                else if (modelFileName.StartsWith("helm"))
                {
                    folderPath += "HEAD\\";
                    unsafe
                    {
                        if (racesStore.TryGetValue(race, out var raceInfo))
                        {
                            var helmName = Path.ChangeExtension((string)model.FileName, null);
                            var prefix = raceInfo->ClientPrefix.ToString();
                            model = helmName + "_" + prefix + (gender == 0 ? "M" : "F") + ".M2";
                            if (HelmRaceInPlaceOf(prefix) is { } other)
                                helmOfOtherRace = folderPath + helmName + "_" + other + (gender == 0 ? "M" : "F") + ".M2";
                        }
                        else
                        {
                            model = Path.ChangeExtension((string)model.FileName, null) + "_m.M2";
                            Console.WriteLine("Trying to load a helm, without race!");
                        }
                    }
                }
                else if (modelFileName.StartsWith("pouch"))
                    folderPath += "Pouch\\";
                else if (modelFileName.StartsWith("shield") || modelFileName.StartsWith("buckler"))
                    folderPath += "Shield\\";
                else if (modelFileName.StartsWith("lshoulder") || modelFileName.StartsWith("rshoulder"))
                    folderPath += "Shoulder\\";
                else
                    folderPath += "WEAPON\\";
            
                model= folderPath + model;
                texture = folderPath + texture + ".blp";

                // helms are made for the races of players: the other races wear the one of the race they are a kind of
                if (helmOfOtherRace != null)
                {
                    using var there = await gameFiles.ReadFile(model, true, 4);
                    if (there == null)
                        model = helmOfOtherRace;
                }
            }

            var m2File= await InternalLoadM2Mesh(model);

            if (m2File == null)
            {
                Console.WriteLine("Cannot find model " + model);
                itemMeshes[key] = null;
                completion.SetResult(null);
                itemMeshesCurrentlyLoaded.Remove(key);
                return null;
            }

            var mesh = m2File.mesh;
            M2 m2 = m2File.m2;
            M2Skin skin = m2File.skin;

            // an item has one texture of its own
            var materials = await CreateMaterials(m2, skin, model.ToString(), null, false, _ => texture);
            if (materials == null)
            {
                itemMeshes[key] = null;
                completion.SetResult(null);
                itemMeshesCurrentlyLoaded.Remove(key);
                return null;
            }

            var mdx = new MdxInstance
            {
                mesh = mesh,
                materials = materials,
                model = m2,
                fileId = model,
                displayId = displayid
            };
            itemMeshes.Add(key, new WeakReference<MdxInstance>(mdx));
            completion.SetResult(mdx);
            itemMeshesCurrentlyLoaded.Remove(key);
            return mdx;
        }
        
        public async ValueTask<(MdxInstance?, WmoManager.WmoInstance?)?> LoadGameObjectModel(uint gameObjectDisplayId)
        {
            if (gameObjectmeshes.TryGetValue(gameObjectDisplayId, out var gameObjectMeshInstance))
            {
                if (gameObjectMeshInstance == null)
                {
                    return null;
                }

                if (gameObjectMeshInstance.Value.Item1 != null &&
                    gameObjectMeshInstance.Value.Item1.TryGetTarget(out var gameObjectMdx))
                {
                    return (gameObjectMdx, null);
                }

                if (gameObjectMeshInstance.Value.Item2 != null &&
                    gameObjectMeshInstance.Value.Item2.TryGetTarget(out var gameObjectWmo))
                {
                    return (null, gameObjectWmo);
                }

                gameObjectmeshes.Remove(gameObjectDisplayId);
            }

            if (gameObjectMeshesCurrentlyLoaded.TryGetValue(gameObjectDisplayId, out var loadInProgress))
            {
                return await loadInProgress;
            }

            var completion = new TaskCompletionSource<(MdxInstance?, WmoManager.WmoInstance?)?>();
            gameObjectMeshesCurrentlyLoaded[gameObjectDisplayId] = completion.Task;
            using var guard = new LoadInProgress<uint, (MdxInstance?, WmoManager.WmoInstance?)?>(gameObjectMeshesCurrentlyLoaded, gameObjectDisplayId, completion);

            FileId modelName;
            unsafe
            {
                if (!gameObjectDisplayInfoStore.TryGetValue(gameObjectDisplayId, out var displayInfo))
                {
                    // 0 = a gameobject which is not to be seen, by design
                    if (gameObjectDisplayId != 0)
                        Console.WriteLine("Cannot find the display of a gameobject " + gameObjectDisplayId);
                    gameObjectmeshes[gameObjectDisplayId] = null;
                    completion.SetResult(null);
                    gameObjectMeshesCurrentlyLoaded.Remove(gameObjectDisplayId);
                    return null;
                }
                modelName = displayInfo->ModelName;
            }

            bool isWmo = false;
            if (modelName.FileType == FileId.Type.FileName &&
                ((string)modelName.FileName).EndsWith("wmo", StringComparison.InvariantCultureIgnoreCase))
            {
                isWmo = true;
            }
            else if (modelName.FileType == FileId.Type.FileId)
            {
                var header = await gameFiles.ReadFile(modelName, maxReadBytes: 4);

                if (header == null)
                {
                    Console.WriteLine("Cannot find model " + gameObjectDisplayId);
                    gameObjectmeshes[gameObjectDisplayId] = null;
                    completion.SetResult(null);
                    gameObjectMeshesCurrentlyLoaded.Remove(gameObjectDisplayId);
                    return null;
                }

                if (header[0] == 'R' && header[1] == 'E' && header[2] == 'V' && header[3] == 'M')
                    isWmo = true;
                header.Dispose();
            }

            if (isWmo)
            {
                var wmoInstance = await wmoManager.LoadWorldMapObject(modelName);
                if (wmoInstance == null)
                {
                    gameObjectmeshes[gameObjectDisplayId] = null;
                    completion.SetResult(null);
                    gameObjectMeshesCurrentlyLoaded.Remove(gameObjectDisplayId);
                    return null;
                }
                gameObjectmeshes[gameObjectDisplayId] = (null, new WeakReference<WmoManager.WmoInstance>(wmoInstance));
                completion.SetResult((null, wmoInstance));
                gameObjectMeshesCurrentlyLoaded.Remove(gameObjectDisplayId);
                return (null, wmoInstance);
            }

            var m2FilePath = modelName;

            var m2File = await InternalLoadM2Mesh(m2FilePath);

            if (m2File == null)
            {
                Console.WriteLine("Cannot find path " + modelName);
                gameObjectmeshes[gameObjectDisplayId] = null;
                completion.SetResult(null);
                gameObjectMeshesCurrentlyLoaded.Remove(gameObjectDisplayId);
                return null;
            }

            var mesh = m2File.mesh;
            M2 m2 = m2File.m2;
            M2Skin skin = m2File.skin;


            var materials = await CreateMaterials(m2, skin, m2FilePath.ToString(), null, false, null);
            if (materials == null)
            {
                gameObjectmeshes[gameObjectDisplayId] = null;
                completion.SetResult(null);
                gameObjectMeshesCurrentlyLoaded.Remove(gameObjectDisplayId);
                return null;
            }

            var mdx = new MdxInstance
            {
                mesh = mesh,
                materials = materials,
                model = m2,
                fileId = modelName,
                displayId = gameObjectDisplayId
            };
            gameObjectmeshes.Add(gameObjectDisplayId, (new WeakReference<MdxInstance>(mdx), null));
            completion.SetResult((mdx, null));
            gameObjectMeshesCurrentlyLoaded.Remove(gameObjectDisplayId);
            return (mdx, null);
        }
        
        private readonly Dictionary<(FileId, uint), WeakReference<MdxInstance>> meshesWithTexture = new();

        /// <summary>A model with the texture which it leaves to who shows it (the texture of an "object skin").</summary>
        public async ValueTask<MdxInstance?> LoadM2Mesh(FileId path, uint objectSkin)
        {
            if (meshesWithTexture.TryGetValue((path, objectSkin), out var known) && known.TryGetTarget(out var instance))
                return instance;
            var file = await InternalLoadM2Mesh(path);
            if (file == null)
                return null;
            var materials = await CreateMaterials(file.m2, file.skin, path.ToString(), null, false,
                type => type == M2Texture.TextureType.TEX_COMPONENT_OBJECT_SKIN ? (FileId)objectSkin : (FileId?)null);
            if (materials == null)
                return null;
            instance = new MdxInstance { mesh = file.mesh, materials = materials, model = file.m2, fileId = path, displayId = 0 };
            meshesWithTexture[(path, objectSkin)] = new WeakReference<MdxInstance>(instance);
            return instance;
        }

        /// <summary>The model is there already, is on its way or is known to be missing: asking for it starts no work.</summary>
        public bool IsM2MeshKnown(FileId path) =>
            meshesCurrentlyLoaded.ContainsKey(path) ||
            meshes.TryGetValue(path, out var mesh) && (mesh == null || mesh.TryGetTarget(out _));

        public async ValueTask<MdxInstance?> LoadM2Mesh(FileId path)
        {
            if (meshes.TryGetValue(path, out var mesh1))
            {
                if (mesh1 == null)
                {
                    return null;
                }
                if (mesh1.TryGetTarget(out var meshInstance))
                {
                    return meshInstance;
                }
                else
                {
                    meshes.Remove(path);
                }
            }

            if (meshesCurrentlyLoaded.TryGetValue(path, out var loadInProgress))
            {
                return await loadInProgress;
            }

            var completion = new TaskCompletionSource<MdxInstance?>();
            meshesCurrentlyLoaded[path] = completion.Task;
            using var guard = new LoadInProgress<FileId, MdxInstance>(meshesCurrentlyLoaded, path, completion);

            var m2FilePath = path;
            
            var m2File = await InternalLoadM2Mesh(m2FilePath);

            if (m2File == null)
            {
                Console.WriteLine("Cannot find model " + path);
                meshes[path] = null;
                completion.SetResult(null);
                meshesCurrentlyLoaded.Remove(path);
                return null;
            }

            var mesh = m2File.mesh;
            M2 m2 = m2File.m2;
            M2Skin skin = m2File.skin;

            var materials = await CreateMaterials(m2, skin, m2FilePath.ToString(), null, false, null, neverFades: true);
            if (materials == null)
            {
                meshes[path] = null;
                completion.SetResult(null);
                meshesCurrentlyLoaded.Remove(path);
                return null;
            }

            var mdx = new MdxInstance
            {
                simplerLooks = m2File.simplerLooks,
                partsOfLook = skin.SubMeshes.Length,
                mesh = mesh,
                materials = materials,
                model = m2,
                fileId = m2FilePath,
                displayId = 0
            };
            meshes.Add(path, new WeakReference<MdxInstance>(mdx));
            completion.SetResult(mdx);
            meshesCurrentlyLoaded.Remove(path);
            return mdx;
        }
        
        /// <summary>The race of players whose helms a race without helms of its own wears (by the prefixes of the client)</summary>
        private static string? HelmRaceInPlaceOf(string prefix) => prefix switch
        {
            "Fo" => "Or", // fel orc
            "Br" => "Dr", // broken
            "Ft" or "It" => "Tr", // forest and ice trolls
            "Tn" => "Ta", // taunka
            "Vr" => "Hu", // vrykul
            "Ns" or "Sk" => "Sc", // skeletons
            _ => null
        };

        private async ValueTask<InternalMesh?> InternalLoadM2Mesh(FileId path)
        {
            if (internalMeshes.TryGetValue(path, out var internalMesh))
            {
                if (internalMesh == null)
                {
                    return null;
                }
                if (internalMesh.TryGetTarget(out var target))
                {
                    return target;
                }

                internalMeshes.Remove(path);
            }

            if (internalMeshesCurrentlyLoaded.TryGetValue(path, out var loadInProgress))
            {
                return await loadInProgress;
            }

            var completion = new TaskCompletionSource<InternalMesh?>();
            internalMeshesCurrentlyLoaded[path] = completion.Task;
            try
            {

            var m2FilePath = path;

            var m2File = await LoadM2WithSkins(m2FilePath);

            if (m2File == null)
            {
                Console.WriteLine("Cannot find model " + path);
                internalMeshes[path] = null;
                completion.SetResult(null);
                internalMeshesCurrentlyLoaded.Remove(path);
                return null;
            }

            M2 m2 = m2File.m2;
            M2Skin skin = m2File.skin;
            
            Vector3[] vertices = null!;
            Vector3[] normals = null!;
            Vector2[] uv1 = null!;
            Vector2[] uv2 = null!;
            Color[] boneWeights = null!;
            Color[] boneIndices = null!;

            await engine.EnterThreadPool;
            var count = skin.Vertices.Length;
            vertices = new Vector3[count];
            normals = new Vector3[count];
            uv1 = new Vector2[count];
            uv2 = new Vector2[count];
            boneWeights = new Color[count];
            boneIndices = new Color[count];

            for (int i = 0; i < count; ++i)
            {
                ref readonly var vert = ref m2.vertices[skin.Vertices[i]];
                vertices[i] = vert.pos;
                normals[i] = vert.normal;
                uv1[i] = vert.tex_coord1;
                uv2[i] = vert.tex_coord2;
                boneWeights[i] = vert.bone_weights;
                boneIndices[i] = vert.bone_indices;
            }
            var simplerLooks = new List<ushort[][]>();
            foreach (var simpler in m2File.simplerSkins)
            {
                if (simplerLooks.Count + 2 > SortKey.MaxSubMeshes / Math.Max(1, skin.SubMeshes.Length) || SimplerSkin.TryMatch(in skin, in simpler) is not { } parts)
                    break;
                simplerLooks.Add(parts);
            }
            var (indices, partRanges) = JoinParts(skin, simplerLooks);
            await engine.EnterGameLoop;
            
            var md = new MeshData(vertices, normals, uv1, indices, null, null, uv2, boneWeights, boneIndices);
            
            var mesh = meshManager.CreateMesh(md);
            mesh.SetSubmeshCount(partRanges.Length);
            for (int i = 0; i < partRanges.Length; ++i)
                mesh.SetSubmeshIndicesRange(i, partRanges[i].Start, partRanges[i].Length);

            var internalMesh_ = new InternalMesh()
            {
                mesh = mesh,
                m2 = m2,
                skin = skin,
                simplerLooks = simplerLooks.Count
            };
            internalMeshes[path] = new WeakReference<InternalMesh>(internalMesh_);
            completion.SetResult(internalMesh_);
            internalMeshesCurrentlyLoaded.Remove(path);
            return internalMesh_;

            }
            catch (Exception e)
            {
                // a wedged completion here would hang every future load of this model
                await engine.EnterGameLoop; // the throw may have happened on the thread pool
                Console.WriteLine("Error while loading model " + path + ": " + e);
                completion.SetResult(null);
                internalMeshesCurrentlyLoaded.Remove(path);
                return null;
            }
        }
        
        /// <summary>The triangles of all the parts of a model one after another, then those of its simpler looks, and
        /// where each part is. In one go: a character has hundreds of parts, and adding them to the mesh one by one
        /// copied all the ones before each time (gigabytes for a crowd, a frame of a third of a second).</summary>
        private static (ushort[] Indices, (int Start, int Length)[] Parts) JoinParts(M2Skin skin, List<ushort[][]> simplerLooks)
        {
            var parts = new (int Start, int Length)[skin.SubMeshes.Length * (1 + simplerLooks.Count)];
            int total = 0;
            int part = 0;
            for (int i = 0; i < skin.SubMeshes.Length; ++i)
                Add(PartIndices(skin, i).Length);
            foreach (var look in simplerLooks)
                foreach (var indices in look)
                    Add(indices.Length);

            var joined = new ushort[total];
            part = 0;
            for (int i = 0; i < skin.SubMeshes.Length; ++i)
                PartIndices(skin, i).CopyTo(joined.AsSpan(parts[part++].Start));
            foreach (var look in simplerLooks)
                foreach (var indices in look)
                    indices.CopyTo(joined.AsSpan(parts[part++].Start));
            return (joined, parts);

            void Add(int length)
            {
                parts[part++] = (total, length);
                total += length;
            }
        }

        private static ReadOnlySpan<ushort> PartIndices(M2Skin skin, int part)
        {
            ref readonly var section = ref skin.SubMeshes[part];
            int start = section.indexStart | (section.Level << 16);
            return skin.Indices.AsSpan(start, Math.Min(section.indexCount, skin.Indices.Length - start));
        }

        public async ValueTask<(M2, M2Skin)?> LoadM2File(FileId path)
        {
            var file = await LoadM2WithSkins(path);
            return file == null ? null : (file.m2, file.skin);
        }

        /// <summary>Ends on any thread</summary>
        private async ValueTask<M2WithSkin?> ReadM2WithSkins(FileId path)
        {
            M2 m2;
            using (var file = await gameFiles.ReadFileInBackground(path).ConfigureAwait(false))
            {
                if (file == null)
                    return null;
                await engine.EnterThreadPool;
                try
                {
                    m2 = M2.Read(new MemoryBinaryReader(file), gameFiles.WoWVersion, path, p =>
                    {
                        // TODO: can I use ReadFileSync? Can be problematic...
                        var bytes = gameFiles.ReadFileSyncLocked(p, true);
                        if (bytes == null)
                            return null;
                        return new MemoryBinaryReader(bytes);
                    });
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);
                    return null;
                }
            }

            var skinFilePath = path.FileType == FileId.Type.FileName
                ? path.Replace(".m2", "00.skin", StringComparison.InvariantCultureIgnoreCase)
                : m2.skinFileId;
            M2Skin skin;
            using (var file = await gameFiles.ReadFileInBackground(skinFilePath).ConfigureAwait(false))
            {
                if (file == null)
                    return null;
                await engine.EnterThreadPool;
                skin = new M2Skin(new MemoryBinaryReader(file));
                m2.BuildColorSlots(in skin);
            }

            var m2WithSkin = new M2WithSkin()
            {
                m2 = m2,
                skin = skin
            };
            for (int i = 0; i < m2.SimplerSkinFileIds.Length; ++i)
            {
                uint simpler = m2.SimplerSkinFileIds[i];
                if (simpler == 0)
                    break;
                using var file = await gameFiles.ReadFileInBackground(simpler, true).ConfigureAwait(false);
                if (file == null)
                    break;
                await engine.EnterThreadPool;
                m2WithSkin.simplerSkins.Add(new M2Skin(new MemoryBinaryReader(file)));
            }
            return m2WithSkin;
        }

        private async ValueTask<M2WithSkin?> LoadM2WithSkins(FileId path)
        {
            path = path.Replace("mdx", "M2", StringComparison.InvariantCultureIgnoreCase);
            path = path.Replace("mdl", "M2", StringComparison.InvariantCultureIgnoreCase); // apparently there are still some MDL models	
            
            if (m2s.TryGetValue(path, out var m2Data))
            {
                if (m2Data == null)
                    return null;
                if (m2Data.TryGetTarget(out var target))
                    return target;
                m2s.Remove(path);
            }

            if (m2sCurrentlyLoaded.TryGetValue(path, out var loadInProgress))
            {
                return await loadInProgress;
            }

            var completion = new TaskCompletionSource<M2WithSkin?>();
            m2sCurrentlyLoaded[path] = completion.Task;
            try
            {

            // (all of its files without going back to the game thread between them: each time is a wait for a frame)
            var m2WithSkin = await ReadM2WithSkins(path).ConfigureAwait(false);
            await engine.EnterGameLoop;

            if (m2WithSkin == null)
            {
                Console.WriteLine("Cannot load model " + path);
                m2s[path] = null;
                completion.SetResult(null);
                m2sCurrentlyLoaded.Remove(path);
                return null;
            }
            m2s[path] = new WeakReference<M2WithSkin>(m2WithSkin);
            completion.SetResult(m2WithSkin);
            m2sCurrentlyLoaded.Remove(path);
            return m2WithSkin;

            }
            catch (Exception e)
            {
                // a wedged completion here would hang every future load of this model
                await engine.EnterGameLoop; // the throw may have happened on the thread pool
                Console.WriteLine("Error while loading model " + path + ": " + e);
                completion.SetResult(null);
                m2sCurrentlyLoaded.Remove(path);
                return null;
            }
        }
        
        public void RenderGUI()
        {
        }
        
        ushort ResolveShaderID1(ushort shaderId, M2 m2, in M2Batch textureUnit, bool Use_Texture_Combiner_Combos, int blendingMode)
        {
            // According to Wowdev.wiki textureUnits with shaderID 0x8000 should not be rendered
            if ((shaderId & 0x8000) != 0)
                return shaderId;

            ushort shaderID = shaderId;

            if (!Use_Texture_Combiner_Combos)
            {
                short textureUnitValue = m2.tex_unit_lookup_table[textureUnit.textureUnitLookupId];

                bool envMapped = textureUnitValue == -1;
                bool isTransparent = blendingMode != 0;

                shaderID = (ushort)((isTransparent ? 0x10 : 0) | (envMapped ? 0x80 : 0));

                if (textureUnitValue == 1)
                {
                    shaderID |= 0x4000;
                }
            }
            else
            {
                // the batch says where its combiners start, they make up the real id
                shaderID = 0;
                // Name is guessed based on usage below
                Span<int> blendOverrideModifier = stackalloc int[2];

                for (int i = 0; i < Math.Min((int)textureUnit.textureCount, 2); i++)
                {
                    int blendOverride = m2.textureCombinerCombos!.Value[i + shaderId];

                    if (i == 0 && blendingMode == 0)
                        blendOverride = 0;

                    short textureUnitValue = m2.tex_unit_lookup_table[i + textureUnit.textureUnitLookupId];
                    bool isEnvMapped = textureUnitValue == -1;
                    bool isTransparent = textureUnitValue == 1;

                    blendOverrideModifier[i] = blendOverride | ((isEnvMapped ? 1 : 0) * 8);

                    if (isTransparent && i + 1 == textureUnit.textureCount)
                        shaderID |= 0x4000;

                }

                shaderID |= (ushort)((blendOverrideModifier[0] * 16) | blendOverrideModifier[1]);
            }

            return shaderID;
        }

        private static (ModelPixelShader, ModelVertexShader)[] M2ShaderTable = new[]
        {
            (ModelPixelShader.Opaque_Mod2xNA_Alpha, ModelVertexShader.Diffuse_T1_Env),
            (ModelPixelShader.Opaque_AddAlpha, ModelVertexShader.Diffuse_T1_Env),
            (ModelPixelShader.Opaque_AddAlpha_Alpha, ModelVertexShader.Diffuse_T1_Env),
            (ModelPixelShader.Opaque_Mod2xNA_Alpha_Add, ModelVertexShader.Diffuse_T1_Env_T1),
            (ModelPixelShader.Mod_AddAlpha, ModelVertexShader.Diffuse_T1_Env),
            (ModelPixelShader.Opaque_AddAlpha, ModelVertexShader.Diffuse_T1_T1),
            (ModelPixelShader.Mod_AddAlpha, ModelVertexShader.Diffuse_T1_T1),
            (ModelPixelShader.Mod_AddAlpha_Alpha, ModelVertexShader.Diffuse_T1_Env),
            (ModelPixelShader.Opaque_Alpha_Alpha, ModelVertexShader.Diffuse_T1_Env),
            (ModelPixelShader.Opaque_Mod2xNA_Alpha_3s, ModelVertexShader.Diffuse_T1_Env_T1),
            (ModelPixelShader.Opaque_AddAlpha_Wgt, ModelVertexShader.Diffuse_T1_T1),
            (ModelPixelShader.Mod_Add_Alpha, ModelVertexShader.Diffuse_T1_Env),
            (ModelPixelShader.Opaque_ModNA_Alpha, ModelVertexShader.Diffuse_T1_Env),
            (ModelPixelShader.Mod_AddAlpha_Wgt, ModelVertexShader.Diffuse_T1_Env),
            (ModelPixelShader.Mod_AddAlpha_Wgt, ModelVertexShader.Diffuse_T1_T1),
            (ModelPixelShader.Opaque_AddAlpha_Wgt, ModelVertexShader.Diffuse_T1_T2),
            (ModelPixelShader.Opaque_Mod_Add_Wgt, ModelVertexShader.Diffuse_T1_Env),
            (ModelPixelShader.Opaque_Mod2xNA_Alpha_UnshAlpha, ModelVertexShader.Diffuse_T1_Env_T1),
            (ModelPixelShader.Mod_Dual_Crossfade, ModelVertexShader.Diffuse_T1),
            (ModelPixelShader.Mod_Depth, ModelVertexShader.Diffuse_EdgeFade_T1),
            (ModelPixelShader.Opaque_Mod2xNA_Alpha_Alpha, ModelVertexShader.Diffuse_T1_Env_T2),
            (ModelPixelShader.Mod_Mod, ModelVertexShader.Diffuse_EdgeFade_T1_T2),
            (ModelPixelShader.Mod_Masked_Dual_Crossfade, ModelVertexShader.Diffuse_T1_T2),
            (ModelPixelShader.Opaque_Alpha, ModelVertexShader.Diffuse_T1_T1),
            (ModelPixelShader.Opaque_Mod2xNA_Alpha_UnshAlpha, ModelVertexShader.Diffuse_T1_Env_T2),
            (ModelPixelShader.Mod_Depth, ModelVertexShader.Diffuse_EdgeFade_Env),
            (ModelPixelShader.Guild, ModelVertexShader.Diffuse_T1_T2_T1),
            (ModelPixelShader.Guild_NoBorder, ModelVertexShader.Diffuse_T1_T2),
            (ModelPixelShader.Guild_Opaque, ModelVertexShader.Diffuse_T1_T2_T1),
            (ModelPixelShader.Illum, ModelVertexShader.Diffuse_T1_T1),
            (ModelPixelShader.Mod_Mod_Mod_Const, ModelVertexShader.Diffuse_T1_T2_T3),
            (ModelPixelShader.Mod_Mod_Mod_Const, ModelVertexShader.Color_T1_T2_T3),
            (ModelPixelShader.Opaque, ModelVertexShader.Diffuse_T1),
            (ModelPixelShader.Mod_Mod2x, ModelVertexShader.Diffuse_EdgeFade_T1_T2),
            (ModelPixelShader.Mod, ModelVertexShader.Diffuse_EdgeFade_T1),
            (ModelPixelShader.Mod_Mod_Depth, ModelVertexShader.Diffuse_EdgeFade_T1_T2)
        };
        
        private ModelPixelShader GetNewPixelShaderID(short shaderId, ushort textureCount)
        {
            ModelPixelShader result = ModelPixelShader.Opaque;

		    if (shaderId < 0)
		    {
			    int shaderTableEntry = shaderId & 0x7FFF;

                if (shaderTableEntry >= M2ShaderTable.Length)
				    return ModelPixelShader.Opaque;

			    result = M2ShaderTable[shaderTableEntry].Item1;
		    }
		    else if (textureCount == 1)
		    {
			    result = (shaderId & 0x70) != 0 ? ModelPixelShader.Mod : ModelPixelShader.Opaque;
		    }
		    else
		    {
			    if ((shaderId & 0x70) > 0)
			    {
				    switch (shaderId & 0x7)
				    {
				    case 3:
				    {
					    result = ModelPixelShader.Mod_Add;
					    break;
				    }
				    case 4:
				    {
					    result = ModelPixelShader.Mod_Mod2x;
					    break;
				    }
				    case 6:
				    {
					    result = ModelPixelShader.Mod_Mod2xNA;
					    break;
				    }
				    case 7:
				    {
					    result = ModelPixelShader.Mod_AddNA;
					    break;
				    }

				    default:
				    {
					    result = ModelPixelShader.Mod_Mod;
					    break;
				    }
				    }
			    }
			    else
			    {
                    switch (shaderId & 0x7)
				    {
				    case 0:
				    {
					    result = ModelPixelShader.Opaque_Opaque;
					    break;
				    }
				    case 3:
				    case 7:
				    {
					    result = ModelPixelShader.Opaque_AddAlpha;
					    break;
				    }
				    case 4:
				    {
					    result = ModelPixelShader.Opaque_Mod2x;
					    break;
				    }
				    case 6:
				    {
					    result = ModelPixelShader.Opaque_Mod2xNA;
					    break;
				    }

				    default:
				    {
					    result = ModelPixelShader.Opaque_Mod;
					    break;
				    }
				    }
			    }
		    }

		    return result;
        }
        
        private static ModelVertexShader GetNewVertexShaderID(short shaderId, ushort textureCount)
        {
            if (shaderId < 0)
            {
                int entry = shaderId & 0x7FFF;
                return entry < M2ShaderTable.Length ? M2ShaderTable[entry].Item2 : ModelVertexShader.Diffuse_T1;
            }

            bool environment1 = (shaderId & 0x80) != 0;
            bool environment2 = (shaderId & 0x8) != 0;
            bool secondCoordinates = (shaderId & 0x4000) != 0;
            if (textureCount == 1)
                return environment1 ? ModelVertexShader.Diffuse_Env :
                    secondCoordinates ? ModelVertexShader.Diffuse_T2 : ModelVertexShader.Diffuse_T1;
            if (environment1)
                return environment2 ? ModelVertexShader.Diffuse_Env_Env : ModelVertexShader.Diffuse_Env_T1;
            return environment2 ? ModelVertexShader.Diffuse_T1_Env :
                secondCoordinates ? ModelVertexShader.Diffuse_T1_T2 : ModelVertexShader.Diffuse_T1_T1;
        }

        private static int GetTexCoordSources(ModelVertexShader shader)
        {
            const M2TexCoordSource uv1 = M2TexCoordSource.Uv1, uv2 = M2TexCoordSource.Uv2,
                environment = M2TexCoordSource.Environment, first = M2TexCoordSource.First;
            var (source1, source2, source3) = shader switch
            {
                ModelVertexShader.Diffuse_Env or ModelVertexShader.Diffuse_EdgeFade_Env => (environment, uv1, uv1),
                ModelVertexShader.Diffuse_T1_T2 or ModelVertexShader.Diffuse_EdgeFade_T1_T2 or
                    ModelVertexShader.BW_Diffuse_T1_T2 or ModelVertexShader.Color_T1_T2_T3 or
                    ModelVertexShader.Diffuse_T1_T2_T3 => (uv1, uv2, uv2),
                ModelVertexShader.Diffuse_T1_T2_T1 => (uv1, uv2, first),
                ModelVertexShader.Diffuse_T1_Env => (uv1, environment, first),
                ModelVertexShader.Diffuse_T1_Env_T1 => (uv1, environment, first),
                ModelVertexShader.Diffuse_T1_Env_T2 => (uv1, environment, uv2),
                ModelVertexShader.Diffuse_Env_T1 => (environment, uv1, uv1),
                ModelVertexShader.Diffuse_Env_Env => (environment, environment, environment),
                ModelVertexShader.Diffuse_Env_T2_Wrath => (environment, uv2, uv2),
                ModelVertexShader.Diffuse_T2 or ModelVertexShader.Diffuse_T2_Wrath => (uv2, uv2, uv2),
                _ => (uv1, uv1, first)
            };
            return (int)source1 | (int)source2 << 2 | (int)source3 << 4;
        }

        (ModelVertexShader, ModelPixelShader) ConvertShaderIDs(M2 m2, in M2Batch batch, ushort batchShaderId)
        {
            // If the shaderId is 0x8000 we don't need to map anything
            if (batchShaderId == 0x8000)
                return (ModelVertexShader.Diffuse_T1, ModelPixelShader.Wrath_Opaque);

            var shaderId = (ushort)(batchShaderId & 0x7FFF);
            ushort textureCount = batch.textureCount;

            ModelPixelShader ps = ModelPixelShader.Wrath_Mod;
            ModelVertexShader vs = ModelVertexShader.Diffuse_Env;
            
            if ((batchShaderId & 0x8000) != 0)
            {
                if (shaderId == 1)
                {
                    vs = ModelVertexShader.Diffuse_T1_Env;
                    ps = ModelPixelShader.Wrath_Opaque_Mod2xNA_Alpha;
                }
                else if (shaderId == 2)
                {
                    vs = ModelVertexShader.Diffuse_T1_Env;
                    ps = ModelPixelShader.Wrath_Opaque_AddAlpha;
                }
                else if (shaderId == 3)
                {
                    vs = ModelVertexShader.Diffuse_T1_Env;
                    ps = ModelPixelShader.Wrath_Opaque_AddAlpha_Alpha;
                }
                else
                {
                    Console.WriteLine("Wrong shader id..?");
                }
            }
            else
            {
                if (textureCount == 0)
                {
                    Console.WriteLine("Fatal: batch has 0 textures");
                }

                ushort t1PixelMode = (ushort)((shaderId >> 4) & 0x7);
                bool t1EnvMapped = ((shaderId >> 4) & 0x8) != 0;
                short textureUnitValue = m2.tex_unit_lookup_table[batch.textureUnitLookupId];

                if (textureCount == 1)
                {
                    // Resolve Vertex Shader Id
                    {
                        if (t1EnvMapped)
                        {
                            vs = ModelVertexShader.Diffuse_Env;
                        }
                        else if (textureUnitValue == 1)
                        {
                            vs = ModelVertexShader.Diffuse_T2_Wrath;
                        }
                        else
                        {
                            vs = ModelVertexShader.Diffuse_T1;
                        }
                    }

                    // Resolve Pixel Shader Id
                    {
                        if (t1PixelMode == 0)
                        {
                            ps = ModelPixelShader.Wrath_Opaque;
                        }
                        /*else if (t1PixelMode == 1)
                        {
                            textureUnit.pixelShaderId = PixelShaderID::Mod;
                        }*/
                        else if (t1PixelMode == 2)
                        {
                            ps = ModelPixelShader.Wrath_Decal;
                        }
                        else if (t1PixelMode == 3)
                        {
                            ps = ModelPixelShader.Wrath_Add;
                        }
                        else if (t1PixelMode == 4)
                        {
                            ps = ModelPixelShader.Wrath_Mod2x;
                        }
                        else if (t1PixelMode == 5)
                        {
                            ps = ModelPixelShader.Wrath_Fade;
                        }
                        else
                        {
                            ps = ModelPixelShader.Wrath_Mod;
                        }
                    }
                }
                else
                {
                    ushort t2PixelMode = (ushort)(shaderId & 0x7);
                    bool t2EnvMapped = (shaderId & 0x8) != 0;

                    // Resolve Vertex Shader Id
                    {
                        if (t1EnvMapped && !t2EnvMapped)
                        {
                            vs = ModelVertexShader.Diffuse_Env_T2_Wrath;
                        }
                        else if (!t1EnvMapped && t2EnvMapped)
                        {
                            vs = ModelVertexShader.Diffuse_T1_Env;
                        }
                        else if (t1EnvMapped && t2EnvMapped)
                        {
                            vs = ModelVertexShader.Diffuse_Env_Env;
                        }
                        else
                        {
                            vs = ModelVertexShader.Diffuse_T1_T2;
                        }
                    }

                    // Resolve Pixel Shader Id
                    {
                        if (t1PixelMode == 0)
                        {
                            if (t2PixelMode == 0)
                            {
                                ps = ModelPixelShader.Wrath_Opaque_Opaque;
                            }
                            /*else if (t2PixelMode == 1)
                            {
                                textureUnit.pixelShaderId = PixelShaderID::Opaque_Mod;
                            }*/
                            else if (t2PixelMode == 3)
                            {
                                ps = ModelPixelShader.Wrath_Opaque_Add;
                            }
                            else if (t2PixelMode == 4)
                            {
                                ps = ModelPixelShader.Wrath_Opaque_Mod2x;
                            }
                            else if (t2PixelMode == 6)
                            {
                                ps = ModelPixelShader.Wrath_Opaque_Mod2xNA;
                            }
                            else if (t2PixelMode == 7)
                            {
                                ps = ModelPixelShader.Wrath_Opaque_AddNA;
                            }
                            else
                            {
                                ps = ModelPixelShader.Wrath_Opaque_Mod;
                            }
                        }
                        else if (t1PixelMode == 1)
                        {
                            if (t2PixelMode == 0)
                            {
                                ps = ModelPixelShader.Wrath_Mod_Opaque;
                            }
                            else if (t2PixelMode == 3)
                            {
                                ps = ModelPixelShader.Wrath_Mod_Add;
                            }
                            else if (t2PixelMode == 4)
                            {
                                ps = ModelPixelShader.Wrath_Mod_Mod2x;
                            }
                            else if (t2PixelMode == 6)
                            {
                                ps = ModelPixelShader.Wrath_Mod_Mod2xNA;
                            }
                            else if (t2PixelMode == 7)
                            {
                                ps = ModelPixelShader.Wrath_Mod_AddNA;
                            }
                            else
                            {
                                ps = ModelPixelShader.Wrath_Mod_Mod;
                            }
                        }
                        else if (t1PixelMode == 3 && t2PixelMode == 1)
                        {
                            ps = ModelPixelShader.Wrath_Add_Mod;
                        }
                        else if (t1PixelMode == 4 && t2PixelMode == 1)
                        {
                            ps = ModelPixelShader.Wrath_Mod2x_Mod;
                        }
                        else if (t1PixelMode == 4 && t2PixelMode == 4)
                        {
                            ps = ModelPixelShader.Wrath_Mod2x_Mod2x;
                        }
                        else
                        {
                            Console.WriteLine("Unknown pixel shader combination: {0}, {1} shader: {2}", t1PixelMode, t2PixelMode, shaderId);
                        }
                    }
                }
            }

            return (vs, ps);
        }
        
        public void Dispose()
        {
            foreach (var mesh in internalMeshes.Values)
                if (mesh != null && mesh.TryGetTarget(out var target))
                    meshManager.DisposeMesh(target.mesh);
        }
    }
}
