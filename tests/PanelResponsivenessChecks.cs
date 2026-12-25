using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using DeskBox;
using DeskBox.Infrastructure;
using DeskBox.Interop;
using DeskBox.Services;
using DeskBox.Theme;

internal static class PanelResponsivenessChecks
{
    internal static int Accent(nint hwnd) => (int)typeof(BackdropService)
        .GetMethod("ReadAccentState", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, new object[] { hwnd })!;

    internal static async Task Run(MainWindow main, Action<bool, string> check)
    {
        main.HidePanel(); await Task.Delay(250);
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var warmField = typeof(MainWindow).GetField("_iconWarmTask", flags)!;
        var tasks = (Dictionary<string, Task<ImageSource?>>)typeof(MainWindow).GetField("_iconTasks", flags)!.GetValue(main)!;
        var originalWarm = warmField.GetValue(main);
        var originalTasks = tasks.ToArray();
        var delayedIcon = new TaskCompletionSource<ImageSource?>();
        var delayedWarm = new TaskCompletionSource();
        try
        {
            // Model a hung shell extension for visible icons and for another group.
            foreach (var key in tasks.Keys.ToArray()) tasks[key] = delayedIcon.Task;
            warmField.SetValue(main, delayedWarm.Task);
            var watch = Stopwatch.StartNew();
            main.ShowPanel();
            bool revealed = false;
            for (int i = 0; i < 20; i++)
            {
                await Task.Delay(25);
                Native.DwmGetWindowAttribute(new WindowInteropHelper(main).Handle, 14, out int cloak, 4);
                if (main.IsVisible && cloak == 0) { revealed = true; break; }
            }
            check(revealed && !delayedIcon.Task.IsCompleted && !delayedWarm.Task.IsCompleted,
                "panel reveals within 500 ms while visible and background icon requests are stalled");
            Console.WriteLine($"INFO stalled-icon panel reveal: {watch.ElapsedMilliseconds} ms");
            await Task.Delay(250);
            var border = (Border)main.FindName("RootBorder");
            var scale = (ScaleTransform)main.FindName("RootScale");
            main.ShowPanel(); main.ShowPanel();
            check(main.IsVisible && border.Opacity > .99 && Math.Abs(scale.ScaleX - 1) < .001,
                "repeated open requests keep the settled panel visible without restarting entry");

            var group = ConfigService.Current.Items.First(item => item.IsGroup && item.Children.Count > 0);
            var home = (ItemsControl)main.FindName("ItemsHost");
            var children = (ItemsControl)main.FindName("FolderHost");
            main.Navigate(group.Id);
            check(children.Visibility == Visibility.Visible && children.Items.Count == group.Children.Count && !delayedIcon.Task.IsCompleted,
                "navigation never waits for stalled shell requests");
            main.Navigate(null);
            check(home.Visibility == Visibility.Visible && children.Visibility == Visibility.Collapsed && !delayedIcon.Task.IsCompleted,
                "back works immediately even when icon extraction has stalled");
            await Task.Delay(300);
            var slide = (TranslateTransform)main.FindName("AreaSlide");
            var scroll = (ScrollViewer)main.FindName("Scroll");
            check(Math.Abs(slide.X) < .001 && scroll.Opacity == 1, "rapid folder reversal settles at full opacity without translation");

            main.HidePanel();
            for (int i = 0; i < 10; i++) { await Task.Delay(30); main.HidePanel(); }
            check(!main.IsVisible, "repeated close requests do not postpone the hide animation");
            main.ShowPanel(); main.HidePanel(); await Task.Delay(250);
            check(!main.IsVisible, "close during first-frame preparation cannot reveal the panel later");
            main.ShowPanel(); await Task.Delay(50);
            main.HidePanel(); await Task.Delay(50);
            main.ShowPanel(); await Task.Delay(350);
            check(main.IsVisible && border.Opacity > .99, "rapid reversal stays responsive with stalled icons");
        }
        finally
        {
            delayedIcon.TrySetResult(null); delayedWarm.TrySetResult();
            foreach (var pair in originalTasks) tasks[pair.Key] = pair.Value;
            warmField.SetValue(main, originalWarm);
            main.Refresh();
        }

        string originalBackdrop = ConfigService.Current.Backdrop;
        foreach (string mode in new[] { "Glass", "Acrylic", "Solid" })
        {
            ConfigService.Current.Backdrop = mode;
            ThemeBrushes.Apply(); main.ApplyTheme();
            await Task.Delay(100);
            int before = MaterialWrites();
            for (int i = 0; i < 5; i++) BackdropService.Apply(main, mode, ThemeBrushes.IsDarkNow);
            check(MaterialWrites() == before, "unchanged " + mode + " material is reused without native resets or log writes");
            main.HidePanel(); await Task.Delay(250);
            main.ShowPanel(); await Task.Delay(300);
            check(MaterialWrites() == before, "reopening " + mode + " panel reuses its existing material");
        }
        if (ThemeService.BuildNumber >= 22621 && BackdropService.TransparencyEnabled)
        {
            ConfigService.Current.Backdrop = "Glass"; main.ApplyTheme();
            int none = 1;
            var hwnd = new WindowInteropHelper(main).Handle;
            Native.DwmSetWindowAttribute(hwnd, 38, ref none, 4);
            BackdropService.Apply(main, "Glass", ThemeBrushes.IsDarkNow);
            Native.DwmGetWindowAttribute(hwnd, 38, out int actual, 4);
            check(actual == 3, "lost DWM material is repaired even when the requested theme is unchanged");
        }
        ConfigService.Current.Backdrop = originalBackdrop;
        ThemeBrushes.Apply(); main.ApplyTheme();
    }

    private static int MaterialWrites() => File.ReadLines(AppPaths.LogFile).Count(line => line.Contains("背景材质："));
}
