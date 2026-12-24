using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TheGuideToTheNewEden.Core.Models.GamePreviews;
using TheGuideToTheNewEden.WPF.Helpers.Interop;
using TheGuideToTheNewEden.WPF.Services.GamePreview;
using TheGuideToTheNewEden.WPF.Services.GamePreview.Overlay;

namespace TheGuideToTheNewEden.WPF.Views.Windows;

/// <summary>
/// 多开预览窗口：把源 EVE 客户端用 <b>DWM 缩略图</b>实时合成进本窗口的内容区，不做抓图、不走 IPC。
/// <para>
/// 两种显示样式（<see cref="PreviewItem.ShowPreviewWindowMode"/>）：
/// <list type="bullet">
///   <item><b>0 带标题栏</b>：就是"普通 WPF-UI 窗口"——标准 <c>ui:TitleBar</c>（与主窗口/频道预警小窗同款），
///         游戏画面只占内容区；标题栏高度比默认略小。</item>
///   <item><b>1 无标题栏</b>：彩色细名称条（颜色取设置里的"名称条颜色"），画面占满其余区域。</item>
/// </list>
/// 与 WinUI 版的架构差异：不使用透明窗口（画面淡化由 DWM 缩略图自身的 opacity 控制，标题栏/边框始终实色）；
/// 窗口位置尺寸全部以物理像素经 Win32 读写；窗口带
/// <c>WS_EX_NOACTIVATE</c>，显示/点击都不抢游戏焦点。
/// </para>
/// <para>
/// <b>窗口尺寸锁定游戏客户区比例</b>：画面所在区域的尺寸会被自动校正为与"游戏客户区"同比例
/// （尺寸里的标题栏/名称条/高亮边距等固定装饰由窗口自己补足），因此画面始终铺满内容区、不出现黑边。
/// 校正在"尺寸稳定后"执行一次（防抖定时器 + 重入保护），可调维度按显示样式区分：
/// 样式 0 保持窗口高度、反算客户区宽度，样式 1 保持宽度、反算高度。想要别的比例就改游戏窗口的宽高比。
/// <para>
/// 每项的 <see cref="PreviewItem.LockAspectRatio"/> 默认打开；关掉后拖拽/滚轮缩放不再反算另一条边，
/// 窗口可以自由改成任意宽高比，画面也会拉伸铺满整个窗口（不再按源比例留边）。
/// </para>
/// </summary>
public sealed partial class GamePreviewWindow : Wpf.Ui.Controls.FluentWindow, IPreviewWindow
{
    /// <summary><c>WM_SIZING</c> 的载荷（只需用到矩形与拖动边）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct RECT32
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    /// <summary><c>WM_GETMINMAXINFO</c> 的载荷（只用到最小跟踪尺寸，见 OnWindowMessage）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT32 ptReserved;
        public POINT32 ptMaxSize;
        public POINT32 ptMaxPosition;
        public POINT32 ptMinTrackSize;
        public POINT32 ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT32
    {
        public int X;
        public int Y;
    }

    /// <summary>
    /// 预览窗尺寸下限（物理像素）：跟随系统窗口最小尺寸（WPF <c>SystemParameters.MinimumWindowWidth</c>，
    /// 当前系统为 136 DIP × 37.6 DIP），而不是以前的 1px。
    /// 这样 Win32 窗口与 WPF 布局使用同一个下限，不会再出现“Win32 被压到 110px、WPF 布局仍是 136 DIP”的对账死循环。
    /// </summary>
    private int MinPreviewWidthPx => Math.Max(
        1,
        (int)Math.Ceiling(SystemParameters.MinimumWindowWidth * VisualTreeHelper.GetDpi(this).DpiScaleX));

    private int MinPreviewHeightPx => Math.Max(
        1,
        (int)Math.Ceiling(SystemParameters.MinimumWindowHeight * VisualTreeHelper.GetDpi(this).DpiScaleY));
    private const int SharedDragDelayMs = 150;
    private const double SharedDragDip = 8;
    private const double FastDragDip = 20;

    /// <summary>
    /// 尺寸校正的死区（物理像素）。校正的基准量全是 Win32 整数矩形，因此收敛是精确的
    /// （数值验证：100%/125%/150%/200% 缩放下都是一轮到位、残余不足 1px）；
    /// 留 2px 只是为了不因无关的偶发取整差反复下发尺寸。
    /// </summary>
    private const int AspectTolerance = 2;

    /// <summary>尺寸稳定多久之后再做比例校正（毫秒）。</summary>
    private const int AspectCorrectionDelayMs = 80;

    /// <summary>轮询"源窗口是否最小化"的间隔（毫秒）。</summary>
    private const int MinimizeWatchIntervalMs = 300;

    /// <summary>角色名"跟随缩放"的基准窗口宽度（物理像素）：窗口等于这个宽度时字号就是设置值。</summary>
    private const int NameOverlayReferenceWidth = 960;

    /// <summary>"跟随缩放"的字号上限倍率，避免窗口拉得很大时角标大到离谱。</summary>
    private const double MaxNameOverlayScale = 4d;

    private PreviewThumbnailSurface? _thumbnailOverlay;
    private readonly DwmThumbnail _thumbnail = new();
    private readonly PreviewSetting _globalSetting;

    private bool UseNativeOverlay => _globalSetting.UseNativeThumbnailOverlay;

    /// <summary>拖动时用于吸附的其它预览窗矩形（由管理器提供，排除自己）。</summary>
    private readonly Func<IReadOnlyList<NativeMethods.RECT>>? _snapTargets;

    /// <summary>本次拖动内的吸附状态（贴住一条边后可沿边滑动）。</summary>
    private readonly PreviewSnapSession _snapSession = new();

    /// <summary>尺寸稳定后做一次比例校正的防抖定时器。</summary>
    private readonly DispatcherTimer _aspectCorrectionTimer;

    /// <summary>轮询"源窗口是否最小化"的定时器（最小化时隐藏缩略图，避免残留快照）。</summary>
    private readonly DispatcherTimer _minimizeWatchTimer;

    private IntPtr _hwnd;

    private bool _stopped;
    private bool _isShowing;
    private bool _isHighlighted;

    /// <summary>源窗口（游戏客户端）当前是否在前台；只用于角色名底色的高亮，与边框高亮开关无关。</summary>
    private bool _isSourceForeground;

    /// <summary>比例校正期间为 true，避免"校正 → 布局回调 → 再校正"的自我循环。</summary>
    private bool _applyingAspectCorrection;

    /// <summary>最近一次观察到的"源窗口已最小化"状态。</summary>
    private bool _sourceMinimized;
    private bool _hiddenByPolicy;
    private long _nextHealthCheck;
    private long _nextRecoveryLog;
    private bool _refreshAfterClick;

    /// <summary>最近一次观察到的源窗口客户区尺寸（用于发现游戏侧改分辨率/窗口比例变化）。</summary>
    private int _lastSourceWidth;

    private int _lastSourceHeight;

    /// <summary>用户正在拖动/缩放窗口（系统模态循环 WM_ENTERSIZEMOVE 期间）——此时不做兜底校正，免得打架。</summary>
    private bool _inSizeMove;

    /// <summary>正在走关闭窗口流程：此时不能再对任何窗口调用 Close()。</summary>
    private bool _closing;

    /// <summary>左上角角色名叠加窗（必须在预览窗口之上，见 <see cref="CreateNameOverlay"/>）。</summary>
    private PreviewNameOverlayWindow? _nameOverlay;

    /// <summary>
    /// 阶段 355：该预览窗对应角色的名字（与"频道预警"会话的 Listener 同名），
    /// 叠加层的 provider 用它来取数据。标题解析不出时回退到配置里的角色名。
    /// </summary>
    private string? _overlayCharacter;

    /// <summary>叠加层刷新是否有排队中 / 是否有新变化（情报连发时合并成一次重排）。</summary>
    private bool _overlayRefreshQueued;

    private bool _overlayDirty;

    /// <summary>最近一次摆放后叠加窗的屏幕矩形（物理像素），用于判断光标是否落在它上面。</summary>
    private NativeMethods.RECT _overlayRect;

    /// <summary>光标当前是否在叠加窗上（由预览窗的鼠标消息推断：叠加窗本身鼠标穿透）。</summary>
    private bool _overlayPointerInside;

    /// <summary>悬停详情是否已展开。</summary>
    private bool _overlayDetailsVisible;

    /// <summary>最近一次刷新的叠加行（悬停详情的来源）。</summary>
    private IReadOnlyList<PreviewOverlayItem> _overlayRows = [];

    /// <summary>悬停延时：光标在叠加区域停留一小会儿才展开详情，避免划过去就弹。</summary>
    private readonly DispatcherTimer _overlayHoverTimer;

    private bool _dragCandidate;
    private bool _dragging;
    /// <summary>阶段 345：本次手势是否由“激活键”发起（松开且未拖动则激活）。</summary>
    private bool _activateCandidate;
    /// <summary>阶段 345：本次手势按下的鼠标键（左/右由全局设置决定）。</summary>
    private MouseButton? _gestureButton;
    private int _gestureStartTime;
    private DpiScale _gestureDpi;
    private NativeMethods.POINT _dragStartCursor;
    private NativeMethods.RECT _dragStartRect;

    private bool _thumbnailUpdateQueued;

    /// <summary>阶段 346：首帧布局完成、窗口位置尺寸已可信（之前不把矩形写回配置）。</summary>
    private bool _boundsReady;

    /// <summary>阶段 346：程序化摆放窗口期间禁止回写（Start/换绑恢复/比例校正）。</summary>
    private int _boundsPersistLock;

    // 尺寸对账告警去重：同一组“布局/实际”尺寸只报一次，避免窄窗口时 300ms 刷屏。
    private int _lastStaleLayoutWidth = -1;
    private int _lastStaleLayoutHeight = -1;
    private int _lastStaleClientWidth = -1;
    private int _lastStaleClientHeight = -1;

    public ProcessInfo Process { get; private set; }

    public PreviewItem Setting { get; private set; }

    public bool IsShowing => _isShowing;

    public event Action<PreviewItem>? SettingChanged;

    public event Action<PreviewItem>? StopRequested;

    internal GamePreviewWindow(
        ProcessInfo process,
        PreviewItem setting,
        PreviewSetting globalSetting,
        Func<IReadOnlyList<NativeMethods.RECT>>? snapTargets = null)
    {
        Process = process;
        Setting = setting;
        _globalSetting = globalSetting;
        _snapTargets = snapTargets;
        _globalSetting.PropertyChanged += GlobalSetting_PropertyChanged;

        InitializeComponent();

        _hwnd = new WindowInteropHelper(this).EnsureHandle();

        _aspectCorrectionTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(AspectCorrectionDelayMs),
        };
        _aspectCorrectionTimer.Tick += OnAspectCorrectionTick;

        _minimizeWatchTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(MinimizeWatchIntervalMs),
        };
        _minimizeWatchTimer.Tick += MinimizeWatchTick;

        TitleBar.CloseClicked += (_, _) =>
        {
            if (_stopped) return;
            Core.Log.Info($"[多开] 标题栏主动关闭 pid={Process.ProcessId} hwnd={_hwnd}");
            StopRequested?.Invoke(Setting);
        };
        PreviewMouseWheel += OnPreviewMouseWheel;
        AttachDragHandlers(ThumbnailFrame);

        // 阶段 355：叠加层（角色名下方的信息行）——provider 报告某角色内容变了就刷新，
        // 单项设置里的开关变化也要立即生效。
        PreviewOverlayHub.Current.Changed += OnOverlayChanged;
        Setting.PropertyChanged += Setting_PropertyChanged;

        // 阶段 390：预览窗一出现，就尝试把该角色的频道预警 / 日志监控拉起来（失败静默）
        TryAutoStartMonitors();

        // 阶段 356：悬停显示预警详情。叠加窗鼠标穿透收不到 hover，只能由本窗（鼠标落在它下面的预览窗）
        // 按光标位置判断，再让叠加窗在信息行下方展开详情。
        _overlayHoverTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(350),
        };
        _overlayHoverTimer.Tick += OnOverlayHoverTick;
        MouseMove += OnOverlayHoverMove;
        MouseLeave += OnOverlayHoverLeave;
    }

    // ---------- 生命周期 ----------

    /// <summary>
    /// WPF-UI 的窗口外观在 SourceInitialized 阶段设置，所以扩展样式必须在 base 之后再加，
    /// 否则会被覆盖掉。
    /// </summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        // EnsureHandle() 会在内部触发本方法，因此构造里那次赋值要等本方法返回才生效——
        // 这里再取一次（EnsureHandle 幂等），保证后续 Win32 调用拿到的句柄有效。
        _hwnd = new WindowInteropHelper(this).EnsureHandle();

        ApplyWindowStyles();
        EnsureTransparentClientArea();

        // 用鼠标拖边框改尺寸时，在 WM_SIZING 里把"另一条边"改写成同游戏客户区比例所需的长度。
        // 注意：这里只改写消息里的矩形、**不调用 SetWindowPos**，所以不存在
        // "改尺寸 → 又收到尺寸消息 → 再改尺寸"的自循环（那个坑见 REFACTORING 阶段 44）。
        HwndSource.FromHwnd(_hwnd)?.AddHook(OnWindowMessage);
    }

    /// <summary>
    /// 让客户区"可以透明"：把窗口背景与 WPF 合成目标的底色都设成透明，再让 DWM 把客户区当玻璃处理
    /// （<see cref="NativeMethods.EnableTransparentClientArea"/>）。画面区因此能透出预览窗口后面的游戏窗口，
    /// 也就是"不透明度"设置真正生效的方式。
    /// <para>
    /// 三件事缺一不可（少一件都表现为"画面区既不透明也不透出后面的窗口，只是整体泛白"——实测踩过）：
    /// ① DWM 侧：<c>DwmExtendFrameIntoClientArea(-1)</c> 把玻璃框铺满客户区（**这一步才是开关**，
    ///    只调 <c>DwmEnableBlurBehindWindow</c> 没有任何效果）；
    /// ② WPF 侧：窗口 <c>Background</c> 必须是透明——WPF-UI 的 <c>FluentWindow</c> 会把它设成主题底色
    ///    （浅色主题就是白），XAML 里写 <c>Background="Transparent"</c> 会被覆盖，所以这里每次重新按回来；
    /// ③ 合成目标 <c>CompositionTarget.BackgroundColor</c> 也必须是透明（默认不是）。
    /// </para>
    /// <para>
    /// WPF-UI 在显示窗口时会再调整一次窗口外观，所以 <see cref="Start"/> / <see cref="ShowWindow"/>
    /// 里各补一次；调用幂等且很轻。
    /// </para>
    /// </summary>
    private void EnsureTransparentClientArea()
    {
        if (_hwnd == IntPtr.Zero)
        {
            return;
        }

        ApplyWpfMinimumSize();

        if (!ReferenceEquals(Background, Brushes.Transparent))
        {
            Background = Brushes.Transparent;
        }

        if (HwndSource.FromHwnd(_hwnd)?.CompositionTarget is { } target
            && target.BackgroundColor != Colors.Transparent)
        {
            target.BackgroundColor = Colors.Transparent;
        }

        NativeMethods.EnableTransparentClientArea(_hwnd);
    }

    /// <summary>
    /// 把 WPF 的 MinWidth/MinHeight 对齐到系统窗口下限，而不是 0。
    /// 0 绕不过 WPF 的硬下限，反而会和 Win32 的实际尺寸形成长期不一致；对齐后两套尺寸口径一致。
    /// </summary>
    private void ApplyWpfMinimumSize()
    {
        var minWidth = SystemParameters.MinimumWindowWidth;
        var minHeight = SystemParameters.MinimumWindowHeight;

        if (Math.Abs(MinWidth - minWidth) > 0.1)
        {
            MinWidth = minWidth;
        }

        if (Math.Abs(MinHeight - minHeight) > 0.1)
        {
            MinHeight = minHeight;
        }
    }

    private IntPtr OnWindowMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_GETMINMAXINFO = 0x0024;
        const int WM_ENTERSIZEMOVE = 0x0231;
        const int WM_EXITSIZEMOVE = 0x0232;
        const int WM_SIZING = 0x0214;
        const int WM_MOVE = 0x0003;

        if (_stopped)
        {
            return IntPtr.Zero;
        }

        try
        {
            // 允许点击继续传递，但不让预览窗成为前台窗口。
            const int WM_CLOSE = 0x0010, WM_SYSCOMMAND = 0x0112, SC_CLOSE = 0xF060;
            if (msg == WM_CLOSE || (msg == WM_SYSCOMMAND && (wParam.ToInt64() & 0xFFF0) == SC_CLOSE))
                Core.Log.Debug($"[多开] 收到关闭消息 msg=0x{msg:X} pid={Process.ProcessId} hwnd={hwnd} foreground={NativeMethods.GetForegroundWindow()}");

            const int WM_MOUSEACTIVATE = 0x0021;
            if (msg == WM_MOUSEACTIVATE)
            {
                handled = true;
                return new IntPtr(3); // MA_NOACTIVATE
            }

            if (msg == WM_MOVE)
            {
                // 原生画面层是独立顶层窗口，移动主窗口时要立即跟随（只在 WM_MOVE 里同步位置）。
                UpdateThumbnailDestination();
                return IntPtr.Zero;
            }

            if (msg == WM_ENTERSIZEMOVE)
            {
                // 用户开始拖动/缩放：期间不做兜底校正（拖动本身在 WM_SIZING 里锁比例）
                _inSizeMove = true;
                return IntPtr.Zero;
            }

            if (msg == WM_EXITSIZEMOVE)
            {
                _inSizeMove = false;
                // 拖动结束：对一次账并校正比例（拖动期间比例的精度由 WM_SIZING 保证，这里兜住残余）
                SyncLayoutSizeIfStale();
                ScheduleAspectCorrection();
                return IntPtr.Zero;
            }

            if (msg == WM_GETMINMAXINFO)
            {
                // 预览浮窗不接受系统默认的最小拖拽尺寸，而是统一使用"系统最小窗口尺寸 + 当前画面比例"：
                // 锁比例时宽度下限 136 DIP 对应的高度也要一起抬高，避免只卡宽度把画面压扁。
                var info = Marshal.PtrToStructure<MINMAXINFO>(lParam);
                var min = GetMinimumWindowSize();
                info.ptMinTrackSize.X = min.Width;
                info.ptMinTrackSize.Y = min.Height;
                Marshal.StructureToPtr(info, lParam, true);
                handled = true;
                return IntPtr.Zero;
            }

            if (msg == WM_SIZING)
            {
                var rect = Marshal.PtrToStructure<RECT32>(lParam);
                var locked = LockClientAspect(rect, wParam.ToInt32());
                if (locked is { } target)
                {
                    rect = target;
                    Marshal.StructureToPtr(rect, lParam, true);
                }
            }
        }
        catch (Exception ex)
        {
            // 钩子里抛异常会打断窗口消息处理，这里只记录、放行
            Core.Log.Error(ex);
        }

        return IntPtr.Zero;
    }

    /// <summary>
    /// 把拖动中的窗口矩形改写成"画面区域仍与游戏客户区同比例"的矩形；无需调整时返回 null。
    /// <para>
    /// 用户拖动哪条边就以哪条边为准：左右边 → 固定宽度、按比例反算高度；上下边 → 固定高度、反算宽度；
    /// 角 → 固定宽度、反算高度（与左右边一致）。这样鼠标始终控制他正在拖的那条边。
    /// </para>
    /// </summary>
    private RECT32? LockClientAspect(RECT32 rect, int edge)
    {
        // 用户关掉"锁定画面比例"后，拖拽边框就是自由改变宽高，不做任何反算
        if (!Setting.LockAspectRatio)
        {
            return null;
        }

        // WM_SIZING 的 wParam：1 左 / 2 右 / 3 上 / 4 左上 / 5 右上 / 6 下 / 7 左下 / 8 右下
        const int WMSZ_LEFT = 1;
        const int WMSZ_TOP = 3;
        const int WMSZ_TOPLEFT = 4;
        const int WMSZ_TOPRIGHT = 5;
        const int WMSZ_BOTTOM = 6;
        const int WMSZ_BOTTOMLEFT = 7;

        var proposedWidth = rect.Right - rect.Left;
        var proposedHeight = rect.Bottom - rect.Top;
        if (proposedWidth <= 0 || proposedHeight <= 0)
        {
            return null;
        }

        // 源窗口最小化时它的客户区是"任务栏缩略图"那种又宽又扁的小矩形，
        // 拿它当比例依据会把预览窗压扁；此时不锁定比例，等还原后再算
        if (IsSourceMinimized())
        {
            return null;
        }

        if (!NativeMethods.GetWindowRect(_hwnd, out var window)
            || !NativeMethods.GetClientRect(_hwnd, out var client)
            || client.Width <= 0
            || client.Height <= 0
            || !TryGetSourceSize(out var sourceWidth, out var sourceHeight))
        {
            return null;
        }

        var padding = GetHighlightPadding();
        var paddingWidth = (int)Math.Round(padding.Horizontal);
        var paddingHeight = (int)Math.Round(padding.Vertical);
        var chromeHeight = GetChromeHeight();
        var aspect = (double)sourceWidth / sourceHeight;

        // 以用户正在拖的那条边为准，另一条边按比例反算。
        // 注意用**proposed（用户给出的新值）**而不是 GetClientRect 里的旧客户区：
        // 用旧值的话拖动期间另一条边不动、画面区比例跑偏（留边处是透明的，
        // 看起来就是"上下/左右出现透明背景"），要等拖动结束后的防抖校正才补回来。
        int width;
        int height;
        var draggingVertical = edge is WMSZ_TOP or WMSZ_BOTTOM;
        if (draggingVertical)
        {
            height = proposedHeight;
            var areaHeight = Math.Max(1, height - chromeHeight - paddingHeight);
            width = (int)Math.Round(areaHeight * aspect) + paddingWidth;
        }
        else
        {
            width = proposedWidth;
            var areaWidth = Math.Max(1, width - paddingWidth);
            height = (int)Math.Round(areaWidth / aspect) + paddingHeight + chromeHeight;
        }

        // 夹进工作区时按"窗口尺寸自身的比例"收缩——那就是最终要维持的比例
        var (clampedWidth, clampedHeight) = ClampToWorkArea(width, height);
        if (Math.Abs(clampedWidth - proposedWidth) <= AspectTolerance && Math.Abs(clampedHeight - proposedHeight) <= AspectTolerance)
        {
            return null;
        }

        // 只动"用户没拖的那两条边"：拖左边/上边时锚点在右/下，反之锚点在左/上
        var anchorRight = edge is WMSZ_LEFT or WMSZ_TOPLEFT or WMSZ_BOTTOMLEFT;
        var anchorBottom = edge is WMSZ_TOP or WMSZ_TOPLEFT or WMSZ_TOPRIGHT;

        var result = new RECT32 { Left = rect.Left, Top = rect.Top, Right = rect.Right, Bottom = rect.Bottom };
        if (anchorRight)
        {
            result.Left = result.Right - clampedWidth;
        }
        else
        {
            result.Right = result.Left + clampedWidth;
        }

        if (anchorBottom)
        {
            result.Top = result.Bottom - clampedHeight;
        }
        else
        {
            result.Bottom = result.Top + clampedHeight;
        }

        return result;
    }

    /// <summary>
    /// 当前窗口允许的最小物理尺寸。锁比例时不能只卡宽度：
    /// 例如无标题栏 16:9，最小宽度 136px 对应最小高度约 77px；标题栏样式还要加上 28px 标题栏。
    /// 这样 WM_GETMINMAXINFO、SetSize、比例校正和拖动共用同一套下限，不会把 110×62 单独夹成 136×62。
    /// </summary>
    private (int Width, int Height) GetMinimumWindowSize()
    {
        var minWidth = MinPreviewWidthPx;
        var minHeight = MinPreviewHeightPx;

        if (!Setting.LockAspectRatio
            || IsSourceMinimized()
            || !TryGetSourceSize(out var sourceWidth, out var sourceHeight)
            || sourceWidth <= 0
            || sourceHeight <= 0)
        {
            return (minWidth, minHeight);
        }

        var padding = GetHighlightPadding();
        var paddingWidth = (int)Math.Round(padding.Horizontal);
        var paddingHeight = (int)Math.Round(padding.Vertical);
        var chromeHeight = GetChromeHeight();
        var aspect = (double)sourceWidth / sourceHeight;
        var areaWidth = Math.Max(1, minWidth - paddingWidth);
        var aspectHeight = (int)Math.Round(areaWidth / aspect) + paddingHeight + chromeHeight;
        return (minWidth, Math.Max(minHeight, aspectHeight));
    }

    /// <summary>把尺寸夹进"当前窗口所在显示器的工作区"，保持自身比例，避免按比例放大后跑出屏幕。</summary>
    private (int Width, int Height) ClampToWorkArea(int width, int height)
    {
        var min = GetMinimumWindowSize();
        if (!NativeMethods.TryGetMonitorWorkArea(_hwnd, out var workArea) || workArea.Width <= 0 || workArea.Height <= 0)
        {
            var minWidth = min.Width;
            var minHeight = min.Height;
            if (width <= 0 || height <= 0)
            {
                return (Math.Max(minWidth, width), Math.Max(minHeight, height));
            }

            if (width < minWidth)
            {
                height = Math.Max(minHeight, (int)Math.Round((double)height * minWidth / width));
                width = minWidth;
            }

            if (height < minHeight)
            {
                width = Math.Max(minWidth, (int)Math.Round((double)width * minHeight / height));
                height = minHeight;
            }

            return (width, height);
        }

        return PreviewGeometry.ScalePreservingAspect(
            width,
            height,
            width,
            height,
            1.0,
            min.Width,
            min.Height,
            Math.Max(min.Width, workArea.Width),
            Math.Max(min.Height, workArea.Height));
    }

    /// <summary>窗口带标准标题栏（样式 0）还是彩色细名称条（样式 1）。</summary>
    private bool HasTitleBar => Setting.ShowPreviewWindowMode <= 0;

    /// <summary>
    /// 标题栏 / 名称条占用的高度（物理像素）。
    /// <para>
    /// <b>不能用「窗口高 − 客户区高」求它</b>：WPF-UI 的 <c>FluentWindow</c> 把标题栏画在<b>客户区内部</b>，
    /// <c>GetClientRect</c> 返回的就是整个窗口，该差值恒为 0（实测日志：<c>窗口=1595x842 客户区=1595x842 非客户区高=0</c>）。
    /// 少扣这 40px 会让"画面区域"虚高，窗口被算得偏宽约 77px，表现为**恒定的左右黑边**。
    /// 因此直接量标题栏元素自身的渲染高度（它是固定 <c>Height=28</c> 的，不受窗口尺寸滞后影响）。
    /// </para>
    /// <para><b>样式 1 返回 0</b>：无标题栏样式的画面占满整个窗口（角色名由独立叠加窗显示）。</para>
    /// </summary>
    private int GetChromeHeight()
    {
        if (!HasTitleBar)
        {
            // 名称条只叠加显示、不占画面区域
            return 0;
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        return Math.Max(0, (int)Math.Round(TitleBar.ActualHeight * dpi.DpiScaleY));
    }

    /// <summary>预览窗口不进 Alt+Tab，也不抢焦点（显示/点击都不激活）。</summary>
    private void ApplyWindowStyles()
    {
        if (_hwnd == IntPtr.Zero)
        {
            return;
        }

        var exStyle = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
        NativeMethods.SetWindowLong(
            _hwnd,
            NativeMethods.GWL_EXSTYLE,
            exStyle | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE);
    }

    /// <summary>
    /// 预览窗口不允许最大化/最小化：它不在任务栏，最小化后无法找回；
    /// 双击标题栏被系统最大化的路径在这里被拉回来。
    /// </summary>
    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (_stopped || WindowState == WindowState.Normal)
        {
            return;
        }

        WindowState = WindowState.Normal;
        var (width, height) = ClampToWorkArea(Setting.WinW, Setting.WinH);
        NativeMethods.SetWindowBounds(_hwnd, Setting.WinX, Setting.WinY, width, height);
        ScheduleThumbnailUpdate();
    }

    public void Start()
    {
        var bounds = ResolveStartBounds();

        _isShowing = true;
        _boundsPersistLock++;
        try
        {
            NativeMethods.SetWindowBounds(_hwnd, bounds.Left, bounds.Top, bounds.Width, bounds.Height);
        }
        finally
        {
            _boundsPersistLock--;
        }

        Show();

        // FluentWindow 在显示时可能再次调整窗口样式，这里补一次
        ApplyWindowStyles();
        EnsureTransparentClientArea();

        Rebind(Process, Setting);
        SetHighlight(Setting.Highlight);

        // 真实前台状态：正常由前台的 ForegroundChanged 维护，启动时先量一次，
        // 避免刚开的预览窗用着"上一次的"前台状态（等于角色名底色选错）
        _isSourceForeground = Process.MainWindowHandle != IntPtr.Zero
            && Process.MainWindowHandle == NativeMethods.GetForegroundWindow();

        // 角色名叠加窗：内容与大小就绪后摆放（ActualWidth/Height 需在布局之后才有效）；
        // 带标题栏的样式下名字隐藏、只显示信息行（阶段 355）
        CreateNameOverlay();
        _overlayCharacter = ResolveOverlayCharacter();
        RefreshOverlayCore();
        BringNameOverlayToFront();

        // 首次布局完成后（尺寸稳定）按游戏客户区比例校正一次：
        // 存档里的旧尺寸可能与游戏比例不符，校正后画面才铺满、没有黑边
        ScheduleThumbnailUpdate();
        ScheduleAspectCorrection();

        _sourceMinimized = IsSourceMinimized();
        if (!_sourceMinimized && TryGetFullSourceSize(out var sourceWidth, out var sourceHeight))
        {
            _lastSourceWidth = sourceWidth;
            _lastSourceHeight = sourceHeight;
        }

        ApplyPreviewPlaceholder();
        _minimizeWatchTimer.Start();
        if (_isSourceForeground && Setting.HideOnForeground) HideWindow();

        // 阶段 346：首帧布局完成后再允许回写位置尺寸（Loaded 优先级在布局之后）
        Dispatcher.BeginInvoke(
            () => _boundsReady = true,
            System.Windows.Threading.DispatcherPriority.Loaded);
    }
    public void Stop()
    {
        if (_stopped)
        {
            return;
        }

        _stopped = true;
        ResetGesture();
        _isShowing = false;
        _boundsReady = false;
        _globalSetting.PropertyChanged -= GlobalSetting_PropertyChanged;
        Setting.PropertyChanged -= Setting_PropertyChanged;
        PreviewOverlayHub.Current.Changed -= OnOverlayChanged;
        MouseMove -= OnOverlayHoverMove;
        MouseLeave -= OnOverlayHoverLeave;
        _overlayHoverTimer.Stop();
        _overlayHoverTimer.Tick -= OnOverlayHoverTick;
        _aspectCorrectionTimer.Stop();
        _minimizeWatchTimer.Stop();
        _thumbnailOverlay?.Hide();
        _thumbnail.Hide();
        _thumbnail.Unregister();
        DestroyNameOverlay();

        // 应用退出时窗口可能已在关闭流程中，
        // 再调 Close() 会抛「在窗口关闭期间，无法……调用 Close」（VerifyNotClosing）。
        if (!_closing)
        {
            Close();
        }
    }

    public void Dispose()
    {
        Stop();
        _thumbnailOverlay?.Dispose();
        _thumbnailOverlay = null;
        _thumbnail.Dispose();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // 只有管理器 Stop 才能关闭预览。普通 WM_CLOSE 不代表用户撤销了预览。
        if (!_stopped && !Dispatcher.HasShutdownStarted)
        {
            e.Cancel = true;
            Core.Log.Warn($"[多开] 拦截意外关闭 pid={Process.ProcessId} hwnd={_hwnd} source={Process.MainWindowHandle} foreground={NativeMethods.GetForegroundWindow()}");
            return;
        }

        _closing = true;
        base.OnClosing(e);
    }

    // ---------- IPreviewWindow ----------

    public void ShowWindow()
    {
        if (_stopped) return;
        _hiddenByPolicy = false;
        if (!_isShowing || !IsVisible)
        {
            Show();
            _isShowing = true;
        }

        if (WindowState != WindowState.Normal)
        {
            WindowState = WindowState.Normal;
        }

        // 隐藏期间源窗口可能已经最小化/还原，重新开始轮询并立刻对齐一次
        _sourceMinimized = IsSourceMinimized();
        ApplyPreviewPlaceholder();
        _minimizeWatchTimer.Start();
        ShowNameOverlayIfNeeded();
        ScheduleOverlayRefresh();
        BringNameOverlayToFront();
        EnsureTransparentClientArea();

        Recover();
    }

    public void HideWindow()
    {
        _hiddenByPolicy = true;
        _refreshAfterClick = false;
        _minimizeWatchTimer.Stop();
        ResetGesture();
        if (_isShowing)
        {
            HideOverlayDetails();
            _thumbnailOverlay?.Hide();
            _thumbnail.Hide();
            _nameOverlay?.Hide();
            Hide();
        }
    }

    /// <summary>只移动叠加窗（拖动过程中跟随），坐标已是物理像素。</summary>
    private void MoveNameOverlay(int x, int y)
    {
        if (_nameOverlay is null || !NativeMethods.GetWindowRect(_hwnd, out var window))
        {
            return;
        }

        // 窗口尺寸没变，宽度直接沿用当前值（字号缩放只与宽度有关）
        UpdateNameOverlayBounds(new NativeMethods.RECT
        {
            Left = x,
            Top = y,
            Right = x + window.Width,
            Bottom = y + window.Height,
        });
    }

    public void SetHighlight(bool highlight)
    {
        if (_isHighlighted == highlight)
        {
            return;
        }

        _isHighlighted = highlight;
        ApplyVisuals();
    }

    /// <summary>
    /// 该客户端当前是否在前台。
    /// <para>
    /// 只影响**角色名底色的高亮**：用户的"高亮"开关只管边框，这里拿的是未过滤的真实前台状态，
    /// 所以关掉边框高亮后，文字底色照样会跟着前台切换（用户明确要求）。
    /// </para>
    /// </summary>
    public void SetForegroundState(bool isForeground)
    {
        if (_isSourceForeground == isForeground)
        {
            return;
        }

        _isSourceForeground = isForeground;
        UpdateNameOverlayBounds();
    }

    public void SetPosition(int x, int y)
    {
        NativeMethods.MoveWindow(_hwnd, x, y);

        // 角色名是独立的叠加窗，不会跟着 Owner 自动移动。自动排列/恢复位置都是只调 SetPosition，
        // 不刷新这里就会出现"画面移过去了、名字还留在原地"（用户反馈）。
        UpdateNameOverlayBounds();
    }

    /// <summary>
    /// 阶段 346：按当前 <see cref="Setting"/> 里存档的位置与尺寸摆放窗口。
    /// <para>
    /// 只用于"换绑配置 / 重新应用配置"这类程序化摆放，因此期间禁止回写（<see cref="_boundsPersistLock"/>），
    /// 避免把刚摆上去的矩形又当成用户操作存一遍。没有历史尺寸时保持当前几何。
    /// </para>
    /// </summary>
    private void ApplySavedBounds()
    {
        if (Setting.WinW <= 0 || Setting.WinH <= 0)
        {
            return;
        }

        var bounds = ResolveStartBounds();
        _boundsPersistLock++;
        try
        {
            NativeMethods.SetWindowBounds(_hwnd, bounds.Left, bounds.Top, bounds.Width, bounds.Height);
            MoveNameOverlay(bounds.Left, bounds.Top);
        }
        finally
        {
            _boundsPersistLock--;
        }
    }

    /// <summary>
    /// 设置尺寸。带的宽高是<b>画面区域</b>的尺寸（窗口会给标题栏/名称条/高亮留白补足差额），
    /// 因此调用方不必自己去算装饰尺寸；不满足游戏客户区比例的请求由尺寸校正自动修正。
    /// </summary>
    public void SetSize(int width, int height)
    {
        var rect = GetRect();
        var (clampedWidth, clampedHeight) = ClampToWorkArea(width, height);
        NativeMethods.SetWindowBounds(
            _hwnd,
            rect.X,
            rect.Y,
            clampedWidth,
            clampedHeight);
        PersistBounds();
    }

    public Int32Rect GetRect()
    {
        NativeMethods.GetWindowRect(_hwnd, out var rect);
        return new Int32Rect(rect.Left, rect.Top, rect.Width, rect.Height);
    }

    /// <summary>自动排列前调用：把防抖中的尺寸校正立即跑完，避免排好之后尺寸又变。</summary>
    public void FlushLayout()
    {
        _aspectCorrectionTimer.Stop();
        CorrectWindowSizeToAspect();
    }

    public void ActivateSource() => GameClientService.Activate(Process.MainWindowHandle, _globalSetting.SetForegroundWindowMode);

    public void ApplySettings()
    {
        ApplyVisuals();
        ScheduleThumbnailUpdate();

        // 字体/字号/底色/跟随缩放都是立即生效的；字号可能与窗口宽度有关，这里同步套用一次
        UpdateNameOverlayBounds();

        // 高亮边距属于"画面之外的固定留白"，改了它画面比例会跟着变，需要重新校正一次
        ScheduleAspectCorrection();
    }

    private void EnsureThumbnailOverlay()
    {
        if (!UseNativeOverlay || _thumbnailOverlay is not null || _hwnd == IntPtr.Zero)
        {
            return;
        }

        try
        {
            _thumbnailOverlay = new PreviewThumbnailSurface(_hwnd, Process.MainWindowHandle);
        }
        catch (Exception ex)
        {
            LogRecovery($"创建原生画面层失败：{ex.Message}");
        }
    }

    private void EnsureLegacyThumbnail()
    {
        if (UseNativeOverlay)
        {
            return;
        }

        _thumbnailOverlay?.Hide();
        _thumbnail.Rebind(_hwnd, Process.MainWindowHandle);
    }

    private void GlobalSetting_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PreviewSetting.UseNativeThumbnailOverlay))
        {
            ApplyTransparencyMode();
        }
        else if (e.PropertyName == nameof(PreviewSetting.ShowIntelAlert)
                 || e.PropertyName == nameof(PreviewSetting.ShowCombatInfo))
        {
            // 全局总开关：立即重排叠加层（关掉即覆盖所有单项设置）
            ScheduleOverlayRefresh();
        }
        else if (e.PropertyName == nameof(PreviewSetting.NameOverlayPosition))
        {
            // 角色名位置是全局设置：所有已打开的预览窗立即重新对齐（不需要重建叠加数据）
            HideOverlayDetails();
            UpdateNameOverlayBounds();
            BringNameOverlayToFront();
        }
    }

    /// <summary>在“原生 layered 画面层”和旧版 DWM 缩略图透明之间切换，立即生效。</summary>
    private void ApplyTransparencyMode()
    {
        if (!_isShowing || _hwnd == IntPtr.Zero)
        {
            return;
        }

        if (UseNativeOverlay)
        {
            _thumbnail.Hide();
            _thumbnail.Unregister();
            EnsureThumbnailOverlay();
            _thumbnailOverlay?.SetSource(Process.MainWindowHandle);
        }
        else
        {
            _thumbnailOverlay?.Hide();
            _thumbnailOverlay?.Dispose();
            _thumbnailOverlay = null;
            EnsureLegacyThumbnail();
        }

        ScheduleThumbnailUpdate();
    }

    public void Rebind(ProcessInfo process, PreviewItem setting)
    {
        var previousSetting = Setting;
        Process = process;
        Setting = setting;

        if (!ReferenceEquals(previousSetting, setting))
        {
            previousSetting.PropertyChanged -= Setting_PropertyChanged;
            setting.PropertyChanged += Setting_PropertyChanged;
        }

        // 重登 / 换绑：角色名可能变了，叠加层数据源要跟着换（阶段 355）
        _overlayCharacter = ResolveOverlayCharacter();

        ApplyVisuals();

        // 阶段 346（修复 1）：换绑到**不同**的配置项时，把该配置里存档的位置尺寸摆上去。
        // 旧实现只应用外观，角色重登/换绑后窗口还停在上一条（或默认）矩形上，
        // 紧接着 PersistBounds 就把默认矩形写回了真配置——表现为“配置没保存、回到左上”。
        if (_isShowing && _hwnd != IntPtr.Zero && !ReferenceEquals(previousSetting, setting))
        {
            ApplySavedBounds();
        }
        if (UseNativeOverlay)
        {
            EnsureThumbnailOverlay();
            _thumbnailOverlay?.SetSource(process.MainWindowHandle);
        }
        else
        {
            EnsureLegacyThumbnail();
        }

        ScheduleThumbnailUpdate();
        ScheduleAspectCorrection();
        ScheduleOverlayRefresh();
    }

    public void Recover()
    {
        if (!_isShowing || _stopped || _hiddenByPolicy)
        {
            return;
        }

        if (UseNativeOverlay)
        {
            EnsureThumbnailOverlay();
            _thumbnailOverlay?.SetSource(Process.MainWindowHandle);
        }
        else
        {
            EnsureLegacyThumbnail();
        }

        ScheduleThumbnailUpdate();
    }

    // ---------- 外观 ----------

    /// <summary>
    /// 高亮边框的实际留白（DIP，左/上/右/下）。
    /// <para>
    /// <b>带标题栏的样式 0 不画上边</b>：高亮区紧挨着标题栏，再留一条上边会显得像多余的空隙，
    /// 所以这种样式下"上边距"设置不生效（只画左/右/下三边），画面从标题栏正下方开始。
    /// 无标题栏的样式 1 四条边照旧。
    /// </para>
    /// </summary>
    private Thickness GetHighlightThickness()
    {
        if (!_isHighlighted)
        {
            return new Thickness(0);
        }

        return new Thickness(
            Math.Max(0d, Setting.HighlightMarginLeft),
            HasTitleBar ? 0d : Math.Max(0d, Setting.HighlightMarginTop),
            Math.Max(0d, Setting.HighlightMarginRight),
            Math.Max(0d, Setting.HighlightMarginBottom));
    }

    /// <summary>
    /// 高亮留白在水平/垂直方向占用的总量（物理像素）。与 <see cref="GetHighlightThickness"/> 同源，
    /// 供比例校正与缩略图摆放共用——两边的"画面区域"必须是同一个矩形。
    /// </summary>
    private (double Horizontal, double Vertical) GetHighlightPadding()
    {
        var thickness = GetHighlightThickness();
        var dpi = VisualTreeHelper.GetDpi(this);
        return (
            (thickness.Left + thickness.Right) * dpi.DpiScaleX,
            (thickness.Top + thickness.Bottom) * dpi.DpiScaleY);
    }

    /// <summary>
    /// 该预览画面应保持的宽高比；源窗口最小化或取不到时返回 0。
    /// 最小化时客户区是任务栏缩略图的形状，绝不能拿来当比例依据。
    /// </summary>
    public double SourceAspect
        => IsSourceMinimized() ? 0
            : TryGetSourceSize(out var width, out var height) && width > 0 && height > 0
                ? (double)width / height
                : 0;

    /// <summary>
    /// 源窗口**完整**客户区尺寸（裁剪前的真实分辨率）；取不到时为 false。
    /// </summary>
    private bool TryGetFullSourceSize(out int width, out int height)
        => PreviewGeometry.TryGetSourceSize(Process.MainWindowHandle, out width, out height);

    /// <summary>
    /// 画面实际显示的源尺寸：默认等于完整客户区；开启自定义区域后等于裁剪区域尺寸。
    /// <para>
    /// 比例校正、目标矩形、WM_SIZING 反算都以它为准——否则裁出来的区域会被按"全画面比例"
    /// 拉伸，出现黑边或变形（阶段 347）。
    /// </para>
    /// </summary>
    private bool TryGetSourceSize(out int width, out int height)
    {
        if (!TryGetFullSourceSize(out var fullWidth, out var fullHeight))
        {
            width = 0;
            height = 0;
            return false;
        }

        if (!Setting.HasCrop)
        {
            width = fullWidth;
            height = fullHeight;
            return true;
        }

        width = Math.Min(Setting.CropW, fullWidth);
        height = Math.Min(Setting.CropH, fullHeight);
        return width > 0 && height > 0;
    }

    /// <summary>
    /// 缩略图要显示的源矩形（源窗口客户区像素）。
    /// <para>
    /// <b>无裁剪时也要返回“整个客户区”</b>，不能返回 null：DWM 缩略图属性是**粘性**的，
    /// 更新时不带 <c>DWM_TNP_RECTSOURCE</c> 就不会清掉上一次设的源矩形——于是“选过区域后再选显示全部”
    /// 永远停在旧区域，只有重新注册（重启程序）才恢复（阶段 348 的用户反馈）。
    /// </para>
    /// </summary>
    private NativeMethods.RECT? GetSourceRect()
    {
        if (!TryGetFullSourceSize(out var fullWidth, out var fullHeight) || fullWidth <= 0 || fullHeight <= 0)
        {
            return null;
        }

        if (!Setting.HasCrop)
        {
            return new NativeMethods.RECT
            {
                Left = 0,
                Top = 0,
                Right = fullWidth,
                Bottom = fullHeight,
            };
        }

        var left = Math.Clamp(Setting.CropX, 0, Math.Max(0, fullWidth - 1));
        var top = Math.Clamp(Setting.CropY, 0, Math.Max(0, fullHeight - 1));
        var width = Math.Clamp(Setting.CropW, 1, fullWidth - left);
        var height = Math.Clamp(Setting.CropH, 1, fullHeight - top);
        return new NativeMethods.RECT
        {
            Left = left,
            Top = top,
            Right = left + width,
            Bottom = top + height,
        };
    }

    private void ApplyVisuals()
    {
        var name = string.IsNullOrWhiteSpace(Setting.Name) ? Process.WindowTitle : Setting.Name;

        // 显示样式：0 标准标题栏；1 无标题栏（画面占满整个窗口）。历史配置里的 2（已废弃的 IPC 无标题栏）并入 1。
        var showTitleBar = HasTitleBar;
        TitleBar.Visibility = showTitleBar ? Visibility.Visible : Visibility.Collapsed;
        // 连外面的实色底一起隐藏：窗口背景是透明的，留着这层 Border 会在画面顶部留一条空白
        TitleBarHost.Visibility = showTitleBar ? Visibility.Visible : Visibility.Collapsed;
        TitleBar.Title = name;
        Title = name;

        // 左上角角色名叠加窗**只在无标题栏样式下显示名字**：带标题栏时名字已经写在标题栏里了，
        // 再叠一个角标是重复信息（用户要求）。阶段 355 起它同时承载"信息行"（预警等），
        // 带标题栏样式下只画信息行、位置落在标题栏正下方。
        if (_nameOverlay is not null)
        {
            _nameOverlay.DisplayName = name;
            ScheduleOverlayRefresh();
        }

        // 高亮由缩略图外框（HighlightColor + 边距）体现；"上边距"在带标题栏的样式下不生效
        // （高亮区紧挨标题栏，画面从标题栏正下方开始），详见 GetHighlightThickness。
        // 注意用**边框**而不是"底色 + Padding"：画面区的底色必须是"洞"（透明），
        // 若给外框填底色，它会从透明的画面区透出来，整幅画面都会被染成高亮色（实测过）。
        ThumbnailFrame.Background = Brushes.Transparent;
        ThumbnailFrame.BorderBrush = _isHighlighted
            ? PreviewColorHelper.ToBrush(Setting.HighlightColor)
            : Brushes.Transparent;
        ThumbnailFrame.BorderThickness = GetHighlightThickness();

        ApplyPreviewPlaceholder();
    }

    // ---------- 角色名叠加窗 ----------

    /// <summary>
    /// 叠加窗的显隐：名字只在"无标题栏样式"显示（带标题栏时名字在标题栏，重复），
    /// 信息行（阶段 355）两种样式都显示——带标题栏时落在标题栏正下方。
    /// </summary>
    private void ShowNameOverlayIfNeeded()
    {
        if (_nameOverlay is null)
        {
            return;
        }

        var name = string.IsNullOrWhiteSpace(Setting.Name) ? Process.WindowTitle : Setting.Name;
        var showName = !HasTitleBar && !string.IsNullOrWhiteSpace(name);
        _nameOverlay.SetNameVisible(showName);

        // 注意用 IsVisible 而不是 _isShowing：_isShowing 只表示"已启动"，
        // 隐藏（游戏窗口活动时隐藏 / 手动隐藏）时它仍是 true，而叠加窗必须跟着预览窗一起消失。
        if (!_isShowing || !IsVisible || (!showName && !_nameOverlay.HasInfoItems))
        {
            _nameOverlay.Hide();
            // 叠加窗不可见时把悬停状态一并复位，避免"隐藏 → 显示"后详情还留着
            _overlayPointerInside = false;
            _overlayHoverTimer.Stop();
            if (_overlayDetailsVisible)
            {
                _overlayDetailsVisible = false;
                _nameOverlay.SetDetails(null);
            }

            return;
        }

        _nameOverlay.Show();
        // 叠加窗可能是从隐藏状态重新显示（例如带标题栏样式下第一次出现预警行）：
        // 先强制跑一次布局，ActualWidth/Height 才是新内容（含信息行）的真实尺寸。
        _nameOverlay.UpdateLayout();
        UpdateNameOverlayBounds();
    }

    // ---------- 叠加层信息行（阶段 355，可扩展） ----------

    /// <summary>该窗口对应的角色名（标题解析优先，配置名兜底）。</summary>
    private string? ResolveOverlayCharacter()
    {
        var fromTitle = Process.GetCharacterName();
        return string.IsNullOrWhiteSpace(fromTitle) ? Setting.Name : fromTitle;
    }

    /// <summary>
    /// 请求刷新叠加层。情报连发时每来一条都会通知，这里用脏标记 + Background 调度合并，
    /// 避免每个消息都触发一次"重排 → 重新量宽高 → SetBounds"。
    /// </summary>
    private void ScheduleOverlayRefresh()
    {
        // 隐藏状态下不刷新：叠加重排会产生布局开销，且 IsVisible=false 时叠加窗本来就该隐藏；
        // ShowWindow 里会再调一次，恢复显示后立刻是最新数据。
        if (_stopped || !_isShowing || !IsVisible || _nameOverlay is null)
        {
            return;
        }

        _overlayDirty = true;
        if (_overlayRefreshQueued)
        {
            return;
        }

        _overlayRefreshQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _overlayRefreshQueued = false;
            if (!_overlayDirty || _stopped || _nameOverlay is null)
            {
                return;
            }

            _overlayDirty = false;
            RefreshOverlayCore();
        }));
    }

    private void RefreshOverlayCore()
    {
        if (_nameOverlay is null)
        {
            return;
        }

        _overlayCharacter = ResolveOverlayCharacter();
        var rows = PreviewOverlayHub.Current.GetItems(
            new PreviewOverlayContext(_overlayCharacter, Setting, _globalSetting));
        _overlayRows = rows;
        _nameOverlay.SetInfoItems(rows);

        // 详情跟着最新内容走；没有行就收起
        if (_overlayDetailsVisible)
        {
            var detail = BuildOverlayDetails();
            if (string.IsNullOrWhiteSpace(detail))
            {
                _overlayDetailsVisible = false;
                _nameOverlay.SetDetails(null);
            }
            else
            {
                _nameOverlay.SetDetails(detail);
            }
        }

        // SizeToContent：内容变了必须重新量一次，再按物理像素摆回去
        _nameOverlay.UpdateLayout();
        ShowNameOverlayIfNeeded();

        // 运行时首次出现信息行（叠加窗此前是隐藏的）：确保仍压在预览窗之上
        if (_nameOverlay is { IsVisible: true })
        {
            BringNameOverlayToFront();
        }
    }

    // ---------- 悬停详情（阶段 356） ----------

    /// <summary>
    /// 光标移动：叠加窗是鼠标穿透的，鼠标消息落在它下面的本窗上。
    /// 这里按屏幕物理坐标判断是否压在叠加窗矩形内，进入后延时展开详情。
    /// </summary>
    private void OnOverlayHoverMove(object sender, MouseEventArgs e)
    {
        var inside = false;
        if (!_stopped && _isShowing && IsVisible
            && !_dragging && _nameOverlay is { IsVisible: true, HasInfoItems: true }
            && NativeMethods.GetCursorPos(out var cursor))
        {
            inside = cursor.X >= _overlayRect.Left && cursor.X < _overlayRect.Right
                     && cursor.Y >= _overlayRect.Top && cursor.Y < _overlayRect.Bottom;
        }

        if (inside == _overlayPointerInside)
        {
            return;
        }

        _overlayPointerInside = inside;
        if (inside)
        {
            _overlayHoverTimer.Stop();
            _overlayHoverTimer.Start();
        }
        else
        {
            _overlayHoverTimer.Stop();
            ShowOverlayDetails(false);
        }
    }

    private void OnOverlayHoverLeave(object sender, MouseEventArgs e)
    {
        _overlayPointerInside = false;
        _overlayHoverTimer.Stop();
        ShowOverlayDetails(false);
    }

    private void OnOverlayHoverTick(object? sender, EventArgs e)
    {
        _overlayHoverTimer.Stop();
        if (_overlayPointerInside)
        {
            ShowOverlayDetails(true);
        }
    }

    /// <summary>展开 / 收起悬停详情。详情是独立 ToolTip 浮层，不改变叠加窗尺寸，因此无需重排。</summary>
    private void ShowOverlayDetails(bool show)
    {
        if (_nameOverlay is null)
        {
            return;
        }

        if (!show)
        {
            if (!_overlayDetailsVisible)
            {
                return;
            }

            _overlayDetailsVisible = false;
            _nameOverlay.SetDetails(null);
            return;
        }

        if (_overlayDetailsVisible)
        {
            return;
        }

        var detail = BuildOverlayDetails();
        if (string.IsNullOrWhiteSpace(detail))
        {
            return;
        }

        _overlayDetailsVisible = true;
        _nameOverlay.SetDetails(detail);
    }

    /// <summary>把各 provider 给出的详情拼起来（provider 自己负责文案与换行）。</summary>
    private string? BuildOverlayDetails()
    {
        if (_overlayRows.Count == 0)
        {
            return null;
        }

        var parts = _overlayRows
            .Select(p => p.Detail)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToList();
        return parts.Count == 0 ? null : string.Join("\n\n", parts);
    }

    private void HideOverlayDetails()
    {
        _overlayPointerInside = false;
        _overlayHoverTimer.Stop();
        ShowOverlayDetails(false);
    }

    private void OnOverlayChanged(string? characterName)
    {
        // provider 报告的是"某角色变了"：只刷新对应窗口；null 表示全量
        if (!string.IsNullOrWhiteSpace(characterName)
            && !string.IsNullOrWhiteSpace(_overlayCharacter)
            && !string.Equals(characterName, _overlayCharacter, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(characterName) && string.IsNullOrWhiteSpace(_overlayCharacter))
        {
            // 窗口还没解析出角色名：先算一次，可能这次就能对上了
            _overlayCharacter = ResolveOverlayCharacter();
        }

        ScheduleOverlayRefresh();
    }

    private void Setting_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PreviewItem.HideOnForeground) && _isShowing && !_stopped)
        {
            if (Setting.HideOnForeground && Process.MainWindowHandle != IntPtr.Zero
                && Process.MainWindowHandle == NativeMethods.GetForegroundWindow())
                HideWindow();
            else if (_hiddenByPolicy)
                ShowWindow();
        }

        if (e.PropertyName == nameof(PreviewItem.ShowIntelAlert)
            || e.PropertyName == nameof(PreviewItem.ShowCombatInfo))
        {
            TryAutoStartMonitors();
        }

        if (e.PropertyName == nameof(PreviewItem.ShowIntelAlert)
            || e.PropertyName == nameof(PreviewItem.ShowCombatInfo)
            || e.PropertyName == nameof(PreviewItem.AlertOverlayFontFamily)
            || e.PropertyName == nameof(PreviewItem.AlertOverlayFontSize)
            || e.PropertyName == nameof(PreviewItem.AlertOverlayFollowScale)
            || e.PropertyName == nameof(PreviewItem.AlertOverlayScaleFactor))
        {
            // 开关 / 预警配色 / 字号变了：立刻重建叠加层（字号与颜色都在胶囊构建时算好）
            ScheduleOverlayRefresh();
        }
    }

    /// <summary>
    /// 阶段 390：预览窗出现、或「频道预警 / 战斗信息」开关打开时，尽力自动启动对应功能的会话，
    /// 让叠加层不需要用户先去两个功能页手动点「开始」。失败只记日志（例如没有聊天日志 / 游戏日志）。
    /// </summary>
    private void TryAutoStartMonitors()
    {
        if (!Setting.ShowPreviewWindow)
        {
            return;
        }

        var name = string.IsNullOrWhiteSpace(Setting.Name) ? _overlayCharacter : Setting.Name;
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        TheGuideToTheNewEden.WPF.Services.GamePreview.PreviewMonitorAutoStart.TryStart(
            name,
            Setting.ShowIntelAlert && _globalSetting.ShowIntelAlert,
            Setting.ShowCombatInfo && _globalSetting.ShowCombatInfo);
    }

    /// <summary>
    /// 建立角色名叠加窗：它必须**独立成窗**并压在预览窗口之上——
    /// DWM 缩略图由系统在本窗口内容之上合成，画在本窗口里的文字一律会被盖住（实测过）。
    /// </summary>
    private void CreateNameOverlay()
    {
        if (_nameOverlay is not null)
        {
            return;
        }

        _nameOverlay = new PreviewNameOverlayWindow
        {
            Owner = this,
            DisplayName = string.IsNullOrWhiteSpace(Setting.Name) ? Process.WindowTitle : Setting.Name,
        };
        _nameOverlay.Show();

        // 名字 / 窗口都已就位，再试一次自动启动（构造时可能还解析不到角色名）
        TryAutoStartMonitors();
    }

    private void DestroyNameOverlay()
    {
        if (_nameOverlay is null)
        {
            return;
        }

        var overlay = _nameOverlay;
        _nameOverlay = null;

        // 窗口正在关闭时不主动 Close()：同一次关闭流程里再关别的窗口会触发
        // VerifyNotClosing（"在窗口关闭期间，无法……调用 Close"）。叠加窗是它的从属窗口，
        // 会随所有者一起销毁。
        if (!_closing)
        {
            overlay.Close();
        }
    }

    /// <summary>
    /// 角色名叠加窗的**实际字号**（DIP）。
    /// <para>
    /// 不跟随时就是设置里的字号（固定视觉大小）。
    /// 跟随时按"窗口宽度 / 基准宽"等比放大：基准宽取 <see cref="NameOverlayReferenceWidth"/>，
    /// 所以预览窗越大字越大；再乘上设置里的倍率，让用户能整体压一档/提一档。
    /// </para>
    /// </summary>
    private double GetNameOverlayFontSize(int windowWidth)
    {
        var baseSize = Math.Max(1d, Setting.NameOverlayFontSize);
        if (!Setting.NameOverlayFollowScale || windowWidth <= 0)
        {
            return baseSize;
        }

        var factor = Math.Max(0.1d, Setting.NameOverlayScaleFactor);
        return Math.Clamp(
            baseSize * (windowWidth / (double)NameOverlayReferenceWidth) * factor,
            1d,
            baseSize * MaxNameOverlayScale);
    }

    /// <summary>预警信息行字号下限：跟随缩放时窗口再小也不会缩到看不清（阶段 356）。</summary>
    private const double AlertOverlayMinFontSize = 12d;

    /// <summary>
    /// 预警信息行的**实际字号**（DIP）。
    /// <para>
    /// 与角色名各自独立：基准字号取"预警文字字号"设置，跟随窗口缩放时按同一基准宽等比放大，
    /// 但**有下限**（12 DIP）——旧实现是"角色名字号 × 0.4"，角色名本身已经随窗口缩放，
    /// 小窗口里再乘一次就缩成了 10px 左右（用户反馈"字体太小"）。
    /// </para>
    /// </summary>
    private double GetAlertOverlayFontSize(int windowWidth)
    {
        var baseSize = Math.Max(1d, Setting.AlertOverlayFontSize);
        if (!Setting.AlertOverlayFollowScale || windowWidth <= 0)
        {
            return Math.Max(AlertOverlayMinFontSize, baseSize);
        }

        var factor = Math.Max(0.1d, Setting.AlertOverlayScaleFactor);
        return Math.Clamp(
            baseSize * (windowWidth / (double)NameOverlayReferenceWidth) * factor,
            Math.Min(AlertOverlayMinFontSize, baseSize),
            baseSize * MaxNameOverlayScale);
    }

    /// <summary>角色名叠加位置（全局设置，越界值按左上处理）。</summary>
    private PreviewNamePosition GetNameOverlayPosition()
        => PreviewNamePositionHelper.Normalize(_globalSetting.NameOverlayPosition);

    /// <summary>把角色名叠加窗摆到全局设置指定的位置（物理像素，随高亮留白内缩），并同步外观。</summary>
    private void UpdateNameOverlayBounds()
    {
        if (_hwnd == IntPtr.Zero || !NativeMethods.GetWindowRect(_hwnd, out var window))
        {
            return;
        }

        UpdateNameOverlayBounds(window);
    }

    private void UpdateNameOverlayBounds(NativeMethods.RECT window)
    {
        if (_nameOverlay is null)
        {
            return;
        }

        // 先套用字号（"跟随缩放"时与窗口宽度有关，字号又决定角标尺寸），再按量好的尺寸摆放。
        // 底色两段式：平时用"背景色"，该客户端在前台时换成"高亮背景色"。
        // 注意用 _isSourceForeground（真实前台）而不是 _isHighlighted（受"高亮"开关过滤）——
        // 关掉边框高亮不该把文字底色的高亮一起关掉。
        var dpi = VisualTreeHelper.GetDpi(this);
        var thickness = GetHighlightThickness();

        // 阶段 382 / 388：把"窗口里真正能用的宽 / 高"交给叠加层，它自己决定怎么换行 / 折叠。
        // 宽高都是物理像素，先换算成 DIP 再减留白（每侧 6）；带标题栏时再扣掉标题栏高度。
        var contentWidth = window.Width / dpi.DpiScaleX - thickness.Left - thickness.Right;
        var contentHeight = window.Height / dpi.DpiScaleY - thickness.Top - thickness.Bottom;
        if (HasTitleBar)
        {
            contentHeight -= GetChromeHeight() / dpi.DpiScaleY;
        }

        var position = GetNameOverlayPosition();
        // 必须先套位置再做高度预算 / 重建胶囊：上下两组的子元素顺序与间距不同。
        _nameOverlay.SetNamePosition(position);
        _nameOverlay.SetMaxContentWidth(Math.Max(160, contentWidth - 12));
        _nameOverlay.SetMaxContentHeight(Math.Max(80, contentHeight - 12));

        _nameOverlay.ApplyAppearance(
            Setting.NameOverlayFontFamily,
            GetNameOverlayFontSize(window.Width),
            Setting.NameOverlayForegroundColor,
            _isSourceForeground ? Setting.NameOverlayBackgroundColorHighlight : Setting.NameOverlayBackgroundColor,
            Setting.AlertOverlayFontFamily,
            GetAlertOverlayFontSize(window.Width));

        var width = (int)Math.Ceiling(_nameOverlay.ActualWidth * dpi.DpiScaleX);
        var height = (int)Math.Ceiling(_nameOverlay.ActualHeight * dpi.DpiScaleY);

        // 可用画面区（物理像素）：左右扣高亮留白，带标题栏时上沿再让出标题栏（GetChromeHeight 已是物理像素）。
        // 带标题栏样式下角色名在标题栏里、叠加窗只画信息行，但仍跟随全局位置（底部位置时贴着画面下沿向上展开）。
        var contentLeft = window.Left + (int)Math.Round(thickness.Left * dpi.DpiScaleX);
        var contentTop = window.Top + (int)Math.Round(thickness.Top * dpi.DpiScaleY)
            + (HasTitleBar ? GetChromeHeight() : 0);
        var contentRight = window.Right - (int)Math.Round(thickness.Right * dpi.DpiScaleX);
        var contentBottom = window.Bottom - (int)Math.Round(thickness.Bottom * dpi.DpiScaleY);

        // 水平：左 / 居中 / 右都贴齐画面区的对应边；窗口极小、叠加层比画面还宽时至少保住左沿。
        var left = PreviewNamePositionHelper.GetHorizontalSlot(position) switch
        {
            1 => contentLeft + Math.Max(0, (contentRight - contentLeft - width) / 2),
            2 => Math.Max(contentLeft, contentRight - width),
            _ => contentLeft,
        };

        // 上方组：名字在上、信息向下展开，固定上沿；下方组：名字在下、信息向上展开，固定下沿。
        // 位置变化 / 内容变多时，下方组通过改变窗口 top 让下沿保持不动（而不是把名字推出去）。
        var top = PreviewNamePositionHelper.IsBottom(position)
            ? Math.Max(contentTop, contentBottom - height)
            : contentTop;

        _nameOverlay.SetBounds(left, top, width, height);
        _overlayRect = new NativeMethods.RECT
        {
            Left = left,
            Top = top,
            Right = left + width,
            Bottom = top + height,
        };
    }

    /// <summary>
    /// 没有实时画面时（源窗口已最小化/已退出）的呈现：**不留空洞**，改为
    /// 高亮色（有高亮时）或主题底色，并叠上与"设置界面右侧的选中预览"相同的提示文字。
    /// <para>
    /// 有画面时底色是**透明**的：缩略图自带"不透明度"，透出的正是预览窗口后面的游戏窗口——
    /// 多开时调低不透明度就是为了看见被预览窗挡住的那个客户端。缩略图按源比例居中摆放时留边露出的
    /// 同样是"后面的窗口"，窗口比例已被锁定成游戏客户区比例，实际并不会留边。
    /// </para>
    /// </summary>
    private void ApplyPreviewPlaceholder()
    {
        var hasPicture = !_sourceMinimized && TryGetSourceSize(out _, out _);

        if (hasPicture)
        {
            PreviewHint.Visibility = Visibility.Collapsed;
            ThumbnailArea.Background = Brushes.Transparent;
            return;
        }

        var background = _sourceMinimized
            ? PreviewColorHelper.ToBrush(Setting.HighlightColor)
            : null;
        if (background is not null)
        {
            ThumbnailArea.Background = background;
            // 底色由用户设置，提示文字按底色取黑/白，保证可读
            PreviewHint.Foreground = PreviewColorHelper.ContrastForeground(Setting.HighlightColor);
        }
        else
        {
            ThumbnailArea.SetResourceReference(BackgroundProperty, "CardBackgroundFillColorSecondaryBrush");
            PreviewHint.SetResourceReference(ForegroundProperty, "TextFillColorSecondaryBrush");
        }

        PreviewHint.SetResourceReference(TextBlock.TextProperty, "GamePreviewPage_PreviewUnavailable");
        PreviewHint.Visibility = Visibility.Visible;
    }

    // ---------- 缩略图 ----------

    private void ScheduleThumbnailUpdate()
    {
        if (_thumbnailUpdateQueued)
        {
            return;
        }

        _thumbnailUpdateQueued = true;

        // 在排队前先刷新一次"是否最小化"：否则最小化后的第一次更新会先画出那张残留快照，
        // 等下一次轮询（最多 300ms）才被抹掉——表现为闪一下压缩画面。
        _sourceMinimized = IsSourceMinimized();

        Dispatcher.BeginInvoke(
            () =>
            {
                _thumbnailUpdateQueued = false;
                UpdateThumbnailDestination();
            },
            DispatcherPriority.Loaded);
    }

    private void UpdateThumbnailDestination()
    {
        if (_hiddenByPolicy || !_isShowing || !IsVisible || _hwnd == IntPtr.Zero)
        {
            return;
        }

        // 源窗口最小化时没有实时画面，DWM 会退化成一张**被压缩的残留快照**（用户反馈的现象）。
        // 状态由 Start / ShowWindow / 轮询定时器维护，这里只读，避免每次布局都去 IsIconic。
        // 注意不能在这里 return：恢复时要能重新画上，重新绘制由 MinimizeWatchTick 触发。
        if (_sourceMinimized)
        {
            _thumbnailOverlay?.Hide();
            _thumbnail.Hide();
            return;
        }

        // 画面区域（物理像素）：**用 Win32 的客户区 + 固定装饰推算，不用 WPF 的布局值**
        // （TransformToAncestor/ActualWidth 那套）。理由：窗口是用 Win32 的 SetWindowPos 改尺寸的，
        // WPF 布局偶尔会滞后于实际窗口（实测见过"布局还停在 460x320 DIP、实际窗口已经 485x110"），
        // 而比例校正用的是 Win32 口径——两边口径必须同源，否则缩略图会按错误的容器摆放、
        // 画面区留边（画面区是透明的，看起来就是"上下多出一条透明背景"）。
        var dpi = VisualTreeHelper.GetDpi(this);
        var thickness = GetHighlightThickness();
        if (!NativeMethods.GetClientRect(_hwnd, out var client))
        {
            return;
        }

        // 注意单位：GetChromeHeight() 已经返回**物理像素**，不能再乘一次 DPI；
        // GetHighlightThickness() 返回 DIP，要乘 DPI。混用会让画面区在标题栏下面多让出约 9px
        // （1.25 缩放下），那一条就是透明的洞——表现成"带标题栏的窗口有一圈透明边框"。
        var chromeHeight = GetChromeHeight();
        var left = (int)Math.Round(thickness.Left * dpi.DpiScaleX);
        var top = chromeHeight + (int)Math.Round(thickness.Top * dpi.DpiScaleY);
        var right = client.Width - (int)Math.Round(thickness.Right * dpi.DpiScaleX);
        var bottom = client.Height - (int)Math.Round(thickness.Bottom * dpi.DpiScaleY);

        if (right <= left || bottom <= top)
        {
            return;
        }

        // 按源画面纵横比摆放目标矩形；关闭"锁定画面比例"时直接铺满整个画面区，
        // 让游戏画面跟随窗口拉伸（用户要求：锁的是窗口比例，不是只锁窗口外壳）。
        var container = new NativeMethods.RECT { Left = left, Top = top, Right = right, Bottom = bottom };
        int sourceWidth;
        int sourceHeight;
        var hasSource = TryGetSourceSize(out sourceWidth, out sourceHeight);
        if (!hasSource)
        {
            _thumbnailOverlay?.Hide();
            _thumbnail.Hide();
            return;
        }

        var destination = Setting.LockAspectRatio
            ? PreviewGeometry.FitAspect(container, sourceWidth, sourceHeight)
            : container;

        // 阶段 347：自定义区域 → 只取源窗口客户区里的这一块
        var sourceRect = GetSourceRect();

        // 默认走原生 layered 画面层；如果 overlay 创建/注册失败，再回退到旧 DWM 缩略图路径。
        var useOverlay = UseNativeOverlay && _thumbnailOverlay is { IsRegistered: true };
        if (useOverlay)
        {
            _thumbnail.Hide();
            var screenPoint = new NativeMethods.POINT { X = destination.Left, Y = destination.Top };
            if (!NativeMethods.ClientToScreen(_hwnd, ref screenPoint))
            {
                return;
            }

            useOverlay = _thumbnailOverlay!.ShowAt(
                screenPoint.X,
                screenPoint.Y,
                destination.Right - destination.Left,
                destination.Bottom - destination.Top,
                Setting.OverlapOpacity,
                sourceRect);
            if (!useOverlay)
            {
                LogRecovery("原生画面层更新失败，切换备用缩略图");
                _thumbnailOverlay.Dispose();
                _thumbnailOverlay = null;
            }
        }
        if (!useOverlay)
        {
            _thumbnailOverlay?.Hide();
            if (!_thumbnail.IsRegistered)
            {
                _thumbnail.Rebind(_hwnd, Process.MainWindowHandle);
            }

            var opacity = (byte)Math.Clamp(
                (int)Math.Round(Setting.OverlapOpacity * 255.0 / 100.0),
                0,
                255);
            if (!_thumbnail.TryUpdate(destination, sourceRect, opacity, true))
            {
                LogRecovery("DWM 更新失败，重新注册");
                if (_thumbnail.TryRegister(_hwnd, Process.MainWindowHandle))
                    _thumbnail.TryUpdate(destination, sourceRect, opacity, true);
            }
        }

        // 角色名叠加窗跟随预览窗口的位置/高亮留白
        UpdateNameOverlayBounds();
        BringNameOverlayToFront();
    }

    /// <summary>
    /// 缩略图现在是独立的 topmost layered 窗口；无标题栏样式下角色名也是独立窗口。
    /// 缩略图 ShowAt 可能把它顶到最上，这里把名字重新提到 topmost 组最前。
    /// </summary>
    private void BringNameOverlayToFront()
    {
        if (_nameOverlay is not { IsVisible: true })
        {
            return;
        }

        var hwnd = new WindowInteropHelper(_nameOverlay).Handle;
        if (hwnd != IntPtr.Zero)
        {
            NativeMethods.SetWindowPos(
                hwnd,
                new IntPtr(-1),
                0,
                0,
                0,
                0,
                0x0001 | 0x0002 | 0x0010); // NOSIZE | NOMOVE | NOACTIVATE
        }
    }

    /// <summary>
    /// 源窗口（游戏客户端）当前是否最小化。
    /// 只认"窗口仍存在且已最小化"：窗口句柄失效（客户端已退出）不算最小化，
    /// 那种情况由 <see cref="Recover"/> / 进程列表刷新去换绑新句柄。
    /// </summary>
    private bool IsSourceMinimized()
    {
        var source = Process.MainWindowHandle;
        return source != IntPtr.Zero && NativeMethods.IsWindow(source) && NativeMethods.IsIconic(source);
    }

    private void LogRecovery(string reason)
    {
        var now = Environment.TickCount64;
        if (now < _nextRecoveryLog) return;
        _nextRecoveryLog = now + 10000;
        NativeMethods.GetWindowRect(_hwnd, out var bounds);
        Core.Log.Warn($"[预览窗恢复] {reason} pid={Process.ProcessId} hwnd={_hwnd} source={Process.MainWindowHandle} " +
            $"foreground={NativeMethods.GetForegroundWindow()} visible={NativeMethods.IsWindowVisible(_hwnd)} " +
            $"topmost={NativeMethods.IsTopmost(_hwnd)} bounds={bounds.Left},{bounds.Top},{bounds.Width}x{bounds.Height}");
    }

    // 复用最小化监视器。只在确实丢失置顶时调整层级，避免多个预览互相抢占。
    private void CheckPreviewHealth()
    {
        var now = Environment.TickCount64;
        if (!_refreshAfterClick && now < _nextHealthCheck) return;
        _nextHealthCheck = now + 1200;
        var refresh = _refreshAfterClick;
        _refreshAfterClick = false;
        var source = Process.MainWindowHandle;
        if (!NativeMethods.IsWindow(source) || !NativeMethods.IsWindow(_hwnd)
            || (Setting.HideOnForeground && source == NativeMethods.GetForegroundWindow())) return;

        if (!IsVisible || !NativeMethods.IsWindowVisible(_hwnd))
        {
            LogRecovery("窗口意外隐藏");
            if (!IsVisible) ShowWindow();
            else NativeMethods.ShowWindow(_hwnd, 4); // SW_SHOWNOACTIVATE
            refresh = true;
        }
        if (!NativeMethods.IsTopmost(_hwnd))
        {
            LogRecovery(NativeMethods.RestoreTopmost(_hwnd) ? "已恢复置顶" : "恢复置顶失败，将重试");
            refresh = true;
        }
        if (NativeMethods.MonitorFromWindow(_hwnd, 0) == IntPtr.Zero
            && NativeMethods.TryGetMonitorWorkArea(source, out _))
        {
            LogRecovery("窗口完全离屏");
            var rect = ResolveStartBounds();
            NativeMethods.SetWindowBounds(_hwnd, rect.Left, rect.Top, rect.Width, rect.Height);
            refresh = true;
        }

        if (IsSourceMinimized() || _thumbnailUpdateQueued || !TryGetSourceSize(out _, out _)) return;
        if (UseNativeOverlay)
        {
            if (_thumbnailOverlay?.IsAlive != true)
            {
                LogRecovery("原生画面层丢失，重新创建");
                _thumbnailOverlay?.Dispose();
                _thumbnailOverlay = null;
                EnsureThumbnailOverlay();
                refresh = true;
            }
            else if (!_thumbnailOverlay.HasValidSource(source))
            {
                LogRecovery("原生缩略图注册失效");
                _thumbnailOverlay.SetSource(source, force: true);
                refresh = true;
            }
            else if (!_thumbnailOverlay.IsVisibleAndTopmost)
            {
                LogRecovery("原生画面层隐藏或失去置顶");
                refresh = true;
            }
        }
        else if (_thumbnail.SourceWindow != source || !_thumbnail.TryGetSourceSize(out _, out _))
        {
            LogRecovery("备用缩略图注册失效");
            _thumbnail.TryRegister(_hwnd, source);
            refresh = true;
        }
        if (refresh)
        {
            ApplyPreviewPlaceholder();
            ShowNameOverlayIfNeeded();
            ScheduleThumbnailUpdate();
        }
    }

    /// <summary>
    /// 轮询源窗口的"最小化/还原"与"客户区尺寸"并据此刷新预览窗。
    /// <para>
    /// 为什么是轮询而不是只靠事件：最小化**不会**改变本窗口尺寸，所以 <c>OnRenderSizeChanged</c> 不会触发；
    /// 而监听源窗口的 <c>WM_SIZE</c>/<c>WM_WINDOWPOSCHANGED</c> 需要跨进程子类化（复杂，且项目已移除 Vanara）。
    /// 本窗口是置顶浮窗、数量有限，300ms 一次 <c>IsIconic</c>/<c>GetClientRect</c> 的开销可以忽略，
    /// 且只在状态真的变化时才动缩略图与窗口尺寸。
    /// </para>
    /// <para>
    /// 客户区尺寸也要盯：游戏侧改分辨率、切窗口/全屏、或游戏窗口被拉伸后，客户区比例会变——
    /// 不重新校正的话预览窗会停在旧比例上，缩略图按比例居中留边，而画面区现在是透明的，
    /// 那圈留边看起来就是"上下（或左右）多出一条透明背景，窗口没按画面比例"（用户反馈）。
    /// </para>
    /// </summary>
    private void MinimizeWatchTick(object? sender, EventArgs e)
    {
        if (_stopped || !_isShowing || _hiddenByPolicy)
        {
            return;
        }

        if (_gestureButton is { } button && !ThumbnailFrame.IsMouseCaptured &&
            (button == MouseButton.Right ? Mouse.RightButton : Mouse.LeftButton) == MouseButtonState.Released)
            ResetGesture();

        if (!_inSizeMove && _gestureButton == null && _boundsReady)
        {
            try { CheckPreviewHealth(); }
            catch (Exception ex) { LogRecovery($"检查异常：{ex.Message}"); }
        }

        // 用户正在拖动/缩放（系统模态循环）时不插手，等 WM_EXITSIZEMOVE 之后再对账
        if (!_inSizeMove)
        {
            SyncLayoutSizeIfStale();
            TrackSourceSizeChange();
            EnsureAspectSizeIfNeeded();
        }

        // 只在状态真的翻转时才动缩略图与占位呈现；_sourceMinimized 由 ScheduleThumbnailUpdate 统一刷新
        if (IsSourceMinimized() == _sourceMinimized)
        {
            return;
        }

        ScheduleThumbnailUpdate();
        ApplyPreviewPlaceholder();
    }

    /// <summary>
    /// 兜底对账：WPF 的窗口尺寸偶尔会与实际窗口（Win32）脱节——实测抓到过"布局 460×320 DIP、实际窗口 485×110"。
    /// 后果有两个：
    /// <list type="number">
    ///   <item>高亮边框是 WPF 画的，会按**错的**尺寸绘制：右侧/下侧画到窗口外，看起来就是"高亮时只有左跟上两个边框"；</item>
    ///   <item>尺寸变化不再触发 <c>OnRenderSizeChanged</c> → 比例校正再也不会被安排 →
    ///         画面区比例跑偏、缩略图按比例留边（留边处是透明的洞，看起来"有时候有白边/透明边"）。</item>
    /// </list>
    /// 每 300ms 对一次账：不一致就把 WPF 的尺寸按当前实际尺寸设回去（等于让 WPF 自己重跑一遍尺寸更新，
    /// 布局与边框跟着对上），并把比例校正安排上。
    /// </summary>
    private void SyncLayoutSizeIfStale()
    {
        if (_hwnd == IntPtr.Zero
            || !NativeMethods.GetClientRect(_hwnd, out var client)
            || client.Width <= 0
            || client.Height <= 0)
        {
            return;
        }

        // 对齐 WPF 硬下限（不是清零）：Win32 允许任意小，但 WPF 布局仍会按系统最小宽度排，
        // 清成 0 并不能绕过，反而会持续产生“WPF 136 / 实际 110”的对账告警。
        ApplyWpfMinimumSize();

        var dpi = VisualTreeHelper.GetDpi(this);
        var wantWidth = client.Width / dpi.DpiScaleX;
        var wantHeight = client.Height / dpi.DpiScaleY;

        // 正常路径下所有入口（启动/恢复/拖动/自动排列/滚轮）都不允许小于系统最小尺寸。
        // 这里再兜一层：旧存档或外部 SetWindowPos 留下的“实际窗口小于 WPF 硬下限”不再参与对账，
        // 否则又会回到“设置 Width 被 WPF 拉回 136、下一轮继续报”的死循环。
        var min = GetMinimumWindowSize();
        if (client.Width < min.Width || client.Height < min.Height)
        {
            return;
        }

        var stale = Math.Abs(ActualWidth - wantWidth) > 2 || Math.Abs(ActualHeight - wantHeight) > 2;
        if (!stale)
        {
            // 已经对齐：清掉去重状态，后续若再次出现同尺寸的不一致仍会重新尝试。
            _lastStaleLayoutWidth = -1;
            _lastStaleLayoutHeight = -1;
            _lastStaleClientWidth = -1;
            _lastStaleClientHeight = -1;
            return;
        }

        // 同一组不一致尺寸只尝试/记录一次：
        // 如果 WPF 已经把布局卡在硬下限，重复设 Width/NotifyClientSize 不会收敛，
        // 只会每 300ms 触发一次重排。尺寸一旦变化，会得到新的组合并重新尝试。
        var layoutWidth = (int)Math.Round(ActualWidth);
        var layoutHeight = (int)Math.Round(ActualHeight);
        if (layoutWidth == _lastStaleLayoutWidth
            && layoutHeight == _lastStaleLayoutHeight
            && client.Width == _lastStaleClientWidth
            && client.Height == _lastStaleClientHeight)
        {
            return;
        }

        _lastStaleLayoutWidth = layoutWidth;
        _lastStaleLayoutHeight = layoutHeight;
        _lastStaleClientWidth = client.Width;
        _lastStaleClientHeight = client.Height;

        Core.Log.Warn($"[预览窗] WPF 尺寸与实际窗口不一致，已按实际尺寸纠正：布局={ActualWidth}x{ActualHeight}(DIP) 实际={client.Width}x{client.Height}(px)");
        Width = wantWidth;
        Height = wantHeight;

        // 只设 Width/Height 有时不够：窗口本身已经是目标尺寸，WPF 会认为"没变化"而跳过重排，
        // 布局仍停在旧尺寸（高亮边框就会画到窗口外）。补一条 WM_SIZE 逼它按真实客户区重新布局。
        NativeMethods.NotifyClientSize(_hwnd, client.Width, client.Height);
        ScheduleAspectCorrection();
    }

    /// <summary>
    /// 兜底对账②：窗口尺寸与游戏客户区比例不符时安排一次校正。
    /// 正常路径是"尺寸变化 → <c>OnRenderSizeChanged</c> → 安排校正"，但那条链路依赖 WPF 的尺寸事件；
    /// 这里不依赖任何事件，每 300ms 用 Win32 口径核一次（拖动过程中跳过，见 <see cref="_inSizeMove"/>）。
    /// </summary>
    private void EnsureAspectSizeIfNeeded()
    {
        if (!Setting.LockAspectRatio)
        {
            return;
        }

        if (_hwnd == IntPtr.Zero || IsSourceMinimized() || !NativeMethods.GetWindowRect(_hwnd, out var window))
        {
            return;
        }

        if (CorrectSizeToAspect(window.Width, window.Height) is not { } target)
        {
            return;
        }

        if (Math.Abs(target.Width - window.Width) < AspectTolerance && Math.Abs(target.Height - window.Height) < AspectTolerance)
        {
            return;
        }

        ScheduleAspectCorrection();
    }

    /// <summary>源窗口客户区尺寸变了就重算比例（缩略图目标矩形 + 窗口尺寸）。</summary>
    private void TrackSourceSizeChange()
    {
        // 最小化时客户区是"任务栏缩略图"那种又宽又扁的形状，不能当比例依据
        if (IsSourceMinimized() || !TryGetSourceSize(out var width, out var height))
        {
            return;
        }

        if (width == _lastSourceWidth && height == _lastSourceHeight)
        {
            return;
        }

        _lastSourceWidth = width;
        _lastSourceHeight = height;

        ScheduleThumbnailUpdate();
        ScheduleAspectCorrection();
        ApplyPreviewPlaceholder();
    }
    // ---------- 比例校正 ----------

    /// <summary>
    /// 画面比例已锁定时只需一次校正；但校正本身会改变窗口尺寸、进而再次触发布局回调，
    /// 所以不能在布局回调里直接改尺寸（会自我循环）。这里用"尺寸稳定后再校正一次"的防抖：
    /// 每次尺寸变化只把定时器往后推，等它真正停下来才动手。
    /// </summary>
    private void ScheduleAspectCorrection()
    {
        if (_stopped)
        {
            return;
        }

        _aspectCorrectionTimer.Stop();
        _aspectCorrectionTimer.Start();
    }

    private void OnAspectCorrectionTick(object? sender, EventArgs e)
    {
        _aspectCorrectionTimer.Stop();
        CorrectWindowSizeToAspect();
    }

    /// <summary>
    /// 把窗口尺寸校正成"画面区域与游戏客户区同比例"，并同步持久化。
    /// 位置不变，所以拖动过程中调用也安全。
    /// </summary>
    private void CorrectWindowSizeToAspect()
    {
        if (!_isShowing || _hwnd == IntPtr.Zero || _stopped || _applyingAspectCorrection)
        {
            return;
        }

        if (!NativeMethods.GetWindowRect(_hwnd, out var window))
        {
            return;
        }

        if (CorrectSizeToAspect(window.Width, window.Height) is not { } size)
        {
            return;
        }

        if (Math.Abs(size.Width - window.Width) < AspectTolerance && Math.Abs(size.Height - window.Height) < AspectTolerance)
        {
            return;
        }

        // 注意：这里**不能**再按"算出的尺寸与上次下发过的一样"来跳过（原实现有个 `_lastCorrectedSize` 去重）。
        // 窗口完全可能在两次校正之间被别的路径改偏几像素（拖动收尾、恢复位置、源画面比例变化……），
        // 那时算出的目标尺寸与上次相同、窗口却已经不对了——一去重就再也不修，表现为"画面上下（或左右）
        // 留一条透明边"，看起来像窗口没按画面比例。防自循环交给上面那条容差判断（下发后窗口就等于目标尺寸，
        // 下一轮必落在容差内）。
        _applyingAspectCorrection = true;
        _boundsPersistLock++;
        try
        {
            NativeMethods.SetWindowBounds(_hwnd, window.Left, window.Top, size.Width, size.Height);
        }
        finally
        {
            _boundsPersistLock--;
            _applyingAspectCorrection = false;
        }

        // 锁外回写：此时窗口矩形就是最终值
        PersistBounds();
    }

    /// <summary>
    /// 由当前的窗口矩形算出"与游戏客户区同比例"的窗口矩形（物理像素）；取不到源画面时返回 null。
    /// <para>
    /// <b>口径（阶段 44 的教训）</b>：全部用 <b>Win32 物理像素</b>——窗口矩形取 <c>GetWindowRect</c>，
    /// 客户区取 <c>GetClientRect</c>，标题栏高度取标题栏元素（固定 28）的渲染高度；
    /// <b>不要用 WPF 的布局值</b>（<c>ActualWidth</c>/<c>TransformToAncestor</c>）：窗口是用
    /// <c>SetWindowPos</c> 改尺寸的，实测 WPF 布局会滞后于实际窗口（见过"布局停在 460×320 DIP、实际窗口 485×110"），
    /// 一旦两边口径不同源，比例校正与缩略图摆放就会各算一套、画面区留边（留边处是透明的，
    /// 看起来就是"上下（或左右）多出一条透明背景，像没按画面比例"）。缩略图摆放（<see cref="UpdateThumbnailDestination"/>）
    /// 现在也用同一套 Win32 口径。
    /// </para>
    /// <para>
    /// 两种样式可调的维度不同：样式 0 标题栏高度固定 → 保持窗口高度、反算画面区宽度；
    /// 样式 1 无标题栏 → 保持宽度、反算高度。
    /// </para>
    /// </summary>
    private (int Width, int Height)? CorrectSizeToAspect(int requestedWidth, int requestedHeight)
    {
        // 关掉"锁定画面比例"后，窗口尺寸就是用户拖出来的尺寸，不再反算另一条边
        if (!Setting.LockAspectRatio)
        {
            return null;
        }

        // 源窗口最小化时**不要校正**：那时它的客户区是"任务栏缩略图"那种又宽又扁的小矩形
        // （实测最小化后 GetClientRect 给出的是很宽很矮的形状），拿它当比例依据会把预览窗
        // 压成很扁的一条——表现就是"最小化状态下启动预览，保存的尺寸没被沿用、高度明显变小"。
        // 保持调用方给的尺寸即可，等游戏还原后下一次校正自然会按真实比例修正。
        if (IsSourceMinimized())
        {
            return null;
        }

        if (!NativeMethods.GetWindowRect(_hwnd, out var window)
            || !NativeMethods.GetClientRect(_hwnd, out var client)
            || client.Width <= 0
            || client.Height <= 0
            || !TryGetSourceSize(out var sourceWidth, out var sourceHeight))
        {
            return null;
        }

        var padding = GetHighlightPadding();
        var paddingWidth = (int)Math.Round(padding.Horizontal);
        var paddingHeight = (int)Math.Round(padding.Vertical);
        var chromeHeight = GetChromeHeight();
        var aspect = (double)sourceWidth / sourceHeight;

        // 画面区域（物理像素）= 客户区 − 标题栏/名称条 − 高亮留白（三者都在客户区内部）
        var areaWidth = Math.Max(1, client.Width - paddingWidth);
        var areaHeight = Math.Max(1, client.Height - chromeHeight - paddingHeight);

        int width;
        int height;
        if (HasTitleBar)
        {
            // 标题栏高度固定 → 保持窗口高度，按比例反算画面区宽度
            height = window.Height;
            width = (int)Math.Round(areaHeight * aspect) + paddingWidth;
        }
        else
        {
            // 无固定名称条 → 保持宽度，按比例反算画面区高度
            width = requestedWidth;
            height = (int)Math.Round(areaWidth / aspect) + paddingHeight + chromeHeight;
        }

        // 用“保持比例缩放到最小尺寸/工作区”的同一套逻辑，而不是分别 Math.Max：
        // 分别夹会把 110×62 变成 136×62，破坏锁定比例；这里会得到 136×77。
        return ClampToWorkArea(width, height);
    }


    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        ScheduleThumbnailUpdate();

        // 尺寸变了就安排一次比例校正（防抖，稳定后才执行）
        ScheduleAspectCorrection();
    }

    // ---------- 交互 ----------

    private void AttachDragHandlers(UIElement element)
    {
        // 阶段 345：拖动/激活分别用哪个键由全局设置决定——两种键都订阅，按下时按设置分派。
        element.MouseDown += OnPointerDown;
        element.MouseMove += OnPointerMove;
        element.MouseUp += OnPointerUp;
        element.LostMouseCapture += (_, _) => ResetGesture();
        element.MouseLeave += (_, _) =>
        {
            if (!element.IsMouseCaptured) ResetGesture();
        };
    }

    private void ResetGesture(bool commit = false)
    {
        var rollback = _dragging && !commit;
        _dragCandidate = false;
        _activateCandidate = false;
        _dragging = false;
        _gestureButton = null;
        _snapSession.Reset();
        if (ThumbnailFrame.IsMouseCaptured) ThumbnailFrame.ReleaseMouseCapture();
        if (rollback && !_stopped)
        {
            NativeMethods.MoveWindow(_hwnd, _dragStartRect.Left, _dragStartRect.Top);
            MoveNameOverlay(_dragStartRect.Left, _dragStartRect.Top);
            Core.Log.Debug($"[预览手势] 中断回退 hwnd={_hwnd} pos={_dragStartRect.Left},{_dragStartRect.Top}");
        }
    }

    private void ActivateFromClick()
    {
        ResetGesture();
        _refreshAfterClick = true;
        _ = ActivateClickAsync(GameClientService.ActivateFromClick);
    }

    private async Task ActivateClickAsync(Func<IntPtr, bool> firstAttempt)
    {
        var id = GameClientService.BeginActivation();
        var source = Process.MainWindowHandle;
        var before = NativeMethods.GetForegroundWindow();
        if (source == IntPtr.Zero || source == before) return;

        var started = Environment.TickCount64;
        var input = NativeMethods.LastInputTime();
        var activated = firstAttempt(source);
        var after = NativeMethods.GetForegroundWindow();
        Core.Log.Debug($"[多开] 鼠标激活 id={id} pid={Process.ProcessId} source={source} foreground={before}->{after} result={activated}");

        // 成功时不等待也不再次激活。若焦点在点击过程中已经转移，尊重新的前台。
        if (activated || after == source || before == IntPtr.Zero || before != after || input == null) return;

        // 回到原 UI 线程后检查最新意图。调度拥堵时丢弃过期请求，不补抢焦点。
        await Task.Delay(60).ConfigureAwait(false);
        if (Dispatcher.HasShutdownStarted) return;
        await Dispatcher.InvokeAsync(() =>
        {
            var current = NativeMethods.GetForegroundWindow();
            if (!GameClientService.IsLatestActivation(id) || Environment.TickCount64 - started > 200
                || _stopped || _hiddenByPolicy || !IsVisible || Dispatcher.HasShutdownStarted
                || Process.MainWindowHandle != source || !NativeMethods.IsWindowVisible(source)
                || NativeMethods.IsIconic(source) || current != before || NativeMethods.LastInputTime() != input
                || NativeMethods.GetWindowOwner(source, out var pid) == 0
                || (Process.ProcessId > 0 && pid != Process.ProcessId))
            {
                Core.Log.Debug($"[多开] 跳过过期或状态已变化的激活重试 id={id} source={source} foreground={current}");
                return;
            }

            // 仅请求一次标准前台切换，不再还原窗口、不附加输入队列、不强制置顶。
            var result = NativeMethods.SetForegroundWindow(source);
            Core.Log.Debug($"[多开] 鼠标激活重试 id={id} source={source} foreground={current}->{NativeMethods.GetForegroundWindow()} result={result}");
        }, DispatcherPriority.Background);
    }

    /// <summary>设置值 0=左键、1=右键。</summary>
    private static bool IsConfiguredButton(MouseButton button, int configured)
        => configured == 1 ? button == MouseButton.Right : button == MouseButton.Left;

    private void OnPointerDown(object sender, MouseButtonEventArgs e)
    {
        GameClientService.BeginActivation();
        var isDragButton = IsConfiguredButton(e.ChangedButton, _globalSetting.DragMouseButton);
        var isActivateButton = IsConfiguredButton(e.ChangedButton, _globalSetting.ActivateMouseButton);
        if (!isDragButton && !isActivateButton)
        {
            // 未参与本功能的键（例如设置为左键拖动时的右键）不拦截，交给其它逻辑
            return;
        }

        // 双击也按两次完整的按下/抬起处理，避免第二次按下时提前切走游戏。
        if (_gestureButton != null) ResetGesture();
        _gestureStartTime = e.Timestamp;
        _gestureButton = e.ChangedButton;
        _dragCandidate = isDragButton;
        _activateCandidate = isActivateButton;
        _dragging = false;

        // 开始拖动/点击：收起悬停详情，避免弹层挡着操作
        HideOverlayDetails();

        if (isDragButton)
        {
            _gestureDpi = VisualTreeHelper.GetDpi(this);
            _dragCandidate = NativeMethods.GetCursorPos(out _dragStartCursor)
                && NativeMethods.GetWindowRect(_hwnd, out _dragStartRect);
            _snapSession.Reset();
        }

        // 非激活窗口可能无法捕获鼠标。保留原地抬键激活，离开画面则取消手势。
        ((UIElement)sender).CaptureMouse();
        e.Handled = true;
    }

    private void OnPointerMove(object sender, MouseEventArgs e)
    {
        if (!_dragCandidate || _gestureButton is null)
        {
            return;
        }

        var pressed = _gestureButton.Value == MouseButton.Right
            ? e.RightButton == MouseButtonState.Pressed
            : e.LeftButton == MouseButtonState.Pressed;
        if (!pressed)
        {
            return;
        }

        if (NativeMethods.GetCursorPos(out var cursor))
            MoveGesture(cursor.X - _dragStartCursor.X, cursor.Y - _dragStartCursor.Y, e.Timestamp);
    }

    private void MoveGesture(int dx, int dy, int timestamp)
    {
        if (!_dragging)
        {
            var elapsed = unchecked((uint)(timestamp - _gestureStartTime));
            var xDip = dx / _gestureDpi.DpiScaleX;
            var yDip = dy / _gestureDpi.DpiScaleY;
            var distance = Math.Sqrt(xDip * xDip + yDip * yDip);
            // 共用按键先过滤快速点击时的手抖。独立拖动键保持原有灵敏度。
            if (_activateCandidate
                ? distance < (elapsed < SharedDragDelayMs ? FastDragDip : SharedDragDip)
                : Math.Abs(dx) + Math.Abs(dy) < 4)
                return;

            _dragging = true;
            Core.Log.Debug($"[预览手势] 开始拖动 hwnd={_hwnd} button={_gestureButton} elapsed={elapsed}ms delta={dx},{dy} start={_dragStartRect.Left},{_dragStartRect.Top}");
        }

        var x = _dragStartRect.Left + dx;
        var y = _dragStartRect.Top + dy;

        // 拖动吸附：只吸其它预览窗。每个轴独立吸附，所以贴住顶边后仍可左右滑动。
        if (_globalSetting.SnapEnabled && _globalSetting.SnapDistance > 0 && _snapTargets is not null)
        {
            var proposed = new NativeMethods.RECT
            {
                Left = x,
                Top = y,
                Right = x + _dragStartRect.Width,
                Bottom = y + _dragStartRect.Height,
            };

            var snap = _snapSession.Snap(proposed, _snapTargets(), _globalSetting.SnapDistance);
            x = snap.X;
            y = snap.Y;
        }
        else
        {
            _snapSession.Reset();
        }

        NativeMethods.MoveWindow(_hwnd, x, y);
        MoveNameOverlay(x, y);
        // WM_MOVE 已同步画面层，拖动期间不回写配置。
    }

    private void OnPointerUp(object sender, MouseButtonEventArgs e)
    {
        if (_gestureButton is null || e.ChangedButton != _gestureButton.Value)
        {
            return;
        }

        // ReleaseMouseCapture 会同步触发 LostMouseCapture，先判断手势。
        if (_dragging)
        {
            if (NativeMethods.MonitorFromWindow(_hwnd, 0) == IntPtr.Zero)
            {
                ResetGesture();
                return;
            }
            ResetGesture(commit: true);
            PersistBounds();
            Core.Log.Debug($"[预览手势] 保存拖动 hwnd={_hwnd} pos={Setting.WinX},{Setting.WinY}");
        }
        else if (_activateCandidate) ActivateFromClick();
        else ResetGesture();
    }

    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var rect = GetRect();
        var factor = e.Delta > 0 ? 1.05 : 1.0 / 1.05;

        // 不锁比例时滚轮也是自由缩放：宽高各自乘倍率，不再按游戏画面比例反算另一条边。
        if (!Setting.LockAspectRatio)
        {
            var scaledWidth = Math.Max(MinPreviewWidthPx, (int)Math.Round(rect.Width * factor));
            var scaledHeight = Math.Max(MinPreviewHeightPx, (int)Math.Round(rect.Height * factor));
            var (freeWidth, freeHeight) = ClampToWorkArea(scaledWidth, scaledHeight);
            NativeMethods.SetWindowBounds(_hwnd, rect.X, rect.Y, freeWidth, freeHeight);
            PersistBounds();
            e.Handled = true;
            return;
        }

        if (!NativeMethods.GetClientRect(_hwnd, out var client)
            || !TryGetSourceSize(out var sourceWidth, out var sourceHeight))
        {
            return;
        }

        // 缩放的是**画面区域**，再换算回窗口尺寸——与比例校正（CorrectSizeToAspect）用同一口径。
        // 不能直接按窗口尺寸缩放：样式 0 的窗口含标题栏（约 35px），窗口比例 ≠ 画面比例，
        // 滚轮刚放大就会被 80ms 后的比例校正拉回去（用户反馈的"缩放放大又自动还原"）。
        var padding = GetHighlightPadding();
        var paddingWidth = (int)Math.Round(padding.Horizontal);
        var paddingHeight = (int)Math.Round(padding.Vertical);
        var chromeHeight = GetChromeHeight();
        var areaWidth = Math.Max(1, client.Width - paddingWidth);
        var areaHeight = Math.Max(1, client.Height - chromeHeight - paddingHeight);

        var maxWidth = rect.Width;
        var maxHeight = rect.Height;
        if (NativeMethods.TryGetMonitorWorkArea(_hwnd, out var workArea))
        {
            maxWidth = workArea.Width;
            maxHeight = workArea.Height;
        }

        var (targetAreaWidth, targetAreaHeight) = PreviewGeometry.ScalePreservingAspect(
            areaWidth,
            areaHeight,
            sourceWidth,
            sourceHeight,
            factor,
            MinPreviewWidthPx,
            MinPreviewHeightPx,
            Math.Max(MinPreviewWidthPx, maxWidth - paddingWidth),
            Math.Max(MinPreviewHeightPx, maxHeight - chromeHeight - paddingHeight));

        var (width, height) = ClampToWorkArea(
            targetAreaWidth + paddingWidth,
            targetAreaHeight + paddingHeight + chromeHeight);

        NativeMethods.SetWindowBounds(_hwnd, rect.X, rect.Y, width, height);
        PersistBounds();
        e.Handled = true;
    }

    private void PersistBounds()
    {
        // 阶段 346（修复 2）：布局未就绪 / 正在程序化摆放时不回写。
        // 这条堵死"窗口刚以默认矩形建出来就把默认值覆盖进已保存配置"的路径。
        if (_dragging || !_boundsReady || _boundsPersistLock > 0)
        {
            return;
        }

        NativeMethods.GetWindowRect(_hwnd, out var rect);
        Setting.WinW = rect.Width;
        Setting.WinH = rect.Height;

        // 完全移出所有显示器时不保存位置，避免下次预览开在看不见的地方
        if (NativeMethods.MonitorFromWindow(_hwnd, 0) != IntPtr.Zero)
        {
            Setting.WinX = rect.Left;
            Setting.WinY = rect.Top;
        }

        ScheduleThumbnailUpdate();
        SettingChanged?.Invoke(Setting);
    }

    private NativeMethods.RECT ResolveStartBounds()
    {
        var width = Setting.WinW > 0 ? Setting.WinW : 480;
        var height = Setting.WinH > 0 ? Setting.WinH : 270;

        if (Setting.WinW <= 0 || Setting.WinH <= 0)
        {
            // 无历史尺寸时按源画面比例给个默认大小（比例未知——例如源窗口最小化——就用 16:9 兜底）
            var aspect = SourceAspect;
            if (aspect <= 0)
            {
                aspect = 16.0 / 9.0;
            }

            width = 480;
            height = Math.Max(MinPreviewHeightPx, (int)Math.Round(480.0 / aspect));
        }

        // 旧存档可能保存了窄于系统最小宽度的尺寸；启动时先按同一套最小尺寸/工作区规则夹一次，
        // 否则会从第一帧就进入“实际 110 / WPF 136”的对账循环。
        (width, height) = ClampToWorkArea(width, height);

        var x = Setting.WinX;
        var y = Setting.WinY;
        NativeMethods.TryGetMonitorWorkArea(Process.MainWindowHandle, out var workArea);

        var maxX = Math.Max(workArea.Left, workArea.Right - width);
        var maxY = Math.Max(workArea.Top, workArea.Bottom - height);
        x = Math.Clamp(x, workArea.Left, maxX);
        y = Math.Clamp(y, workArea.Top, maxY);

        return new NativeMethods.RECT { Left = x, Top = y, Right = x + width, Bottom = y + height };
    }
}
