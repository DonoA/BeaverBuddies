using System;
using System.Runtime.InteropServices;
using System.Threading;

// Injects real input (SendInput) into a game window. Unlike SendKeys or
// SetForegroundWindow, a synthesized mouse click is allowed to take focus
// from a background process, after which keyboard input reaches the game.
public static class WinInput
{
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }

    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint f, int dx, int dy, uint d, UIntPtr e);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint f, UIntPtr e);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();

    const uint LEFTDOWN = 0x02, LEFTUP = 0x04, KEYUP = 0x02;
    const byte VK_RETURN = 0x0D;

    // Clicks the centre of the window's top area (away from buttons), presses
    // Enter, and restores the cursor. Returns true if the window had focus.
    public static bool ClickAndEnter(IntPtr hwnd)
    {
        RECT r;
        if (!GetWindowRect(hwnd, out r)) return false;
        POINT old; GetCursorPos(out old);
        int x = (r.Left + r.Right) / 2, y = r.Top + (r.Bottom - r.Top) / 6;
        SetCursorPos(x, y);
        Thread.Sleep(50);
        mouse_event(LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
        mouse_event(LEFTUP, 0, 0, 0, UIntPtr.Zero);
        Thread.Sleep(300);
        bool focused = GetForegroundWindow() == hwnd;
        keybd_event(VK_RETURN, 0x1C, 0, UIntPtr.Zero);
        Thread.Sleep(80);
        keybd_event(VK_RETURN, 0x1C, KEYUP, UIntPtr.Zero);
        SetCursorPos(old.X, old.Y);
        return focused;
    }
}
