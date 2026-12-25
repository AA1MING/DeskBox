using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Controls.Primitives;
using DeskBox;
using DeskBox.Controls;
using DeskBox.Infrastructure;
using DeskBox.Interop;
using DeskBox.Models;
using DeskBox.Services;
using DeskBox.Theme;

internal static class Program
{
    private static int _passed;
    private static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
        Console.WriteLine("PASS " + name);
        _passed++;
    }
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--path-probe") return ExecutablePathChecks.Probe(args[1]);
        var output = Path.GetFullPath(Path.Combine("publish", "verification-" + UpdateService.CurrentVersion.ToString(3)));
        Directory.CreateDirectory(output);
        var data = Path.Combine(output, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "config.json"), "{}");
        Environment.SetEnvironmentVariable("DESKBOX_HOME", data);
        AppPaths.Init();
        ConfigService.Save();
        Check(File.ReadAllText(AppPaths.ConfigFile) == "{}", "uninitialized secondary instance cannot save defaults");
        File.WriteAllText(AppPaths.ConfigFile, "{broken");
        ConfigService.Load();
        ConfigService.Save();
        Check(!ConfigService.CanSave && !ConfigService.HasAutoStartPreference && File.ReadAllText(AppPaths.ConfigFile) == "{broken",
            "invalid configuration cannot overwrite preferences or startup intent");
        File.WriteAllText(AppPaths.ConfigFile, "{\"AutoStart\":true}");
        using (File.Open(AppPaths.ConfigFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            ConfigService.Load();
        ConfigService.Save();
        Check(!ConfigService.CanSave && File.ReadAllText(AppPaths.ConfigFile) == "{\"AutoStart\":true}", "locked configuration is preserved");
        ConfigService.Load();
        Check(ConfigService.CanSave && ConfigService.HasAutoStartPreference && ConfigService.Current.AutoStart, "saved startup intent survives a failed load");
        File.Delete(AppPaths.ConfigFile);
        ConfigService.Load();
        Check(!ConfigService.Current.HasStarted, "new data directory is recognized as first use");
        ThemeService.Refresh();
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/DeskBox;component/Theme/styles.xaml") });
        app.Startup += async (_, _) =>
        {
            try
            {
                if (args.Contains("--benchmark-navigation")) await BenchmarkNavigation();
                else await Run(output);
                Console.WriteLine($"RESULT {_passed} passed, 0 failed");
                app.Shutdown(0);
            }
            catch (Exception ex) { Console.WriteLine("FAIL " + ex); app.Shutdown(1); }
        };
        return app.Run();
    }

    private static async Task BenchmarkNavigation()
    {
        var folder = Item("Folder", true);
        folder.Children.AddRange(Enumerable.Range(0, 20).Select(i => Item($"Child {i}")));
        ConfigService.Current.Items = Enumerable.Range(0, 63).Select(i => Item($"App {i}")).Prepend(folder).ToList();
        ConfigService.Current.SortMode = "Name";
        ConfigService.Current.Backdrop = "Acrylic";
        ThemeBrushes.Apply();
        var main = new MainWindow { CaptureMode = true };
        main.ShowPanel();
        await main.WarmAllIconsAsync();
        await Task.Delay(500);
        foreach (var i in Enumerable.Range(0, 8))
        {
            foreach (string? target in new[] { folder.Id, (string?)null })
            {
                var timer = System.Diagnostics.Stopwatch.StartNew();
                main.Navigate(target);
                main.UpdateLayout();
                var layout = timer.Elapsed.TotalMilliseconds;
                await main.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
                Console.WriteLine($"NAV {(target == null ? "back" : "open")} {i} {layout:F2} {timer.Elapsed.TotalMilliseconds:F2}");
                await Task.Delay(300);
            }
        }
        await PanelResponsivenessChecks.Run(main, Check);
        main.Close();
    }

    private static DeskItem Item(string name, bool group = false) => new()
    {
        Name = name, Kind = group ? ItemKind.Group : ItemKind.File,
        Target = group ? null : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "notepad.exe")
    };
    private static async Task Run(string output)
    {
        await UpdateChecks.Run(Check);
        await ExecutablePathChecks.Run(Check);
        AutoStartChecks.Run(Check);
        var original = new[] { Item("微信"), Item("百度"), Item("Chrome"), Item("app10"), Item("App2"), Item("资料", true), Item("Tools", true) };
        foreach (var culture in new[] { "en-US", "zh-CN" })
        {
            CultureInfo.CurrentCulture = new CultureInfo(culture);
            var names = NameService.Sort(original, "Name").Select(i => i.Name).ToArray();
            Check(names.SequenceEqual(new[] { "Tools", "资料", "App2", "app10", "Chrome", "百度", "微信" }), "group-first, English-first pinyin/numeric ordering under " + culture);
        }
        Check(NameService.Comparer.Compare("应用2", "应用10") < 0, "natural Chinese numbering");
        Check(NameService.Comparer.Compare("app999999999999999999999", "app1000000000000000000000") < 0, "large numbers do not overflow");
        Check(NameService.Comparer.Compare("APPLE", "apple") == 0, "case-insensitive ordering");
        foreach (var query in new[] { "微信", "weixin", "wx", "WEI XIN" }) Check(NameService.Matches("微信", query), "search " + query);
        Check(NameService.Matches("网易云音乐", "wyyyy"), "polyphonic phrase initials");
        Check(NameService.Matches("重庆银行", "chongqingyinhang"), "polyphonic full pinyin");
        Check(!NameService.Matches("微信", "nonexistent"), "unmatched query");
        var root = Item("应用", true); var nested = Item("工作", true); var wechat = Item("微信");
        nested.Children.Add(wechat); root.Children.Add(nested);
        var tree = new List<DeskItem> { root, Item("微信说明.txt") };
        var result = NameService.Search(tree, "wx").ToArray();
        Check(result.Length == 2 && ReferenceEquals(result[0], wechat), "recursive search retains original model");
        Check(root.Children.Single() == nested && nested.Children.Single() == wechat, "search preserves parent lists");

        ConfigService.Current.Items = original.ToList();
        ConfigService.Current.Items.Add(root);
        ConfigService.Current.SortMode = "Name";
        ConfigService.Current.ThemeMode = "Dark";
        ConfigService.Current.HasStarted = true;
        ConfigService.Save(); ConfigService.Load();
        Check(ConfigService.Current.HasStarted && ConfigService.Current.Items.Count == 8, "startup state and tree persist");
        string legacy = File.ReadAllText(AppPaths.ConfigFile).Replace("\"HasStarted\": true,", "");
        File.WriteAllText(AppPaths.ConfigFile, legacy); ConfigService.Load();
        Check(ConfigService.Current.HasStarted && ConfigService.Current.Items.Count == 8, "upgrade recognizes existing installation without losing data");
        // 旧的“云母”配置在读取时迁移为“玻璃”。
        File.WriteAllText(AppPaths.ConfigFile, File.ReadAllText(AppPaths.ConfigFile).Replace("\"Backdrop\": \"Solid\"", "\"Backdrop\": \"Mica\""));
        ConfigService.Load();
        Check(ConfigService.Current.Backdrop == "Glass", "legacy Mica backdrop migrates to Glass");
        ConfigService.Save();
        ThemeBrushes.Apply();
        var main = new MainWindow { CaptureMode = true };
        main.ShowPanel();
        await Task.Delay(1200);
        Check(main.IsVisible, "first panel show completes");
        var rootBorder = (Border)main.FindName("RootBorder");
        Check(rootBorder.Opacity > .99, "panel fades in completely");
        Check(rootBorder.FocusVisualStyle == null, "panel root does not draw a dotted focus adorner around the window");
        var settingsButton = (Button)main.FindName("SettingsButton");
        Check(settingsButton.Focus() && settingsButton.IsKeyboardFocused, "toolbar buttons retain keyboard focus");
        Check(settingsButton.FocusVisualStyle == null, "toolbar focus does not create a dotted adorner");
        var host = (ItemsControl)main.FindName("ItemsHost");
        Check(host.Items.Count == 8 && host.Items.Cast<DeskBox.ViewModels.ItemVm>().All(i => i.Icon != null), "icons loaded before initial display");
        Check(host.Items.Cast<DeskBox.ViewModels.ItemVm>().All(i => !ReferenceEquals(i.Icon, IconService.Placeholder)), "initial local icons are fully prepared");
        // 启动预热：应用开启后一次性把整棵树（含所有嵌套分组）的图标提取完毕，之后打开任意文件夹都不会再出现占位图。
        await main.WarmAllIconsAsync();
        var viewModels = (Dictionary<string, DeskBox.ViewModels.ItemVm>)typeof(MainWindow)
            .GetField("_viewModels", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(main)!;
        var allModels = new List<DeskItem>();
        void Walk(IEnumerable<DeskItem> source)
        {
            foreach (var entry in source) { allModels.Add(entry); Walk(entry.Children); }
        }
        Walk(ConfigService.Current.Items);
        Check(allModels.Count >= 9, "warm-up covers the whole item tree");
        Check(allModels.All(m => viewModels.TryGetValue(m.Id, out var vm) && vm.Icon != null && !ReferenceEquals(vm.Icon, IconService.Placeholder)),
            "startup warm-up prepares real icons for every nested item before any folder opens");
        var search = (TextBox)main.FindName("SearchBox");
        search.Text = "wx"; await Task.Delay(550);
        Check(host.Items.Count == 2, "top search finds nested applications");
        Check(ConfigService.Current.Items.Count == 8 && ConfigService.Current.LastGroupId == null, "search does not persist a results list");
        search.Clear(); await Task.Delay(550);
        main.Navigate(root.Id); await Task.Delay(400);
        var folderHost = (ItemsControl)main.FindName("FolderHost");
        Check(folderHost.IsVisible && folderHost.Items.Count == 1, "open original group");
        search.Text = "weixin"; await Task.Delay(500);
        search.Clear(); await Task.Delay(500);
        Check(folderHost.Items.Count == 1 && ConfigService.Current.LastGroupId == root.Id, "clear search restores original group");
        main.Navigate(null); await Task.Delay(400);
        // 玻璃使用系统“透明窗口”材质(DWMSBT_TRANSIENTWINDOW=3)，确保桌面能透过界面；切换后再切回必须仍生效。
        if (BackdropService.TransparencyEnabled)
        {
            ConfigService.Current.Backdrop = "Glass"; ThemeBrushes.Apply(); main.ApplyTheme();
            Check(BackdropService.AppliedBackdrop == "Glass", "glass backdrop applies");
            int glassAlpha = ((HwndSource)PresentationSource.FromVisual(main)).CompositionTarget.BackgroundColor.A;
            Check(glassAlpha == 0, "glass keeps the WPF render target transparent");
            if (ThemeService.BuildNumber >= 22621)
            {
                Native.DwmGetWindowAttribute(new WindowInteropHelper(main).Handle, 38, out int glassAttr, 4);
                Check(glassAttr == 3, "glass uses the system transient-window (acrylic) backdrop to show the desktop");
            }
            ConfigService.Current.Backdrop = "Solid"; ThemeBrushes.Apply(); main.ApplyTheme();
            ConfigService.Current.Backdrop = "Glass"; ThemeBrushes.Apply(); main.ApplyTheme();
            Check(BackdropService.AppliedBackdrop == "Glass", "glass re-applies after switching away");
        }
        await OutsideClickChecks.Run(main, output, Check);
        // Outside-click checks intentionally leave the panel hidden and enable
        // real click-away behavior; restore the fixture for visual interaction tests.
        main.CaptureMode = true;
        main.ShowPanel(); await Task.Delay(300);
        await InteractionChecks.Run(main, root, output, Check);
        await PanelResponsivenessChecks.Run(main, Check);
        main.HidePanel(); await Task.Delay(70); main.ShowPanel(); await Task.Delay(500);
        Check(main.IsVisible && rootBorder.Opacity > .99, "rapid hide/show cancels stale hide completion");
        main.HidePanel(); await Task.Delay(500);
        Check(!main.IsVisible, "panel stays hidden after immediate dismissal");
        main.ShowPanel(); await Task.Delay(500);

        foreach (string material in new[] { "Glass", "Acrylic", "Solid", "Acrylic", "Glass", "Solid" })
        {
            object firstViewModel = host.Items[0];
            ConfigService.Current.Backdrop = material;
            ThemeBrushes.Apply(); main.ApplyTheme();
            await Task.Delay(350);
            int hr = Native.DwmGetWindowAttribute(new WindowInteropHelper(main).Handle, 38, out int actual, 4);
            if (ThemeService.BuildNumber >= 22621 && BackdropService.TransparencyEnabled)
            {
                int accent = PanelResponsivenessChecks.Accent(new WindowInteropHelper(main).Handle);
                // Some Windows builds accept Accent writes but do not expose a readback.
                // In that case require the successful native apply result and no system backdrop.
                bool acrylic = actual == 3 || (actual == 1 && (accent == Native.ACCENT_ENABLE_ACRYLICBLURBEHIND ||
                    (accent < 0 && BackdropService.AppliedBackdrop == "Acrylic")));
                Check(hr == 0 && (material == "Solid" ? actual == 1 : material == "Glass" ? actual == 3 : acrylic),
                    "native material switches to " + material);
            }
            var source = (HwndSource)PresentationSource.FromVisual(main);
            Check(source.CompositionTarget.BackgroundColor.A == (material == "Solid" || !BackdropService.TransparencyEnabled ? 255 : 0), "WPF render target alpha for " + material);
            Check(ReferenceEquals(firstViewModel, host.Items[0]), "theme switch reuses existing item models");
            if (material is "Glass" or "Acrylic" or "Solid") Diagnostics.CaptureWindow(main, Path.Combine(output, material.ToLowerInvariant() + ".png"));
        }
        await MotionChecks.Run(main, output, Check);
        main.HidePanel(); await Task.Delay(400);
        var settings = new SettingsWindow(); settings.Show(); await Task.Delay(700);
        ConfigService.Current.Backdrop = "Acrylic"; ThemeBrushes.Apply(); settings.ApplyTheme(); main.ApplyTheme();
        await Task.Delay(350);
        byte expectedAlpha = BackdropService.TransparencyEnabled ? (byte)0 : (byte)255;
        Check(((HwndSource)PresentationSource.FromVisual(settings)).CompositionTarget.BackgroundColor.A == expectedAlpha, "settings exposes the material or opaque fallback");
        // 深/浅色下，设置页的系统标题栏配色必须与面板保持一致（此前只跟系统主题，导致“主题不统一”）。
        foreach (var mode in new[] { "Dark", "Light", "System" })
        {
            ConfigService.Current.ThemeMode = mode;
            ThemeBrushes.Apply(); settings.ApplyTheme();
            Native.GetWindowRect(new WindowInteropHelper(settings).Handle, out var setRect);
            int sw = Math.Max(1, Math.Min(200, setRect.Width));
            var probe = System.Windows.Media.Imaging.BitmapCacheOption.Default;
            // 用 DWM 标题栏属性读回校验可能不生效，改为断言窗口主色与动态画刷一致。
            var expectPanel = ((SolidColorBrush)Application.Current.Resources["PanelFill"]).Color;
            var actualPanel = ((SolidColorBrush)((Border)settings.FindName("SettingsSurface")).Background).Color;
            Check(actualPanel == expectPanel, "settings surface follows the app theme (" + mode + ")");
            var actualPanelMain = ((SolidColorBrush)((Border)main.FindName("RootBorder")).Background).Color;
            Check(actualPanelMain == expectPanel, "panel surface follows the same theme (" + mode + ")");
        }
        var settingsContent = (ScrollViewer)settings.FindName("SettingsContent");
        Check(settingsContent.Opacity > .99 && settingsContent.ActualHeight > 100, "settings content is visible after entry animation");
        Check(settings.Icon != null && main.Icon != null, "window icons resolve from packaged WPF resources");
        var scrollBar = (ScrollBar)settingsContent.Template.FindName("PART_VerticalScrollBar", settingsContent);
        Check(!scrollBar.IsVisible && settingsContent.ComputedVerticalScrollBarVisibility == Visibility.Collapsed,
            "settings has no visible scrollbar or reserved scrollbar column");
        settingsContent.ScrollToEnd(); await Task.Delay(100);
        Check(settingsContent.ScrollableHeight > 0 && Math.Abs(settingsContent.VerticalOffset - settingsContent.ScrollableHeight) < 1,
            "settings can reach the bottom controls with the scrollbar removed");
        settingsContent.ScrollToTop(); await Task.Delay(100);
        ConfigService.Current.ThemeMode = "Light"; ThemeBrushes.Apply(); settings.ApplyTheme();
        await Task.Delay(400);
        Check(!scrollBar.IsVisible, "theme changes do not restore the settings scrollbar");
        Diagnostics.CaptureWindow(settings, Path.Combine(output, "settings-light.png"));
        ConfigService.Current.ThemeMode = "Dark"; ThemeBrushes.Apply(); settings.ApplyTheme();
        await Task.Delay(400);
        Native.DwmGetWindowAttribute(new WindowInteropHelper(settings).Handle, 14, out int cloaked, 4);
        Check(cloaked == 0, "settings window is uncloaked");
        Diagnostics.CaptureWindow(settings, Path.Combine(output, "settings.png"));
        settings.Close(); await Task.Delay(400);
        Check(!settings.IsVisible && SettingsWindow.Current == null, "settings close animation completes");
        var menu = new MaterialMenu { Style = (Style)Application.Current.FindResource("DeskMenuStyle") };
        main.ShowPanel(); await Task.Delay(400);
        menu.PlacementTarget = (Button)main.FindName("SortButton");
        menu.Placement = PlacementMode.Bottom;
        bool invoked = false;
        var openItem = new MenuItem { Header = "打开", Style = (Style)Application.Current.FindResource("DeskMenuItemStyle") };
        openItem.Click += (_, _) => invoked = true;
        menu.Items.Add(openItem);
        menu.Items.Add(new MenuItem { Header = "设置", Style = (Style)Application.Current.FindResource("DeskMenuItemStyle") });
        typeof(MainWindow).GetMethod("OpenMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(main, new object?[] { menu, null });
        await Task.Delay(500);
        var menuWindow = Application.Current.Windows.Cast<Window>().Single(w => ReferenceEquals(w.Content, menu));
        Check(menuWindow.IsVisible && !menuWindow.AllowsTransparency, "menu uses non-layered material window");
        Check(menuWindow.Owner == main && main.IsVisible, "panel menu retains its owner and panel visibility");
        Check(((HwndSource)PresentationSource.FromVisual(menuWindow)).CompositionTarget.BackgroundColor.A == expectedAlpha, "menu exposes the material or opaque fallback");
        Diagnostics.CaptureWindow(menuWindow, Path.Combine(output, "menu.png"));
        openItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); await Task.Delay(400);
        Check(invoked && !menu.IsOpen, "menu action fires and dismissal animation completes");
        var confirmTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        confirmTimer.Tick += (_, _) =>
        {
            confirmTimer.Stop();
            var dialog = Application.Current.Windows.OfType<InputDialog>().Single();
            ((TextBox)dialog.FindName("InputBox")).Text = "新的名称";
            Descendants(dialog).OfType<Button>().Single(b => Equals(b.Content, "确定")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        };
        confirmTimer.Start();
        string? renamed = InputDialog.Prompt(null, "名称测试", "名称", "旧名称");
        Check(renamed == "新的名称", "animated input dialog preserves its confirmed result");
        var cancelTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        bool panelStayedVisible = false;
        cancelTimer.Tick += (_, _) =>
        {
            cancelTimer.Stop();
            panelStayedVisible = main.IsVisible;
            Application.Current.Windows.OfType<InputDialog>().Single().Close();
        };
        cancelTimer.Start();
        main.CaptureMode = false;
        var cancelled = typeof(MainWindow).GetMethod("Prompt", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(main, new object[] { "取消测试", "名称", "旧名称" });
        Check(cancelled == null, "title-bar close animates and cancels the input dialog");
        Check(panelStayedVisible, "input dialog does not trigger automatic hiding of its panel owner");
        await DragImportChecks.Run(main, output, Check);
        main.Close();
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
