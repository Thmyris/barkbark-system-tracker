// Keeps every window a test creates invisible and unable to take the foreground or keyboard focus
// from the user, and reports any foreground change to this process.
//
// QuietWindows.Install() before the first window. It installs a CBT hook on the calling thread:
//   - every new top-level window is created layered (shown only once given an alpha, and the tests
//     give alpha 0), click-through, no-activate, without a taskbar button, and off-screen;
//   - every activation of a window of this thread is refused.
// It also watches EVENT_SYSTEM_FOREGROUND; ForegroundHits counts foreground changes to this process.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;

static class QuietWindows
{
    delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int obj, int child, uint thread, uint time);

    [StructLayout(LayoutKind.Sequential)]
    struct CREATESTRUCT
    {
        public IntPtr lpCreateParams, hInstance, hMenu, hwndParent;
        public int cy, cx, y, x, style;
        public IntPtr lpszName, lpszClass;
        public int dwExStyle;
    }

    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint thread, uint flags);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();

    const int WH_CBT = 5, HCBT_CREATEWND = 3, HCBT_ACTIVATE = 5;
    const int WS_CHILD = 0x40000000;
    const int WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20;
    const uint EVENT_SYSTEM_FOREGROUND = 3;

    static HookProc cbt;          // referenced so the GC keeps the callbacks alive
    static WinEventProc fgProc;
    static int selfPid;

    public static int RefusedActivations;
    public static int ForegroundHits;
    public static readonly List<string> ForegroundLog = new List<string>();

    public static void Install()
    {
        selfPid = Process.GetCurrentProcess().Id;
        cbt = Cbt;
        if (SetWindowsHookEx(WH_CBT, cbt, IntPtr.Zero, GetCurrentThreadId()) == IntPtr.Zero)
            throw new InvalidOperationException("CBT hook failed");
        fgProc = OnForeground;
        SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, fgProc, 0, 0, 0);
    }

    static IntPtr Cbt(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code == HCBT_CREATEWND)
        {
            IntPtr pcs = Marshal.ReadIntPtr(lParam);   // CBT_CREATEWND.lpcs
            CREATESTRUCT cs = (CREATESTRUCT)Marshal.PtrToStructure(pcs, typeof(CREATESTRUCT));
            if ((cs.style & WS_CHILD) == 0)
            {
                cs.dwExStyle |= WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_LAYERED | WS_EX_TRANSPARENT;
                cs.x = SystemInformation.VirtualScreen.Right + 200;
                cs.y = 0;
                Marshal.StructureToPtr(cs, pcs, false);
            }
        }
        else if (code == HCBT_ACTIVATE)
        {
            RefusedActivations++;
            return new IntPtr(1);
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    static void OnForeground(IntPtr hook, uint evt, IntPtr hwnd, int obj, int child, uint thread, uint time)
    {
        int pid;
        GetWindowThreadProcessId(hwnd, out pid);
        if (pid != selfPid) return;
        ForegroundHits++;
        ForegroundLog.Add("foreground went to this process: hwnd " + hwnd);
    }

    public static bool ForegroundIsSelf()
    {
        int pid;
        GetWindowThreadProcessId(GetForegroundWindow(), out pid);
        return pid == selfPid;
    }
}
