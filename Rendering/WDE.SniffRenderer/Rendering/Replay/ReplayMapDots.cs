using Hexa.NET.ImGui;
using TheMaths;
using WDE.MapRenderer.Modules;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>The objects of the sniff on the world map: what the player sees at the time of the replay, and faintly
/// everything else that the sniff has, where it was seen for the first time.</summary>
public sealed class ReplayMapDots : IWorldMapLayer
{
    // from afar they would be one blot; the faint ones are many more
    private const float MinTileSizeForSeen = 48;
    private const float MinTileSizeForAll = 128;
    private const float SmallestDot = 2, BiggestDot = 4.5f;
    private const float BiggestDotTileSize = 1024;
    private const float FaintAlpha = 0.35f;
    // with few corners: there can be tens of thousands of them
    private const int FaintDotCorners = 6, DotCorners = 12;
    private const float HoverDistance = 6;

    private const uint CreatureColor = 0x0040E0FF;
    private const uint GameObjectColor = 0x00FFC040;
    private const uint PlayerColor = 0x0080FF60;
    private const uint SniffingPlayerColor = 0x00FFFFFF;
    private const uint OutlineColor = 0xC0000000;
    private const uint Opaque = 0xFF000000;

    private struct FirstSeen
    {
        public Vector2 Place;
        /// <summary>null = the sniff doesn't say</summary>
        public int? Map;
        public bool IsKnown;
        public uint Color;
    }

    private readonly ReplayScene scene;
    private readonly ReplayNames names;
    private readonly ReplayCamera camera;
    private readonly ReplaySelection selection;
    private FirstSeen[]? firstSeen;

    private int describedObject = -1;
    private bool describedAsSeen;
    private uint describedEntry;
    private string description = "";

    // under the mouse, -1 = nothing
    private int hoveredObject = -1;
    private bool hoveredObjectIsSeen;

    public ReplayMapDots(ReplayScene scene, ReplayNames names, ReplayCamera camera, ReplaySelection selection)
    {
        this.camera = camera;
        this.selection = selection;
        this.scene = scene;
        this.names = names;
    }

    /// <summary>Selects the object and goes to it. One which is not there now: to the time when it was seen first.</summary>
    public bool Click()
    {
        int index = hoveredObject;
        if (index < 0 || index >= scene.Count)
            return false;
        var obj = scene.GetObject(index);
        if (!hoveredObjectIsSeen && obj.Exists.FirstTimestamp is { } first)
            scene.Clock.Seek(first);
        // it would take the camera back at once
        if (index != scene.IndexOf(scene.Replay.PlayerGuid))
            camera.FollowsPlayer = false;
        selection.Select(index);
        camera.GoTo(scene.GetPlaceAt(obj, scene.Clock.Time));
        return true;
    }

    public void Draw(in WorldMapCanvas canvas)
    {
        hoveredObject = -1;
        if (canvas.TileSize < MinTileSizeForSeen)
            return;

        var objects = firstSeen ??= FindFirstSeen();
        long time = scene.Clock.Time;
        bool isOnMap = scene.IsOnMap;
        float growth = MathF.Log2(canvas.TileSize / MinTileSizeForSeen) / MathF.Log2(BiggestDotTileSize / MinTileSizeForSeen);
        float radius = SmallestDot + (BiggestDot - SmallestDot) * Math.Clamp(growth, 0, 1);
        int hovered = -1;
        bool hoveredIsSeen = false;
        float hoverDistance = HoverDistance * HoverDistance;

        if (canvas.TileSize >= MinTileSizeForAll)
        {
            uint alpha = (uint)(FaintAlpha * 255) << 24;
            int map = scene.ViewMapId;
            for (int i = 0; i < objects.Length; ++i)
            {
                ref readonly var obj = ref objects[i];
                if (!obj.IsKnown || obj.Map is { } itsMap && itsMap != map || isOnMap && scene.IsThereAt(i, time))
                    continue;
                var at = canvas.ToScreen(obj.Place);
                if (!canvas.IsVisible(at, radius))
                    continue;
                canvas.DrawList.AddCircleFilled(at, radius, obj.Color | alpha, FaintDotCorners);
                Hover(i, false, at, in canvas);
            }
        }

        // over the faint ones
        int player = scene.IndexOf(scene.Replay.PlayerGuid);
        if (isOnMap)
        {
            for (int i = 0; i < objects.Length; ++i)
                if (i != player && scene.IsThereAt(i, time))
                    DrawSeen(i, objects[i].Color, radius, in canvas);
            if (player >= 0 && scene.IsThereAt(player, time))
                DrawSeen(player, SniffingPlayerColor, radius + 1, in canvas);
        }

        (hoveredObject, hoveredObjectIsSeen) = (hovered, hoveredIsSeen);
        if (hovered >= 0)
            ImGui.SetTooltip(Describe(hovered, hoveredIsSeen));

        void DrawSeen(int index, uint color, float size, in WorldMapCanvas canvas)
        {
            var obj = scene.GetObject(index);
            if (color == 0 || !scene.IsPlaced(obj, time))
                return;
            var at = canvas.ToScreen(scene.GetPlaceAt(obj, time).XYZ().XY());
            if (!canvas.IsVisible(at, size))
                return;
            canvas.DrawList.AddCircleFilled(at, size + 1, OutlineColor, DotCorners);
            canvas.DrawList.AddCircleFilled(at, size, color | Opaque, DotCorners);
            Hover(index, true, at, in canvas);
        }

        void Hover(int index, bool isSeen, Vector2 at, in WorldMapCanvas canvas)
        {
            if (canvas.Mouse is not { } mouse)
                return;
            float distance = Vector2.DistanceSquared(at, mouse);
            // what is seen goes before what is not
            if (distance > hoverDistance && !(isSeen && !hoveredIsSeen && distance <= HoverDistance * HoverDistance))
                return;
            (hovered, hoveredIsSeen, hoverDistance) = (index, isSeen, distance);
        }
    }

    private string Describe(int index, bool isSeen)
    {
        var guid = scene.GetGuid(index);
        uint entry = scene.Replay.GetEntry(guid, scene.Clock.Time);
        if (index == describedObject && isSeen == describedAsSeen && entry == describedEntry)
            return description;
        (describedObject, describedAsSeen, describedEntry) = (index, isSeen, entry);
        description = names.WithEntry(guid, scene.Clock.Time);
        if (!isSeen && scene.GetObject(index).Exists.FirstTimestamp is { } first)
            description += $"\nFirst seen at {TimeSpan.FromMilliseconds(first):h\\:mm\\:ss}, click to go there";
        return description;
    }

    private FirstSeen[] FindFirstSeen()
    {
        var replay = scene.Replay;
        var result = new FirstSeen[scene.Count];
        for (int i = 0; i < result.Length; ++i)
        {
            uint color = scene.GetGuid(i).Type switch
            {
                UniversalHighGuid.Creature or UniversalHighGuid.Vehicle or UniversalHighGuid.Pet => CreatureColor,
                UniversalHighGuid.GameObject or UniversalHighGuid.Transport => GameObjectColor,
                UniversalHighGuid.Player => PlayerColor,
                _ => 0 // items, corpses and the like
            };
            result[i].Color = color;
            var obj = scene.GetObject(i);
            if (color == 0 || obj.Exists.FirstTimestamp is not { } time || !scene.IsPlaced(obj, time))
                continue;
            result[i].Place = scene.GetPlaceAt(obj, time).XYZ().XY();
            result[i].Map = replay.HasMapInfo ? replay.MapId.GetValueAt(time) : null;
            result[i].IsKnown = true;
        }
        return result;
    }
}
