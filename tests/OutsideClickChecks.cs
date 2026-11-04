using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using DeskBox;
using DeskBox.Interop;

internal static class OutsideClickChecks
{
    private static readonly BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;

    private static nint Field(MainWindow main, string name) =>
        (nint)typeof(MainWindow).GetField(name, Flags)!.GetValue(main)!;

    private static void SetField(MainWindow main, string name, object value) =>
        typeof(MainWindow).GetField(name, Flags)!.SetValue(main, value);

    private static bool WouldClose(MainWindow main, nint hwnd) =>
        (bool)typeof(MainWindow).GetMethod("OutsideClickWouldClose", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(main, new object[] { hwnd })!;

    internal static async System.Threading.Tasks.Task Run(MainWindow main, string output, Action<bool, string> check)
    {
        main.CaptureMode = true;
        main.ShowPanel();
        await System.Threading.Tasks.Task.Delay(400);
        check(main.IsVisible, "panel is visible before outside-click checks");
        main.CaptureMode = false;

        // The click-away decision is driven by a global mouse hook, installed while open.
        check(Field(main, "_mouseHook") != IntPtr.Zero, "global mouse hook is installed while the panel is open");

        nint self = new WindowInteropHelper(main).Handle;
        nint foreign = new IntPtr(0x1234);

        check(WouldClose(main, foreign), "a window that is not the panel counts as an outside click");
        check(!WouldClose(main, self), "the panel's own window is not an outside click");
        check(!WouldClose(main, IntPtr.Zero), "an unresolved hit target never triggers closing");

        // The pin keeps the panel open even for a genuine outside click.
        SetField(main, "_pinned", true);
        check(!WouldClose(main, foreign), "pinned panel ignores outside clicks");
        SetField(main, "_pinned", false);

        // An open menu / dialog must also suppress click-away.
        SetField(main, "_menuOpen", true);
        check(!WouldClose(main, foreign), "open menu suppresses outside-click closing");
        SetField(main, "_menuOpen", false);
        SetField(main, "_dragging", true);
        check(!WouldClose(main, foreign), "an active outgoing drag is not dismissed as an outside click");
        SetField(main, "_dragging", false);
        SetField(main, "_dragActive", true);
        check(!WouldClose(main, foreign), "an incoming drag is not dismissed as an outside click");
        SetField(main, "_dragActive", false);

        // While Settings (an external dialog) is open, click-away must be frozen.
        typeof(MainWindow).GetMethod("SetExternalDialogOpen", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public)!
            .Invoke(main, new object[] { true });
        check(!WouldClose(main, foreign), "open settings freezes outside-click closing");
        typeof(MainWindow).GetMethod("BeginCloseFromOutsideClick", Flags)!.Invoke(main, null);
        await System.Threading.Tasks.Task.Delay(300);
        check(main.IsVisible, "panel stays open while settings is open");
        typeof(MainWindow).GetMethod("SetExternalDialogOpen", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public)!
            .Invoke(main, new object[] { false });

        // The next dispatcher turn must already see a hidden HWND, with no fade.
        typeof(MainWindow).GetMethod("BeginCloseFromOutsideClick", Flags)!.Invoke(main, null);
        await main.Dispatcher.InvokeAsync(() =>
            check(!main.IsVisible, "outside click hides the panel in the next dispatcher turn without an animation"), DispatcherPriority.Normal);

        check(Field(main, "_mouseHook") == IntPtr.Zero, "global mouse hook is released after the panel hides");

        // Feed native button-down messages without waiting for a matching button-up.
        var outside = new Window { Width = 60, Height = 60, Left = 0, Top = 0, Topmost = true,
            ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
        main.CaptureMode = true;
        outside.Show();
        nint data = Marshal.AllocHGlobal(Marshal.SizeOf<Native.MSLLHOOKSTRUCT>());
        try
        {
            foreach (int message in new[] { Native.WM_LBUTTONDOWN, Native.WM_RBUTTONDOWN, Native.WM_MBUTTONDOWN, Native.WM_XBUTTONDOWN })
            {
                main.CaptureMode = true;
                main.ShowPanel(); await System.Threading.Tasks.Task.Delay(300);
                var point = outside.PointToScreen(new Point(20, 20));
                Marshal.StructureToPtr(new Native.MSLLHOOKSTRUCT { pt = new Native.POINT { X = (int)point.X, Y = (int)point.Y } }, data, false);
                main.CaptureMode = false;
                typeof(MainWindow).GetMethod("MouseHookProc", Flags)!.Invoke(main, new object[] { 0, (nint)message, data });
                await main.Dispatcher.InvokeAsync(() =>
                    check(!main.IsVisible, "native button-down " + message + " closes before button release"), DispatcherPriority.Normal);
            }
            main.CaptureMode = true;
            main.ShowPanel(); await System.Threading.Tasks.Task.Delay(300);
            main.CaptureMode = false;
            typeof(MainWindow).GetMethod("BeginCloseFromOutsideClick", Flags)!.Invoke(main, null);
            main.HidePanel();
            check(!main.IsVisible, "explicit hide returns with the window already hidden");
            main.ShowPanel();
            await main.Dispatcher.InvokeAsync(() => check(main.IsVisible, "a stale queued outside click cannot close a newly reopened panel"), DispatcherPriority.Normal);
            main.CaptureMode = true;
        }
        finally { Marshal.FreeHGlobal(data); outside.Close(); }
    }
}
