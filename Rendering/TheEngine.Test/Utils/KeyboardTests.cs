using NUnit.Framework;
using TheEngine.Input;

namespace TheEngine.Test.Utils;

public class KeyboardTests
{
    [Test]
    public void NoKeyIsDownWhenTheWindowLosesTheFocus()
    {
        var keyboard = new Keyboard(null!);
        keyboard.KeyDown(Key.W);
        keyboard.KeyDown(Key.LeftShift);

        keyboard.ReleaseAllKeysOnFocusLoss(modifiers: false);
        Assert.That(keyboard.RawIsDown(Key.W), Is.False);
        Assert.That(keyboard.RawIsDown(Key.LeftShift), Is.True, "its release still arrives, and it is not repeated while it is held");
        Assert.That(keyboard.focusLost, Is.True);

        keyboard.ReleaseAllKeysOnFocusLoss(modifiers: true);
        Assert.That(keyboard.RawIsDown(Key.LeftShift), Is.False);
    }
}
