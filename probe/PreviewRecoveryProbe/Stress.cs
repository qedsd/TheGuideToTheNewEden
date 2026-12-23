using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TheGuideToTheNewEden.Core.Models.GamePreviews;
using TheGuideToTheNewEden.WPF.Services.GamePreview;
using TheGuideToTheNewEden.WPF.Views.Windows;

internal static partial class Program
{
    private static Window MakeSource(int index) => new()
    {
        Title = $"Preview stress {index}", ShowActivated = false, ShowInTaskbar = false,
        Width = 290, Height = 160, Left = 20 + index * 12, Top = 10,
        Background = new SolidColorBrush(Color.FromRgb((byte)(20 * index), 110, 150)),
        Content = new System.Windows.Controls.TextBlock { Text = $"Client {index}", FontSize = 24 }
    };

    private static void Client(string index)
    {
        var app = new Application();
        var source = MakeSource(int.Parse(index));
        source.Show();
        Console.WriteLine(new WindowInteropHelper(source).Handle.ToInt64());
        Console.Out.Flush();
        // Parent closes stdin on completion or exit.
        _ = Task.Run(() => { Console.ReadLine(); app.Dispatcher.BeginInvoke(new Action(app.Shutdown)); });
        app.Run();
    }

    // --stress starts ten independent processes. --local controls for cross-process focus rules.
    private static void Stress(bool local)
    {
        var clients = new List<Process>();
        var localWindows = new List<Window>();
        var windows = new List<GamePreviewWindow>();
        var settings = new PreviewSetting { UseNativeThumbnailOverlay = true, SnapEnabled = true, ActivateMouseButton = 0 };
        using var keys = new GlobalHotkeyService(0);
        using var manager = new PreviewWindowManager(settings, keys);
        var mode = local ? "local" : "process";
        using var csv = new StreamWriter($"stress-{mode}.csv") { AutoFlush = true };
        csv.WriteLine("click,dragButton,target,before,immediate,afterInterval,final,ms,hidden,disabled,moved,previewActivations");
        int steals = 0, hidden = 0, disabled = 0, moved = 0, immediateMiss = 0, late = 0, failed = 0, lost = 0;
        try
        {
            var scale = VisualTreeHelper.GetDpi(new System.Windows.Controls.Border()).DpiScaleX;
            for (int i = 0; i < 10; i++)
            {
                nint handle;
                int pid;
                if (local)
                {
                    var source = MakeSource(i);
                    localWindows.Add(source);
                    source.Show();
                    handle = new WindowInteropHelper(source).Handle;
                    pid = Environment.ProcessId;
                }
                else
                {
                    var client = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "PreviewRecoveryProbe.exe"), $"--client {i}")
                    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true })!;
                    clients.Add(client);
                    handle = (nint)long.Parse(client.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult()!);
                    pid = client.Id;
                }
                var process = new ProcessInfo { ProcessId = pid, MainWindowHandle = handle, WindowTitle = $"EVE - Stress{i}" };
                var item = new PreviewItem { ShowPreviewWindow = true, ShowPreviewWindowMode = i % 2,
                    WinX = 195 * (i % 5), WinY = (int)(200 * scale) + 145 * (i / 5), WinW = 185, WinH = 120,
                    HideOnForeground = false, ShowIntelAlert = false, ShowCombatInfo = false };
                if (!manager.Start(process, item)) throw new Exception("start failed");
                var preview = (GamePreviewWindow)manager.Find(process)!;
                preview.Activated += (_, _) => steals++;
                windows.Add(preview);
            }
            Wait(1000);
            var bounds = windows.Select(w => w.GetRect()).ToArray();
            var move = typeof(GamePreviewWindow).GetMethod("MoveGesture", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var watch = Stopwatch.StartNew();
            for (int i = 0; i < 1000; i++)
            {
                var start = watch.ElapsedMilliseconds;
                var w = windows[(i * 7) % 10];
                var target = w.Process.MainWindowHandle;
                settings.DragMouseButton = i < 500 ? 0 : 1;
                var frame = (UIElement)w.FindName("ThumbnailFrame");
                var before = GetForegroundWindow();
                var t = Environment.TickCount;
                frame.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, t, MouseButton.Left) { RoutedEvent = UIElement.MouseDownEvent });
                if (i < 500) move.Invoke(w, new object[] { (int)(VisualTreeHelper.GetDpi(w).DpiScaleX * (4 + i % 12)), 2, t + 8 });
                frame.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, t + 12, MouseButton.Left) { RoutedEvent = UIElement.MouseUpEvent });
                var first = GetForegroundWindow();
                if (first != target) immediateMiss++;
                Wait(22);
                var next = GetForegroundWindow();
                if (next != target)
                {
                    late++;
                    if (first == target) lost++;
                    Wait(100);
                }
                var last = GetForegroundWindow();
                if (last != target) failed++;
                manager.ApplyForeground(last);
                int h = 0, d = 0, m = 0;
                for (int j = 0; j < windows.Count; j++)
                {
                    var v = windows[j];
                    if (!v.Process.Running || !v.Process.PreviewExpected || !manager.IsRunning(v.Process)) d++;
                    var layer = Field(v, "_thumbnailOverlay");
                    if (layer == null || !IsWindowVisible(Handle(v)) || !IsWindowVisible(Handle(layer)) ||
                        MonitorFromWindow(Handle(v), 0) == 0 || (GetWindowLongW(Handle(v), -20) & 8) == 0 ||
                        !(bool)layer.GetType().GetMethod("HasValidSource")!.Invoke(layer, new object[]{v.Process.MainWindowHandle})!) h++;
                    var rect = v.GetRect();
                    if (rect.X != bounds[j].X || rect.Y != bounds[j].Y) m++;
                }
                hidden += h; disabled += d; moved += m;
                csv.WriteLine($"{i+1},{settings.DragMouseButton},{target},{before},{first},{next},{last},{watch.ElapsedMilliseconds-start},{h},{d},{m},{steals}");
                if ((i+1)%100==0) Console.WriteLine($"{mode} n={i+1} elapsed={watch.Elapsed.TotalSeconds:F1} immediateMiss={immediateMiss} late={late} lost={lost} failed={failed} hidden={hidden} disabled={disabled} moved={moved} steals={steals}");
            }
            if (failed + hidden + disabled + moved + steals > 0) Environment.ExitCode = 1;
        }
        finally
        {
            manager.Dispose();
            foreach (var window in localWindows) window.Close();
            foreach (var client in clients) { client.StandardInput.Close(); client.Dispose(); }
        }
    }
}

