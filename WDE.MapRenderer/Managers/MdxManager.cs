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
    }
    
    public class MdxManager : System.IDisposable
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
            public int m2_pad1;
            public int m2_pad2;
            public int m2_pad3;
            public Vector4 mesh_color;
        };

        public class MdxInstance
        {
            public IMesh mesh;
            public (Material material, int submesh, MdxBatchData batch)[] materials;
            public M2 model;
            public float scale = 1;
            public FileId fileId;
            public uint displayId;
            private bool? hasAnimations;
            public List<(M2AttachmentType, MdxInstance)>? attachments;

            public bool HasAnimations
            {
                get
                {
                    if (hasAnimations.HasValue)
                        return hasAnimations.Value;
                    
                    if (model.sequences.Length == 0)
                        return false;

                    if (model.bones.Length == 0 && model.colors.Length == 0 && model.texture_transforms.Length == 0)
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
        }

        private class InternalMesh
        {
            public IMesh mesh;
            public M2 m2;
            public M2Skin skin;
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

            FileId m2FilePath;
            uint extendedDisplayInfoId;
            float creatureModelScale;
            unsafe
            {
                if (!creatureDisplayInfoStore.TryGetValue(displayid, out var creatureDisplayInfo) ||
                    !creatureModelDataStore.TryGetValue((uint)creatureDisplayInfo->ModelId, out var modelData))
                {
                    Console.WriteLine("Cannot find model " + displayid);
                    creaturemeshes[displayid] = null;
                    completion.SetResult(null);
                    creatureMeshesCurrentlyLoaded.Remove(displayid);
                    return null;
                }
                m2FilePath = modelData->ModelName;
                extendedDisplayInfoId = creatureDisplayInfo->ExtendedDisplayInfoID;
                creatureModelScale = creatureDisplayInfo->CreatureModelScale;
            }
            var m2File = await InternalLoadM2Mesh(m2FilePath);

            if (m2File == null)
            {
                Console.WriteLine("Cannot find model " + displayid + " (" + m2FilePath + ")");
                creaturemeshes[displayid] = null;
                completion.SetResult(null);
                creatureMeshesCurrentlyLoaded.Remove(displayid);
                return null;
            }

            var mesh = m2File.mesh;
            M2 m2 = m2File.m2;
            M2Skin skin = m2File.skin;

            // 1 : load items to define active geosets
            // 2 : if no item, set default geosets
            bool isCharacterModel = false;
            HashSet<int>? activeGeosets = null;
            
            List<(M2AttachmentType, MdxInstance)>? attachments = null;
            
            if (extendedDisplayInfoId > 0)
            {
                bool hasDisplayInfoExtra;
                (uint Race, uint Gender, int HairStyle, int BeardStyle, uint Helm, uint Shoulder, uint Shirt, uint Cuirass, uint Legs, uint Boots, uint Gloves, uint Cape, uint Tabard, uint Belt) displayinfoextra = default;
                unsafe
                {
                    hasDisplayInfoExtra = creatureDisplayInfoExtraStore.TryGetValue(extendedDisplayInfoId, out var dei);
                    if (hasDisplayInfoExtra)
                    {
                        displayinfoextra = (dei->Race, dei->Gender, dei->HairStyle, dei->BeardStyle, dei->Helm, dei->Shoulder,
                            dei->Shirt, dei->Cuirass, dei->Legs, dei->Boots, dei->Gloves, dei->Cape, dei->Tabard, dei->Belt);
                    }
                }
                if (hasDisplayInfoExtra)
                {
                    attachments = new();

                    isCharacterModel = true;
                    int geosetSkin = 0;
                    int geosetHair = 0; // Hair: { 1 - 21: various hairstyles}
                    int geosetFacial1 = 100; // Facial1: {1-8: varies} (usually beard, but not always)
                    int geosetFacial2 = 200; // Facial2: {1: none (DNE), 2-6: varies} (usually mustacheᵘ, but not always)
                    int geosetFacial3 = 300; // Facial3: { 1: none(DNE), 2 - 11: varies} (usually sideburnsᵘ, but not always)
                    int geosetGlove = 401;  // {0: No Geoset; 1: Default; 2: Thin; 3: Folded; 4: Thick}
                    int geosetBoots = 501; // {0: No Geoset; 1: Default; 2: High Boot; 3: Folded Boot; 4: Puffed; 5: Boot 4}
                    int geosetTail = 600; 
                    int geosetEars = 702; // {1: none (DNE), 2: ears}
                    int geosetSleeves = 801; // {1: Default (No Geoset); 2: Flared Sleeve; 3: Puffy Sleeve; 4: Panda Collar Shirt}
                    int geosetlegcuffs = 901; // {1: Default (No Geoset); 2: Flared Pant Cuff; 3: Knickers; 4: Panda Pants}
                    int geosetChest = 1001; // {1: Default (No Geoset); 2: Doublet; 3: Body 2; 4: Body 3}
                    int geosetpants = 1101; // {1: Default (No Geoset); 2: Mini Skirt; 4: Heavy}
                    int geosetTabard = 1201; // {1: Default (No Geoset); 2: Tabard}
                    int geosetTrousers = 1301; // {0: No Geoset; 1: Default; 2: Long Skirt}
                    int geosetFemaleLoincloth = 1400; // DH/Pandaren female Loincloth
                    int geosetCloak = 1501; // {1: Default (No Geoset); 2: Ankle Length; 3: Knee Length; 4: Split Banner; 5: Tapered Waist; // 6: Notched Back; 7: Guild Cloak; 8: Split (Long); 9: Tapered (Long); 10: Notched (Long)}
                    int geosetNoseEarrings = 1600; // geoset4 in CharacterFacialHairStyles ?
                    int geosetEyeglows = 1700; // small\big ears for BloodElves
                    int geosetBelt = 1801; // {0: No Geoset; 1: Default; 2: Heavy Belt; 3: Panda Cord Belt}
                    int geosetBone = 1900; // ?
                    int geosetFeet = 2001; // {0: No Geoset; 1: Default (Basic Shoes); 2: Toes}
                    int geosetHead = 2101; // {0: No Geoset; 1: Show Head}. default = show head ?
                    int geosetTorso = 2201;// {0: No Geoset; 1: Default; 2: Covered Torso}
                    int geosetHandsAttachments = 2301;  // {0: No Geoset; 1: Default}
                    int geosetHeadAttachments = 2400;
                    int geosetBlindfolds = 2500;
                    int geosetShoulders = 2600; // {0: No Geoset; 1: Show Shoulders, SL+ 2: Non-Mythic only; 3: Mythic}
                    int geosetHelm = 2701; // {1: Default (No Geoset); 2: Helm 1; SL+ 3: Non-Mythic only; 4: Mythic}
                    int geosetUNK28 = 2801; // {0: No Geoset; 1: Default}

                    // hair
                    unsafe
                    {
                        CharHairGeosets* hairstyle = null;
                        foreach (var charHair in charHairGeosetsStore)
                        {
                            if (charHair->RaceID == displayinfoextra.Race && charHair->SexId == displayinfoextra.Gender &&
                                charHair->VariationId == displayinfoextra.HairStyle)// maybe +1 like beards ?
                            {
                                hairstyle = charHair;
                                break;
                            }
                        }
                        if (hairstyle != null)
                        {
                            if (hairstyle->ShowScalp != 0 && hairstyle->GeosetId == 0)
                            {
                                // looks like scalp geoset is 1?
                                geosetHair = 1;
                            }
                            else
                            {
                                geosetHair += hairstyle->GeosetId;
                            }
                            // use CharHairGeosetsStore.ShowScalp (bald) or is it only some client stuff ?
                            // showscalp seems to be used for some races like goblins that don't use normal variations, but how ?
                        }
                        else
                        {
                            geosetHair = 1; // scalp?
                        }
                    }
                    //else Console.WriteLine("invalid hairstyle id for display id " + creatureDisplayInfo.Id + " race " + displayinfoextra.Race + " gender " + displayinfoextra.Gender);
                    // goblin males require to always lookup hairstyle even with default because their scalp geoset is an edditional geoset defined in charHairGeosetsStore variation 0
                    // but goblin females don't have an entry in it at all and will error there


                    // facial hair
                    // using first of default because it seems some NPCs use invalid variation id
                    unsafe
                    {
                        CharacterFacialHairStyles* facialhairstyle = null;
                        foreach (var x in characterFacialHairStylesStore)
                        {
                            if (x->RaceID == displayinfoextra.Race && x->SexId == displayinfoextra.Gender &&
                                x->VariationId == displayinfoextra.BeardStyle) // maybe variation +1
                            {
                                facialhairstyle = x;
                                break;
                            }
                        }
                        if (facialhairstyle != null)
                        {
                            geosetFacial1 += facialhairstyle->Geoset1;
                            geosetFacial2 += facialhairstyle->Geoset2; // apparently this is group 3 ? verify in game.
                            geosetFacial3 += facialhairstyle->Geoset3;
                            geosetNoseEarrings += facialhairstyle->Geoset4;
                            geosetEyeglows += facialhairstyle->Geoset5;
                        }
                    }
                    // else Console.WriteLine("invalid facialhairstyle id for display id " + creatureDisplayInfo.Id + " race " + displayinfoextra.Race + " gender " + displayinfoextra.Gender);

                    if (displayinfoextra.Helm > 0)
                    {
                        bool hasHelmDisplayInfo;
                        int helmGeosetGroup1 = 0, helmVisFemale = 0, helmVisMale = 0;
                        unsafe
                        {
                            hasHelmDisplayInfo = itemDisplayInfoStore.TryGetValue(displayinfoextra.Helm, out var helmDisplayInfo);
                            if (hasHelmDisplayInfo)
                            {
                                helmGeosetGroup1 = helmDisplayInfo->geosetGroup1;
                                helmVisFemale = helmDisplayInfo->helmetGeosetVisFemale;
                                helmVisMale = helmDisplayInfo->helmetGeosetVisMale;
                            }
                        }
                        if (hasHelmDisplayInfo)
                        {
                        // geoset group 2 ? some enable/disable 2100 (head) ?
                        geosetHelm = 2702 + helmGeosetGroup1;
                        var itemModel = await LoadItemMesh(displayinfoextra.Helm, false, displayinfoextra.Race, displayinfoextra.Gender);
                        if (itemModel != null)
                        {
                            attachments.Add((M2AttachmentType.Helm, itemModel));

                            // set helm geoset visibility
                            // todo : figure out what negative hidegeoset numbers means
                            // do we restore default or set none ?
                            int helmetGeosetVisDataId = 0;

                            if (displayinfoextra.Gender == 1) // female
                                    helmetGeosetVisDataId = helmVisFemale;
                            else // male
                                    helmetGeosetVisDataId = helmVisMale;

                            if (helmetGeosetVisDataId > 0)
                            {
                                unsafe
                                {
                                    if (!helmetGeosetVisDataStore.TryGetValue((uint)helmetGeosetVisDataId, out var helmetGeosetVisData))
                                        throw new Exception("Not expected");
                                    for (int i = 0; i < 32; i++)
                                    {
                                        uint maskPow = (uint)Math.Pow(2, i-1);
                                        // if the current set hair geoset is this flag
                                        if (geosetHair == i)
                                        { // check if this flag is set to be hidden in helmetGeosetVisData
                                            if ((helmetGeosetVisData->HairFlags & maskPow) != 0)
                                                geosetHair = 1;
                                        }
                                        if ((geosetEars - 700) == i) // ears
                                        {
                                            if ((helmetGeosetVisData->EarsFlags & maskPow) != 0)
                                                geosetEars = 701; // no ears. maybe 700(don't render at all)
                                        }
                                        if ((geosetFacial1 - 100) == i) // facial1
                                            if ((helmetGeosetVisData->Facial1Flags & maskPow) != 0)
                                                geosetFacial1 = 101;
                                        if ((geosetFacial2 - 200) == i) // facial2
                                        {
                                            if ((helmetGeosetVisData->Facial2Flags & maskPow) != 0)
                                                geosetFacial2 = 201;
                                        }
                                        if ((geosetFacial3 - 300) == i) // facial3
                                        {
                                            if ((helmetGeosetVisData->Facial3Flags & maskPow) != 0)
                                                geosetFacial3 = 301;
                                        }
                                        if ((geosetEyeglows - 1700) == i) // eyes
                                        {
                                            if ((helmetGeosetVisData->EyesFlags & maskPow) != 0)
                                                geosetEyeglows = 1700;
                                        }
                                        // guessed MiscFlags is geosetNoseEarrings, could be wrong, no documentation available.
                                        if ((geosetNoseEarrings - 1600) == i) // eyes
                                        {
                                            if ((helmetGeosetVisData->MiscFlags & maskPow) != 0)
                                                geosetNoseEarrings = 1600;
                                        }
                                    }
                                }
                            }
                        }
                        }
                    }

                    if (displayinfoextra.Shoulder > 0)
                    {
                        int shoulderGeosetGroup1 = 0;
                        unsafe
                        {
                            if (itemDisplayInfoStore.TryGetValue((uint)displayinfoextra.Shoulder, out var shoulderInfo))
                                shoulderGeosetGroup1 = shoulderInfo->geosetGroup1;
                        }
                        geosetShoulders = 2601 + shoulderGeosetGroup1;
                        var shoulderLeft = await LoadItemMesh(displayinfoextra.Shoulder, false, 0, 0);
                        if (shoulderLeft != null)
                            attachments.Add((M2AttachmentType.ShoulderLeft, shoulderLeft));

                        var shoulderRight = await LoadItemMesh(displayinfoextra.Shoulder, true, 0, 0);
                        if (shoulderRight != null)
                            attachments.Add((M2AttachmentType.ShoulderRight, shoulderRight));
                    }

                    unsafe
                    {
                        if (displayinfoextra.Shirt > 0)
                        {
                            if (itemDisplayInfoStore.TryGetValue((uint)displayinfoextra.Shirt, out var shirtInfo))
                            {
                                geosetSleeves = 801 + shirtInfo->geosetGroup1;
                                geosetChest = 1001 + shirtInfo->geosetGroup2;
                            }
                        }
                        if (displayinfoextra.Cuirass > 0)
                        {
                            if (itemDisplayInfoStore.TryGetValue((uint)displayinfoextra.Cuirass, out var cuirassInfo))
                            {
                                geosetSleeves = 801 + cuirassInfo->geosetGroup1;
                                geosetChest = 1001 + cuirassInfo->geosetGroup2;
                                // 1301 trousers set below
                                // in later expensions, geoset group 4 and 5 ?
                            }
                        }

                        if (displayinfoextra.Legs > 0)
                        {
                            if (itemDisplayInfoStore.TryGetValue((uint)displayinfoextra.Legs, out var legsInfo))
                            {
                                geosetpants = 801 + legsInfo->geosetGroup1;
                                geosetlegcuffs = 1001 + legsInfo->geosetGroup2;
                                geosetTrousers = 1301 + legsInfo->geosetGroup3;
                            }

                            // Chest Robes set legs trousers in priority
                            // Priority : Chest geosetGroup[2] (1301 set) > Pants geosetGroup[2] (1301 set)
                            if (displayinfoextra.Cuirass > 0)
                                if (itemDisplayInfoStore.TryGetValue((uint)displayinfoextra.Cuirass, out var cuirassInfo2) && cuirassInfo2->geosetGroup3 > 0)
                                    geosetTrousers = 1301 + cuirassInfo2->geosetGroup3;

                        }

                        if (displayinfoextra.Boots > 0)
                        {
                            if (itemDisplayInfoStore.TryGetValue((uint)displayinfoextra.Boots, out var bootsInfo))
                            {
                                geosetBoots = 501 + bootsInfo->geosetGroup1;
                                geosetFeet = 2002 + bootsInfo->geosetGroup2;
                            }
                        }

                        if (displayinfoextra.Gloves > 0)
                        {
                            if (itemDisplayInfoStore.TryGetValue((uint)displayinfoextra.Gloves, out var glovesInfo))
                            {
                                geosetGlove = 401 + glovesInfo->geosetGroup1;
                                geosetHandsAttachments = 2301 + glovesInfo->geosetGroup2;
                            }
                        }

                        if (displayinfoextra.Cape > 0)
                        {
                            if (itemDisplayInfoStore.TryGetValue((uint)displayinfoextra.Cape, out var capeInfo))
                                geosetCloak = 1501 + capeInfo->geosetGroup1;
                        }

                        if (displayinfoextra.Tabard > 0)
                        {
                            if (itemDisplayInfoStore.TryGetValue((uint)displayinfoextra.Tabard, out var tabardInfo))
                                geosetTabard = 1201 + tabardInfo->geosetGroup1;
                        }

                        if (displayinfoextra.Belt > 0) // priority : belt > tabard
                        {
                            if (itemDisplayInfoStore.TryGetValue((uint)displayinfoextra.Belt, out var beltInfo))
                                geosetBelt = 1801 + beltInfo->geosetGroup1;
                        }
                    }
                    // Priority : Chest geosetGroup[2] (1301 set) > Pants geosetGroup[2] (1301 set) > Boots geosetGroup[0] (501 set) > Pants geosetGroup[1] (901 set)
                    
                    
                    activeGeosets = new HashSet<int>(){ geosetSkin, geosetHair, geosetFacial1, geosetFacial2, geosetFacial3, geosetGlove, geosetBoots, geosetTail, geosetEars,
                        geosetSleeves, geosetlegcuffs, geosetChest, geosetpants, geosetTabard, geosetTrousers, geosetFemaleLoincloth, geosetCloak, geosetNoseEarrings, geosetEyeglows, geosetBelt, geosetBone, geosetFeet,
                        geosetHead, geosetTorso, geosetHandsAttachments, geosetHeadAttachments, geosetBlindfolds, geosetShoulders, geosetHelm, geosetUNK28 };
                }
            }
            
            (Material, int, MdxBatchData batch)[] materials = new (Material, int, MdxBatchData)[skin.Batches.Length];
            int j = 0;
            foreach (var batch in skin.Batches)
            {
                if (batch.skinSectionIndex == ushort.MaxValue ||
                    batch.materialIndex >= m2.materials.Length ||
                    batch.skinSectionIndex >= skin.SubMeshes.Length)
                {
                    Console.WriteLine("Sth wrong with batch " + j + " in model " + displayid);
                    continue;
                }

                if (IsBatchAlwaysInvisible(m2, in batch))
                    continue;

                var sectionSkinSectionId = skin.SubMeshes[batch.skinSectionIndex].skinSectionId;
                var sectionIndexCount = skin.SubMeshes[batch.skinSectionIndex].indexCount;
                var sectionIndexStart = skin.SubMeshes[batch.skinSectionIndex].indexStart;
                
                // titi, check if element is active
                // loading all meshes for non humanoids (crdisplayinfoextra users), might need tob e tweaked
                var geosetActive = !isCharacterModel || activeGeosets!.Contains(sectionSkinSectionId);
                if (!geosetActive)
                     continue;

                j++;

                ITexture? th = null;
                ITexture? th2 = null;
                ITexture? th3 = null;
                for (int i = 0; i < (batch.textureCount >= 5 ? 1 : batch.textureCount); ++i)
                {
                    if (batch.textureLookupId + i >= m2.texture_lookup_table.Length)
                    {
                        if (th2 != null)
                            th3 = textureManager.EmptyTexture;
                        else if (th != null)
                            th2 = textureManager.EmptyTexture;
                        else
                            th = textureManager.EmptyTexture;
                        Console.WriteLine("File " + displayid + " batch " + j + " tex " + i + " out of range");
                        continue;
                    }
                    var texId = m2.texture_lookup_table[batch.textureLookupId + i];
                    if (texId == -1)
                    {
                        if (th2 != null)
                            th3 = textureManager.EmptyTexture;
                        else if (th != null)
                            th2 = textureManager.EmptyTexture;
                        else
                            th = textureManager.EmptyTexture;
                    }
                    else
                    {
                        var textureDefType = m2.textures[texId].type;
                        
                        FileId? texFile = null;
                        
                        if (textureDefType == 0) // if texture is hardcoded
                            texFile = m2.textures[texId].filename.AsString();

                        // character models
                        else if (isCharacterModel) // doesn't have a CreatureDisplayInfoExtra entry
                        {
                            unsafe
                            {
                            if (creatureDisplayInfoExtraStore.TryGetValue(extendedDisplayInfoId, out var displayinfoextra))
                            {
                            if (textureDefType == M2Texture.TextureType.TEX_COMPONENT_SKIN) // character skin
                            {
                                // This is for player characters... Creatures always come with a baked texture.
                                // texFile = charSectionsStore.First(x => x.RaceID == displayinfoextra.Race
                                // && x.BaseSection == 0 && x.ColorIndex == displayinfoextra.SkinColor).TextureName1;
                                texFile = displayinfoextra->Texture.FileType == FileId.Type.FileName ? "textures\\BakedNpcTextures\\" + displayinfoextra->Texture.FileName.ToString() : textureFileDataStore.TryGetValue((int)displayinfoextra->Texture.FileDataId, out var data) ? data->FileData : null;
                            }

                            // only seen for tauren female facial features
                            else if (textureDefType == M2Texture.TextureType.TEX_COMPONENT_SKIN_EXTRA)
                            {
                                // Console.WriteLine("skin extra extdisp id : " + displayinfoextra.Id);
                                // use skin color or hair color ?
                                texFile = null;
                                foreach (var x in charSectionsStore)
                                {
                                    if (x->RaceID == displayinfoextra->Race && x->SexId == displayinfoextra->Gender
                                                                          && x->ColorIndex ==
                                                                          displayinfoextra->SkinColor &&
                                                                          x->BaseSection == 0)
                                    {
                                        texFile = x->TextureName2;
                                        break;
                                    }
                                }
                            }

                            // mostly used for cloaks
                            else if (textureDefType == M2Texture.TextureType.TEX_COMPONENT_OBJECT_SKIN)
                            {
                                // cloak
                                if (1500 <= sectionSkinSectionId && sectionSkinSectionId <= 1599)
                                {
                                    ItemDisplayInfo* capedisplayinfo = null;
                                    foreach (var x in itemDisplayInfoStore)
                                    {
                                        if (x->Id == displayinfoextra->Cape)
                                        {
                                            capedisplayinfo = x;
                                            break;
                                        }
                                    }
                                    if (capedisplayinfo != null)
                                        texFile = "Item\\ObjectComponents\\Cape\\" + capedisplayinfo->LeftModelTexture.ToString() + ".blp";
                                    if (texFile == default)
                                        Console.WriteLine("Couldn't get Cape texture from displayextra, cape id : " + displayinfoextra->Cape);
                                }
                                else
                                {
                                    // there are probably other object skin types than capes
                                    Console.WriteLine("geoset group not implemented for TEX_COMPONENT_SKIN_EXTRA : " + sectionSkinSectionId);
                                }
                            }

                            else if (textureDefType == M2Texture.TextureType.TEX_COMPONENT_CHAR_HAIR || textureDefType == M2Texture.TextureType.TEX_COMPONENT_CHAR_FACIAL_HAIR) // character skin
                            {
                                // CharHairTextures or charsection ?
                                // 1st version, it's awful.
                                // string hairid = displayinfoextra.HairColor.ToString();
                                //
                                // if (displayinfoextra.HairColor < 10)
                                //     hairid = "0" + hairid;
                                //
                                // var pathsplit = m2FilePath.Split('\\');
                                // texFile = pathsplit[0] + "\\" + pathsplit[1] + "\\Hair00_" + hairid + ".blp";


                                if (sectionSkinSectionId >= 100) // facial hair :: 100-400
                                {
                                    // https://wowdev.wiki/DB/CharSections#Field_Descriptions

                                    // need to combine lower and upper ?
                                    // issue : many of the textures referenced in charSections don't actually exist
                                    // texFile = charSectionsStore.First(x => x.RaceID == displayinfoextra.Race && x.SexId == displayinfoextra.Gender
                                    // && x.ColorIndex == displayinfoextra.HairColor && x.VariationIndex == displayinfoextra.BeardStyle && x.BaseSection == 2).TextureName2;

                                    // this makes no sense but it works, use the hair section but use beard style to get the variation
                                    texFile = null;
                                    foreach (var x in charSectionsStore)
                                    {
                                        if (x->RaceID == displayinfoextra->Race && x->SexId == displayinfoextra->Gender
                                                                              && x->ColorIndex ==
                                                                              displayinfoextra->HairColor &&
                                                                              x->VariationIndex ==
                                                                              displayinfoextra->BeardStyle &&
                                                                              x->BaseSection == 3)
                                        {
                                            texFile = x->TextureName1;
                                            break;
                                        }
                                    }

                                }
                                else // hair < 100
                                {
                                    texFile = null;

                                    foreach (var x in charSectionsStore)
                                    {
                                        if (x->RaceID == displayinfoextra->Race && x->SexId == displayinfoextra->Gender
                                                                              &&  x->ColorIndex == displayinfoextra->HairColor && x->VariationIndex == displayinfoextra->HairStyle && x->BaseSection == 3)
                                        {
                                            texFile = x->TextureName1;
                                            break;
                                        }
                                    }
                                }

                            }
                            }
                            }
                        }

                        // TITI, set creature texture
                        else if (textureDefType == M2Texture.TextureType.TEX_COMPONENT_MONSTER_1) // creature skin1
                        {
                            unsafe
                            {
                                if (creatureDisplayInfoStore.TryGetValue(displayid, out var cdiForTex))
                                {
                                    if (cdiForTex->TextureVariation1.FileType == FileId.Type.FileId)
                                        texFile = cdiForTex->TextureVariation1;
                                    else
                                        texFile = ((string)m2FilePath.FileName).Replace(((string)m2FilePath.FileName).Split('\\').Last(), cdiForTex->TextureVariation1.FileName.ToString()
                                            + ".blp", StringComparison.InvariantCultureIgnoreCase); // replace m2 name by tetxure name
                                }
                            }
                        }

                        else if (textureDefType == M2Texture.TextureType.TEX_COMPONENT_MONSTER_2) // creature skin2
                        {
                            unsafe
                            {
                                if (creatureDisplayInfoStore.TryGetValue(displayid, out var cdiForTex))
                                {
                                    if (cdiForTex->TextureVariation2.FileType == FileId.Type.FileId)
                                        texFile = cdiForTex->TextureVariation2;
                                    else
                                        texFile = ((string)m2FilePath.FileName).Replace(((string)m2FilePath.FileName).Split('\\').Last(), cdiForTex->TextureVariation2.FileName.ToString()
                                            + ".blp", StringComparison.InvariantCultureIgnoreCase); // replace m2 name by tetxure name
                                }
                            }
                        }

                        else if (textureDefType == M2Texture.TextureType.TEX_COMPONENT_MONSTER_3) // creature skin3
                        {
                            unsafe
                            {
                                if (creatureDisplayInfoStore.TryGetValue(displayid, out var cdiForTex))
                                {
                                    if (cdiForTex->TextureVariation3.FileType == FileId.Type.FileId)
                                        texFile = cdiForTex->TextureVariation3;
                                    else
                                        texFile = ((string)m2FilePath.FileName).Replace(((string)m2FilePath.FileName).Split('\\').Last(), cdiForTex->TextureVariation3.FileName.ToString()
                                            + ".blp", StringComparison.InvariantCultureIgnoreCase); // replace m2 name by tetxure name
                                }
                            }
                        }

                        else
                        {
                            Console.WriteLine("Wasn't able to set texture for display id " + displayid);
                            Console.WriteLine("texture type : " + textureDefType + " not implemented yet");
                        }

                        // System.Diagnostics.Debug.WriteLine($"M2 texture path :  {texFile}");
                        // var texFile = textureDef.filename.AsString();
                        if (texFile == default)
                        {
                            Console.WriteLine("texture path is empty for display id : " + displayid + " dispextra : " + extendedDisplayInfoId);
                            Console.WriteLine("texture type : " + textureDefType);
                            Console.WriteLine("skin section id : " + sectionSkinSectionId);
                        }

                        var resTex = await textureManager.GetTexture(texFile);
                        if (th2 != null)
                            th3 = resTex;
                        else if (th != null)
                            th2 = resTex;
                        else
                            th = resTex;
                    }
                }

                var material = CreateMaterial(m2, in batch, th, th2, th3);

                var batchData = new MdxBatchData()
                {
                    activeByDefault = geosetActive,
                    colorIndex = batch.colorIndex,
                    geoset = sectionSkinSectionId,
                    textureTransformIndex = batch.textureUVAnimationLookupId == -1 || batch.textureUVAnimationLookupId >= m2.texture_transforms_lookup_table.Length ? -1 : m2.texture_transforms_lookup_table[batch.textureUVAnimationLookupId],
                    textureTransformIndex2 = batch.textureUVAnimationLookupId == -1 || batch.textureUVAnimationLookupId >= m2.texture_transforms_lookup_table.Length ? -1 : m2.texture_transforms_lookup_table[batch.textureUVAnimationLookupId],
                    model = m2
                };

                materials[j - 1] = (material, batch.skinSectionIndex, batchData);
            }

            if (j == 0)
            {
                Console.WriteLine("Model " + m2FilePath + " has 0 materials");
                creaturemeshes[displayid] = null;
                completion.SetResult(null);
                creatureMeshesCurrentlyLoaded.Remove(displayid);
                return null;
            }

            var mdx = new MdxInstance
            {
                mesh = mesh,
                materials = materials.AsSpan(0, j).ToArray(),
                model = m2,
                attachments = attachments,
                scale = creatureModelScale,
                fileId = m2FilePath,
                displayId = displayid
            };
            creaturemeshes.Add(displayid, new WeakReference<MdxInstance>(mdx)); // titi test
            completion.SetResult(mdx);
            creatureMeshesCurrentlyLoaded.Remove(displayid);
            return mdx;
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

        private Material<MdxMaterialData> CreateMaterial(M2 m2, in M2Batch batch, ITexture? textureHandle1, ITexture? textureHandle2, ITexture? textureHandle3)
        {
            ref readonly var materialDef = ref m2.materials[batch.materialIndex];
            var skinned = !(m2.bones.Length == 0 || m2.bones.Length == 1 && m2.bones[0].flags == 0);
            // @TODO, overriding skinned to true, because in order to render attachments, we need to have bones
            //        this is poor way, there should be a way to dynamcially set skinned or not, but atm there is not, so this is a workaround
            skinned = true;
            var material = materialManager.CreateMaterial<MdxMaterialData>(GetPipeline(materialDef.blending_mode, materialDef.flags.HasFlagFast(M2MaterialFlags.TwoSided), skinned));

            var tex1 = textureHandle1 ?? textureManager.EmptyTexture;
            var tex2 = textureHandle2 ?? textureManager.EmptyTexture;
            var tex3 = textureHandle3 ?? textureManager.EmptyTexture;
            // textures are sampled bindlessly (texture1Index..texture3Index below); keep them alive only
            material.KeepAlive(tex1);
            material.KeepAlive(tex2);
            material.KeepAlive(tex3);

            var trans = 1.0f;
            if (batch.colorIndex != -1 && m2.colors.Length < batch.colorIndex)
            {
                if (m2.colors[batch.colorIndex].alpha.values.Length == 0 ||
                    m2.colors[batch.colorIndex].alpha.values[0].Length == 0)
                    trans = 1;
                else
                    trans = m2.colors[batch.colorIndex].alpha.values[0][0].Value;
            }

            if (batch.textureTransparencyLookupId != -1 && m2.textureWeights.Length > batch.textureTransparencyLookupId)
            {
                if (m2.textureWeights[batch.textureTransparencyLookupId].weight.values.Length > 0 &&
                    m2.textureWeights[batch.textureTransparencyLookupId].weight.values[0].Length > 0)
                    trans *= m2.textureWeights[batch.textureTransparencyLookupId].weight.values[0][0].Value;
            }

            Vector4 mesh_color = new Vector4(1.0f, 1.0f, 1.0f, trans);
            MdxMaterialData data = default;

            data.mesh_color = mesh_color;
            data.texture1Index = engine.TextureManager.GetBindlessIndex(tex1);
            data.texture2Index = engine.TextureManager.GetBindlessIndex(tex2);
            data.texture3Index = engine.TextureManager.GetBindlessIndex(tex3);
            data.translucent = 0;
            if (gameFiles.WoWVersion == GameFilesVersion.Wrath_3_3_5a)
            {
                var shaderId = ResolveShaderID1(batch.shaderId, m2, in batch, (m2.global_flags & M2Flags.FLAG_USE_TEXTURE_COMBINER_COMBOS) != 0, (int)materialDef.blending_mode);
                var shaders = ConvertShaderIDs(m2, in batch, shaderId);
                data.pixel_shader = (int)shaders.Item2;
            }
            else
            {
                data.pixel_shader = (int)GetNewPixelShaderID((short)batch.shaderId, batch.textureCount);
            }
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

            data.unlit = materialDef.flags.HasFlagFast(M2MaterialFlags.Unlit) ? 1 : 0;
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
            }

            if (model.FileType == FileId.Type.FileName)
            {
                // don't know what is the right way to determine the folder name
                // that works for 3.3.5 tho
                var folderPath = "ITEM\\OBJECTCOMPONENTS\\";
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
                            model = Path.ChangeExtension((string)model.FileName, null) + "_" + raceInfo->ClientPrefix.ToString() + (gender == 0 ? "M" : "F") + ".M2";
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

            (Material, int, MdxBatchData)[] materials = new (Material, int, MdxBatchData)[skin.Batches.Length];
            int j = 0;
            foreach (var batch in skin.Batches)
            {
                if (batch.skinSectionIndex == ushort.MaxValue ||
                    batch.materialIndex >= m2.materials.Length ||
                    batch.skinSectionIndex >= skin.SubMeshes.Length)
                {
                    Console.WriteLine("Sth wrong with batch " + j + " in model " + model);
                    continue;
                }

                if (IsBatchAlwaysInvisible(m2, in batch))
                    continue;

                var sectionIndexCount = skin.SubMeshes[batch.skinSectionIndex].indexCount;
                var sectionIndexStart = skin.SubMeshes[batch.skinSectionIndex].indexStart;
                
                j++;

                ITexture? th = null;
                ITexture? th2 = null;
                ITexture? th3 = null;
                for (int i = 0; i < (batch.textureCount >= 5 ? 1 : batch.textureCount); ++i)
                {
                    if (batch.textureLookupId + i >= m2.texture_lookup_table.Length)
                    {
                        if (th2 != null)
                            th3 = textureManager.EmptyTexture;
                        else if (th != null)
                            th2 = textureManager.EmptyTexture;
                        else
                            th = textureManager.EmptyTexture;
                        Console.WriteLine("File " + model + " batch " + j + " tex " + i + " out of range");
                        continue;
                    }
                    var texId = m2.texture_lookup_table[batch.textureLookupId + i];
                    if (texId == -1)
                    {
                        if (th2 != null)
                            th3 = textureManager.EmptyTexture;
                        else if (th != null)
                            th2 = textureManager.EmptyTexture;
                        else
                            th = textureManager.EmptyTexture;
                    }
                    else
                    {
                        var textureDefType = m2.textures[texId].type;
                        FileId texFile = default;
                        if (textureDefType == 0) // if tetx is hardcoded
                            texFile = m2.textures[texId].filename.AsString();
                        else
                        {
                            if (textureDefType != M2Texture.TextureType.TEX_COMPONENT_OBJECT_SKIN)
                                Console.WriteLine("okay, so there is model " + model + " which has texture type: " + textureDefType + ". What is it?");
                            texFile = texture;
                        }

                        var resTex = await textureManager.GetTexture(texFile);
                        if (th2 != null)
                            th3 = resTex;
                        else if (th != null)
                            th2 = resTex;
                        else
                            th = resTex;
                    }
                }

                var batchData = new MdxBatchData()
                {
                    activeByDefault = true,
                    colorIndex = batch.colorIndex,
                    geoset = -1,
                    textureTransformIndex = batch.textureUVAnimationLookupId == -1 || batch.textureUVAnimationLookupId >= m2.texture_transforms_lookup_table.Length ? -1 : m2.texture_transforms_lookup_table[batch.textureUVAnimationLookupId],
                    textureTransformIndex2 = batch.textureUVAnimationLookupId == -1 || batch.textureUVAnimationLookupId >= m2.texture_transforms_lookup_table.Length ? -1 : m2.texture_transforms_lookup_table[batch.textureUVAnimationLookupId],
                    model = m2
                };

                materials[j - 1] = (CreateMaterial(m2, in batch, th, th2, th3), batch.skinSectionIndex, batchData);
            }
            
            if (j == 0)
            {
                Console.WriteLine("Model " + model + " has 0 materials");
                itemMeshes[key] = null;
                completion.SetResult(null);
                itemMeshesCurrentlyLoaded.Remove(key);
                return null;
            }

            var mdx = new MdxInstance
            {
                mesh = mesh,
                materials = materials.AsSpan(0, j).ToArray(),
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

            FileId modelName;
            unsafe
            {
                if (!gameObjectDisplayInfoStore.TryGetValue(gameObjectDisplayId, out var displayInfo))
                {
                    Console.WriteLine("Cannot find model " + gameObjectDisplayId);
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


            (Material, int, MdxBatchData)[] materials = new (Material, int, MdxBatchData)[skin.Batches.Length];
            int j = 0;
            foreach (var batch in skin.Batches)
            {
                if (batch.skinSectionIndex == ushort.MaxValue ||
                    batch.materialIndex >= m2.materials.Length ||
                    batch.skinSectionIndex >= skin.SubMeshes.Length)
                {
                    Console.WriteLine("Sth wrong with batch " + j + " in model " + gameObjectDisplayId);
                    continue;
                }

                if (IsBatchAlwaysInvisible(m2, in batch))
                    continue;

                var sectionIndexCount = skin.SubMeshes[batch.skinSectionIndex].indexCount;
                var sectionIndexStart = skin.SubMeshes[batch.skinSectionIndex].indexStart;
                
                j++;
                
                ITexture? th = null;
                ITexture? th2 = null;
                ITexture? th3 = null;
                for (int i = 0; i < (batch.textureCount >= 5 ? 1 : batch.textureCount); ++i)
                {
                    if (batch.textureLookupId + i >= m2.texture_lookup_table.Length)
                    {
                        if (th2 != null)
                            th3 = textureManager.EmptyTexture;
                        else if (th != null)
                            th2 = textureManager.EmptyTexture;
                        else
                            th = textureManager.EmptyTexture;
                        Console.WriteLine("File " + gameObjectDisplayId + " batch " + j + " tex " + i + " out of range");
                        continue;
                    }
                    var texId = m2.texture_lookup_table[batch.textureLookupId + i];
                    if (texId == -1)
                    {
                        if (th2 != null)
                            th3 = textureManager.EmptyTexture;
                        else if (th != null)
                            th2 = textureManager.EmptyTexture;
                        else
                            th = textureManager.EmptyTexture;
                    }
                    else
                    {
                        var texFile = m2.textures[texId].filename.AsString();
                        var resTex = await textureManager.GetTexture(texFile);
                        if (th2 != null)
                            th3 = resTex;
                        else if (th != null)
                            th2 = resTex;
                        else
                            th = resTex;
                    }
                }

                var batchData = new MdxBatchData()
                {
                    activeByDefault = true,
                    colorIndex = batch.colorIndex,
                    geoset = -1,
                    textureTransformIndex = batch.textureUVAnimationLookupId == -1 || batch.textureUVAnimationLookupId >= m2.texture_transforms_lookup_table.Length ? -1 : m2.texture_transforms_lookup_table[batch.textureUVAnimationLookupId],
                    textureTransformIndex2 = batch.textureUVAnimationLookupId == -1 || batch.textureUVAnimationLookupId >= m2.texture_transforms_lookup_table.Length ? -1 : m2.texture_transforms_lookup_table[batch.textureUVAnimationLookupId],
                    model = m2
                };
                materials[j - 1] = (CreateMaterial(m2, in batch, th, th2, th3), batch.skinSectionIndex, batchData);
            }

            if (j == 0)
            {
                Console.WriteLine("Model " + m2FilePath + " has 0 materials");
                gameObjectmeshes[gameObjectDisplayId] = null;
                completion.SetResult(null);
                gameObjectMeshesCurrentlyLoaded.Remove(gameObjectDisplayId);
                return null;
            }

            var mdx = new MdxInstance
            {
                mesh = mesh,
                materials = materials.AsSpan(0, j).ToArray(),
                model = m2,
                fileId = modelName,
                displayId = gameObjectDisplayId
            };
            gameObjectmeshes.Add(gameObjectDisplayId, (new WeakReference<MdxInstance>(mdx), null));
            completion.SetResult((mdx, null));
            gameObjectMeshesCurrentlyLoaded.Remove(gameObjectDisplayId);
            return (mdx, null);
        }
        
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

            (Material, int, MdxBatchData)[] materials = new (Material, int, MdxBatchData)[skin.Batches.Length];
            int j = 0;
            foreach (var batch in skin.Batches)
            {
                if (batch.skinSectionIndex == ushort.MaxValue ||
                    batch.materialIndex >= m2.materials.Length ||
                    batch.skinSectionIndex >= skin.SubMeshes.Length)
                {
                    Console.WriteLine("Sth wrong with batch " + j + " in model " + path);
                    continue;
                }

                if (IsBatchAlwaysInvisible(m2, in batch))
                    continue;

                var sectionIndexCount = skin.SubMeshes[batch.skinSectionIndex].indexCount;
                var sectionIndexStart = skin.SubMeshes[batch.skinSectionIndex].indexStart;

                j++;

                ITexture? th = null;
                ITexture? th2 = null;
                ITexture? th3 = null;
                for (int i = 0; i < (batch.textureCount >= 5 ? 1 : batch.textureCount); ++i)
                {
                    if (batch.textureLookupId + i >= m2.texture_lookup_table.Length)
                    {
                        if (th2 != null)
                            th3 = textureManager.EmptyTexture;
                        else if (th != null)
                            th2 = textureManager.EmptyTexture;
                        else
                            th = textureManager.EmptyTexture;
                        Console.WriteLine("File " + path + " batch " + j + " tex " + i + " out of range");
                        continue;
                    }
                    var texId = m2.texture_lookup_table[batch.textureLookupId + i];
                    if (texId == -1)
                    {
                        if (th2 != null)
                            th3 = textureManager.EmptyTexture;
                        else if (th != null)
                            th2 = textureManager.EmptyTexture;
                        else
                            th = textureManager.EmptyTexture;
                    }
                    else
                    {
                        var texFile = m2.textures[texId].filename.AsString();
                        var resTex = await textureManager.GetTexture(texFile);
                        if (th2 != null)
                            th3 = resTex;
                        else if (th != null)
                            th2 = resTex;
                        else
                            th = resTex;
                    }
                }

                var batchData = new MdxBatchData()
                {
                    activeByDefault = true,
                    colorIndex = batch.colorIndex,
                    geoset = -1,
                    textureTransformIndex = batch.textureUVAnimationLookupId == -1 || batch.textureUVAnimationLookupId >= m2.texture_transforms_lookup_table.Length ? -1 : m2.texture_transforms_lookup_table[batch.textureUVAnimationLookupId],
                    textureTransformIndex2 = batch.textureUVAnimationLookupId == -1 || batch.textureUVAnimationLookupId >= m2.texture_transforms_lookup_table.Length ? -1 : m2.texture_transforms_lookup_table[batch.textureUVAnimationLookupId],
                    model = m2
                };
                materials[j - 1] = (CreateMaterial(m2, in batch, th, th2, th3), batch.skinSectionIndex, batchData);
            }
            
            if (j == 0)
            {
                Console.WriteLine("Model " + m2FilePath + " has 0 materials");
                meshes[path] = null;
                completion.SetResult(null);
                meshesCurrentlyLoaded.Remove(path);
                return null;
            }

            var mdx = new MdxInstance
            {
                mesh = mesh,
                materials = materials.AsSpan(0, j).ToArray(),
                model = m2,
                fileId = m2FilePath,
                displayId = 0
            };
            meshes.Add(path, new WeakReference<MdxInstance>(mdx));
            completion.SetResult(mdx);
            meshesCurrentlyLoaded.Remove(path);
            return mdx;
        }
        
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

            var m2File = await LoadM2File(m2FilePath);

            if (!m2File.HasValue)
            {
                Console.WriteLine("Cannot find model " + path);
                internalMeshes[path] = null;
                completion.SetResult(null);
                internalMeshesCurrentlyLoaded.Remove(path);
                return null;
            }

            M2 m2 = m2File.Value.Item1;
            M2Skin skin = m2File.Value.Item2;
            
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
            await engine.EnterGameLoop;
            
            var md = new MeshData(vertices, normals, uv1, new ushort[] { }, null, null, uv2, boneWeights, boneIndices);
            
            var mesh = meshManager.CreateMesh(md);
            mesh.SetSubmeshCount(skin.SubMeshes.Length);

            int j = 0;
            foreach (var subMesh in skin.SubMeshes)
            {
                var sectionIndexCount = subMesh.indexCount;
                var sectionIndexStart = subMesh.indexStart | (subMesh.Level << 16);
                var indices = skin.Indices.AsSpan(sectionIndexStart, Math.Min(sectionIndexCount, skin.Indices.Length - sectionIndexStart));
                mesh.SetIndices(indices, j++);
            }
            mesh.RebuildIndices();

            var internalMesh_ = new InternalMesh()
            {
                mesh = mesh,
                m2 = m2,
                skin = skin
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
        
        public async ValueTask<(M2, M2Skin)?> LoadM2File(FileId path)
        {          
            path = path.Replace("mdx", "M2", StringComparison.InvariantCultureIgnoreCase);
            path = path.Replace("mdl", "M2", StringComparison.InvariantCultureIgnoreCase); // apparently there are still some MDL models	
            
            if (m2s.TryGetValue(path, out var m2Data))
            {
                if (m2Data == null)
                    return null;
                if (m2Data.TryGetTarget(out var target))
                    return (target.m2, target.skin);
                m2s.Remove(path);
            }

            if (m2sCurrentlyLoaded.TryGetValue(path, out var loadInProgress))
            {
                var loaded = await loadInProgress;
                return loaded == null ? null : (loaded.m2, loaded.skin);
            }

            var completion = new TaskCompletionSource<M2WithSkin?>();
            m2sCurrentlyLoaded[path] = completion.Task;
            try
            {

            var file = await gameFiles.ReadFile(path);

            if (file == null)
            {
                Console.WriteLine("Cannot find model " + path);
                m2s[path] = null;
                completion.SetResult(null);
                m2sCurrentlyLoaded.Remove(path);
                return null;
            }

            M2 m2 = null!;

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
                //Directory.CreateDirectory("broken_models");
                //File.WriteAllBytes("broken_models/" + path, file.Result.AsArray().AsSpan(file.Result.Length).ToArray());
                //File.WriteAllText("broken_models/" + path + ".txt", e.ToString());
            }
            finally
            {
                file.Dispose();
            }

            await engine.EnterGameLoop;

            if (m2 == null)
            {
                Console.WriteLine("Cannot load model " + path);
                m2s[path] = null;
                completion.SetResult(null);
                m2sCurrentlyLoaded.Remove(path);
                return null;
            }
            
            FileId skinFilePath;
            if (path.FileType == FileId.Type.FileName)
            {
                skinFilePath = path.Replace(".m2", "00.skin", StringComparison.InvariantCultureIgnoreCase);
            }
            else
            {
                skinFilePath = m2.skinFileId;
            }
            
            var skinFile = await gameFiles.ReadFile(skinFilePath);

            if (skinFile == null)
            {
                Console.WriteLine("Cannot find model " + path);
                m2s[path] = null;
                completion.SetResult(null);
                m2sCurrentlyLoaded.Remove(path);
                return null;
            }

            M2Skin skin = new();

            await engine.EnterThreadPool;

            skin = new M2Skin(new MemoryBinaryReader(skinFile));
            skinFile.Dispose();

            await engine.EnterGameLoop;

            var m2WithSkin = new M2WithSkin()
            {
                m2 = m2,
                skin = skin
            };
            m2s[path] = new WeakReference<M2WithSkin>(m2WithSkin);
            completion.SetResult(m2WithSkin);
            m2sCurrentlyLoaded.Remove(path);
            return (m2, skin);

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

                if (isTransparent)
                {
                    shaderID = 0x01;

                    if (envMapped)
                        shaderID |= 0x08;

                    shaderID *= 0x10;
                }

                if (textureUnitValue == 1)
                {
                    shaderID |= 0x4000;
                }
            }
            else
            {
                // Name is guessed based on usage below
                Span<int> blendOverrideModifier = stackalloc int[2];

                for (int i = 0; i < textureUnit.textureCount; i++)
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
            (ModelPixelShader.Mod_Depth, ModelVertexShader.Diffuse_EdgeFade_Env)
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
                        if (t1PixelMode != 0)
                        {
                            vs = ModelVertexShader.Diffuse_Env;
                        }
                        else if (textureUnitValue == 0)
                        {
                            vs = ModelVertexShader.Diffuse_T1;
                        }
                        else
                        {
                            vs = ModelVertexShader.Diffuse_T2_Wrath;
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
                                ps = ModelPixelShader.Wrath_Mod2x;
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
