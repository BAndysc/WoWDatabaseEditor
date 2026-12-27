using System.Runtime.CompilerServices;
using Hexa.NET.ImGui;
using TheEngine.ECS;
using TheEngine.Utils;
using WDE.Common.Utils;
using WDE.MpqReader.DBC;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers.Entities;

/// <summary>The weapons of a unit, in its hands or put away.</summary>
public struct HeldItems : IComponentData
{
    public struct Slot
    {
        public uint DisplayId;
        public uint InventoryType;
        public uint SheatheType;
        public WeaponGrip Grip;
        /// <summary>empty while the model is being loaded</summary>
        public Entity Entity;
    }

    [InlineArray(HeldItemPlacement.SlotCount)]
    public struct SlotArray
    {
        private Slot first;
    }

    public SlotArray Slots;
    public SheathState Sheath;

    /// <summary>Combat stance which goes with what is in the hands.</summary>
    public readonly M2AnimationType ReadyAnimation => Sheath switch
    {
        SheathState.Melee when Slots[HeldItemPlacement.MainHand].Entity != Entity.Empty =>
            HeldItemPlacement.GetReadyAnimation(Slots[HeldItemPlacement.MainHand].InventoryType, Slots[HeldItemPlacement.MainHand].Grip),
        SheathState.Ranged when Slots[HeldItemPlacement.Ranged].Entity != Entity.Empty =>
            HeldItemPlacement.GetReadyAnimation(Slots[HeldItemPlacement.Ranged].InventoryType, WeaponGrip.OneHand),
        _ => M2AnimationType.ReadyUnarmed
    };

    /// <summary>Swing of the weapon in the given hand, or of the fist.</summary>
    public readonly M2AnimationType GetAttackAnimation(bool offHand)
    {
        ref readonly var held = ref Slots[offHand ? HeldItemPlacement.OffHand : HeldItemPlacement.MainHand];
        if (Sheath != SheathState.Melee || held.Entity == Entity.Empty)
            return offHand ? M2AnimationType.AttackUnarmedOff : M2AnimationType.AttackUnarmed;
        return HeldItemPlacement.GetAttackAnimation(held.Grip, offHand);
    }

    public readonly M2AnimationType ParryAnimation =>
        Sheath == SheathState.Melee && Slots[HeldItemPlacement.MainHand].Entity != Entity.Empty
            ? HeldItemPlacement.GetParryAnimation(Slots[HeldItemPlacement.MainHand].Grip)
            : M2AnimationType.ParryUnarmed;

    public readonly bool HasShield => Sheath == SheathState.Melee && Slots[HeldItemPlacement.OffHand].Entity != Entity.Empty &&
                                      Slots[HeldItemPlacement.OffHand].InventoryType == HeldItemPlacement.InventoryTypeShield;
}

public sealed class HeldItemSystem
{
    private readonly IGameContext gameContext;
    private readonly IEntityManager entityManager;

    public HeldItemSystem(IGameContext gameContext, IEntityManager entityManager, EntityInspector entityInspector)
    {
        this.gameContext = gameContext;
        this.entityManager = entityManager;
        entityInspector.RegisterInspectorDrawer(new HeldItemsInspector(this));
    }

    /// <summary>Puts an item in a weapon slot, 0 empties it.</summary>
    /// <param name="slot">0 - main hand, 1 - off hand, 2 - ranged</param>
    /// <param name="unit">who holds it</param>
    /// <param name="itemId">the item, 0 = nothing</param>
    /// <param name="cancellationToken">gives up the model which is being loaded</param>
    public ValueTask SetItem(Entity unit, int slot, uint itemId, CancellationToken cancellationToken)
    {
        uint displayId = 0, inventoryType = 0, sheatheType = 0;
        var grip = WeaponGrip.OneHand;
        unsafe
        {
            if (itemId != 0 && gameContext.DbcManager.ItemStore.TryGetValue(itemId, out var item))
            {
                displayId = item->DisplayId;
                inventoryType = item->InventoryType;
                sheatheType = item->SheatheType;
                grip = HeldItemPlacement.GetGrip(item->ClassId, item->SubclassId, item->InventoryType);
            }
        }
        return SetItem(unit, slot, displayId, inventoryType, sheatheType, grip, cancellationToken);
    }

    private async ValueTask SetItem(Entity unit, int slot, uint displayId, uint inventoryType, uint sheatheType, WeaponGrip grip, CancellationToken cancellationToken)
    {
        if (!entityManager.Exist(unit) || (uint)slot >= HeldItemPlacement.SlotCount)
            return;
        var previous = GetSlot(unit, slot);
        if (previous.DisplayId == displayId && previous.InventoryType == inventoryType && previous.SheatheType == sheatheType && previous.Grip == grip)
            return;
        entityManager.DestroyEntity(previous.Entity);
        GetSlot(unit, slot) = new HeldItems.Slot { DisplayId = displayId, InventoryType = inventoryType, SheatheType = sheatheType, Grip = grip };
        if (displayId != 0)
        {
            var model = await gameContext.MdxManager.LoadItemMesh(displayId, false, 0, 0);

            if (!entityManager.Exist(unit) || GetSlot(unit, slot).DisplayId != displayId || GetSlot(unit, slot).Entity != Entity.Empty)
                return; // the slot got something else in the meantime
            if (cancellationToken.IsCancellationRequested)
            {
                GetSlot(unit, slot) = default; // not shown: the same item can be given again
                return;
            }

            if (model != null)
            {
                var (entity, _) = gameContext.ModelEntities.CreateAttached(unit, "Held item", model,
                    entityManager.GetManagedComponent<M2AnimationComponentData>(unit),
                    HeldItemPlacement.GetHand(slot, inventoryType));
                GetSlot(unit, slot).Entity = entity;
            }
        }
        Place(unit);
    }

    // valid only until an entity is created, destroyed or gets a component
    private ref HeldItems.Slot GetSlot(Entity unit, int slot) => ref entityManager.GetComponent<HeldItems>(unit).Slots[slot];

    /// <summary>Takes weapons out or puts them away.</summary>
    /// <param name="animate">false = it is just so, e.g. after a jump in time</param>
    /// <param name="unit">whose weapons</param>
    /// <param name="state">what is drawn: nothing, the melee weapons or the ranged one</param>
    public void SetSheathState(Entity unit, SheathState state, bool animate)
    {
        ref var items = ref entityManager.GetComponent<HeldItems>(unit);
        if (items.Sheath == state)
            return;
        var previous = items.Sheath;
        items.Sheath = state;
        Place(unit);

        if (!animate)
            return;
        // the main weapon says how it is done
        for (int slot = 0; slot < HeldItemPlacement.SlotCount; ++slot)
        {
            var held = GetSlot(unit, slot);
            if (held.Entity == Entity.Empty || HeldItemPlacement.IsInHand(slot, previous) == HeldItemPlacement.IsInHand(slot, state))
                continue;
            gameContext.AnimationSystem.PlayOnce(entityManager.GetManagedComponent<M2AnimationComponentData>(unit),
                HeldItemPlacement.GetSheathAnimation(held.SheatheType));
            break;
        }
    }

    private void Place(Entity unit)
    {
        var items = entityManager.GetComponent<HeldItems>(unit);
        var owner = entityManager.GetManagedComponent<M2AnimationComponentData>(unit);
        var hands = M2Hands.None;
        for (int slot = 0; slot < HeldItemPlacement.SlotCount; ++slot)
        {
            ref readonly var held = ref items.Slots[slot];
            if (held.Entity == Entity.Empty)
                continue;
            var place = HeldItemPlacement.Get(slot, items.Sheath, held.InventoryType, held.SheatheType);
            // most creatures have no place for a weapon on their back
            bool isPlaced = place.HasValue && HasAttachment(owner.Model, place.Value);
            if (isPlaced)
            {
                entityManager.GetManagedComponent<M2AnimationComponentData>(held.Entity).AttachmentType = place;
                hands |= HeldItemPlacement.GetClosedHand(place!.Value);
            }
            gameContext.ModelEntities.SetPartHidden(held.Entity, !isPlaced);
        }
        owner.ClosedHands = hands;
    }

    private static bool HasAttachment(M2 model, M2AttachmentType type)
    {
        var attachments = model.attachments;
        for (int i = 0; i < attachments.Length; ++i)
        {
            if (attachments[i].id == type)
                return true;
        }
        return false;
    }
}

public sealed class HeldItemsInspector : IRefInspectorDrawer<HeldItems>
{
    private static readonly string[] slotNames = { "Main hand", "Off hand", "Ranged" };
    private static readonly string[] sheathNames = Enum.GetNames<SheathState>();
    private readonly HeldItemSystem system;
    private readonly int[] itemIds = new int[HeldItemPlacement.SlotCount];

    public HeldItemsInspector(HeldItemSystem system)
    {
        this.system = system;
    }

    public void Draw(Entity entity, ref HeldItems component)
    {
        var items = component; // the component can move when an item is set
        int sheath = (int)items.Sheath;
        if (ImGui.Combo("Weapons", ref sheath, sheathNames, sheathNames.Length))
            system.SetSheathState(entity, (SheathState)sheath, true);

        for (int slot = 0; slot < HeldItemPlacement.SlotCount; ++slot)
        {
            ref readonly var held = ref items.Slots[slot];
            ImGui.PushID(slot);
            ImGui.TextUnformatted(held.DisplayId == 0 ? $"{slotNames[slot]}: empty" : $"{slotNames[slot]}: item display {held.DisplayId}");
            ImGui.InputInt("Item id"u8, ref itemIds[slot]);
            ImGui.SameLine();
            if (ImGui.Button("Set"u8))
                system.SetItem(entity, slot, (uint)Math.Max(0, itemIds[slot]), CancellationToken.None).AsTask().ListenErrors();
            ImGui.PopID();
        }
    }
}
