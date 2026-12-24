using System.IO;
using System.Reflection;
using TheGuideToTheNewEden.WPF.Services;
using TheGuideToTheNewEden.WPF.Services.Settings;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Threading;
using TheGuideToTheNewEden.Core.Models.GamePreviews;
using TheGuideToTheNewEden.WPF.Services.GamePreview;
using TheGuideToTheNewEden.WPF.Views.Windows;

// Run on an interactive Windows desktop with DWM enabled. Only manipulates the probe's own windows.
internal static partial class Program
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

    // 真实窗口和 WPF 按下/抬起事件，注入相对位移，以免移动用户的系统鼠标。
    static void VerifyGestures(PreviewWindowManager manager, PreviewSetting settings, GamePreviewWindow[] windows)
    {
        var move = typeof(GamePreviewWindow).GetMethod("MoveGesture", BindingFlags.Instance | BindingFlags.NonPublic)!;
        void Button(GamePreviewWindow w, bool pressed, MouseButton button, int time)
        {
            var frame = (UIElement)w.FindName("ThumbnailFrame");
            frame.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, time, button)
                { RoutedEvent = pressed ? UIElement.MouseDownEvent : UIElement.MouseUpEvent });
        }

        settings.ActivateMouseButton = settings.DragMouseButton = 0;
        settings.SetForegroundWindowMode = 2;
        settings.SnapEnabled = true;
        var original = windows[0].Process.MainWindowHandle;
        var sources = new List<Window>();
        try
        {
            foreach (var w in windows)
            {
                var source = new Window { Title = $"Test {sources.Count}", ShowActivated = false,
                    ShowInTaskbar = false, Width = 320, Height = 180, Left = 0, Top = 0 };
                sources.Add(source);
                source.Show();
                w.Setting.HideOnForeground = false;
                w.Process.MainWindowHandle = new WindowInteropHelper(source).Handle;
                w.Recover();
            }
            Wait(500);
            var bounds = windows.Select(w => w.GetRect()).ToArray();
            var saved = windows.Select(w => (w.Setting.WinX, w.Setting.WinY)).ToArray();
            int activated = 0;
            for (int i = 0; i < 90; i++)
            {
                var w = windows[i % windows.Length];
                settings.DragMouseButton = i < 45 ? 0 : 1;
                if (i % 10 == 0) SendMessageW(Handle(w), 0x0010, 0, 0); // WM_CLOSE
                var t = Environment.TickCount;
                var scale = System.Windows.Media.VisualTreeHelper.GetDpi(w).DpiScaleX;
                Button(w, true, MouseButton.Left, t);
                if (settings.DragMouseButton == 0) move.Invoke(w, new object[] { (int)(scale * (4 + i % 12)), 2, t + 35 });
                if ((bool)Field(w, "_dragging")) throw new Exception("false drag");
                Button(w, false, MouseButton.Left, t + 55);
                if (GetForegroundWindow() == w.Process.MainWindowHandle) activated++;
                manager.ApplyForeground(w.Process.MainWindowHandle);
                Wait(30);
                for (int j = 0; j < windows.Length; j++)
                {
                    var v = windows[j];
                    if (!v.Process.Running || !v.Process.PreviewExpected || !manager.IsRunning(v.Process) ||
                        !IsWindowVisible(Handle(v)) || !IsWindowVisible(Surface(v)) ||
                        // 无标题栏窗口会随源窗口客户区比例调整高度。检查位置、宽度及实际可见面积。
                        v.GetRect().X != bounds[j].X || v.GetRect().Y != bounds[j].Y ||
                        v.GetRect().Width != bounds[j].Width || v.GetRect().Height <= 0 || saved[j] != (v.Setting.WinX, v.Setting.WinY))
                        throw new Exception($"at {i}, window {j} running={v.Process.Running} expected={v.Process.PreviewExpected} visible={IsWindowVisible(Handle(v))}/{IsWindowVisible(Surface(v))} bounds={bounds[j]}->{v.GetRect()} saved={saved[j]}->{v.Setting.WinX},{v.Setting.WinY}");
                }
            }
            Check(manager.RunningCount == windows.Length && activated == 90, $"90 rapid clicks, stable windows and stored positions, foreground matches {activated}/90");
            var first = windows[0];
            // 注入首次失败，重试仍调用真实的 SetForegroundWindow。
            var click = typeof(GamePreviewWindow).GetMethod("ActivateClickAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Task FailClick() => (Task)click.Invoke(first, new object[] { new Func<nint, bool>(_ => false) })!;
            void SetSource(int index)
            {
                sources[index].Activate();
                Wait(40);
                Check(GetForegroundWindow() == windows[index].Process.MainWindowHandle, $"source {index} active");
            }
            SetSource(1);
            var retry = FailClick();
            Check(!retry.IsCompleted && GetForegroundWindow() == windows[1].Process.MainWindowHandle, "failure does not retry inline");
            Wait(140);
            Check(retry.IsCompletedSuccessfully && GetForegroundWindow() == first.Process.MainWindowHandle, "retry after failure");
            SetSource(1);
            retry = FailClick();
            Button(windows[2], true, MouseButton.Left, Environment.TickCount);
            Wait(140);
            Check(retry.IsCompletedSuccessfully && GetForegroundWindow() == windows[1].Process.MainWindowHandle, "new press cancels earlier retry");
            Button(windows[2], false, MouseButton.Left, Environment.TickCount);
            SetSource(1);
            retry = FailClick();
            windows[1].ActivateSource();
            Wait(140);
            Check(retry.IsCompletedSuccessfully && GetForegroundWindow() == windows[1].Process.MainWindowHandle, "hotkey path cancels earlier retry");
            retry = FailClick();
            sources[2].Activate();
            Wait(140);
            Check(retry.IsCompletedSuccessfully && GetForegroundWindow() == windows[2].Process.MainWindowHandle, "foreground change wins");
            retry = FailClick();
            first.HideWindow();
            Wait(140);
            Check(retry.IsCompletedSuccessfully && GetForegroundWindow() == windows[2].Process.MainWindowHandle, "hidden preview cannot retry");
            first.ShowWindow();
            Wait(100);
            settings.DragMouseButton = 0;
            settings.SnapEnabled = false;
            int start = Environment.TickCount;
            Button(first, true, MouseButton.Left, start);
            move.Invoke(first, new object[] { (int)Math.Ceiling(10 * System.Windows.Media.VisualTreeHelper.GetDpi(first).DpiScaleX), 0, start + 250 });
            var frame = (UIElement)first.FindName("ThumbnailFrame");
            Check((bool)Field(first, "_dragging") && first.Setting.WinX == saved[0].WinX, "held drag, deferred save");
            frame.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, start + 260) { RoutedEvent = UIElement.LostMouseCaptureEvent });
            Check(first.GetRect() == bounds[0], "lost capture rolls back");
            Button(first, true, MouseButton.Left, start + 300);
            move.Invoke(first, new object[] { 70, 0, start + 320 });
            Button(first, false, MouseButton.Left, start + 330);
            Check(first.Setting.WinX == bounds[0].X + 70, "fast deliberate drag commits");
            settings.DragMouseButton = 1;
            Button(first, true, MouseButton.Left, start + 400);
            Check(!(bool)Field(first, "_dragCandidate"), "split left click cannot drag");
            Button(first, false, MouseButton.Left, start + 410);
            Button(first, true, MouseButton.Right, start + 420);
            move.Invoke(first, new object[] { -70, 0, start + 430 });
            Button(first, false, MouseButton.Right, start + 440);
            Check(first.GetRect() == bounds[0], "right drag");
        }
        finally
        {
            foreach (var w in windows) w.Process.MainWindowHandle = original;
            foreach (var source in sources) source.Close();
        }
    }

    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--client") { Client(args[1]); return; }
        TheGuideToTheNewEden.Core.Config.AppDataPath = AppContext.BaseDirectory;
        var root = Directory.CreateTempSubdirectory("PreviewGesture-");
        typeof(DataPathService).GetProperty("Current")!.SetValue(null, root.FullName);
        var config = root.CreateSubdirectory("Configs");
        var path = Path.Combine(config.FullName, "GamePreviewSetting.json");
        var load = typeof(GamePreviewSettingService).GetMethod("Load", BindingFlags.Static | BindingFlags.NonPublic)!;
        PreviewSetting Read() => (PreviewSetting)load.Invoke(null, null)!;
        Check(Read() is { ActivateMouseButton: 0, DragMouseButton: 1 }, "new WPF defaults");
        File.WriteAllText(path, "{}");
        Check(Read() is { ActivateMouseButton: 0, DragMouseButton: 0 }, "legacy missing keys");
        File.WriteAllText(path, """{"ActivateMouseButton":1,"DragMouseButton":0}""");
        Check(Read() is { ActivateMouseButton: 1, DragMouseButton: 0 }, "existing custom keys");
        File.Delete(path);
        config.Delete();
        root.Delete();
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        if (args.Contains("--stress")) { Stress(args.Contains("--local")); return; }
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
                var item = new PreviewItem { ShowPreviewWindowMode = i % 2, ShowPreviewWindow = true, WinX = 220 * i, WinY = 220,
                    WinW = 210, WinH = 120, HideOnForeground = i == 0, ShowIntelAlert = false, ShowCombatInfo = false };
                Check(manager.Start(process, item), "start " + i);
            }
            Wait(500);
            var windows = manager.Windows.Cast<GamePreviewWindow>().ToArray();
            int previewActivations = 0;
            foreach (var preview in windows) preview.Activated += (_, _) => previewActivations++;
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
            Check(previewActivations == 0, "no preview activated during recovery");
            Check(manager.RunningCount == 3 && GetForegroundWindow() == foreground,
                $"recovery preserves focus {foreground}->{GetForegroundWindow()}");
            SendMessageW(Handle(second), 0x0112, 0xF060, 0);
            Wait(100);
            Check(manager.IsRunning(second.Process) && second.Process.PreviewExpected, "unexpected SC_CLOSE preserves enabled state");
            VerifyGestures(manager, settings, windows);
            Check(previewActivations == 0, "no preview activated during clicks");
            settings.UseNativeThumbnailOverlay = false;
            Wait(300);
            Check(windows.All(w => (bool)Field(w, "_thumbnail").GetType().GetProperty("IsRegistered")!.GetValue(Field(w, "_thumbnail"))!), "legacy mode");

            using (var vm = new TheGuideToTheNewEden.WPF.ViewModels.GamePreview.GamePreviewViewModel())
            {
                // 模拟进程仍存活，但连续四次找不到主窗口。
                var keyword = "PreviewMissing" + Guid.NewGuid().ToString("N");
                vm.Setting.ProcessKeywords = keyword;
                var client = new ProcessInfo { Process = System.Diagnostics.Process.GetCurrentProcess(),
                    ProcessId = Environment.ProcessId, ProcessName = keyword, WindowTitle = "EVE - Probe",
                    MainWindowHandle = sourceHandle };
                vm.Processes.Add(client);
                var registry = (PreviewWindowManager)Field(vm, "_manager");
                Check(registry.Start(client, new PreviewItem { Name = "Probe", ShowPreviewWindow = false }), "start scan probe");
                for (int round = 0; round < 4; round++)
                {
                    var task = vm.RefreshAsync();
                    while (!task.IsCompleted) Wait(10);
                    task.GetAwaiter().GetResult();
                }
                Check(vm.Processes.Contains(client) && client.MissingTicks == 4 && client.Running && client.PreviewExpected,
                    "live client retained after four missing scans");
                vm.StopAll();
                Check(!client.PreviewExpected && !client.Running, "stop all clears expectation");
            }
            manager.Stop(second.Process, byUser: true);
            Wait(500);
            Check(!second.Process.PreviewExpected && !second.Process.Running && manager.RunningCount == 2, "explicit stop remains stopped");
        }
        finally
        {
            manager.Dispose();
            source.Close();
            app.Shutdown();
        }
    }
}
