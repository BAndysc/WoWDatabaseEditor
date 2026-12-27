using System;
using TheEngine.ECS;
using TheMaths;

namespace TheEngine.Interfaces
{
        
    public interface IDrawingCommand
    {
        Vector2 Measure();
        Vector2 Draw(float x, float y, float width, float height);
    }
    
    public interface IUIManager
    {
        /// <summary>A text which is drawn as long as its entity exists</summary>
        Entity CreateWorldText(string text, in WorldTextStyle style);
        /// <summary>A text for this frame</summary>
        void DrawWorldText(ReadOnlySpan<char> text, Vector3 position, in WorldTextStyle style);
        /// <summary>Where a text of the world is in the view (0 - 1 of it, y goes down), to tell if the pointer is on it.
        /// False when its place is behind the camera.</summary>
        bool TryGetWorldTextRect(ReadOnlySpan<char> text, Vector3 position, in WorldTextStyle style, out Vector2 min, out Vector2 max);
        /// <summary>A bar for this frame, its middle above the position; fill: 0-1, how much of it is filled</summary>
        void DrawWorldBar(Vector3 position, float fill, in WorldBarStyle style);
        /// <summary>Limits of sizes of labels on the screen, for labelScale in shaders</summary>
        int LabelSizeRange { get; }
        void DrawText(string font, ReadOnlySpan<char> text, float fontSize, float x, float y, float? maxWidth, Vector4 color);
        void DrawBox(float x, float y, float w, float h, Vector4 color);
        Vector2 MeasureText(string font, ReadOnlySpan<char> text, float fontSize);

        IImGui BeginImmediateDrawAbs(float x, float y);
        IImGui BeginImmediateDrawRel(float x, float y, float pivotX, float pivotY);

        event Action OnMenuBarDraw;
    }

    public interface IImGui : System.IDisposable
    {
        void BeginVerticalBox(Vector4 color, float padding);
        void BeginHorizontalBox();
        void Text(string font, string str, float size, Vector4 color);
        void EndBox();
        void Rectangle(Vector4 color, float padding, float width, float height);
        void StretchFill(float minWidth, float minHeight);
    }
}