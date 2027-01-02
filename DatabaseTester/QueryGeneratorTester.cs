using System.Numerics;
using WDE.Common.Database;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;

namespace DatabaseTester;

public class QueryGeneratorTester
{
    private readonly IQueryGenerator<CreatureSpawnModelEssentials> creature;
    private readonly IQueryGenerator<GameObjectSpawnModelEssentials> gameobject;
    private readonly IQueryGenerator<ISpawnGroupTemplate> spawnGroupTemplate;
    private readonly IQueryGenerator<ISpawnGroupSpawn> spawnGroupSpawn;
    private readonly IQueryGenerator<QuestChainDiff> questChain;
    private readonly IQueryGenerator<QuestRequestItemsDiff> questRequestItems;
    private readonly IQueryGenerator<CreatureDiff> creatureDiff;
    private readonly IQueryGenerator<GameObjectDiff> gameobjectDiff;
    private readonly IQueryGenerator<ICreatureText> creatureText;
    private readonly IQueryGenerator<IGossipMenuOption> gossipMenuOption;
    private readonly IQueryGenerator<IGossipMenuLine> gossipMenu;
    private readonly IQueryGenerator<CreatureGossipUpdate> creatureTemplateDiff;
    private readonly IQueryGenerator<GossipOptionLinkUpdate> gossipOptionLink;
    private readonly IQueryGenerator<IPointOfInterest> pointOfInterest;
    private readonly IQueryGenerator<INpcTextFull> npcTextInsert;
    private readonly IQueryGenerator<INpcText> npcTextDelete;
    private readonly IQueryGenerator<IWaypointData> waypointData;
    private readonly IQueryGenerator<ISmartScriptWaypoint> smartScriptWaypoint;
    private readonly IQueryGenerator<IScriptWaypoint> scriptWaypoint;
    private readonly IQueryGenerator<IMangosWaypoint> mangosWaypoint;
    private readonly IQueryGenerator<ICreatureFormation> creatureFormation;
    private readonly IQueryGenerator<ISpawnGroupFormation> spawnGroupFormation;
    private readonly IQueryGenerator<IPoolTemplate> poolTemplate;
    private readonly IQueryGenerator<IPoolCreatureMember> poolCreature;
    private readonly IQueryGenerator<IPoolGameObjectMember> poolGameObject;
    private readonly IQueryGenerator<IPoolNesting> poolNesting;
    private readonly IQueryGenerator<IGameEventCreature> eventCreature;
    private readonly IQueryGenerator<IGameEventGameObject> eventGameObject;
    private readonly IQueryGenerator<IMangosCreatureMovement> mangosCreatureMovement;
    private readonly IQueryGenerator<IMangosCreatureMovementTemplate> mangosCreatureMovementTemplate;
    private readonly IQueryGenerator<IWaypointPathHeader> waypointPathHeader;
    private readonly IQueryGenerator<IMangosWaypointsPathName> mangosPathName;
    private readonly IQueryGenerator<CreatureAddonUpdate> creatureAddon;
    private readonly IQueryGenerator<CreatureMovementUpdate> creatureMovement;
    private readonly IQueryGenerator<CreatureRespawnUpdate> creatureRespawn;
    private readonly IQueryGenerator<GameObjectRespawnUpdate> gameObjectRespawn;
    private readonly IQueryGenerator<SpellAreaUpdate> spellArea;
    private readonly IEnumerable<IPhaseAreaProvider> phaseAreas;
    private readonly IEnumerable<ICreaturePathAttachmentProvider> pathAttachments;
    private readonly IEnumerable<IQuestRelationProvider> questRelations;
    private readonly IEnumerable<IVendorItemProvider> vendorItems;
    private readonly IEnumerable<ILootRowProvider> lootRows;
    private readonly IEnumerable<IQuestTextProvider> questTexts;
    private readonly IEnumerable<ICreatureTextChangeProvider> creatureTexts;
    private readonly IEnumerable<ICreatureEquipmentProvider> equipment;
    private readonly IEnumerable<ISpellClickProvider> spellClicks;
    private readonly IEnumerable<IGossipOptionConditionProvider> gossipConditions;
    private readonly IEnumerable<IQuestSpellProvider> questSpells;
    private readonly IEnumerable<IModelSizeProvider> modelSizes;
    private readonly IEnumerable<ISharedSpawnProvider> sharedSpawns;
    private readonly IEnumerable<ISpawnPhaseProvider> spawnPhases;
    private readonly IEnumerable<ISpellTargetProvider> spellTargets;
    private readonly IEnumerable<ISpellPlaceProvider> spellPlaces;
    private readonly IEnumerable<IVehicleAccessoryProvider> vehicleRiders;
    private readonly IEnumerable<ICreatureMoveProvider> creatureMoves;
    private readonly IEnumerable<ICreatureBarSpellProvider> creatureBars;
    private readonly IEnumerable<IGameObjectStateProvider> gameObjectStates;
    private readonly IQueryGenerator<CreatureTemplateUpdate> creatureTemplates;

    public QueryGeneratorTester(IQueryGenerator<CreatureSpawnModelEssentials> creature,
        IQueryGenerator<GameObjectSpawnModelEssentials> gameobject,
        IQueryGenerator<ISpawnGroupTemplate> spawnGroupTemplate,
        IQueryGenerator<ISpawnGroupSpawn> spawnGroupSpawn,
        IQueryGenerator<QuestChainDiff> questChain,
        IQueryGenerator<QuestRequestItemsDiff> questRequestItems,
        IQueryGenerator<CreatureDiff> creatureDiff,
        IQueryGenerator<GameObjectDiff> gameobjectDiff,
        IQueryGenerator<ICreatureText> creatureText,
        IQueryGenerator<IGossipMenuOption> gossipMenuOption,
        IQueryGenerator<IGossipMenuLine> gossipMenu,
        IQueryGenerator<CreatureGossipUpdate> creatureTemplateDiff,
        IQueryGenerator<GossipOptionLinkUpdate> gossipOptionLink,
        IQueryGenerator<IPointOfInterest> pointOfInterest,
        IQueryGenerator<INpcTextFull> npcTextInsert,
        IQueryGenerator<INpcText> npcTextDelete,
        IQueryGenerator<IWaypointData> waypointData,
        IQueryGenerator<ISmartScriptWaypoint> smartScriptWaypoint,
        IQueryGenerator<IScriptWaypoint> scriptWaypoint,
        IQueryGenerator<IMangosWaypoint> mangosWaypoint,
        IQueryGenerator<IMangosCreatureMovement> mangosCreatureMovement,
        IQueryGenerator<IMangosCreatureMovementTemplate> mangosCreatureMovementTemplate,
        IQueryGenerator<IWaypointPathHeader> waypointPathHeader,
        IQueryGenerator<IMangosWaypointsPathName> mangosPathName,
        IQueryGenerator<CreatureAddonUpdate> creatureAddon,
        IQueryGenerator<CreatureMovementUpdate> creatureMovement,
        IQueryGenerator<CreatureRespawnUpdate> creatureRespawn,
        IQueryGenerator<GameObjectRespawnUpdate> gameObjectRespawn,
        IQueryGenerator<SpellAreaUpdate> spellArea,
        IEnumerable<IPhaseAreaProvider> phaseAreas,
        IEnumerable<ICreaturePathAttachmentProvider> pathAttachments,
        IEnumerable<IQuestRelationProvider> questRelations,
        IEnumerable<IVendorItemProvider> vendorItems,
        IEnumerable<ILootRowProvider> lootRows,
        IEnumerable<IQuestTextProvider> questTexts,
        IEnumerable<ICreatureTextChangeProvider> creatureTexts,
        IEnumerable<ICreatureEquipmentProvider> equipment,
        IEnumerable<ISpellClickProvider> spellClicks,
        IEnumerable<IGossipOptionConditionProvider> gossipConditions,
        IEnumerable<IQuestSpellProvider> questSpells,
        IEnumerable<IModelSizeProvider> modelSizes,
        IEnumerable<ISharedSpawnProvider> sharedSpawns,
        IEnumerable<ISpawnPhaseProvider> spawnPhases,
        IEnumerable<ISpellTargetProvider> spellTargets,
        IEnumerable<ISpellPlaceProvider> spellPlaces,
        IEnumerable<IVehicleAccessoryProvider> vehicleRiders,
        IEnumerable<ICreatureMoveProvider> creatureMoves,
        IEnumerable<ICreatureBarSpellProvider> creatureBars,
        IEnumerable<IGameObjectStateProvider> gameObjectStates,
        IQueryGenerator<CreatureTemplateUpdate> creatureTemplates,
        IQueryGenerator<ICreatureFormation> creatureFormation,
        IQueryGenerator<ISpawnGroupFormation> spawnGroupFormation,
        IQueryGenerator<IPoolTemplate> poolTemplate,
        IQueryGenerator<IPoolCreatureMember> poolCreature,
        IQueryGenerator<IPoolGameObjectMember> poolGameObject,
        IQueryGenerator<IPoolNesting> poolNesting,
        IQueryGenerator<IGameEventCreature> eventCreature,
        IQueryGenerator<IGameEventGameObject> eventGameObject)
    {
        this.poolTemplate = poolTemplate;
        this.poolCreature = poolCreature;
        this.poolGameObject = poolGameObject;
        this.poolNesting = poolNesting;
        this.eventCreature = eventCreature;
        this.eventGameObject = eventGameObject;
        this.equipment = equipment;
        this.spellClicks = spellClicks;
        this.gossipConditions = gossipConditions;
        this.questSpells = questSpells;
        this.modelSizes = modelSizes;
        this.sharedSpawns = sharedSpawns;
        this.spawnPhases = spawnPhases;
        this.spellTargets = spellTargets;
        this.spellPlaces = spellPlaces;
        this.vehicleRiders = vehicleRiders;
        this.creatureMoves = creatureMoves;
        this.creatureBars = creatureBars;
        this.gameObjectStates = gameObjectStates;
        this.creatureTemplates = creatureTemplates;
        this.questRelations = questRelations;
        this.vendorItems = vendorItems;
        this.lootRows = lootRows;
        this.questTexts = questTexts;
        this.creatureTexts = creatureTexts;
        this.creature = creature;
        this.gameobject = gameobject;
        this.spawnGroupTemplate = spawnGroupTemplate;
        this.spawnGroupSpawn = spawnGroupSpawn;
        this.questChain = questChain;
        this.questRequestItems = questRequestItems;
        this.creatureDiff = creatureDiff;
        this.gameobjectDiff = gameobjectDiff;
        this.creatureText = creatureText;
        this.gossipMenuOption = gossipMenuOption;
        this.gossipMenu = gossipMenu;
        this.creatureTemplateDiff = creatureTemplateDiff;
        this.gossipOptionLink = gossipOptionLink;
        this.pointOfInterest = pointOfInterest;
        this.npcTextInsert = npcTextInsert;
        this.npcTextDelete = npcTextDelete;
        this.waypointData = waypointData;
        this.smartScriptWaypoint = smartScriptWaypoint;
        this.scriptWaypoint = scriptWaypoint;
        this.mangosWaypoint = mangosWaypoint;
        this.mangosCreatureMovement = mangosCreatureMovement;
        this.mangosCreatureMovementTemplate = mangosCreatureMovementTemplate;
        this.waypointPathHeader = waypointPathHeader;
        this.mangosPathName = mangosPathName;
        this.creatureAddon = creatureAddon;
        this.creatureMovement = creatureMovement;
        this.creatureRespawn = creatureRespawn;
        this.gameObjectRespawn = gameObjectRespawn;
        this.spellArea = spellArea;
        this.phaseAreas = phaseAreas;
        this.pathAttachments = pathAttachments;
        this.creatureFormation = creatureFormation;
        this.spawnGroupFormation = spawnGroupFormation;
    }

    /// <summary>false = the database has them by the model of the client, which nothing writes</summary>
    public bool HasModelSizes { get; set; } = true;

    public IEnumerable<DatabaseTable?> Tables()
    {
        yield return creature.TableName;
        yield return gameobject.TableName;
        yield return spawnGroupTemplate.TableName;
        yield return spawnGroupSpawn.TableName;
        yield return creatureText.TableName;
        yield return gossipMenuOption.TableName;
        yield return gossipMenu.TableName;
        yield return DatabaseTable.WorldTable("conditions"); // of the gossip options
        yield return poolTemplate.TableName;
        yield return poolCreature.TableName;
        yield return poolGameObject.TableName;
        yield return poolNesting.TableName;
        yield return eventCreature.TableName;
        yield return eventGameObject.TableName;
        yield return creatureTemplateDiff.TableName;
        yield return pointOfInterest.TableName;
        yield return npcTextInsert.TableName;
        yield return waypointData.TableName;
        yield return smartScriptWaypoint.TableName;
        yield return scriptWaypoint.TableName;
        yield return mangosWaypoint.TableName;
        yield return mangosCreatureMovement.TableName;
        yield return mangosCreatureMovementTemplate.TableName;
        yield return waypointPathHeader.TableName;
        yield return mangosPathName.TableName;
        yield return creatureAddon.TableName;
        yield return creatureMovement.TableName;
        yield return spellArea.TableName;
    }

    public IEnumerable<Func<IQuery>> Generate()
    {
        yield return () => gossipMenuOption.Insert(new AbstractGossipMenuOption()
        {
            MenuId = 1,
        });
        yield return () => gossipMenuOption.Delete(new AbstractGossipMenuOption()
        {
            MenuId = 1
        });
        yield return () => gossipMenu.Insert(new AbstractGossipMenuLine()
        {
            MenuId = 1,
        });
        yield return () => gossipMenu.Delete(new AbstractGossipMenuLine()
        {
            MenuId = 1
        });
        yield return () => creature.Insert(new CreatureSpawnModelEssentials()
        {
            Guid = 0xFFFFFF - 1,
            Entry = 1
        });
        yield return () => creatureDiff.Update(new CreatureDiff()
        {
            Guid = 0xFFFFFF - 1,
            Position = Vector3.Zero,
            Orientation = 0
        });
        yield return () => gameobject.Insert(new GameObjectSpawnModelEssentials()
        {
            Guid = 0xFFFFFF - 1,
            Entry = 29
        });
        yield return () => creature.Delete(new CreatureSpawnModelEssentials()
        {
            Guid = 0xFFFFFF - 1
        });
        yield return () => gameobjectDiff.Update(new GameObjectDiff()
        {
            Guid = 0xFFFFFF - 1,
            Position = Vector3.Zero,
            Orientation = 0,
            Rotation = Quaternion.Identity
        });
        yield return () => gameobject.Delete(new GameObjectSpawnModelEssentials()
        {
            Guid = 0xFFFFFF - 1
        });
        yield return () => spawnGroupTemplate.Insert(new AbstractSpawnGroupTemplate()
        {
            Id = int.MaxValue - 1
        });
        yield return () => spawnGroupSpawn.Insert(new AbstractSpawnGroupSpawn()
        {
            TemplateId = int.MaxValue - 1,
            Guid = int.MaxValue - 1
        });
        yield return () => spawnGroupTemplate.Delete(new AbstractSpawnGroupTemplate()
        {
            Id = int.MaxValue - 1
        });
        yield return () => spawnGroupSpawn.Delete(new AbstractSpawnGroupSpawn()
        {
            TemplateId = int.MaxValue - 1,
            Guid = int.MaxValue - 1
        });
        const uint pool = 8300100, mother = 8300101;
        var ofPool = new AbstractPoolTemplate { Entry = pool, MaxLimit = 1, Description = "Test" };
        yield return () => poolTemplate.Delete(ofPool);
        yield return () => poolTemplate.Insert(ofPool);
        var poolSpawn = new AbstractPoolCreatureMember { Guid = pool, PoolEntry = pool, Chance = 25, Description = "Test" };
        yield return () => poolCreature.Delete(poolSpawn);
        yield return () => poolCreature.Insert(poolSpawn);
        yield return () => poolCreature.TryDeleteAll(poolSpawn)!;
        var poolObject = new AbstractPoolGameObjectMember { Guid = pool, PoolEntry = pool };
        yield return () => poolGameObject.Delete(poolObject);
        yield return () => poolGameObject.Insert(poolObject);
        yield return () => poolGameObject.TryDeleteAll(poolObject)!;
        var nesting = new AbstractPoolNesting { PoolId = pool, MotherPool = mother };
        yield return () => poolNesting.Delete(nesting);
        yield return () => poolNesting.Insert(nesting);
        yield return () => poolNesting.TryDeleteAll(nesting)!;
        var ofEvent = new AbstractGameEventCreature { Guid = pool, Event = 1 };
        yield return () => eventCreature.Delete(ofEvent);
        yield return () => eventCreature.Insert(ofEvent);
        yield return () => eventCreature.TryBulkReplace([ofEvent, new AbstractGameEventCreature { Guid = pool, Event = -2 }])!;
        var objectOfEvent = new AbstractGameEventGameObject { Guid = pool, Event = -1 };
        yield return () => eventGameObject.Delete(objectOfEvent);
        yield return () => eventGameObject.Insert(objectOfEvent);
        yield return () => questChain.Update(new QuestChainDiff()
        {
            Id = int.MaxValue - 1,
            BreadcrumbQuestId = 1,
            ExclusiveGroup = -2,
            NextQuestId = 3,
            PrevQuestId = -1
        });
        yield return () => questRequestItems.Update(new QuestRequestItemsDiff()
        {
            Id = int.MaxValue - 1,
            IsNew = true,
            CompletionText = "abc",
            EmoteOnComplete = 1,
            EmoteOnIncomplete = 2,
            Title = "test"
        });
        yield return () => questRequestItems.Update(new QuestRequestItemsDiff()
        {
            Id = int.MaxValue - 1,
            CompletionText = "def",
            EmoteOnIncomplete = 3
        });
        yield return () => creatureText.Insert(new AbstractCreatureText()
        {
            CreatureId = 1,
            GroupId = byte.MaxValue - 1,
            Id = byte.MaxValue - 1,
            Text = "abc"
        });
        yield return () => creatureText.Delete(new AbstractCreatureText()
        {
            CreatureId = 1
        });
        yield return () => creatureTemplateDiff.Update(new CreatureGossipUpdate()
        {
            Entry = 1,
            GossipMenuId = 1
        });
        yield return () => gossipOptionLink.Update(new GossipOptionLinkUpdate()
        {
            MenuId = 1,
            OptionIndex = 1,
            ActionMenuId = 1
        });
        yield return () => pointOfInterest.Insert(new AbstractPointOfInterest()
        {
            Id = 0xFFFFFF - 1
        });
        yield return () => pointOfInterest.Delete(new AbstractPointOfInterest()
        {
            Id = 0xFFFFFF - 1
        });
        yield return () => npcTextInsert.Insert(new AbstractNpcTextFull()
        {
            Id = 0xFFFFFF - 10
        });
        yield return () => npcTextDelete.Delete(new AbstractNpcText()
        {
            Id = 0xFFFFFF - 10
        });
        foreach (var isTemplate in new[] { false, true })
        {
            yield return () => creatureAddon.Update(new CreatureAddonUpdate()
            {
                Key = 0xFFFFFF - 1, IsTemplate = isTemplate,
                Mount = 1, StandState = 1, AnimTier = 1, VisFlags = 1, Sheath = 1, PvP = 1, Emote = 1, Auras = "1 2"
            });
            // a new row takes over the values in effect
            yield return () => creatureAddon.Update(new CreatureAddonUpdate()
            {
                Key = 0xFFFFFF - 1, IsTemplate = isTemplate, Current = new TestAddon(), Emote = 1
            });
        }
        yield return () => creatureMovement.Update(new CreatureMovementUpdate()
        {
            Guid = 0xFFFFFF - 1, MovementType = MovementType.Random, WanderDistance = 5, Position = new Vector3(1, 2, 3), Orientation = 1
        });
        yield return () => creatureRespawn.Update(new CreatureRespawnUpdate { Entry = 0xFFFFFF - 1, Respawn = new RespawnTime(60), WholeMap = 0 });
        yield return () => creatureRespawn.Update(new CreatureRespawnUpdate { Entry = 0xFFFFFF - 1, Respawn = new RespawnTime(60), Guids = [0xFFFFFF - 1, 0xFFFFFF - 2] });
        yield return () => gameObjectRespawn.Update(new GameObjectRespawnUpdate { Entry = 0xFFFFFF - 1, Respawn = new RespawnTime(60), WholeMap = 0 });
        // MyISAM on cmangos: the rollback leaves the row there
        yield return () => Queries.Raw(DataDatabaseType.World, $"DELETE FROM `spell_area` WHERE `spell` = {0xFFFFFF - 1}");
        yield return () => spellArea.TryBulkReplace(new[]
        {
            new SpellAreaUpdate() { Spell = 0xFFFFFF - 1, Area = 1, QuestStart = 1, QuestStartStates = PhaseQuestStates.Taken, QuestEnd = 1 }
        })!;
        yield return () => gossipMenu.TryBulkReplace(new[] { new AbstractGossipMenuLine() { MenuId = 0xFFFF - 1, TextId = 1 }, new AbstractGossipMenuLine() { MenuId = 0xFFFF - 1, TextId = 2 } })!;
        yield return () => gossipMenuOption.TryBulkReplace(new[] { new AbstractGossipMenuOption() { MenuId = 0xFFFF - 1, OptionIndex = 1 }, new AbstractGossipMenuOption() { MenuId = 0xFFFF - 1, OptionIndex = 2 } })!;
        yield return () => gossipMenu.Delete(new AbstractGossipMenuLine() { MenuId = 0xFFFF - 1 });
        yield return () => gossipMenuOption.Delete(new AbstractGossipMenuOption() { MenuId = 0xFFFF - 1 });
        yield return () => Queries.Raw(DataDatabaseType.World, $"DELETE FROM `spell_area` WHERE `spell` = {0xFFFFFF - 1}");
        foreach (var phaseArea in phaseAreas)
            yield return () => phaseArea.Insert(new PhaseAreaUpdate()
            {
                Phase = 0xFFFFFF - 1, Area = 1, Conditions = new[]
                {
                    new PhaseCondition(1, PhaseQuestStates.Complete, 0, 0, false, "1"), new PhaseCondition(1, 0, 1, 1, true, "1")
                }
            });
        foreach (var questRelation in questRelations)
            foreach (var starts in new[] { true, false })
                foreach (var type in new[] { QuestRelationObjectType.Creature, QuestRelationObjectType.GameObject })
                    yield return () => questRelation.Insert(starts, type, 0xFFFFFF - 1, 1);
        foreach (var questRelation in questRelations)
            foreach (var type in new[] { QuestRelationObjectType.Creature, QuestRelationObjectType.GameObject })
                yield return () =>
                {
                    questRelation.GetEventQuests().GetAwaiter().GetResult();
                    return questRelation.InsertStarter(1, type, 0xFFFFFF - 1, 1);
                };
        foreach (var vendor in vendorItems)
        {
            yield return () =>
            {
                vendor.GetItems(1).GetAwaiter().GetResult();
                vendor.GetStocks([1, 2]).GetAwaiter().GetResult();
                return vendor.Insert(0xFFFFFF - 1, new[] { new VendorItemRow(1, 1, 2, 3, 4, 5, true, "it's"), new VendorItemRow(2, 1, 0, 0, 0, 0, false) });
            };
        }
        foreach (var loot in lootRows)
            yield return () =>
            {
                loot.GetMaxMoney(1).GetAwaiter().GetResult();
                return loot.SetMoney(0xFFFFFF - 1, 1, 2, 2);
            };
        foreach (var loot in lootRows)
            foreach (var type in new[] { LootSourceType.Creature, LootSourceType.Skinning, LootSourceType.Pickpocketing, LootSourceType.GameObject })
            {
                yield return () =>
                {
                    loot.GetQuestItems(new[] { 1, 2 }).GetAwaiter().GetResult();
                    loot.GetUsualDrops(type, new[] { 1, 2 }).GetAwaiter().GetResult();
                    return loot.Insert(type, 0xFFFFFF - 1, new[] { new LootRow(1, false, 12.5f, true, 1, 2, "it's"), new LootRow(2, loot.HasCurrencies, 100, false, 1, 1) });
                };
                if (type != LootSourceType.GameObject)
                    yield return () => loot.SetCreatureLootId(type, 0xFFFFFF - 1, 1, 2);
            }
        foreach (var questText in questTexts)
            foreach (var kind in new[] { QuestTextKind.Details, QuestTextKind.OfferReward })
            {
                yield return () =>
                {
                    questText.Get(kind, 1).GetAwaiter().GetResult();
                    return questText.Update(kind, 0xFFFFFF - 1, "it's", [new QuestTextEmote(1, 2)], true, "test");
                };
                yield return () => questText.Update(kind, 0xFFFFFF - 1, "abc", [new QuestTextEmote(1, 2)], false, "test");
            }
        foreach (var texts in creatureTexts)
            yield return () => texts.Change([new CreatureTextChange(UnusedEntry, 0, 0, 1, 2, "it's"), new CreatureTextChange(UnusedEntry, 0, 1, 1, null, null), new CreatureTextChange(UnusedEntry, 0, 2, null, 2, null)]);
        foreach (var texts in creatureTexts)
            yield return () => texts.Correct([new CreatureTextCorrection(UnusedEntry, 0, 0, "it's", 1, "it was"), new CreatureTextCorrection(UnusedEntry, 0, 1, "it", 0, null)]);
        foreach (var held in equipment)
        {
            yield return () => held.Change(new EquipmentChange(UnusedEntry, "it's")
            {
                NewSets = [new EquipmentItems(4, 5, 6), new EquipmentItems(0, 5, 0)], ForEntry = new HeldSet(new EquipmentItems(4, 5, 6)),
                Spawns = [new SpawnEquipment(0xFFFFFF - 1, new HeldSet(new EquipmentItems(0, 5, 0))), new SpawnEquipment(0xFFFFFF - 2, new HeldSet(new EquipmentItems(4, 5, 6)))]
            }).GetAwaiter().GetResult();
            // the second set of a creature which has one, a set which another creature has
            if (held.Rules.HasManySets)
                yield return () => held.Change(new EquipmentChange(68, "it's") { CorrectFirst = new EquipmentItems(1899, 0, 0) }).GetAwaiter().GetResult();
            yield return () => held.Change(new EquipmentChange(68, "it's") { NewSets = [new EquipmentItems(1899, 143, 0)], ForEntry = new HeldSet(new EquipmentItems(1899, 143, 0)) }).GetAwaiter().GetResult();
        }
        foreach (var phases in spawnPhases.Where(p => p.PhaseIdColumn != null))
            foreach (var isGameObject in new[] { false, true })
                yield return () => phases.SetPhase(isGameObject, [0xFFFFFF - 1, 0xFFFFFF - 2], 169, "it's")!;
        foreach (var shared in sharedSpawns)
            foreach (var isGameObject in new[] { false, true }.Where(o => shared.CanShare(o, 2)))
                yield return () => shared.Share(isGameObject, 0xFFFFFF - 1, [68, 69], "it's");
        foreach (var spellClick in spellClicks)
            foreach (var quests in new uint[][] { [], [1], [1, 2] })
                yield return () =>
                {
                    spellClick.GetSpells(1).GetAwaiter().GetResult();
                    return spellClick.Add(0xFFFFFF - 1, [new ClickedSpell(46598, NpcSpellClickFlags.CasterClicker, quests), new ClickedSpell(46599, NpcSpellClickFlags.CasterClicker, [3])], "it's");
                };
        foreach (var spellClick in spellClicks)
            if (spellClick.LetClick(0xFFFFFF - 1, "it's") is { } letClick)
                yield return () => letClick;
        // (vehicles which everybody can click. null = not in this database)
        foreach (var spellClick in spellClicks)
            foreach (var vehicle in new uint[] { 28605, 29929, 30066, 33778 })
                foreach (var states in new[] { QuestStates.Taken, QuestStates.Incomplete })
                    if (spellClick.Limit(vehicle, 1, states, "it's").GetAwaiter().GetResult() is { } limit)
                        yield return () => limit;
        const uint unusedMenu = ushort.MaxValue - 1;
        foreach (var gossipCondition in gossipConditions)
            foreach (var states in new[] { QuestStates.Taken, QuestStates.Rewarded, QuestStates.NotTaken })
                yield return () =>
                {
                    gossipCondition.HasConditions(unusedMenu, 1).GetAwaiter().GetResult();
                    // (a session keeps the conditions of an option together with its row)
                    var transaction = Queries.BeginTransaction(DataDatabaseType.World);
                    transaction.Add(gossipMenuOption.Insert(new AbstractGossipMenuOption { MenuId = unusedMenu, OptionIndex = 1 }));
                    transaction.Add(gossipCondition.Add(unusedMenu, 1, 0xFFFFFF - 1, states, "it's").GetAwaiter().GetResult()!.Value.Query);
                    return transaction.Close();
                };
        foreach (var questSpell in questSpells)
            yield return () =>
            {
                questSpell.GetAcceptSpell(1).GetAwaiter().GetResult();
                questSpell.IsCastByStartItem(1, 1).GetAwaiter().GetResult();
                questSpell.IsCastByScript(1, 2).GetAwaiter().GetResult();
                questSpell.GetRewardSpells(1).GetAwaiter().GetResult();
                return questSpell.SetAcceptSpell(0xFFFFFF - 1, 46598, "it's");
            };
        foreach (var modelSize in HasModelSizes ? modelSizes : [])
        {
            yield return () => modelSize.SetSize(0xFFFFFF - 1, 0.5f, 1.5f, "it's");
            yield return () => modelSize.SetSize(0xFFFFFF - 1, null, 1.5f, null);
        }
        foreach (var spellTarget in spellTargets)
            yield return () =>
            {
                spellTarget.GetTargets(1).GetAwaiter().GetResult();
                NewSpellTarget[] found = [new(new(SpellTargetKind.Creature, 1), 5), new(new(SpellTargetKind.GameObject, 2))];
                return spellTarget.Add(0xFFFFFF - 1, 1, found, "it's").GetAwaiter().GetResult();
            };
        foreach (var spellPlace in spellPlaces)
            yield return () =>
            {
                spellPlace.GetPlaces(1).GetAwaiter().GetResult();
                return spellPlace.Set(0xFFFFFF - 1, [0, 2], new SpellPlace(1, new Vector3(1, 2, 3), 1.5f), "it's");
            };
        foreach (var states in gameObjectStates)
            yield return () =>
            {
                states.GetStates().GetAwaiter().GetResult();
                states.GetStates(1).GetAwaiter().GetResult();
                return Queries.Empty(DataDatabaseType.World);
            };
        foreach (var riders in vehicleRiders)
            yield return () =>
            {
                riders.GetRiders(1).GetAwaiter().GetResult();
                riders.GetAll().GetAwaiter().GetResult();
                return riders.Add(0xFFFFFF - 1, new[] { (0, 1u, "it's"), (3, 2u, "b") }).GetAwaiter().GetResult();
            };
        foreach (var moves in creatureMoves)
            yield return () =>
            {
                moves.GetStates([1, 0xFFFFFF - 1]).GetAwaiter().GetResult();
                return moves.Add(new CreatureMoveState(0xFFFFFF - 1, true, true), "it's");
            };
        foreach (var bars in creatureBars)
            yield return () =>
            {
                bars.GetSpells([1, 0xFFFFFF - 1]).GetAwaiter().GetResult();
                return bars.Add([new CreatureBarSpell(0xFFFFFF - 1, 0, 1), new CreatureBarSpell(0xFFFFFF - 1, bars.Slots - 1, 2)], "it's");
            };
        yield return () => creatureTemplates.Update(new CreatureTemplateUpdate { Entry = 0xFFFFFF - 1, Faction = 35, AddNpcFlags = 3, AddUnitFlags = GameDefines.UnitFlags.ImmuneToPc, RemoveUnitFlags = GameDefines.UnitFlags.ImmuneToNpc, SpeedWalk = 1.2f, SpeedRun = 1.14286f, Comment = "it's" });
        yield return () => creatureTemplates.Update(new CreatureTemplateUpdate { Entry = 0xFFFFFF - 1, KillCredit1 = 1, KillCredit2 = 2 });
        if (vehicleRiders.Any())
            yield return () => creatureTemplates.Update(new CreatureTemplateUpdate { Entry = 0xFFFFFF - 1, VehicleId = 221 });
        foreach (var attachment in pathAttachments)
        {
            yield return () => attachment.Attach(0xFFFFFF - 1, attachment.PathIdsOf(0xFFFFFF - 1).First);
            yield return () => attachment.Detach(0xFFFFFF - 1, attachment.PathIdsOf(0xFFFFFF - 1).First);
            yield return () => attachment.Attach(0xFFFFFF - 1, attachment.PathIdsOf(0xFFFFFF - 1).First, attachment.ClosedSpline(true));
            yield return () => attachment.EnableMovement(0xFFFFFF - 1, attachment.BackAndForth);
            if (attachment.RunFromSpawn(0xFFFFFF - 1) is { } run)
                yield return () => run;
            if (attachment.EntryPathNeedsAddon)
                yield return () => creatureAddon.Update(attachment.EntryAddon(0xFFFFFF - 1, null, attachment.EntryPathIdsOf(0xFFFFFF - 1).First, attachment.ClosedSpline(true)));
        }
    }

    private class TestAddon : IBaseCreatureAddon
    {
        public uint PathId => 1;
        public uint SplinePathId => 1;
        public uint Mount => 1;
        public uint MountCreatureId => 1;
        public byte StandState => 1;
        public byte VisFlags => 1;
        public byte AnimTier => 1;
        public byte Sheath => 1;
        public byte PvP => 1;
        public uint Emote => 1;
        public uint VisibilityDistanceType => 1;
        public string? Auras => "1";
    }

    // ---- waypoint exporters -----------------------------------------------------------------------
    // Gated separately from Generate(): waypoint tables vary not only per core family but per
    // DATABASE within a family (current TC removed `waypoints`/`script_waypoint`, older TDB forks
    // still have them), so the runner checks the table exists before executing. A missing per-core
    // provider surfaces as TableNotSupportedException, the runner's existing skip path.

    /// <summary>A creature of no core. 100 ids of it still fit into the columns of sets.</summary>
    private const uint UnusedEntry = 83001;
    private const uint TestPathId = 0xFFFFF0;

    /// <summary>(gate table, query) pairs: the runner skips entries whose table is absent in the
    /// tested database. Entries per family: insert a far-key point, path-level rows, cleanup.</summary>
    public IEnumerable<(DatabaseTable? table, Func<IQuery> query)> GenerateGated()
    {
        var point = new TestWaypoint();

        // waypoint_data family (waypoint_data on Wrath/Azeroth/Cata, waypoint_path_node on master)
        yield return (waypointData.TableName, Gated(() => waypointData.TryInsert(point), "waypoint_data"));
        // master's per-path metadata row (gate on the node table: cmangos has its own unrelated
        // waypoint_path and must not run this - its provider is absent, so it skips either way)
        yield return (waypointData.TableName, Gated(() => waypointPathHeader.TryUpdate(new WaypointPathHeader
        {
            PathId = TestPathId, MoveType = 1, Flags = 0, Velocity = null, Comment = "wde test",
        }), "waypoint_path"));
        // cleanup: DeleteAll where it exists (master: drops the waypoint_path parent too), else Delete
        yield return (waypointData.TableName, Gated(() => waypointData.TryDeleteAll(point) ?? waypointData.TryDelete(point), "waypoint_data"));

        yield return (smartScriptWaypoint.TableName, Gated(() => smartScriptWaypoint.TryInsert(point), "waypoints"));
        yield return (smartScriptWaypoint.TableName, Gated(() => smartScriptWaypoint.TryDelete(point), "waypoints"));

        yield return (scriptWaypoint.TableName, Gated(() => scriptWaypoint.TryInsert(point), "script_waypoint"));
        yield return (scriptWaypoint.TableName, Gated(() => scriptWaypoint.TryDelete(point), "script_waypoint"));

        yield return (mangosWaypoint.TableName, Gated(() => mangosWaypoint.TryInsert(point), "waypoint_path"));
        yield return (mangosWaypoint.TableName, Gated(() => mangosWaypoint.TryDelete(point), "waypoint_path"));

        yield return (mangosPathName.TableName ?? DatabaseTable.WorldTable("waypoint_path_name"),
            Gated(() => mangosPathName.TryUpdate(new TestPathName(TestPathId, "wde test")), "waypoint_path_name"));
        yield return (mangosPathName.TableName ?? DatabaseTable.WorldTable("waypoint_path_name"),
            Gated(() => mangosPathName.TryUpdate(new TestPathName(TestPathId, "")), "waypoint_path_name"));

        yield return (mangosCreatureMovement.TableName, Gated(() => mangosCreatureMovement.TryInsert(point), "creature_movement"));
        yield return (mangosCreatureMovement.TableName, Gated(() => mangosCreatureMovement.TryDelete(point), "creature_movement"));

        yield return (mangosCreatureMovementTemplate.TableName, Gated(() => mangosCreatureMovementTemplate.TryInsert(point), "creature_movement_template"));
        yield return (mangosCreatureMovementTemplate.TableName, Gated(() => mangosCreatureMovementTemplate.TryDelete(point), "creature_movement_template"));

        var member = new TestFormationRow(TestPathId, TestPathId);
        yield return (creatureFormation.TableName, Gated(() => creatureFormation.TryDelete(member), "creature_formations"));
        yield return (creatureFormation.TableName, Gated(() => creatureFormation.TryBulkInsert([member]), "creature_formations"));
        yield return (creatureFormation.TableName, Gated(() => creatureFormation.TryDelete(member), "creature_formations"));

        var formation = new AbstractSpawnGroupFormation
        {
            Id = TestPathId, FormationType = FormationShape.Formation3, Spread = 2, MovementType = MovementType.LinearPath, Comment = "it's"
        };
        yield return (spawnGroupFormation.TableName, Gated(() => spawnGroupFormation.TryDelete(formation), "spawn_group_formation"));
        yield return (spawnGroupFormation.TableName, Gated(() => spawnGroupFormation.TryInsert(formation), "spawn_group_formation"));
        yield return (spawnGroupFormation.TableName, Gated(() => spawnGroupFormation.TryDelete(formation), "spawn_group_formation"));
    }

    // a provider missing on this core -> the runner's TableNotSupportedException skip path
    private static Func<IQuery> Gated(Func<IQuery?> factory, string fallbackTableName) =>
        () => factory() ?? throw new TableNotSupportedException(DatabaseTable.WorldTable(fallbackTableName));

    /// <summary>One far-key waypoint usable as every point contract at once.</summary>
    private class TestWaypoint : IWaypointData, ISmartScriptWaypoint, IScriptWaypoint, IMangosWaypoint,
        IMangosCreatureMovement, IMangosCreatureMovementTemplate
    {
        public uint PathId => TestPathId;
        public uint Guid => TestPathId;         // creature_movement's key
        public uint Entry => TestPathId;        // creature_movement_template's primary key
        public uint PointId => 1;
        public float X => 1;
        public float Y => 2;
        public float Z => 3;
        public uint Delay => 1000;
        public uint WaitTime => 1000;
        public int MoveType => 0;
        public int Action => 0;
        public byte ActionChance => 100;
        public uint ScriptId => 0;
        public bool? SmoothTransition => null;
        public string? Comment => "wde test";
        public float? Velocity => null;
        float? IWaypointData.Orientation => null;
        float? ISmartScriptWaypoint.Orientation => null;
        float IMangosWaypoint.Orientation => 0;
        float IMangosCreatureMovement.Orientation => 0;
        float IMangosCreatureMovementTemplate.Orientation => 0;
        public UniversalWaypoint ToUniversal() => new() { PathId = PathId, PointId = PointId, X = X, Y = Y, Z = Z };
    }

    private sealed record TestFormationRow(uint LeaderGuid, uint MemberGuid) : ICreatureFormation
    {
        public float Dist => 2.5f;
        public float Angle => 90;
        public uint GroupAi => 515;
        public int Point1 => 0;
        public int Point2 => 0;
    }

    private class TestPathName : IMangosWaypointsPathName
    {
        public TestPathName(uint pathId, string name)
        {
            PathId = pathId;
            Name = name;
        }

        public uint PathId { get; }
        public string Name { get; }
    }
}