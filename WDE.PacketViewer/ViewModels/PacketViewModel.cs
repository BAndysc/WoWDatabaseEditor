using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.ViewModels
{
    public unsafe class PacketViewModel //: INotifyPropertyChanged
    {
        private int diff;
        public int OriginalId { get; }
        public int Id => Packet.BaseData.Number;
        private string? cachedOpcode;
        public string Opcode => cachedOpcode ??= Packet.BaseData.Opcode.ToString() ?? "";
        private PacketHolder* packet;
        public ref PacketHolder Packet => ref *packet;
        public DateTime Time => Packet.BaseData.Time.ToDateTime();

        public int Diff
        {
            get => diff;
            set
            {
                diff = value;
                OnPropertyChanged();
            }
        }

        public uint Entry { get; }
        public UniversalGuid? MainActor { get; }
        /// <summary>Of whom the packet is, and of the spell. Looked up when it is shown: many are named only later in the sniff.</summary>
        public string? ObjectName
        {
            get
            {
                var name = objectName ?? (MainActor is { } actor ? names.NameOf(actor, Entry) : null);
                return spellName == null ? name : name == null ? spellName : name + " / " + spellName;
            }
        }
        private readonly PacketObjectNames names;
        private readonly string? objectName;
        private readonly string? spellName;
        public PacketHolder* PacketPtr => packet;

        public PacketViewModel(PacketHolder* packet, int originalId, uint entry, UniversalGuid? mainActor, PacketObjectNames names, string? objectName, string? spellName)
        {
            this.names = names;
            this.objectName = objectName;
            this.spellName = spellName;
            OriginalId = originalId;
            this.packet = packet;
            Entry = entry;
            MainActor = mainActor;
        }

//        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
  //          PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}