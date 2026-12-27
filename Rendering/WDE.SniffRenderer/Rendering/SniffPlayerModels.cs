using TheEngine.Structures;
using WDE.MapRenderer.Managers;
using WDE.MapRenderer.Managers.Entities;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Turns the sniffed look of a player into a model of the loaded client data.</summary>
internal static class SniffPlayerModels
{
    public static CreatureInstance Create(IGameContext gameContext, string? name, uint displayId, PlayerAppearance? appearance, RenderLayer renderLayer, bool loadsFirst = false)
    {
        return new CreatureInstance(gameContext, name ?? "Player", displayId, renderLayer,
            Resolve(gameContext.MdxManager, displayId, appearance)) { LoadsFirst = loadsFirst };
    }

    /// <summary>The character to show, or null when the display id is to be shown as it is (a shapeshift
    /// form, a transformation, or nothing is known about the player).</summary>
    private static CharacterAppearance? Resolve(MdxManager models, uint displayId, PlayerAppearance? appearance)
    {
        if (appearance == null)
            return null;

        bool keepLook = true;
        if (!models.TryGetCharacterRace(displayId, out var race, out var sex))
        {
            if (models.HasCreatureDisplay(displayId))
                return null;

            // the client data doesn't know the display: a newer race or form. Show the character itself,
            // as its own race, the race it descends from or, when there is none, a human of the same sex.
            race = appearance.Race;
            sex = appearance.Sex;
            if (models.GetCharacterDisplayId(race, sex) == 0)
            {
                race = CharacterRaces.GetRelatedRace(race);
                if (race == 0 || models.GetCharacterDisplayId(race, sex) == 0)
                {
                    race = CharacterRaces.Human;
                    keepLook = false; // the numbers mean something else on another race
                }
            }
            if (models.GetCharacterDisplayId(race, sex) == 0)
                return null;
        }

        return new CharacterAppearance
        {
            Race = race,
            Sex = sex,
            Skin = keepLook ? appearance.Skin : (byte)0,
            Face = keepLook ? appearance.Face : (byte)0,
            HairStyle = keepLook ? appearance.HairStyle : (byte)1,
            HairColor = keepLook ? appearance.HairColor : (byte)0,
            FacialHair = keepLook ? appearance.FacialHair : (byte)0,
            CustomDisplay0 = keepLook ? appearance.CustomDisplay0 : (byte)0,
            CustomDisplay1 = keepLook ? appearance.CustomDisplay1 : (byte)0,
            CustomDisplay2 = keepLook ? appearance.CustomDisplay2 : (byte)0,
            // an item the client data doesn't have leaves its slot empty
            Helm = appearance.HideHelm ? 0 : models.GetItemDisplayId(appearance.GetItem(PlayerAppearance.SlotHead)),
            Shoulder = models.GetItemDisplayId(appearance.GetItem(PlayerAppearance.SlotShoulders)),
            Shirt = models.GetItemDisplayId(appearance.GetItem(PlayerAppearance.SlotShirt)),
            Chest = models.GetItemDisplayId(appearance.GetItem(PlayerAppearance.SlotChest)),
            Belt = models.GetItemDisplayId(appearance.GetItem(PlayerAppearance.SlotWaist)),
            Legs = models.GetItemDisplayId(appearance.GetItem(PlayerAppearance.SlotLegs)),
            Boots = models.GetItemDisplayId(appearance.GetItem(PlayerAppearance.SlotFeet)),
            Wrist = models.GetItemDisplayId(appearance.GetItem(PlayerAppearance.SlotWrists)),
            Gloves = models.GetItemDisplayId(appearance.GetItem(PlayerAppearance.SlotHands)),
            Tabard = models.GetItemDisplayId(appearance.GetItem(PlayerAppearance.SlotTabard)),
            Cape = appearance.HideCloak ? 0 : models.GetItemDisplayId(appearance.GetItem(PlayerAppearance.SlotBack)),
        };
    }
}
