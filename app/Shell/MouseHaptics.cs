using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Windows.Devices.Haptics;
using Windows.Foundation.Metadata;
using WinSqueeze.Settings;

#pragma warning disable CA1416 // Prepare checks at run time that this Windows has them

namespace WinSqueeze.Shell;

// A small knock in a haptic mouse for each step of a control (SPEC.md › Press and hold for fine control). Windows 11's own haptics: its Mouse settings hold the switch and the strength.
// Windows only hands a mouse's haptics to the thread whose window just had input from it, and the page's input goes to WebView2's process. So when the mouse first reaches such a control,
// a small see-through window of ours sits under the pointer for one mouse move, and what it is given is kept until the devices change. All on the UI thread.
static class MouseHaptics
{
    const int CatcherSize = 40, CatchMilliseconds = 300, MostAttempts = 5;
    static readonly TimeSpan retryAfter = TimeSpan.FromSeconds(10);
    static bool? available; static bool linked, reported; static int attempts; static DateTime lastAttempt;
    static HwndSource? catcher;

    // The mouse is over a control that knocks: link to it, unless that's done or keeps failing
    public static void Prepare(IntPtr ownerWindow)
    {
        if (linked || catcher != null || attempts >= MostAttempts || DateTime.UtcNow - lastAttempt < retryAfter) return;
        lastAttempt = DateTime.UtcNow;
        try
        {
            available ??= ApiInformation.IsTypePresent("Windows.Devices.Haptics.InputHapticsManager") && Supported();
            if (available != true) { attempts = MostAttempts; Log("not supported by this Windows"); return; }
            if (!DevicePresent()) return;
            if (TryLink()) { Log("linked directly"); return; }
            attempts++; Catch(ownerWindow);
        }
        catch (Exception error) { attempts = MostAttempts; Log("failed: " + error.Message); }
    }

    public static void Knock()
    {
        if (!linked) return;
        try { var sent = Send(); if (!reported) { reported = true; Log(sent ? "first knock sent" : "first knock refused by Windows"); } }
        catch (Exception error) { Log("knock failed: " + error.Message); DevicesChanged(); }
    }

    // A mouse came, went or reconnected: link again when it next reaches a control
    public static void DevicesChanged() { if (available == false) return; linked = reported = false; attempts = 0; lastAttempt = default; if (overrideToken != null) try { Release(); } catch { overrideToken = null; } }

    // ---- Windows' haptics types stay inside these, so older Windows never loads them ----
    static object? overrideToken;
    [MethodImpl(MethodImplOptions.NoInlining)] static bool Supported() => InputHapticsManager.IsSupported();
    [MethodImpl(MethodImplOptions.NoInlining)] static bool DevicePresent() => InputHapticsManager.IsHapticDevicePresent();
    [MethodImpl(MethodImplOptions.NoInlining)] static bool Send() => InputHapticsManager.GetForCurrentThread().TrySendHapticWaveform(KnownSimpleHapticsControllerWaveforms.Step, 0);
    [MethodImpl(MethodImplOptions.NoInlining)] static void Release() { var token = (HapticsControllerOverrideToken)overrideToken!; overrideToken = null; InputHapticsManager.GetForCurrentThread().ClearOverrideHapticsController(token); }
    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool TryLink()
    {
        var manager = InputHapticsManager.GetForCurrentThread();
        if (manager.CurrentHapticsController is not { } controller) return false;
        overrideToken = manager.SetOverrideHapticsController(manager.CurrentHapticsControllerDeviceType, controller);
        return linked = true;
    }

    // ---- The see-through window ----
    static void Catch(IntPtr ownerWindow)
    {
        if (GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0 || !GetCursorPos(out var pointer)) { attempts--; lastAttempt = default; return; } // mid-press: leave the mouse alone
        const int WS_POPUP = unchecked((int)0x80000000), WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000;
        var opened = catcher = new HwndSource(new HwndSourceParameters("WinSqueeze haptics") { ParentWindow = ownerWindow, WindowStyle = WS_POPUP, ExtendedWindowStyle = WS_EX_TOOLWINDOW | WS_EX_LAYERED | WS_EX_NOACTIVATE, Width = CatcherSize, Height = CatcherSize, PositionX = pointer.X - CatcherSize / 2, PositionY = pointer.Y - CatcherSize / 2 });
        opened.AddHook(CatcherHook);
        SetLayeredWindowAttributes(opened.Handle, 0, 1, 2 /*LWA_ALPHA*/); // 1 in 255: invisible, yet still under the mouse
        SetWindowPos(opened.Handle, IntPtr.Zero, pointer.X - CatcherSize / 2, pointer.Y - CatcherSize / 2, CatcherSize, CatcherSize, 0x0010 /*NOACTIVATE*/ | 0x0040 /*SHOWWINDOW*/);
        _ = LetGoSoonAsync(opened);
    }
    static async Task LetGoSoonAsync(HwndSource opened) { await Task.Delay(CatchMilliseconds); if (catcher == opened) { Log("no link: the mouse kept still, or has no haptics"); LetGo(); } }
    static void LetGo() { var closing = catcher; catcher = null; if (closing == null) return; ShowWindow(closing.Handle, 0); closing.Dispatcher.BeginInvoke(closing.Dispose); }

    static IntPtr CatcherHook(IntPtr windowHandle, int messageId, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_SETCURSOR = 0x20, WM_MOUSEACTIVATE = 0x21, WM_MOUSEMOVE = 0x200, WM_LBUTTONDOWN = 0x201;
        switch (messageId)
        {
            case WM_SETCURSOR: handled = true; return (IntPtr)1; // the pointer keeps its look
            case WM_MOUSEACTIVATE: handled = true; return (IntPtr)3 /*MA_NOACTIVATE*/;
            case WM_MOUSEMOVE: try { if (catcher != null && TryLink()) { Log("linked"); LetGo(); } } catch (Exception error) { attempts = MostAttempts; Log("failed: " + error.Message); LetGo(); } break;
            case WM_LBUTTONDOWN: handled = true; if (catcher != null) { LetGo(); mouse_event(GetSystemMetrics(23 /*SWAPBUTTON*/) == 0 ? 2u /*LEFTDOWN*/ : 8u /*RIGHTDOWN*/, 0, 0, 0, UIntPtr.Zero); } break; // pressed in that instant: hand the press on to the page
        }
        return IntPtr.Zero;
    }

    // logs\haptics.log: whether a mouse could be linked; no device names. Kept to its last 100 lines
    static void Log(string line)
    {
        try
        {
            var logPath = Path.Combine(AppPaths.LogsFolder, "haptics.log"); Directory.CreateDirectory(AppPaths.LogsFolder);
            var lines = File.Exists(logPath) ? File.ReadAllLines(logPath).TakeLast(99).ToList() : new List<string>();
            lines.Add($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {line}"); File.WriteAllLines(logPath, lines);
        }
        catch { }
    }

    [StructLayout(LayoutKind.Sequential)] struct Point32 { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Point32 pointer);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int virtualKey);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr windowHandle, uint colourKey, byte alpha, uint flags);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr windowHandle, IntPtr insertAfter, int left, int top, int width, int height, uint flags);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr windowHandle, int command);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, int moveX, int moveY, uint data, UIntPtr extraInfo);
}
