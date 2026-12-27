using System.Text;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using WDE.Common.DBC;
using WDE.Common.MPQ;
using WDE.Common.Utils;
using WDE.MpqReader.DBC;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers
{
    public class DbcManager
    {
        private readonly IGameFiles gameFiles;
        private readonly IDatabaseClientFileOpener opener;

        public AreaTableStore AreaTableStore { get; }
        public WmoAreaTableStore WmoAreaTableStore { get; }
        public AreaTriggerStore AreaTriggerStore { get; }
        public CreatureDisplayInfoStore CreatureDisplayInfoStore { get; }
        public CreatureDisplayInfoExtraStore CreatureDisplayInfoExtraStore { get; }
        public EmoteStore EmoteStore { get; }
        /// <summary>Empty before Cataclysm</summary>
        public AnimKitStore AnimKitStore { get; }
        public AnimationDataStore AnimationDataStore { get; }
        public ItemAppearanceStore ItemAppearanceStore { get; }
        public ItemModifiedAppearanceStore ItemModifiedAppearanceStore { get; }
        public ItemStore ItemStore { get; }
        public CurrencyTypeStore CurrencyTypeStore { get; }
        public ItemDisplayInfoStore ItemDisplayInfoStore { get; }
        public CreatureModelDataStore CreatureModelDataStore { get; }
        public GameObjectDisplayInfoStore GameObjectDisplayInfoStore { get; }
        public HelmetGeosetVisDataStore HelmetGeosetVisDataStore { get; }
        public CharSectionsStore CharSectionsStore { get; }
        public ChrRacesStore ChrRacesStore { get; }
        public CharacterFacialHairStylesStore CharacterFacialHairStylesStore { get; }
        public CharHairGeosetsStore CharHairGeosetsStore { get; }
        public MapStore MapStore { get; }
        public LightDataStore LightDataStore { get; }
        public LightIntParamStore LightIntParamStore { get; }
        public LightFloatParamStore LightFloatParamStore { get; }
        public LightParamStore LightParamStore { get; }
        public LightStore LightStore { get; }
        public ZoneLightStore ZoneLightStore { get; } = new();
        public LightSkyboxStore LightSkyboxStore { get; }
        public WeatherStore WeatherStore { get; }
        public TextureFileDataStore TextureFileDataStore { get; }
        public ItemComponentTextureStore ItemComponentTextureStore { get; } = new();
        public NpcItemDisplayStore NpcItemDisplayStore { get; } = new();
        public CharacterLookStore CharacterLookStore { get; } = new();
        public HelmetHidesStore HelmetHidesStore { get; } = new();
        public CreatureGeosets CreatureGeosets { get; } = new();
        public ItemModelFileStore ItemModelFileStore { get; } = new();
        public ModelFileDataStore ModelFileDataStore { get; }
        public LiquidTypeStore LiquidTypeStore { get; }
        public LiquidObjectStore LiquidObjectStore { get; }
        public LiquidMaterialStore LiquidMaterialStore { get; }
        public WorldMapAreaStore WorldMapAreaStore { get; }
        public GroundEffectTextureStore GroundEffectTextureStore { get; }
        public GroundEffectDoodadStore GroundEffectDoodadStore { get; }
        public VehicleStore VehicleStore { get; }
        public VehicleSeatStore VehicleSeatStore { get; }

        private TaxiPathNodeStore? taxiPathNodeStore;

        /// <summary>The places of the paths of flights and transports. Read when it is asked for the first time: only
        /// what shows transports needs it.</summary>
        public TaxiPathNodeStore TaxiPathNodeStore
        {
            get
            {
                if (taxiPathNodeStore == null)
                {
                    try
                    {
                        taxiPathNodeStore = new((dynamic)OpenDbc("TaxiPathNode"));
                    }
                    catch (Exception e)
                    {
                        Console.WriteLine("The paths of transports can't be read: " + e.Message);
                        taxiPathNodeStore = new();
                    }
                }
                return taxiPathNodeStore;
            }
        }

        private TransportAnimationStore? transportAnimationStore;

        /// <summary>The rounds of lifts and other transports which stay at their place. Read when it is asked for the
        /// first time.</summary>
        public TransportAnimationStore TransportAnimationStore
        {
            get
            {
                if (transportAnimationStore == null)
                {
                    try
                    {
                        transportAnimationStore = new((dynamic)OpenDbc("TransportAnimation"));
                    }
                    catch (Exception e)
                    {
                        Console.WriteLine("The rounds of lifts can't be read: " + e.Message);
                        transportAnimationStore = new();
                    }
                }
                return transportAnimationStore;
            }
        }
        public FactionTemplateStore FactionTemplateStore { get; }

        // every table which is taken in here: their files are read at once, side by side. The archives of some
        // clients give a table only after its patches are worked into it, and that is most of the time it takes.
        private static readonly string[] Tables =
        {
            "AnimationData", "AnimKitSegment", "AreaTable", "AreaTrigger", "CharacterFacialHairStyles", "CharHairGeosets",
            "CharSections", "ChrRaces", "ComponentModelFileData", "ComponentTextureFileData", "CreatureDisplayInfo", "CreatureDisplayInfoExtra",
            "CreatureModelData", "CurrencyTypes", "Emotes", "FactionTemplate", "GameObjectDisplayInfo", "GroundEffectDoodad",
            "GroundEffectTexture", "HelmetGeosetVisData", "Item", "ItemAppearance", "ItemDisplayInfo", "ItemDisplayInfoMaterialRes",
            "ItemModifiedAppearance", "Light", "LightData", "LightFloatBand", "LightIntBand", "LightParams", "LightSkybox",
            "LiquidMaterial", "LiquidObject", "LiquidType", "Map", "ModelFileData", "NPCModelItemSlotDisplayInfo",
            "TextureFileData", "Vehicle", "VehicleSeat", "Weather", "WMOAreaTable", "WorldMapArea"
        };

        private readonly Dictionary<string, byte[]> readAhead = new();

        private void ReadAhead()
        {
            var files = new byte[]?[Tables.Length];
            // The storage of the newer clients gives a file at once, but one more reader of it takes a second to
            // open: there the files are read one after another.
            if (!gameFiles.ReadsSideBySide)
            {
                for (int i = 0; i < Tables.Length; ++i)
                    files[i] = ReadTable(Tables[i], file => gameFiles.ReadFileSync(file, true));
            }
            else
                Parallel.For(0, Tables.Length, i => files[i] = ReadTable(Tables[i], gameFiles.ReadFileOnAnyThread));
            for (int i = 0; i < Tables.Length; ++i)
            {
                if (files[i] != null)
                    readAhead[Tables[i]] = files[i]!;
            }
        }

        // a table is of the one kind or of the other, by the client: that the first is not there is no news
        private static byte[]? ReadTable(string name, Func<FileId, byte[]?> read)
        {
            return read($"DBFilesClient\\{name}.dbc") ?? read($"DBFilesClient\\{name}.db2");
        }

        private Dictionary<uint, string>? spellNames;

        /// <summary>The name of a spell as the files of the game have it, for where the editor has no tables of spells
        /// of its own; null when the files don't have it. The names are read when the first one is asked for.</summary>
        public string? GetSpellName(uint spell)
        {
            spellNames ??= ReadSpellNames();
            return spellNames.GetValueOrDefault(spell);
        }

        private const int WrathSpellName = 136, CataclysmSpellName = 21, MopSpellName = 1;
        // a text of the oldest clients has a column for every language, and only the one of the client is filled
        private const int Languages = 16;

        private static string NameInAnyLanguage(IDbcIterator row, int firstColumn)
        {
            for (int language = 0; language < Languages; ++language)
            {
                var name = row.GetString(firstColumn + language);
                if (!string.IsNullOrEmpty(name))
                    return name;
            }
            return "";
        }

        private Dictionary<uint, string> ReadSpellNames()
        {
            var names = new Dictionary<uint, string>();
            try
            {
                if (gameFiles.WoWVersion < GameFilesVersion.Legion_7_3_5)
                {
                    // the table of the spells: where the name is in a row is another place in every one of the old clients
                    foreach (var row in (IEnumerable<IDbcIterator>)OpenDbc("Spell"))
                    {
                        var name = gameFiles.WoWVersion switch
                        {
                            GameFilesVersion.Wrath_3_3_5a => NameInAnyLanguage(row, WrathSpellName),
                            GameFilesVersion.Cataclysm_4_3_4 => row.GetString(CataclysmSpellName),
                            _ => row.GetString(MopSpellName)
                        };
                        if (!string.IsNullOrEmpty(name))
                            names[row.GetUInt(0)] = name;
                    }
                }
                else
                {
                    // the names have a table of their own in the clients after Legion; in Legion they are in the one of the spells
                    const string name = "Name_lang";
                    foreach (var row in (IEnumerable<IWdcIterator>)OpenDbc(HasDbc("SpellName") ? "SpellName" : "Spell"))
                    {
                        if (!row.HasField(name))
                            break;
                        names[(uint)row.Id] = row.GetString(name);
                    }
                }
            }
            catch (Exception e)
            {
                Console.WriteLine("The names of the spells can't be read from the files of the game: " + e.Message);
            }
            return names;
        }

        /// <summary>Whether the client has the table: some are gone from the newer ones</summary>
        private bool HasDbc(string name)
        {
            if (readAhead.ContainsKey(name))
                return true;
            var bytes = ReadTable(name, file => gameFiles.ReadFileSyncLocked(file, true)); // some tables are read later, while others read files
            if (bytes == null)
                return false;
            readAhead[name] = bytes;
            return true;
        }

        private IEnumerable<object> OpenDbc(string name)
        {
            if (!readAhead.Remove(name, out var bytes))
                bytes = ReadTable(name, file => gameFiles.ReadFileSyncLocked(file, true)); // some tables are read later, while others read files

            if (bytes == null)
                throw new Exception($"Couldn't find {name} DBC!");

            if (gameFiles.WoWVersion >= GameFilesVersion.Legion_7_3_5)
            {
                try
                {
                    // in place: an object for every row of these tables is more than a gigabyte of them
                    return opener.OpenWdcInPlace(name, bytes);
                }
                catch (Exception e)
                {
                    throw new Exception("An exception occured while opening file " + name + " (" + e.Message + ")", e);
                }
            }
            
            return opener.Open(bytes);
        }

        private ItemModelFileStore OpenItemModelFiles(IEnumerable<object> modelFiles)
        {
            try
            {
                return new ItemModelFileStore((dynamic)modelFiles, (dynamic)OpenDbc("ComponentModelFileData"));
            }
            catch (Exception e)
            {
                Console.WriteLine("Which model of an item is for whom can't be read: " + e.Message);
                return new ItemModelFileStore();
            }
        }

        private CharacterLookStore OpenCharacterLooks()
        {
            const string elements = "ChrCustomizationElement";
            if (!HasDbc(elements))
                return new CharacterLookStore();
            try
            {
                return new CharacterLookStore((dynamic)OpenDbc("CreatureDisplayInfoOption"), (dynamic)OpenDbc(elements),
                    (dynamic)OpenDbc("ChrCustomizationGeoset"), (dynamic)OpenDbc("ChrCustomizationMaterial"),
                    (dynamic)OpenDbc("ChrModelTextureLayer"), (dynamic)OpenDbc("ChrRaceXChrModel"), (dynamic)OpenDbc("ChrModel"),
                    TextureFileDataStore, (dynamic)OpenDbc("ChrCustomizationOption"), (dynamic)OpenDbc("ChrCustomizationChoice"),
                    (dynamic)OpenDbc("CharComponentTextureLayouts"), (dynamic)OpenDbc("CharComponentTextureSections"));
            }
            catch (Exception e)
            {
                Console.WriteLine("The looks of the creatures which are characters can't be read: " + e.Message);
                return new CharacterLookStore();
            }
        }

        private NpcItemDisplayStore OpenNpcItems()
        {
            try
            {
                return new NpcItemDisplayStore((dynamic)OpenDbc("NPCModelItemSlotDisplayInfo"));
            }
            catch (Exception e)
            {
                Console.WriteLine("What the creatures wear can't be read: " + e.Message);
                return new NpcItemDisplayStore();
            }
        }

        // only the clothes of characters need them: the view works without
        private ItemComponentTextureStore OpenItemComponentTextures(IEnumerable<object> textureFiles)
        {
            try
            {
                return new ItemComponentTextureStore((dynamic)OpenDbc("ItemDisplayInfoMaterialRes"), (dynamic)textureFiles,
                    (dynamic)OpenDbc("ComponentTextureFileData"));
            }
            catch (Exception e)
            {
                Console.WriteLine("The textures of worn items can't be read: " + e.Message);
                return new ItemComponentTextureStore();
            }
        }

        // only the sniff replay uses them: the view works without
        private AnimKitStore OpenAnimKits()
        {
            if (gameFiles.WoWVersion == GameFilesVersion.Wrath_3_3_5a)
                return new AnimKitStore();
            try
            {
                if (gameFiles.WoWVersion < GameFilesVersion.Legion_7_3_5)
                    return new AnimKitStore((dynamic)OpenDbc("AnimKitSegment"));
                return new AnimKitStore((dynamic)OpenDbc("AnimKitSegment"), (dynamic)OpenDbc("AnimKitConfigBoneSet"));
            }
            catch (Exception e)
            {
                Console.WriteLine("Couldn't load animation kits: " + e.Message);
                return new AnimKitStore();
            }
        }

        public DbcManager(IGameFiles gameFiles, IDatabaseClientFileOpener opener)
        {
            this.gameFiles = gameFiles;
            this.opener = opener;
            ReadAhead();
            AreaTableStore = new((dynamic)OpenDbc("AreaTable"), gameFiles.WoWVersion);
            WmoAreaTableStore = new((dynamic)OpenDbc("WMOAreaTable"));
            AreaTriggerStore = new((dynamic)OpenDbc("AreaTrigger"), gameFiles.WoWVersion);
            CreatureDisplayInfoStore = new((dynamic)OpenDbc("CreatureDisplayInfo"), gameFiles.WoWVersion);
            CreatureDisplayInfoExtraStore = new((dynamic)OpenDbc("CreatureDisplayInfoExtra")); // for humanoids
            CreatureModelDataStore = new((dynamic)OpenDbc("CreatureModelData"));
            EmoteStore = new((dynamic)OpenDbc("Emotes"));
            AnimKitStore = OpenAnimKits();
            AnimationDataStore = new((dynamic)OpenDbc("AnimationData"), gameFiles.WoWVersion);
            GameObjectDisplayInfoStore = new((dynamic)OpenDbc("GameObjectDisplayInfo"));
            if (gameFiles.WoWVersion >= GameFilesVersion.Legion_7_3_5)
            {
                ItemAppearanceStore = new((dynamic)OpenDbc("ItemAppearance"));
                ItemModifiedAppearanceStore = new((dynamic)OpenDbc("ItemModifiedAppearance"));
            }
            else
                ItemAppearanceStore = new();
            if (HasDbc("CreatureDisplayInfoGeosetData"))
                CreatureGeosets = new((dynamic)OpenDbc("CreatureDisplayInfoGeosetData"));
            if (HasDbc("HelmetGeosetData"))
                HelmetHidesStore = new((dynamic)OpenDbc("HelmetGeosetData"));
            HelmetGeosetVisDataStore = HasDbc("HelmetGeosetVisData") ? new((dynamic)OpenDbc("HelmetGeosetVisData")) : new();
            ChrRacesStore = new((dynamic)OpenDbc("ChrRaces"));
            CharacterFacialHairStylesStore = new((dynamic)OpenDbc("CharacterFacialHairStyles"), gameFiles.WoWVersion);
            CharHairGeosetsStore = new((dynamic)OpenDbc("CharHairGeosets"), gameFiles.WoWVersion);
            MapStore = new ((dynamic)OpenDbc("Map"), gameFiles.WoWVersion);
            // the clients whose files have no names: the files of a map are found through the one its row names
            for (int i = 0; i < MapStore.Count; ++i)
            {
                ref var map = ref MapStore.ElementAt(i);
                if (map.WdtFileId != 0)
                    gameFiles.SetMapFile(map.Directory.ToString(), map.WdtFileId);
            }
            LiquidTypeStore = new((dynamic)OpenDbc("LiquidType"));
            if (gameFiles.WoWVersion >= GameFilesVersion.Retail && HasDbc("LiquidTypeXTexture"))
                LiquidTypeStore.SetTextureFiles((dynamic)OpenDbc("LiquidTypeXTexture"));
            LiquidMaterialStore = new((dynamic)OpenDbc("LiquidMaterial"));
            CurrencyTypeStore = new((dynamic)OpenDbc("CurrencyTypes"));
            if (gameFiles.WoWVersion == GameFilesVersion.Wrath_3_3_5a)
            {
                LightIntParamStore = new ((dynamic)OpenDbc("LightIntBand"));
                LightFloatParamStore = new ((dynamic)OpenDbc("LightFloatBand"));
                LightDataStore = new();
                TextureFileDataStore = new();
                ModelFileDataStore = new();
                LiquidObjectStore = new();
            }
            else if (gameFiles.WoWVersion == GameFilesVersion.Cataclysm_4_3_4)
            {
                LightIntParamStore = new ((dynamic)OpenDbc("LightIntBand"));
                LightFloatParamStore = new ((dynamic)OpenDbc("LightFloatBand"));
                LightDataStore = new();
                TextureFileDataStore = new();
                ModelFileDataStore = new();
                LiquidObjectStore = new((dynamic)OpenDbc("LiquidObject"));
            }
            else if (gameFiles.WoWVersion == GameFilesVersion.Mop_5_4_8)
            {
                LightIntParamStore = new ();
                LightFloatParamStore = new ();
                LightDataStore = new((dynamic)OpenDbc("LightData"));      
                TextureFileDataStore = new();
                ModelFileDataStore = new();
                LiquidObjectStore = new((dynamic)OpenDbc("LiquidObject"));
            }
            else
            {
                LightIntParamStore = new ();
                LightFloatParamStore = new ();
                LightDataStore = new((dynamic)OpenDbc("LightData"));
                var textureFiles = OpenDbc("TextureFileData");
                TextureFileDataStore = new((dynamic)textureFiles);
                var modelFiles = OpenDbc("ModelFileData");
                ModelFileDataStore = new((dynamic)modelFiles);
                ItemModelFileStore = OpenItemModelFiles(modelFiles);
                ItemComponentTextureStore = OpenItemComponentTextures(textureFiles);
                NpcItemDisplayStore = OpenNpcItems();
                CharacterLookStore = OpenCharacterLooks();
                LiquidObjectStore = new((dynamic)OpenDbc("LiquidObject"));
            }
            ItemStore = new((dynamic)OpenDbc("Item"), ItemModifiedAppearanceStore, ItemAppearanceStore);
            CharSectionsStore = HasDbc("CharSections") ? new((dynamic)OpenDbc("CharSections"), TextureFileDataStore) : new();
            ItemDisplayInfoStore = new((dynamic)OpenDbc("ItemDisplayInfo"), gameFiles.WoWVersion, ModelFileDataStore, TextureFileDataStore);
            LightParamStore = new (gameFiles.WoWVersion, (dynamic)OpenDbc("LightParams"), LightIntParamStore, LightFloatParamStore, LightDataStore);
            LightStore = new ((dynamic)OpenDbc("Light"), LightParamStore);
            if (HasDbc("ZoneLight") && HasDbc("ZoneLightPoint"))
                ZoneLightStore = new((dynamic)OpenDbc("ZoneLight"), (dynamic)OpenDbc("ZoneLightPoint"));
            LightSkyboxStore = new ((dynamic)OpenDbc("LightSkybox"));
            WeatherStore = HasDbc("Weather") ? new((dynamic)OpenDbc("Weather"), gameFiles.WoWVersion) : new();
            WorldMapAreaStore = HasDbc("WorldMapArea") ? new((dynamic)OpenDbc("WorldMapArea"), gameFiles.WoWVersion) : new();
            if (gameFiles.WoWVersion >= GameFilesVersion.Wrath_3_3_5a)
            {
                VehicleStore = new((dynamic)OpenDbc("Vehicle"), gameFiles.WoWVersion);
                VehicleSeatStore = new((dynamic)OpenDbc("VehicleSeat"), gameFiles.WoWVersion);
            }
            else
            {
                VehicleStore = new();
                VehicleSeatStore = new();
            }
            GroundEffectTextureStore = new((dynamic)OpenDbc("GroundEffectTexture"));
            GroundEffectDoodadStore = new((dynamic)OpenDbc("GroundEffectDoodad"));
            FactionTemplateStore = new((dynamic)OpenDbc("FactionTemplate"));
            // what was read ahead and not asked for (a table which this client has but which is not used with it)
            readAhead.Clear();
        }

        public IEnumerable<(System.Type, object)> Stores()
        {
            var properties = GetType().GetProperties().Where(prop => prop.Name.EndsWith("Store"));
            foreach (var property in properties)
            {
                var store = property.GetValue(this);
                if (store != null)
                    yield return (property.PropertyType, store);
            }
        }
    }
}