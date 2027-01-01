using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace WDE.Common.Utils;

/// <summary>
/// macOS slows an app down several times when its windows are hidden ("App Nap"). Work which somebody waits for, e.g. an
/// AI tool in a terminal in front of the editor, has to tell the system that it is such work.
/// </summary>
public static partial class FullSpeed
{
    private const string ObjCRuntime = "/usr/lib/libobjc.A.dylib";
    /// <summary>NSActivityUserInitiatedAllowingIdleSystemSleep: the computer may still go to sleep when nobody uses it.</summary>
    private const ulong UserInitiated = 0x00EFFFFF;

    /// <param name="why">for the system, seen in its tools</param>
    /// <returns>dispose it when the work is done. The work can overlap with other work</returns>
    public static IDisposable? Begin(string why) => OperatingSystem.IsMacOS() ? new Activity(why) : null;

    private sealed class Activity : IDisposable
    {
        private nint token;

        public Activity(string why)
        {
            var pool = PushPool();
            var reason = Send(GetClass("NSString"), GetSelector("stringWithUTF8String:"), why);
            // (it belongs to the pool, which doesn't live as long as the work)
            token = Send(Send(ProcessInfo(), GetSelector("beginActivityWithOptions:reason:"), UserInitiated, reason), GetSelector("retain"));
            PopPool(pool);
        }

        public void Dispose()
        {
            var activity = Interlocked.Exchange(ref token, 0);
            if (activity == 0)
                return;
            var pool = PushPool();
            Send(ProcessInfo(), GetSelector("endActivity:"), activity);
            Send(activity, GetSelector("release"));
            PopPool(pool);
        }

        private static nint ProcessInfo() => Send(GetClass("NSProcessInfo"), GetSelector("processInfo"));
    }

    [LibraryImport(ObjCRuntime, EntryPoint = "objc_getClass", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GetClass(string name);

    [LibraryImport(ObjCRuntime, EntryPoint = "sel_registerName", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GetSelector(string name);

    [LibraryImport(ObjCRuntime, EntryPoint = "objc_autoreleasePoolPush")]
    private static partial nint PushPool();

    [LibraryImport(ObjCRuntime, EntryPoint = "objc_autoreleasePoolPop")]
    private static partial void PopPool(nint pool);

    [LibraryImport(ObjCRuntime, EntryPoint = "objc_msgSend")]
    private static partial nint Send(nint receiver, nint selector);

    [LibraryImport(ObjCRuntime, EntryPoint = "objc_msgSend")]
    private static partial nint Send(nint receiver, nint selector, nint argument);

    [LibraryImport(ObjCRuntime, EntryPoint = "objc_msgSend", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint Send(nint receiver, nint selector, string text);

    [LibraryImport(ObjCRuntime, EntryPoint = "objc_msgSend")]
    private static partial nint Send(nint receiver, nint selector, ulong options, nint reason);
}
