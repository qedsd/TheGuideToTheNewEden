using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using TheGuideToTheNewEden.Core.Models.GamePreviews;
using TheGuideToTheNewEden.WPF.Services.GamePreview;
using TheGuideToTheNewEden.WPF.Views.Windows;

// Run on an interactive Windows desktop with DWM enabled. Only manipulates the probe's own windows.
internal static class Program
{
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint h, int cmd);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint h, nint after, int x, int y, int w, int height, uint flags);
    [DllImport("user32.dll")] static extern int GetWindowLongW(nint h, int index);
    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint h, int flags);
    [DllImport("user32.dll")] static extern nint SendMessageW(nint h, int msg, nint w, nint l);
    static object Field(object instance, string name) =>
        instance.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(instance)!;
    static nint Handle(object instance) => (nint)Field(instance, "_hwnd");
    static nint Surface(GamePreviewWindow window) => Handle(Field(window, "_thumbnailOverlay"));

    static void Wait(int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
        Console.WriteLine("PASS " + message);
    }

    [STAThread]
    static void Main()
    {
        TheGuideToTheNewEden.Core.Config.AppDataPath = AppContext.BaseDirectory;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var source = new Window { Title = "Preview test", ShowActivated = false, ShowInTaskbar = false,
            Width = 320, Height = 180, Left = 0, Top = 0 };
        source.Show();
        var sourceHandle = new WindowInteropHelper(source).Handle;
        var foreground = GetForegroundWindow();
        using var keys = new GlobalHotkeyService(sourceHandle);
        var settings = new PreviewSetting { UseNativeThumbnailOverlay = true };
        using var manager = new PreviewWindowManager(settings, keys);
        try
        {
            for (int i = 0; i < 3; ++i)
            {
                var process = new ProcessInfo { MainWindowHandle = sourceHandle, WindowTitle = "Preview test" };
                var item = new PreviewItem { ShowPreviewWindow = true, WinX = 220 * i, WinY = 220,
                    WinW = 210, WinH = 120, HideOnForeground = i == 0, ShowIntelAlert = false, ShowCombatInfo = false };
                Check(manager.Start(process, item), "start " + i);
            }
            Wait(500);
            var windows = manager.Windows.Cast<GamePreviewWindow>().ToArray();
            var first = windows[0];
            var second = windows[1];
            var third = windows[2];
            Check(windows.All(w => IsWindowVisible(Surface(w))), "three native surfaces");
            Check(SendMessageW(Handle(first), 0x21, Handle(first), 0x02010001) == 3, "MA_NOACTIVATE");
            var frame = (UIElement)first.FindName("ThumbnailFrame");
            var down = new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,
                Environment.TickCount, System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.MouseDownEvent };
            frame.RaiseEvent(down);
            Check((bool)Field(first, "_activateCandidate"), "mouse down starts gesture");
            if (frame.IsMouseCaptured) frame.ReleaseMouseCapture();
            else frame.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice,
                Environment.TickCount) { RoutedEvent = UIElement.LostMouseCaptureEvent });
            Check(Field(first, "_gestureButton") == null && !(bool)Field(first, "_activateCandidate"), "clear interrupted gesture");
            manager.ApplyForeground(sourceHandle);
            Wait(200);
            ShowWindow(Surface(second), 0);
            SetWindowPos(Handle(third), -2, 0, 0, 0, 0, 0x13);
            Wait(2000);
            Check(!IsWindowVisible(Handle(first)) && !IsWindowVisible(Surface(first)), "foreground remains hidden");
            Check(IsWindowVisible(Surface(second)), "restore hidden native surface");
            Check((GetWindowLongW(Handle(third), -20) & 8) != 0, "restore topmost");
            for (int i = 0; i < 3; ++i)
            {
                SetWindowPos(Handle(third), -2, 0, 0, 0, 0, 0x13);
                Check((GetWindowLongW(Handle(third), -20) & 8) == 0, "inject lost topmost");
                Wait(1800);
                Check((GetWindowLongW(Handle(third), -20) & 8) != 0 && !first.IsVisible, "recover without showing hidden preview");
            }
            manager.ApplyForeground(0);
            Wait(300);
            Check(IsWindowVisible(Handle(first)) && IsWindowVisible(Surface(first)), "restore after switching away");
            ShowWindow(Handle(second), 0);
            SetWindowPos(Handle(third), 0, -30000, -30000, 0, 0, 0x15);
            var thumbnail = Field(Field(first, "_thumbnailOverlay"), "_thumbnail");
            thumbnail.GetType().GetMethod("Unregister")!.Invoke(thumbnail, null);
            Wait(2000);
            Check(IsWindowVisible(Handle(second)) && IsWindowVisible(Surface(second)), "restore hidden host");
            Check(MonitorFromWindow(Handle(third), 0) != 0, "recover offscreen");
            Check((bool)thumbnail.GetType().GetProperty("IsRegistered")!.GetValue(thumbnail)!, "register DWM again");
            settings.UseNativeThumbnailOverlay = false;
            Wait(300);
            Check(windows.All(w => (bool)Field(w, "_thumbnail").GetType().GetProperty("IsRegistered")!.GetValue(Field(w, "_thumbnail"))!), "legacy mode");
            Check(manager.RunningCount == 3 && GetForegroundWindow() == foreground, "running count and foreground unchanged");
        }
        finally
        {
            manager.Dispose();
            source.Close();
            app.Shutdown();
        }
    }
}
