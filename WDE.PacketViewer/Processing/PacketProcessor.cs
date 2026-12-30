using System;

namespace WowPacketParser.Proto.Processing
{
    public abstract class PacketProcessor<T> : IPacketProcessor<T>
    {
        protected ulong GameBuild { get; private set; }
        
        public virtual void Initialize(ulong gameBuild)
        {
            GameBuild = gameBuild;
        }

        public unsafe TPtr? Unpack<TPtr>(TPtr* ptr) where TPtr : unmanaged => ptr == null ? null : *ptr;

        public unsafe delegate TVal UnpackDelegate<TPtr, TVal>(TPtr* ptr) where TPtr : unmanaged;

        public unsafe TVal? Unpack<TPtr, TVal>(TPtr* ptr, UnpackDelegate<TPtr, TVal> extract) where TPtr : unmanaged where TVal : unmanaged => ptr == null ? null : extract(ptr);

        public virtual T? Process(ref readonly PacketHolder packet)
        {
            switch (packet.KindCase)
            {
                case PacketHolder.KindOneofCase.None:
                    return default;
                case PacketHolder.KindOneofCase.Chat:
                    return Process(in packet.BaseData, in packet.Chat);
                case PacketHolder.KindOneofCase.QueryCreatureResponse:
                    return Process(in packet.BaseData, in packet.QueryCreatureResponse);
                case PacketHolder.KindOneofCase.Emote:
                    return Process(in packet.BaseData, in packet.Emote);
                case PacketHolder.KindOneofCase.PlaySound:
                    return Process(in packet.BaseData, in packet.PlaySound);
                case PacketHolder.KindOneofCase.PlayMusic:
                    return Process(in packet.BaseData, in packet.PlayMusic);
                case PacketHolder.KindOneofCase.PlayObjectSound:
                    return Process(in packet.BaseData, in packet.PlayObjectSound);
                case PacketHolder.KindOneofCase.GossipHello:
                    return Process(in packet.BaseData, in packet.GossipHello);
                case PacketHolder.KindOneofCase.GossipMessage:
                    return Process(in packet.BaseData, in packet.GossipMessage);
                case PacketHolder.KindOneofCase.GossipSelect:
                    return Process(in packet.BaseData, in packet.GossipSelect);
                case PacketHolder.KindOneofCase.GossipClose:
                    return Process(in packet.BaseData, in packet.GossipClose);
                case PacketHolder.KindOneofCase.SpellStart:
                    return Process(in packet.BaseData, in packet.SpellStart);
                case PacketHolder.KindOneofCase.SpellGo:
                    return Process(in packet.BaseData, in packet.SpellGo);
                case PacketHolder.KindOneofCase.AuraUpdate:
                    return Process(in packet.BaseData, in packet.AuraUpdate);
                case PacketHolder.KindOneofCase.MonsterMove:
                    return Process(in packet.BaseData, in packet.MonsterMove);
                case PacketHolder.KindOneofCase.PhaseShift:
                    return Process(in packet.BaseData, in packet.PhaseShift);
                case PacketHolder.KindOneofCase.SpellClick:
                    return Process(in packet.BaseData, in packet.SpellClick);
                case PacketHolder.KindOneofCase.PlayerLogin:
                    return Process(in packet.BaseData, in packet.PlayerLogin);
                case PacketHolder.KindOneofCase.OneShotAnimKit:
                    return Process(in packet.BaseData, in packet.OneShotAnimKit);
                case PacketHolder.KindOneofCase.SetAnimKit:
                    return Process(in packet.BaseData, in packet.SetAnimKit);
                case PacketHolder.KindOneofCase.PlaySpellVisualKit:
                    return Process(in packet.BaseData, in packet.PlaySpellVisualKit);
                case PacketHolder.KindOneofCase.QuestGiverAcceptQuest:
                    return Process(in packet.BaseData, in packet.QuestGiverAcceptQuest);
                case PacketHolder.KindOneofCase.QuestGiverCompleteQuestRequest:
                    return Process(in packet.BaseData, in packet.QuestGiverCompleteQuestRequest);
                case PacketHolder.KindOneofCase.QuestGiverQuestComplete:
                    return Process(in packet.BaseData, in packet.QuestGiverQuestComplete);
                case PacketHolder.KindOneofCase.QuestGiverRequestItems:
                    return Process(in packet.BaseData, in packet.QuestGiverRequestItems);
                case PacketHolder.KindOneofCase.NpcText:
                    return Process(in packet.BaseData, in packet.NpcText);
                case PacketHolder.KindOneofCase.NpcTextOld:
                    return Process(in packet.BaseData, in packet.NpcTextOld);
                case PacketHolder.KindOneofCase.DbReply:
                    return Process(in packet.BaseData, in packet.DbReply);
                case PacketHolder.KindOneofCase.UpdateObject:
                    return Process(in packet.BaseData, in packet.UpdateObject);
                case PacketHolder.KindOneofCase.QueryGameObjectResponse:
                    return Process(in packet.BaseData, in packet.QueryGameObjectResponse);
                case PacketHolder.KindOneofCase.ClientAreaTrigger:
                    return Process(in packet.BaseData, in packet.ClientAreaTrigger);
                case PacketHolder.KindOneofCase.QueryPlayerNameResponse:
                    return Process(in packet.BaseData, in packet.QueryPlayerNameResponse);
                case PacketHolder.KindOneofCase.QuestComplete:
                    return Process(in packet.BaseData, in packet.QuestComplete);
                case PacketHolder.KindOneofCase.QuestFailed:
                    return Process(in packet.BaseData, in packet.QuestFailed);
                case PacketHolder.KindOneofCase.QuestAddKillCredit:
                    return Process(in packet.BaseData, in packet.QuestAddKillCredit);
                case PacketHolder.KindOneofCase.ClientUseItem:
                    return Process(in packet.BaseData, in packet.ClientUseItem);
                case PacketHolder.KindOneofCase.ClientQuestGiverChooseReward:
                    return Process(in packet.BaseData, in packet.ClientQuestGiverChooseReward);
                case PacketHolder.KindOneofCase.ClientMove:
                    return Process(in packet.BaseData, in packet.ClientMove);
                case PacketHolder.KindOneofCase.ClientUseGameObject:
                    return Process(in packet.BaseData, in packet.ClientUseGameObject);
                case PacketHolder.KindOneofCase.GossipPoi:
                    return Process(in packet.BaseData, in packet.GossipPoi);
                case PacketHolder.KindOneofCase.GameObjectCustomAnim:
                    return Process(in packet.BaseData, in packet.GameObjectCustomAnim);
                case PacketHolder.KindOneofCase.SpellCastFailed:
                    return Process(in packet.BaseData, in packet.SpellCastFailed);
                case PacketHolder.KindOneofCase.SpellFailure:
                    return Process(in packet.BaseData, in packet.SpellFailure);
                case PacketHolder.KindOneofCase.LoginSetTimeSpeed:
                    return Process(in packet.BaseData, in packet.LoginSetTimeSpeed);
                case PacketHolder.KindOneofCase.AuraUpdateAll:
                    return Process(in packet.BaseData, in packet.AuraUpdateAll);
                case PacketHolder.KindOneofCase.AiReaction:
                    return Process(in packet.BaseData, in packet.AiReaction);
                case PacketHolder.KindOneofCase.InitWorldStates:
                    return Process(in packet.BaseData, in packet.InitWorldStates);
                case PacketHolder.KindOneofCase.UpdateWorldState:
                    return Process(in packet.BaseData, in packet.UpdateWorldState);
                case PacketHolder.KindOneofCase.Dismount:
                    return Process(in packet.BaseData, in packet.Dismount);
                case PacketHolder.KindOneofCase.AttackerStateUpdate:
                    return Process(in packet.BaseData, in packet.AttackerStateUpdate);
                case PacketHolder.KindOneofCase.QueryQuestResponse:
                    return Process(in packet.BaseData, in packet.QueryQuestResponse);
                case PacketHolder.KindOneofCase.UnitMove:
                    return Process(in packet.BaseData, in packet.UnitMove);
                case PacketHolder.KindOneofCase.QuestGiverStatus:
                    return Process(in packet.BaseData, in packet.QuestGiverStatus);
                case PacketHolder.KindOneofCase.GameObjectDespawn:
                    return Process(in packet.BaseData, in packet.GameObjectDespawn);
                case PacketHolder.KindOneofCase.GameObjectAnimKit:
                    return Process(in packet.BaseData, in packet.GameObjectAnimKit);
                case PacketHolder.KindOneofCase.PlaySpellVisual:
                    return Process(in packet.BaseData, in packet.PlaySpellVisual);
                case PacketHolder.KindOneofCase.Scene:
                    return Process(in packet.BaseData, in packet.Scene);
                case PacketHolder.KindOneofCase.TriggerMovie:
                    return Process(in packet.BaseData, in packet.TriggerMovie);
                case PacketHolder.KindOneofCase.VendorInventory:
                    return Process(in packet.BaseData, in packet.VendorInventory);
                case PacketHolder.KindOneofCase.QuestGiverOfferReward:
                    return Process(in packet.BaseData, in packet.QuestGiverOfferReward);
                case PacketHolder.KindOneofCase.QuestGiverQuestDetails:
                    return Process(in packet.BaseData, in packet.QuestGiverQuestDetails);
                case PacketHolder.KindOneofCase.LootResponse:
                    return Process(in packet.BaseData, in packet.LootResponse);
                case PacketHolder.KindOneofCase.WorldServerInfo:
                    return Process(in packet.BaseData, in packet.WorldServerInfo);
                case PacketHolder.KindOneofCase.PetSpells:
                    return Process(in packet.BaseData, in packet.PetSpells);
                case PacketHolder.KindOneofCase.SpellCooldown:
                    return Process(in packet.BaseData, in packet.SpellCooldown);
                case PacketHolder.KindOneofCase.ItemPushResult:
                    return Process(in packet.BaseData, in packet.ItemPushResult);
                case PacketHolder.KindOneofCase.ClientSetSelection:
                    return Process(in packet.BaseData, in packet.ClientSetSelection);
                case PacketHolder.KindOneofCase.ExperienceGain:
                    return Process(in packet.BaseData, in packet.ExperienceGain);
                case PacketHolder.KindOneofCase.LevelUp:
                    return Process(in packet.BaseData, in packet.LevelUp);
                case PacketHolder.KindOneofCase.ClientTextEmote:
                    return Process(in packet.BaseData, in packet.ClientTextEmote);
                case PacketHolder.KindOneofCase.Exploration:
                    return Process(in packet.BaseData, in packet.Exploration);
                case PacketHolder.KindOneofCase.QuestEnders:
                    return Process(in packet.BaseData, in packet.QuestEnders);
                case PacketHolder.KindOneofCase.LearnedSpells:
                    return Process(in packet.BaseData, in packet.LearnedSpells);
                case PacketHolder.KindOneofCase.HealthUpdate:
                    return Process(in packet.BaseData, in packet.HealthUpdate);
                case PacketHolder.KindOneofCase.PowerUpdate:
                    return Process(in packet.BaseData, in packet.PowerUpdate);
                case PacketHolder.KindOneofCase.Teleport:
                    return Process(in packet.BaseData, in packet.Teleport);
                case PacketHolder.KindOneofCase.Weather:
                    return Process(in packet.BaseData, in packet.Weather);
                case PacketHolder.KindOneofCase.SpellCombatLog:
                    return Process(in packet.BaseData, in packet.SpellCombatLog);
                case PacketHolder.KindOneofCase.QueryCreatureResponses:
                    return Process(in packet.BaseData, in packet.QueryCreatureResponses);
                default:
                    throw new ArgumentOutOfRangeException();
            }
        }

        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketQueryGameObjectResponse packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketClientAreaTrigger packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketPhaseShift packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketAuraUpdate packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketSpellGo packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketSpellStart packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketGossipClose packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketGossipSelect packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketGossipMessage packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketGossipHello packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketPlayObjectSound packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketPlayMusic packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketPlaySound packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketEmote packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketChat packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketQueryCreatureResponse packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketQueryCreatureResponses packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketMonsterMove packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketSpellClick packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketPlayerLogin packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketOneShotAnimKit packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketSetAnimKit packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketPlaySpellVisualKit packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverAcceptQuest packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverCompleteQuestRequest packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverQuestComplete packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverRequestItems packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketNpcText packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketNpcTextOld packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketDbReply packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketUpdateObject packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketQueryPlayerNameResponseWrapper packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketQuestComplete packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketQuestFailed packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketQuestAddKillCredit packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketClientUseItem packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketClientQuestGiverChooseReward packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketClientMove packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketClientUseGameObject packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketGossipPoi packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketGameObjectCustomAnim packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketSpellCastFailed packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketSpellFailure packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketLoginSetTimeSpeed packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketAuraUpdateAll packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketAIReaction packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketInitWorldStates packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketUpdateWorldState packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketDismount packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketAttackerStateUpdate packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketQueryQuestResponse packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketUnitMove packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketSpellCombatLog packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketWeather packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverStatus packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketGameObjectDespawn packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketGameObjectAnimKit packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketPlaySpellVisual packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketScene packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketTriggerMovie packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketVendorInventory packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverOfferReward packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverQuestDetails packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketLootResponse packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketWorldServerInfo packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketPetSpells packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketSpellCooldown packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketItemPushResult packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketClientSetSelection packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketExperienceGain packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketLevelUp packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketClientTextEmote packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketExploration packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketLearnedSpells packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketQuestEnders packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketHealthUpdate packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketPowerUpdate packet) => default;
        protected virtual T? Process(ref readonly PacketBase basePacket, ref readonly PacketTeleport packet) => default;
    }
}
