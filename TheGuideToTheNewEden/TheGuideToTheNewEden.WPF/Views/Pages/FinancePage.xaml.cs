using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TheGuideToTheNewEden.Core;
using TheGuideToTheNewEden.WPF.Controls.Finance;
using TheGuideToTheNewEden.WPF.Services;
using TheGuideToTheNewEden.WPF.Services.Characters;
using TheGuideToTheNewEden.WPF.Services.Finance;
using TheGuideToTheNewEden.WPF.Services.Settings;
using static TheGuideToTheNewEden.WPF.Controls.Finance.FinanceUi;

namespace TheGuideToTheNewEden.WPF.Views.Pages;

public partial class FinancePage : Page
{
    private readonly FinanceReport _overview = new(), _flows = new(), _wealth = new();
    private readonly FinanceLedger _journal = new(), _trades = new();
    private readonly UserControl[] _views;
    private readonly bool[] _ready = new bool[5];
    private readonly string?[] _messages = new string?[5];
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(2) };
    private CancellationTokenSource? _sessionToken, _selectionToken;
    private FinanceSession? _session;
    private Account[] _accounts = [];
    private Movement[]? _movements;
    private Trade[]? _fills;
    private HashSet<long> _selected = [];
    private int _period = 7;
    private DateOnly? _openingDate;
    private bool _busy, _pricing, _localized;
    private string _language = "", _priceNote = "";
    private (int Index, Drill Target)? _pending;
    private int? _back;
    private bool _switching;
    private Window? _host;
    private Account[] SelectedAccounts => _accounts.Where(a => _selected.Contains(a.Pilot.Id)).ToArray();

    public FinancePage()
    {
        InitializeComponent();
        _views = [_overview, _flows, _wealth, _journal, _trades];
        foreach (var view in _views)
        {
            view.Visibility = Visibility.Collapsed;
            ViewsHost.Children.Add(view);
            if (view is FinanceReport report)
            {
                report.Journal += target => Navigate(3, target);
                report.Details += ShowPilot;
                report.Rules += ShowRules;
            }
        }
        _trades.OpenTrade += ShowTrade;
        _journal.OpenMovement += ShowMovement;
        Options.Click += (_, _) => ShowSettings();
        Refresh.Click += (_, _) => _ = RefreshAsync(true);
        Rules.Click += (_, _) => ShowRules();
        Status.MouseLeftButtonUp += (_, _) => ShowRules();
        Back.Click += (_, _) => { if (_back is { } index) Tabs.SelectedIndex = index; };
        Tabs.SelectionChanged += (_, e) =>
        {
            if (e.Source != Tabs) return;
            if (!_switching) { _back = null; _pending = null; }
            Display();
        };
        Loaded += OnLoaded;
        _timer.Tick += (_, _) => CheckCurrent();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_host == null && Window.GetWindow(this) is { } window)
        {
            _host = window;
            window.Closed += OnClosed;
            CharacterStore.Changed += Changed;
            CoreInitializer.GameServerChanged += Changed;
            LanguageService.LanguageChanged += Changed;
            _timer.Start();
        }
        CheckCurrent();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _timer.Stop();
        CharacterStore.Changed -= Changed;
        CoreInitializer.GameServerChanged -= Changed;
        LanguageService.LanguageChanged -= Changed;
        Stop();
    }

    private void Changed(object? sender, EventArgs e) => Dispatcher.InvokeAsync(CheckCurrent);
    private void Changed(object? sender, string language) => Dispatcher.InvokeAsync(CheckCurrent);

    private void CheckCurrent()
    {
        if (_host != null && !_timer.IsEnabled) return;
        var s = _session;
        if (s == null || s.Server != GameServerSelectorService.Value || s.Today != DateOnly.FromDateTime(DateTime.Today)
            || _localized != Config.NeedLocalization ||
            !s.Pilots.ToHashSet().SetEquals(CharacterStore.Characters.Select(FinanceSession.Identify)))
        {
            _ = RefreshAsync(false);
        }
        else if (_language != LanguageService.Value)
        {
            _language = LanguageService.Value;
            ApplySelection();
        }
    }

    private void Stop()
    {
        _sessionToken?.Cancel();
        _sessionToken?.Dispose();
        _sessionToken = null;
        _selectionToken?.Cancel();
        _selectionToken?.Dispose();
        _selectionToken = null;
        _journal.Cancel();
        _trades.Cancel();
        _overview.Clear();
        _flows.Clear();
        _wealth.Clear();
        CloseTools();
    }

    private void Navigate(int index, Drill target)
    {
        _back = Tabs.SelectedIndex;
        _pending = (index, target);
        _switching = true;
        Tabs.SelectedIndex = index;
        _switching = false;
        Display();
    }

    private void Display()
    {
        var s = _session;
        if (s == null || Tabs.SelectedIndex < 0) return;
        var index = Tabs.SelectedIndex;
        var empty = s.Pilots.Length == 0;
        var message = empty ? T("NoPilots") : _messages[index];
        if (_ready[index] && _pending is { } link && link.Index == index)
        {
            _pending = null;
            if (message == null) _ = ((FinanceLedger)_views[index]).Apply(link.Target);
        }
        for (var i = 0; i < _views.Length; i++)
            _views[i].Visibility = index == i && _ready[i] && message == null ? Visibility.Visible : Visibility.Collapsed;
        Message.Text = message;
        Message.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
        Waiting.Visibility = message == null && !_ready[index] ? Visibility.Visible : Visibility.Collapsed;
        Back.Visibility = _back.HasValue ? Visibility.Visible : Visibility.Collapsed;
        Options.IsEnabled = !empty;
        var area = _selected.Count == s.Pilots.Length ? T("All") : F("PilotCount", _selected.Count);
        var range = index switch
        {
            2 => _openingDate is { } start ? $"{start:MM/dd} – {s.Today:MM/dd}" : F("Period", _period),
            3 => T("Journal"),
            4 => T("Trades"),
            _ => $"{s.Today.AddDays(1 - _period):MM/dd} – {s.Today:MM/dd}"
        };
        Scope.Text = $"{T(s.Server.ToString())}    ·    {area}    ·    {range}    ·    ISK";
        Status.Text = empty ? "" : (_busy ? T("Syncing") : (s.Issues.IsEmpty ? T("Synced") : T("Status")) + $"  {s.Sampled:MM/dd HH:mm}") +
            (s.Issues.IsEmpty ? "" : "    ⚠ " + F("Issues", s.Issues.Count));
        Status.ToolTip = s.Issues.IsEmpty ? T("Rules") : string.Join(Environment.NewLine, s.Issues.Take(6).Select(x => x.Name + "  " + T(x.Issue)));
    }

    private async Task RefreshAsync(bool force)
    {
        Stop();
        _sessionToken = new();
        var token = _sessionToken.Token;
        _language = LanguageService.Value;
        _localized = Config.NeedLocalization;
        var session = _session = new(GameServerSelectorService.Value, CharacterStore.Characters.ToArray(), force, token);
        _accounts = [];
        _movements = null;
        _fills = null;
        _busy = _pricing = session.Pilots.Length != 0;
        _priceNote = T("Estimating");
        ReadSelection(session);
        ApplySelection();
        if (!_busy) return;
        try
        {
            await Task.WhenAll(LoadAccounts(), LoadJournal(), LoadTrades());
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Log.Error(ex);
            if (!token.IsCancellationRequested)
            {
                session.Issues.Enqueue(("", "Error"));
                for (var i = 0; i < 5; i++) if (!_ready[i]) _messages[i] = T("Error");
            }
        }
        finally
        {
            if (!token.IsCancellationRequested) { _busy = false; Display(); }
        }

        async Task LoadAccounts()
        {
            var balances = await Task.Run(session.BalancesAsync, token);
            token.ThrowIfCancellationRequested();
            _accounts = balances;
            ShowAccounts(Comparison.Empty);
            await LoadValues();
        }

        async Task LoadJournal()
        {
            try
            {
                var rows = await Task.Run(session.JournalAsync, token);
                token.ThrowIfCancellationRequested();
                _movements = rows;
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                Log.Error(ex);
                session.Issues.Enqueue(("", "JournalError"));
                _movements = [];
            }
            await BindJournal(_selectionToken!.Token);
        }

        async Task LoadTrades()
        {
            try
            {
                var rows = await Task.Run(session.TradesAsync, token);
                token.ThrowIfCancellationRequested();
                _fills = rows;
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                Log.Error(ex);
                session.Issues.Enqueue(("", "TradeError"));
                _fills = [];
            }
            await BindTrades(_selectionToken!.Token);
        }

        async Task LoadValues()
        {
            // 合并高频行情进度，避免为每个类型排一个 UI 任务。
            long last = 0;
            void Progress(string key, int done, int total)
            {
                long now = Environment.TickCount64;
                if (done < total && now - Interlocked.Read(ref last) < 200) return;
                Interlocked.Exchange(ref last, now);
                Dispatcher.InvokeAsync(() =>
                {
                    if (token.IsCancellationRequested || !_pricing) return;
                    _priceNote = $"{LanguageService.Get(key)}   {done:N0} / {total:N0}";
                    _overview.Progress(_priceNote);
                    _wealth.Progress(_priceNote);
                });
            }
            try
            {
                var values = await Task.Run(() => session.ValueAsync(Progress), token);
                token.ThrowIfCancellationRequested();
                _accounts = values;
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                Log.Error(ex);
                session.Issues.Enqueue(("", "PriceError"));
            }
            _pricing = false;
            await CompareAsync(_selectionToken!.Token);
        }
    }

    private void ApplySelection()
    {
        _selectionToken?.Cancel();
        _selectionToken?.Dispose();
        _selectionToken = CancellationTokenSource.CreateLinkedTokenSource(_sessionToken!.Token);
        var ct = _selectionToken.Token;
        _pending = null;
        _back = null;
        _openingDate = null;
        _journal.Cancel();
        _trades.Cancel();
        Array.Clear(_ready);
        Array.Clear(_messages);
        Display();
        if (_accounts.Length > 0)
        {
            if (_pricing) ShowAccounts(Comparison.Empty);
            else _ = CompareAsync(ct);
        }
        if (_movements != null) _ = BindJournal(ct);
        if (_fills != null) _ = BindTrades(ct);
    }

    private void ShowAccounts(Comparison comparison)
    {
        _openingDate = comparison.Days.FirstOrDefault()?.Day;
        var accounts = SelectedAccounts;
        var note = _pricing ? _priceNote : accounts.Any(a => a.Sample == null) ? T("Incomplete") : T("NeedHistory");
        _overview.Overview(accounts, comparison, _pricing, note);
        _wealth.Growth(accounts, comparison, _session!.Today, note, _pricing);
        _ready[0] = _ready[2] = true;
        Display();
    }

    private async Task CompareAsync(CancellationToken ct)
    {
        var session = _session!;
        var samples = SelectedAccounts.Select(a => a.Sample).OfType<Snapshot>().ToArray();
        var period = _period;
        var result = Comparison.Empty;
        if (session.History != null && samples.Length == _selected.Count)
        {
            try { result = await Task.Run(() => session.History.Compare(samples, session.Today, period, ct), ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) { Log.Error(ex); session.Issues.Enqueue(("", "ReadError")); }
        }
        if (!ct.IsCancellationRequested) ShowAccounts(result);
    }

    private async Task BindJournal(CancellationToken ct)
    {
        var session = _session!;
        var selected = _selected;
        var pilots = session.Pilots.Where(p => selected.Contains(p.Id) && session.HasJournal(p.Id)).ToArray();
        var rows = _movements!;
        var period = _period;
        try
        {
            if (pilots.Length == 0) _messages[1] = _messages[3] = T("NoJournal");
            else
            {
                var flow = await Task.Run(() => CashFlow.Build(rows, selected, session.Today, period, ct), ct);
                ct.ThrowIfCancellationRequested();
                _flows.Flows(pilots, flow);
                _ready[1] = true;
                Display();
                await _journal.BindAsync(pilots, session.Today, period, rows, null, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        catch (Exception ex) { Log.Error(ex); _messages[1] = _messages[3] = T("Error"); }
        if (!ct.IsCancellationRequested) { _ready[1] = _ready[3] = true; Display(); }
    }

    private async Task BindTrades(CancellationToken ct)
    {
        var session = _session!;
        var pilots = session.Pilots.Where(p => _selected.Contains(p.Id) && session.HasTrades(p.Id)).ToArray();
        try
        {
            if (pilots.Length == 0) _messages[4] = T("NoTrades");
            else await _trades.BindAsync(pilots, session.Today, _period, null, _fills!, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        catch (Exception ex) { Log.Error(ex); _messages[4] = T("Error"); }
        if (!ct.IsCancellationRequested) { _ready[4] = true; Display(); }
    }
}
