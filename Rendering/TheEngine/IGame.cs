
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("RenderingTester")]
[assembly: InternalsVisibleTo("TheEngineTest")]
namespace TheEngine
{
    public interface IGame
    {
        public bool Initialize(Engine engine);
        public void Update(float diff);
        public void Render(float delta);
        public void RenderTransparent(float delta);
        public void RenderGUI(float delta);
        public event Action RequestDispose;

        /// <summary>A frame ended with an exception, on the thread of the game. No frame follows: the game is expected
        /// to ask for its end (<see cref="RequestDispose"/>) when it has told its user. The exception doesn't go on
        /// from there: one which leaves the loop of the frames ends the whole process, with all which is open in it.</summary>
        public void FrameFailed(Exception exception) { }
        
        // This method can only be executed from the engine context!
        public void DisposeGame();
    }
}