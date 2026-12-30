using WDE.Common.Database;
using WDE.Common.DBC;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Processing.Processors;
using WowPacketParser.Proto;
using WowPacketParser.Proto.Processing;

namespace WDE.PacketViewer.ViewModels
{
    [AutoRegister]
    public class PacketViewModelFactory
    {
        private readonly ICachedDatabaseProvider databaseProvider;
        private readonly ISpellStore spellStore;
        private static EntryExtractorProcessor entryExtractorProcessor = new ();
        private static GuidExtractorProcessor guidExtractorProcessor = new ();

        private readonly PacketObjectNames names;
        private UniversalGuid? playerGuid;

        public PacketViewModelFactory(ICachedDatabaseProvider databaseProvider, 
            ISpellStore spellStore)
        {
            this.databaseProvider = databaseProvider;
            names = new PacketObjectNames(databaseProvider);
            this.spellStore = spellStore;
        }
        
        public unsafe PacketViewModel? Process(PacketHolder* packetPtr, int originalId)
        {
            ref PacketHolder packet = ref *packetPtr;
            if (packet.KindCase == PacketHolder.KindOneofCase.PlayerLogin)
                playerGuid = packet.PlayerLogin.PlayerGuid;
            else if (playerGuid == null && packet.KindCase == PacketHolder.KindOneofCase.ClientMove)
                playerGuid = packet.ClientMove.Mover;
            
            names.Learn(in packet);

            var guid = guidExtractorProcessor.Process(in packet);
            var entry = entryExtractorProcessor.Process(in packet);

            string? name = null, spellName = null;
            if (packet.KindCase == PacketHolder.KindOneofCase.QuestGiverAcceptQuest)
            {
                entry = packet.QuestGiverAcceptQuest.QuestId;
                name = names.NameOfQuest(entry);
            }
            else if (packet.KindCase == PacketHolder.KindOneofCase.QuestGiverRequestItems)
            {
                entry = packet.QuestGiverRequestItems.QuestId;
                name = names.NameOfQuest(entry);
            }
            else if (packet.KindCase == PacketHolder.KindOneofCase.QuestGiverQuestComplete)
            {
                entry = packet.QuestGiverQuestComplete.QuestId;
                name = names.NameOfQuest(entry);
            }
            else if (packet.KindCase == PacketHolder.KindOneofCase.QuestGiverCompleteQuestRequest)
            {
                entry = packet.QuestGiverCompleteQuestRequest.QuestId;
                name = names.NameOfQuest(entry);
            }

            if (guid != null && playerGuid != null && guid.Equals(playerGuid))
                name = "You";

            if (packet.KindCase == PacketHolder.KindOneofCase.SpellGo
                || packet.KindCase == PacketHolder.KindOneofCase.SpellStart)
            {
                if (packet.KindCase == PacketHolder.KindOneofCase.SpellGo && packet.SpellGo.Data == null || packet.KindCase == PacketHolder.KindOneofCase.SpellStart && packet.SpellStart.Data == null)
                    return null;
                var spellId = packet.KindCase == PacketHolder.KindOneofCase.SpellGo ? packet.SpellGo.Data->Spell : packet.SpellStart.Data->Spell;
                spellName = spellStore.HasSpell(spellId) ? spellStore.GetName(spellId) : null;
            }

            return new PacketViewModel(packetPtr, originalId, entry, guid, names, name, spellName);
        }
    }
}
