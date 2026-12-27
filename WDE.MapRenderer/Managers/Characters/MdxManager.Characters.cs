using SixLabors.ImageSharp.PixelFormats;
using TheEngine.Interfaces;
using TheEngine.Resources;
using WDE.MpqReader;
using WDE.MpqReader.DBC;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers
{
    // Character models: the creatures with a CreatureDisplayInfoExtra row and the players of a sniff go
    // through the same code, they only differ in where the appearance and the skin texture come from.
    public partial class MdxManager
    {
        private Dictionary<CharacterAppearance, WeakReference<MdxInstance>?> characterMeshes = new();
        private Dictionary<CharacterAppearance, Task<MdxInstance?>> characterMeshesCurrentlyLoaded = new();

        /// <summary>Everything of one character model that is not in the model file.</summary>
        private const int LookTextureKinds = 32;

        private sealed class CharacterModelData
        {
            public readonly int[] Geosets = new int[CharacterGeosets.GroupCount];
            // bald: the part for it was added, whether the model needs it or not
            public bool HasBaldCover;
            public readonly List<(M2AttachmentType, MdxInstance)> Attachments = new();
            // the body texture: a file (creatures come with a baked one) or painted here (players)
            public FileId? SkinFile;
            public ITexture? Skin;
            public FileId? SkinExtra;
            public FileId? Hair;
            public FileId? Cape;
            // by the kind of texture of the model: the file which the look of the character gives it, 0 = none
            public readonly uint[] LookTextures = new uint[LookTextureKinds];

            public (FileId? file, ITexture? texture) GetTexture(M2Texture.TextureType type, int geoset)
            {
                switch (type)
                {
                    case M2Texture.TextureType.TEX_COMPONENT_SKIN:
                        return (SkinFile, Skin);
                    case M2Texture.TextureType.TEX_COMPONENT_SKIN_EXTRA:
                        return (SkinExtra, null);
                    case M2Texture.TextureType.TEX_COMPONENT_OBJECT_SKIN:
                        return (geoset is >= 1500 and <= 1599 ? Cape : null, null);
                    case M2Texture.TextureType.TEX_COMPONENT_CHAR_HAIR:
                    case M2Texture.TextureType.TEX_COMPONENT_CHAR_FACIAL_HAIR:
                        return (Hair, null);
                    default:
                        return ((uint)type < LookTextureKinds && LookTextures[(int)type] != 0 ? new FileId(LookTextures[(int)type]) : (FileId?)null, null);
                }
            }
        }

        private static bool IsEmpty(FileId file)
        {
            if (file.FileType == FileId.Type.FileId)
                return file.FileDataId == 0;
            return IsEmptyName(file.FileName.ToString());
        }

        // a string the client data left out is empty or the placeholder of an unset ManagedString
        private static bool IsEmptyName(string name) => name.Length == 0 || name == ManagedString.Empty.ToString();

        // note: a bare null would turn into a FileId through its conversion from string
        private static FileId? NullIfEmpty(FileId file) => IsEmpty(file) ? (FileId?)null : file;

        /// <summary>Race and sex of the playable character model with this display id.</summary>
        public unsafe bool TryGetCharacterRace(uint displayId, out byte race, out byte sex)
        {
            race = 0;
            sex = 0;
            if (displayId == 0)
                return false;
            foreach (var row in racesStore)
            {
                if (row->Id > byte.MaxValue)
                    continue;
                if (row->MaleDisplayId == displayId || row->FemaleDisplayId == displayId ||
                    displayId == row->HighResMaleDisplayId || displayId == row->HighResFemaleDisplayId)
                {
                    race = (byte)row->Id;
                    sex = (byte)(row->MaleDisplayId == displayId || row->HighResMaleDisplayId == displayId ? 0 : 1);
                    return true;
                }
            }
            foreach (var model in characterLooks.Models)
            {
                if (model.Display == displayId || CharacterRaces.GetOldDisplayId(model.Race, model.Sex) == displayId)
                {
                    race = (byte)model.Race;
                    sex = (byte)model.Sex;
                    return true;
                }
            }
            return false;
        }

        // the clients where a look is a list of choices also have the models of the races in tables of their own
        private CharacterLookStore characterLooks => gameContext.DbcManager.CharacterLookStore;

        /// <summary>Display id of the character model of a race, 0 when the client data has none.</summary>
        public unsafe uint GetCharacterDisplayId(byte race, byte sex)
        {
            if (characterLooks.GetDisplay(race, sex) is var known && known != 0 && HasCreatureDisplay(known))
                return known;
            if (!racesStore.TryGetValue(race, out var row))
                return 0;
            // the model of the newer clients when the race has one
            var highRes = sex == 0 ? row->HighResMaleDisplayId : row->HighResFemaleDisplayId;
            if (highRes > 0 && HasCreatureDisplay((uint)highRes))
                return (uint)highRes;
            var displayId = sex == 0 ? row->MaleDisplayId : row->FemaleDisplayId;
            return displayId > 0 && creatureDisplayInfoStore.TryGetValue((uint)displayId, out _) ? (uint)displayId : 0;
        }

        private ItemComponentTextureStore itemComponentTextures => gameContext.DbcManager.ItemComponentTextureStore;

        // whether the model of the race is the one of the newer clients: its skin is of other rows of
        // CharSections and is laid out in another way
        private unsafe bool IsHighResCharacter(int race, int sex)
        {
            if (!racesStore.TryGetValue((uint)race, out var row))
                return false;
            var highRes = sex == 0 ? row->HighResMaleDisplayId : row->HighResFemaleDisplayId;
            return highRes > 0 && GetCharacterDisplayId((byte)race, (byte)sex) == (uint)highRes &&
                   TryFindCharSection(race, sex, HighResSections, 0, 0, out var skin, out _, out _) && !IsEmpty(skin);
        }

        private Dictionary<uint, uint>? highResModels;

        /// <summary>The model (CreatureModelData) which newer clients show in place of the old model of a race:
        /// there the old one is only what is left of it, its bones don't hold together any more.</summary>
        private unsafe bool TryGetHighResModel(uint modelId, out uint highResModelId)
        {
            if (highResModels == null)
            {
                highResModels = new();
                foreach (var row in racesStore)
                {
                    AddHighResModel(row->MaleDisplayId, row->HighResMaleDisplayId);
                    AddHighResModel(row->FemaleDisplayId, row->HighResFemaleDisplayId);
                }
                foreach (var model in characterLooks.Models)
                    AddHighResModel(CharacterRaces.GetOldDisplayId(model.Race, model.Sex), (int)model.Display);
            }
            return highResModels.TryGetValue(modelId, out highResModelId);
        }

        private bool IsHighResModel(uint modelId)
        {
            if (highResModels == null)
                TryGetHighResModel(modelId, out _);
            return highResModels!.ContainsValue(modelId);
        }

        private unsafe void AddHighResModel(int displayId, int highResDisplayId)
        {
            if (displayId > 0 && highResDisplayId > 0 &&
                creatureDisplayInfoStore.TryGetValue((uint)displayId, out var old) &&
                creatureDisplayInfoStore.TryGetValue((uint)highResDisplayId, out var newer) &&
                creatureModelDataStore.TryGetValue((uint)newer->ModelId, out _))
                highResModels![(uint)old->ModelId] = (uint)newer->ModelId;
        }

        // the rows of what is painted on the skin of some classes: of the old models, then of the newer ones
        private const int TattooSections = 10;

        // skin, face, facial hair, hair and underwear of the newer models follow those of the old ones
        private const int HighResSections = 5;

        public unsafe bool HasCreatureDisplay(uint displayId)
        {
            return creatureDisplayInfoStore.TryGetValue(displayId, out var display) &&
                   creatureModelDataStore.TryGetValue((uint)display->ModelId, out _);
        }

        /// <summary>Display id (ItemDisplayInfo) of an item, 0 when the client data doesn't know the item.</summary>
        public unsafe uint GetItemDisplayId(uint itemId)
        {
            if (itemId == 0 || !gameContext.DbcManager.ItemStore.TryGetValue(itemId, out var item))
                return 0;
            return itemDisplayInfoStore.TryGetValue(item->DisplayId, out _) ? item->DisplayId : 0;
        }

        /// <summary>
        /// The model of a character with the given appearance, its body texture painted out of the skin,
        /// face, hair and item textures. Shared by everyone who looks the same. Null when the client data
        /// has no such race or no skin for it.
        /// </summary>
        public async ValueTask<MdxInstance?> LoadCharacterModel(CharacterAppearance appearance)
        {
            if (characterMeshes.TryGetValue(appearance, out var cached))
            {
                if (cached == null)
                    return null;
                if (cached.TryGetTarget(out var cachedInstance))
                    return cachedInstance;
                characterMeshes.Remove(appearance);
            }
            if (characterMeshesCurrentlyLoaded.TryGetValue(appearance, out var loadInProgress))
                return await loadInProgress;

            var completion = new TaskCompletionSource<MdxInstance?>();
            characterMeshesCurrentlyLoaded[appearance] = completion.Task;
            MdxInstance? mdx;
            try
            {
                var displayId = GetCharacterDisplayId(appearance.Race, appearance.Sex);
                mdx = displayId == 0 ? null : await BuildCreatureModel(displayId, appearance);
            }
            catch
            {
                characterMeshesCurrentlyLoaded.Remove(appearance);
                completion.SetResult(null);
                throw;
            }
            characterMeshes[appearance] = mdx == null ? null : new WeakReference<MdxInstance>(mdx);
            characterMeshesCurrentlyLoaded.Remove(appearance);
            completion.SetResult(mdx);
            return mdx;
        }

        private unsafe CharacterAppearance AppearanceOf(CreatureDisplayInfoExtra* extra)
        {
            var worn = gameContext.DbcManager.NpcItemDisplayStore;
            uint id = extra->Id;
            return new CharacterAppearance
            {
                Race = (byte)extra->Race,
                Sex = (byte)extra->Gender,
                Skin = (byte)extra->SkinColor,
                Face = (byte)extra->FaceType,
                HairStyle = (byte)extra->HairStyle,
                HairColor = (byte)extra->HairColor,
                FacialHair = (byte)extra->BeardStyle,
                CustomDisplay0 = extra->CustomDisplay0,
                CustomDisplay1 = extra->CustomDisplay1,
                CustomDisplay2 = extra->CustomDisplay2,
                // newer clients have what is worn in a table of its own
                Helm = extra->Helm | worn.GetItem(id, NpcItemDisplayStore.Head),
                Shoulder = extra->Shoulder | worn.GetItem(id, NpcItemDisplayStore.Shoulder),
                Shirt = extra->Shirt | worn.GetItem(id, NpcItemDisplayStore.Shirt),
                Chest = extra->Cuirass | worn.GetItem(id, NpcItemDisplayStore.Chest),
                Belt = extra->Belt | worn.GetItem(id, NpcItemDisplayStore.Belt),
                Legs = extra->Legs | worn.GetItem(id, NpcItemDisplayStore.Legs),
                Boots = extra->Boots | worn.GetItem(id, NpcItemDisplayStore.Boots),
                Wrist = extra->Wrist | worn.GetItem(id, NpcItemDisplayStore.Wrist),
                Gloves = extra->Gloves | worn.GetItem(id, NpcItemDisplayStore.Gloves),
                Tabard = extra->Tabard | worn.GetItem(id, NpcItemDisplayStore.Tabard),
                Cape = extra->Cape | worn.GetItem(id, NpcItemDisplayStore.Cape)
            };
        }

        private unsafe ItemGeosetGroups GetItemGeosets(uint itemDisplayId)
        {
            if (itemDisplayId == 0 || !itemDisplayInfoStore.TryGetValue(itemDisplayId, out var info))
                return default;
            return new ItemGeosetGroups(info->geosetGroup1, info->geosetGroup2, info->geosetGroup3);
        }

        private unsafe bool TryFindCharSection(int race, int sex, int section, int variation, int color,
            out FileId texture1, out FileId texture2, out FileId texture3)
        {
            foreach (var row in charSectionsStore)
            {
                if (row->RaceID == race && row->SexId == sex && row->BaseSection == section &&
                    row->VariationIndex == variation && row->ColorIndex == color)
                {
                    texture1 = row->TextureName1;
                    texture2 = row->TextureName2;
                    texture3 = row->TextureName3;
                    return true;
                }
            }
            texture1 = texture2 = texture3 = default;
            return false;
        }

        private unsafe CharacterGeosetInput GetGeosetInput(in CharacterAppearance appearance)
        {
            var input = new CharacterGeosetInput
            {
                Race = appearance.Race,
                Helm = GetItemGeosets(appearance.Helm),
                Shoulder = GetItemGeosets(appearance.Shoulder),
                Shirt = GetItemGeosets(appearance.Shirt),
                Chest = GetItemGeosets(appearance.Chest),
                Belt = GetItemGeosets(appearance.Belt),
                Legs = GetItemGeosets(appearance.Legs),
                Boots = GetItemGeosets(appearance.Boots),
                Gloves = GetItemGeosets(appearance.Gloves),
                Cape = GetItemGeosets(appearance.Cape),
                Tabard = GetItemGeosets(appearance.Tabard),
                LowerArmCovered = HasItemTexture(appearance.Chest, CharacterTextureRegion.ArmLower) ||
                                  HasItemTexture(appearance.Wrist, CharacterTextureRegion.ArmLower) ||
                                  HasItemTexture(appearance.Gloves, CharacterTextureRegion.ArmLower),
            };

            foreach (var hair in charHairGeosetsStore)
            {
                // where the table has more than the hair, the hair is one kind of its rows
                if (hair->RaceID == appearance.Race && hair->SexId == appearance.Sex && hair->VariationId == appearance.HairStyle &&
                    (itemComponentTextures.IsEmpty || hair->VariationType == CharHairGeosets.HairOfNewerClients))
                {
                    input.HairKnown = true;
                    input.HairGeoset = hair->GeosetId;
                    input.HairShowsScalp = hair->ShowScalp != 0;
                    break;
                }
            }

            foreach (var facial in characterFacialHairStylesStore)
            {
                if (facial->RaceID == appearance.Race && facial->SexId == appearance.Sex && facial->VariationId == appearance.FacialHair)
                {
                    input.FacialKnown = true;
                    input.Facial1 = facial->Geoset1;
                    input.Facial2 = facial->Geoset2;
                    input.Facial3 = facial->Geoset3;
                    input.Facial4 = facial->Geoset4;
                    input.Facial5 = facial->Geoset5;
                    break;
                }
            }

            if (input.Helm.Worn && itemDisplayInfoStore.TryGetValue(appearance.Helm, out var helm))
            {
                var visId = appearance.Sex == 1 ? helm->helmetGeosetVisFemale : helm->helmetGeosetVisMale;
                if (visId > 0 && helmetGeosetVisDataStore.TryGetValue((uint)visId, out var vis))
                {
                    input.HasHelmetVis = true;
                    input.HelmetHidesHair = vis->HairFlags;
                    input.HelmetHidesFacial1 = vis->Facial1Flags;
                    input.HelmetHidesFacial2 = vis->Facial2Flags;
                    input.HelmetHidesFacial3 = vis->Facial3Flags;
                    input.HelmetHidesEars = vis->EarsFlags;
                    input.HelmetHidesMisc = vis->MiscFlags;
                    input.HelmetHidesEyes = vis->EyesFlags;
                }
            }

            return input;
        }

        private unsafe void FindCharacterTextures(in CharacterAppearance appearance, CharacterModelData data)
        {
            int sections = IsHighResCharacter(appearance.Race, appearance.Sex) ? HighResSections : 0;
            if (TryFindCharSection(appearance.Race, appearance.Sex, sections, 0, appearance.Skin, out _, out var skinExtra, out _))
                data.SkinExtra = NullIfEmpty(skinExtra);

            // the hair texture of the style and color, else of any style with that color
            if (TryFindCharSection(appearance.Race, appearance.Sex, sections + 3, appearance.HairStyle, appearance.HairColor, out var hair, out _, out _))
                data.Hair = NullIfEmpty(hair);
            if (data.Hair == null)
            {
                foreach (var row in charSectionsStore)
                {
                    if (row->RaceID == appearance.Race && row->SexId == appearance.Sex && row->BaseSection == sections + 3 &&
                        row->ColorIndex == appearance.HairColor && !IsEmpty(row->TextureName1))
                    {
                        data.Hair = row->TextureName1;
                        break;
                    }
                }
            }

            if (appearance.Cape != 0 && itemDisplayInfoStore.TryGetValue(appearance.Cape, out var cape) && !IsEmpty(cape->LeftModelTexture))
            {
                data.Cape = cape->LeftModelTexture.FileType == FileId.Type.FileName
                    ? "Item\\ObjectComponents\\Cape\\" + cape->LeftModelTexture + ".blp"
                    : cape->LeftModelTexture;
            }
        }

        private unsafe void HideUnderHelmet(in CharacterAppearance appearance, int[] geosets)
        {
            if (appearance.Helm == 0 || !itemDisplayInfoStore.TryGetValue(appearance.Helm, out var helm))
                return;
            int kind = appearance.Sex == 1 ? helm->helmetGeosetVisFemale : helm->helmetGeosetVisMale;
            CharacterGeosets.Hide(geosets, gameContext.DbcManager.HelmetHidesStore.Get(kind, appearance.Race));
        }

        /// <summary>Geosets, attached item models and textures of a character. <paramref name="bakedSkin"/>
        /// is the ready body texture of a creature; without it the body texture is painted here.</summary>
        private async ValueTask<CharacterModelData> PrepareCharacter(CharacterAppearance appearance, FileId? bakedSkin)
        {
            var data = new CharacterModelData();
            var input = GetGeosetInput(in appearance);
            CharacterGeosets.Compute(in input, data.Geosets);
            FindCharacterTextures(in appearance, data);
            List<CharacterSkinLayer>? skin = null;
            if (!characterLooks.IsEmpty)
            {
                skin = bakedSkin.HasValue ? null : new();
                ReadOnlySpan<byte> numbers = [appearance.Skin, appearance.Face, appearance.HairStyle, appearance.HairColor, appearance.FacialHair,
                    appearance.CustomDisplay0, appearance.CustomDisplay1, appearance.CustomDisplay2];
                var choices = appearance.Look != 0 ? characterLooks.GetChoices(appearance.Look) : characterLooks.GetChoices(appearance.Race, appearance.Sex, numbers);
                characterLooks.Apply(choices, appearance.Race, appearance.Sex, data.Geosets, data.LookTextures, skin);
                data.HasBaldCover = CharacterGeosets.CoverBaldHead(data.Geosets, appearance.Race);
                const int hair = (int)M2Texture.TextureType.TEX_COMPONENT_CHAR_HAIR;
                if (data.LookTextures[hair] != 0)
                    data.Hair = new FileId(data.LookTextures[hair]);
                // the fur: the mane and the tail of tauren and the like
                const int fur = (int)M2Texture.TextureType.TEX_COMPONENT_SKIN_EXTRA;
                if (data.LookTextures[fur] != 0)
                    data.SkinExtra = new FileId(data.LookTextures[fur]);
            }

            // after the look: it is what gives the hair which the helmet hides
            HideUnderHelmet(in appearance, data.Geosets);

            if (bakedSkin.HasValue)
                data.SkinFile = bakedSkin;
            else
                data.Skin = await ComposeCharacterSkin(appearance, skin);

            if (appearance.Helm != 0)
            {
                var helm = await LoadItemMesh(appearance.Helm, false, appearance.Race, appearance.Sex);
                if (helm != null)
                    data.Attachments.Add((M2AttachmentType.Helm, helm));
            }

            await AddPartsOfOwnModels(appearance, data);

            if (appearance.Shoulder != 0)
            {
                var left = await LoadItemMesh(appearance.Shoulder, false, 0, 0);
                if (left != null)
                    data.Attachments.Add((M2AttachmentType.ShoulderLeft, left));
                var right = await LoadItemMesh(appearance.Shoulder, true, 0, 0);
                if (right != null)
                    data.Attachments.Add((M2AttachmentType.ShoulderRight, right));
            }

            return data;
        }

        /// <summary>
        /// The parts of the look which are not in the model of the character but in one which is worn with it and
        /// moves by its bones: the horns and the blindfold of a demon hunter, the claws of its skin.
        /// </summary>
        private async ValueTask AddPartsOfOwnModels(CharacterAppearance a, CharacterModelData data)
        {
            if (itemComponentTextures.IsEmpty)
                return; // only the newer clients have such parts

            List<(uint File, int Geoset)>? wanted = null;
            unsafe
            {
                foreach (var row in charHairGeosetsStore)
                {
                    if (row->CustomGeoFile == 0 || row->RaceID != a.Race || row->SexId != a.Sex)
                        continue;
                    int look = row->VariationType - CharHairGeosets.FirstCustomDisplay;
                    int chosen = look == 0 ? a.CustomDisplay0 : look == 1 ? a.CustomDisplay1 : look == 2 ? a.CustomDisplay2 : 0;
                    // a row of no kind is a part which goes with a color of the skin
                    bool ofSkin = row->VariationType == 0 && row->ColorIndex == a.Skin;
                    if (!ofSkin && (chosen == 0 || row->VariationId != chosen))
                        continue;
                    (wanted ??= new()).Add((row->CustomGeoFile, row->GeosetType * 100 + row->GeosetId));
                }
            }
            if (wanted == null)
                return;

            for (int i = 0; i < wanted.Count; ++i)
            {
                uint file = wanted[i].File;
                bool done = false;
                for (int j = 0; j < i; ++j)
                    done |= wanted[j].File == file;
                if (done)
                    continue;

                // of this model only the chosen parts, with the skin and the hair of the character
                var part = new CharacterModelData { SkinFile = data.SkinFile, Skin = data.Skin, SkinExtra = data.SkinExtra, Hair = data.Hair };
                Array.Fill(part.Geosets, -1);
                foreach (var (ofFile, geoset) in wanted)
                {
                    if (ofFile == file && geoset / 100 is >= 0 and < CharacterGeosets.GroupCount)
                        part.Geosets[geoset / 100] = geoset;
                }

                var model = await InternalLoadM2Mesh(file);
                if (model == null)
                    continue;
                var materials = await CreateMaterials(model.m2, model.skin, "a part of a character", part, true, null);
                if (materials == null || materials.Length == 0)
                    continue;
                data.Attachments.Add((default, new MdxInstance
                {
                    mesh = model.mesh,
                    materials = materials,
                    model = model.m2,
                    fileId = file,
                    skinnedByOwner = true
                }));
            }
        }

        private readonly record struct ItemLayer(int Order, FileId File, FileId Alternative, CharacterTextureRegion Region);

        private static uint GetItemInSlot(in CharacterAppearance a, CharacterItemSlot slot) => slot switch
        {
            CharacterItemSlot.Shirt => a.Shirt,
            CharacterItemSlot.Chest => a.Chest,
            CharacterItemSlot.Belt => a.Belt,
            CharacterItemSlot.Legs => a.Legs,
            CharacterItemSlot.Boots => a.Boots,
            CharacterItemSlot.Wrist => a.Wrist,
            CharacterItemSlot.Gloves => a.Gloves,
            CharacterItemSlot.Tabard => a.Tabard,
            _ => 0
        };

        private static unsafe string GetItemTexture(ItemDisplayInfo* info, CharacterTextureRegion region) => region switch
        {
            CharacterTextureRegion.ArmUpper => info->UpperArmTexture,
            CharacterTextureRegion.ArmLower => info->LowerArmTexture,
            CharacterTextureRegion.Hand => info->HandsTexture,
            CharacterTextureRegion.TorsoUpper => info->UpperTorsoTexture,
            CharacterTextureRegion.TorsoLower => info->LowerTorsoTexture,
            CharacterTextureRegion.LegUpper => info->UpperLegTexture,
            CharacterTextureRegion.LegLower => info->LowerLegTexture,
            _ => info->FootTexture
        };

        private unsafe bool HasItemTexture(uint itemDisplayId, CharacterTextureRegion region)
        {
            if (itemDisplayId == 0 || !itemDisplayInfoStore.TryGetValue(itemDisplayId, out var info))
                return false;
            // the sexes have the same parts painted
            return itemComponentTextures.IsEmpty
                ? !IsEmptyName(GetItemTexture(info, region))
                : itemComponentTextures.GetTexture(itemDisplayId, (int)region, 0) != 0;
        }

        /// <summary>The texture parts of all worn items, in the order to paint them.</summary>
        private unsafe List<ItemLayer> GetItemLayers(in CharacterAppearance a)
        {
            var layers = new List<ItemLayer>();
            bool robeWorn = GetItemGeosets(a.Chest).Group3 > 0;
            bool bareFeet = racesStore.TryGetValue(a.Race, out var race) && race->HasBareFeet;
            for (var slot = CharacterItemSlot.Shirt; slot <= CharacterItemSlot.Tabard; ++slot)
            {
                var itemDisplayId = GetItemInSlot(in a, slot);
                if (itemDisplayId == 0 || !itemDisplayInfoStore.TryGetValue(itemDisplayId, out var info))
                    continue;
                var geosets = GetItemGeosets(itemDisplayId);
                for (int i = 0; i < CharacterTextureCompositor.ItemRegionCount; ++i)
                {
                    var region = (CharacterTextureRegion)i;
                    var order = CharacterTextureCompositor.GetItemLayer(slot, region, in geosets, robeWorn);
                    if (order < 0 || (bareFeet && region == CharacterTextureRegion.Foot))
                        continue;
                    if (!itemComponentTextures.IsEmpty)
                    {
                        // newer clients: a table tells the file
                        var file = itemComponentTextures.GetTexture(itemDisplayId, i, a.Sex);
                        if (file != 0)
                            layers.Add(new ItemLayer(order, file, default, region));
                        continue;
                    }
                    var name = GetItemTexture(info, region);
                    if (IsEmptyName(name))
                        continue;
                    // a texture comes per sex (_M / _F) or for both (_U)
                    var path = "Item\\TextureComponents\\" + CharacterTextureCompositor.ItemFolder(region) + "\\" + name;
                    layers.Add(new ItemLayer(order, path + (a.Sex == 1 ? "_F.blp" : "_M.blp"), path + "_U.blp", region));
                }
            }
            layers.Sort(static (x, y) => x.Order.CompareTo(y.Order)); // regions don't overlap, an order is used once in each
            return layers;
        }

        private void AddLayer(List<(FileId file, FileId alternative, CharacterTextureRegion region)> layers, FileId file, CharacterTextureRegion region)
        {
            if (!IsEmpty(file))
                layers.Add((file, default, region));
        }

        /// <summary>The skin of a character of the newer clients: the layers which its choices bring, then what is worn.</summary>
        private async ValueTask<ITexture?> PaintCharacterSkin(CharacterAppearance a, List<CharacterSkinLayer> look)
        {
            // without what covers all of the body there is nothing to paint on
            if (look.Count == 0 || !look[0].Place.IsWhole)
                return null;
            var items = GetItemLayers(in a);
            var files = new PooledArray<byte>?[look.Count + items.Count];
            for (int i = 0; i < files.Length; ++i)
                files[i] = await gameFiles.ReadFile(i < look.Count ? new FileId(look[i].File) : items[i - look.Count].File, true);

            await engine.EnterThreadPool;
            Rgba32[]? pixels = null;
            int width = 0, height = 0;
            try
            {
                for (int i = 0; i < files.Length; ++i)
                {
                    if (files[i] is not { } file)
                    {
                        if (i == 0)
                            break;
                        continue;
                    }
                    var blp = new BLP(file.AsArray(), 0, file.Length);
                    if (pixels == null)
                    {
                        width = (int)blp.RealWidth;
                        height = (int)blp.RealHeight;
                        pixels = new Rgba32[width * height];
                    }
                    if (i < look.Count)
                        CharacterTextureCompositor.Paint(pixels, width, height, blp.Data[0], (int)blp.RealWidth, (int)blp.RealHeight, look[i].Place, look[i].Blend);
                    else
                        CharacterTextureCompositor.Blend(pixels, height, blp.Data[0], (int)blp.RealWidth, (int)blp.RealHeight, items[i - look.Count].Region, false, width >= height * 2);
                }
            }
            catch (Exception e)
            {
                Console.WriteLine("Couldn't paint the skin of a character: " + e.Message);
                pixels = null;
            }
            finally
            {
                foreach (var file in files)
                    file?.Dispose();
            }
            if (pixels == null)
            {
                await engine.EnterGameLoop;
                return null;
            }
            CharacterTextureCompositor.MakeOpaque(pixels);
            return await engine.TextureManager.CreateTextureAsync(new[] { pixels }, width, height, true, FilteringMode.Linear, WrapMode.Repeat);
        }

        private async ValueTask<ITexture?> ComposeCharacterSkin(CharacterAppearance a, List<CharacterSkinLayer>? look)
        {
            if (look != null)
                return await PaintCharacterSkin(a, look);

            // an unknown skin color falls back to the first one of the race
            bool wide = IsHighResCharacter(a.Race, a.Sex);
            int sections = wide ? HighResSections : 0;
            if ((!TryFindCharSection(a.Race, a.Sex, sections, 0, a.Skin, out var skin, out _, out _) || IsEmpty(skin)) &&
                (!TryFindCharSection(a.Race, a.Sex, sections, 0, 0, out skin, out _, out _) || IsEmpty(skin)))
                return null;
            int skinColor = TryFindCharSection(a.Race, a.Sex, sections, 0, a.Skin, out _, out _, out _) ? a.Skin : 0;

            var layers = new List<(FileId file, FileId alternative, CharacterTextureRegion region)>();
            AddLayer(layers, skin, CharacterTextureRegion.Whole);
            // the first of the looks which only some classes have is painted on the skin (the tattoos of demon hunters)
            if (a.CustomDisplay0 != 0 &&
                (TryFindCharSection(a.Race, a.Sex, TattooSections + (wide ? 1 : 0), a.CustomDisplay0, skinColor, out var tattoo, out _, out _) && !IsEmpty(tattoo) ||
                 TryFindCharSection(a.Race, a.Sex, TattooSections + (wide ? 1 : 0), a.CustomDisplay0, 0, out tattoo, out _, out _)))
                AddLayer(layers, tattoo, CharacterTextureRegion.Whole);
            if (TryFindCharSection(a.Race, a.Sex, sections + 1, a.Face, skinColor, out var faceLower, out var faceUpper, out _))
            {
                AddLayer(layers, faceLower, CharacterTextureRegion.FaceLower);
                AddLayer(layers, faceUpper, CharacterTextureRegion.FaceUpper);
            }
            if (TryFindCharSection(a.Race, a.Sex, sections + 2, a.FacialHair, a.HairColor, out var facialLower, out var facialUpper, out _))
            {
                AddLayer(layers, facialLower, CharacterTextureRegion.FaceLower);
                AddLayer(layers, facialUpper, CharacterTextureRegion.FaceUpper);
            }
            if (TryFindCharSection(a.Race, a.Sex, sections + 3, a.HairStyle, a.HairColor, out _, out var scalpLower, out var scalpUpper))
            {
                AddLayer(layers, scalpLower, CharacterTextureRegion.FaceLower);
                AddLayer(layers, scalpUpper, CharacterTextureRegion.FaceUpper);
            }
            if (TryFindCharSection(a.Race, a.Sex, sections + 4, 0, skinColor, out var pelvis, out var torso, out _))
            {
                // underwear, only where no clothes are
                if (!HasItemTexture(a.Legs, CharacterTextureRegion.LegUpper) && !HasItemTexture(a.Chest, CharacterTextureRegion.LegUpper))
                    AddLayer(layers, pelvis, CharacterTextureRegion.LegUpper);
                if (!HasItemTexture(a.Shirt, CharacterTextureRegion.TorsoUpper) && !HasItemTexture(a.Chest, CharacterTextureRegion.TorsoUpper))
                    AddLayer(layers, torso, CharacterTextureRegion.TorsoUpper);
            }
            foreach (var item in GetItemLayers(in a))
                layers.Add((item.File, item.Alternative, item.Region));

            var files = new PooledArray<byte>?[layers.Count];
            for (int i = 0; i < layers.Count; ++i)
            {
                files[i] = await gameFiles.ReadFile(layers[i].file, true);
                if (files[i] == null && !IsEmpty(layers[i].alternative))
                    files[i] = await gameFiles.ReadFile(layers[i].alternative, true);
            }

            if (files[0] == null)
            {
                foreach (var file in files)
                    file?.Dispose();
                return null;
            }

            // decoding and painting off the render thread, the upload goes through the transfer queue
            await engine.EnterThreadPool;
            Rgba32[]? pixels = null;
            int size = 0;
            try
            {
                for (int i = 0; i < files.Length; ++i)
                {
                    if (files[i] == null)
                        continue;
                    var blp = new BLP(files[i]!.AsArray(), 0, files[i]!.Length);
                    if (pixels == null)
                    {
                        // the wide skin is two squares: the body and the face
                        size = Math.Max(512, (int)blp.RealHeight);
                        pixels = new Rgba32[size * size * (wide ? 2 : 1)];
                    }
                    CharacterTextureCompositor.Blend(pixels, size, blp.Data[0], (int)blp.RealWidth, (int)blp.RealHeight, layers[i].region, i == 0, wide);
                }
            }
            catch (Exception e)
            {
                Console.WriteLine("Couldn't paint a character texture: " + e.Message);
                pixels = null;
            }
            finally
            {
                foreach (var file in files)
                    file?.Dispose();
            }

            if (pixels == null)
            {
                await engine.EnterGameLoop;
                return null;
            }

            CharacterTextureCompositor.MakeOpaque(pixels);
            return await engine.TextureManager.CreateTextureAsync(new[] { pixels }, wide ? size * 2 : size, size, true,
                FilteringMode.Linear, WrapMode.Repeat);
        }
    }
}
