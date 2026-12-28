using System.Windows;
using System.Windows.Controls;
using TheGuideToTheNewEden.Core;
using TheGuideToTheNewEden.Core.Enums;
using TheGuideToTheNewEden.Core.Models.Character;
using TheGuideToTheNewEden.WPF.Services;
using TheGuideToTheNewEden.WPF.Services.Assets;
using TheGuideToTheNewEden.WPF.Services.Characters;
using TheGuideToTheNewEden.WPF.Services.Settings;
using TheGuideToTheNewEden.WPF.Views.Windows;
using Wpf.Ui.Controls;
using UserControl = System.Windows.Controls.UserControl;

namespace TheGuideToTheNewEden.WPF.Controls.Assets;

public partial class AssetBrowser : UserControl
{
    private readonly CharacterContext? _character;
    private bool Multi => _character == null;
    private AssetView _view = AssetView.Summary;
    private AssetSettingsWindow? _settingsWindow;
    private readonly HashSet<ToolWindow> _tools = [];
    private HashSet<PlaceKey> _places = [];
    private HashSet<string> _categories = [];
    private bool _locationsReady, _notified;
    private CancellationTokenSource? _session, _query;
    private AssetCatalog? _catalog;
    private AssetResults? _display;
    private CharacterAssets[] _sources = [];
    private HashSet<long>? _owners;
    private GameServerType? _server;
    private string? _language;
    private HashSet<AssetAccess> _roster = [];
    private bool _localized;
    private bool _active, _watching, _refreshQueued;

    internal event Action? Updated;
    internal event Action? ResultsChanged;
    internal AssetCatalog? Catalog => _catalog;
    internal AssetPricing? Prices => _pricing;
    internal AssetResults? Display => _display;
    internal bool PriceFailed => _priceFailed;
    internal bool PricingInProgress => Pricing.Visibility == Visibility.Visible;

    public AssetBrowser() : this(null) { }

    internal AssetBrowser(CharacterContext? character)
    {
        _character = character;
        InitializeComponent();
        Host.Margin = Multi ? new Thickness(20, 16, 20, 16) : new Thickness(6);
        Table.Activated += row => ShowAsset(row, Window.GetWindow(this));
        Report.DetailRequested += (report, metric, kind, group) =>
            ShowTool(new AssetAnalysisWindow(this, report, metric, kind, group).Shell, Window.GetWindow(this));
        SetMode();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private static string T(string key) => LanguageService.Get("Assets." + key);
    private static string F(string key, params object[] args) => LanguageService.Format("Assets." + key, args);

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _active = true;
        UpdateSubscriptions();
        if (!IsCurrent())
        {
            _ = RefreshAsync(false);
            return;
        }

        RefreshExpiredPrices();
        NotifyStatistics();
    }

    private void RefreshExpiredPrices()
    {
        if (_session != null && !PricingInProgress && !_priceFailed && _pricing?.Market.Expired == true)
            _ = LoadPricesAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _active = false;
        UpdateSubscriptions();
    }

    private IEnumerable<AuthorizedCharacterData> CurrentRoster() =>
        CharacterStore.Characters.Where(c => _character == null || c.CharacterID == _character.CharacterId);

    // 导航缓存按页面实例保留。角色顺序、令牌更新、同一角色换实例都不影响资产。
    private bool IsCurrent() => _session != null && _server == GameServerSelectorService.Value &&
        _language == LanguageService.Value && _localized == Config.NeedLocalization &&
        _roster.SetEquals(CurrentRoster().Select(AssetAccess.From));

    // 离开后只在工具窗仍打开或后台任务运行时监听切服等变更。空闲后解除静态事件引用。
    private void UpdateSubscriptions()
    {
        var watch = _active || _tools.Count > 0 || (_session != null && (!_locationsReady || PricingInProgress));
        if (watch == _watching) return;
        _watching = watch;
        if (watch)
        {
            CharacterStore.Changed += Reload;
            CoreInitializer.GameServerChanged += Reload;
            LanguageService.LanguageChanged += Reload;
        }
        else
        {
            CharacterStore.Changed -= Reload;
            CoreInitializer.GameServerChanged -= Reload;
            LanguageService.LanguageChanged -= Reload;
        }
    }

    private void Reload(object? sender, EventArgs e) => QueueRefresh();
    private void Reload(object? sender, string language) => QueueRefresh();
    private void QueueRefresh()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.InvokeAsync(QueueRefresh); return; }
        if (_refreshQueued) return;
        _refreshQueued = true;
        Dispatcher.InvokeAsync(() =>
        {
            _refreshQueued = false;
            if (_session == null || IsCurrent()) return;
            if (_active) _ = RefreshAsync(false);
            else Stop();
        });
    }

    private static void Cancel(ref CancellationTokenSource? source)
    {
        source?.Cancel();
        source?.Dispose();
        source = null;
    }

    internal void Stop()
    {
        Cancel(ref _query);
        Cancel(ref _valuation);
        Cancel(ref _session);
        Report.Clear();
        foreach (var tool in _tools.ToArray())
            if (_tools.Contains(tool)) tool.Close();
        SetWaiting(false);
        UpdateSubscriptions();
    }

    // 每个资产控件独立管理首屏等待。切换功能或角色时保留原进度，估值只使用卡片上的进度条。
    private void SetWaiting(bool busy)
    {
        if (busy) WaitingText.Text = T("Loading");
        Host.IsEnabled = !busy;
        Waiting.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void RefreshClick(object sender, RoutedEventArgs e) => await RefreshAsync(true);

    internal async Task RefreshAsync(bool force)
    {
        if (!force && IsCurrent()) return;
        Stop();
        var token = (_session = new()).Token;
        _language = LanguageService.Value;
        _localized = Config.NeedLocalization;
        var characters = CurrentRoster().ToArray();
        _roster = characters.Select(AssetAccess.From).ToHashSet();
        SetMode();
        var server = GameServerSelectorService.Value;
        if (_server != server)
        {
            _server = server;
            _owners = null;
            _places = [];
            _categories = [];
        }
        _catalog = null;
        _sources = [];
        _display = null;
        _pricing = null;
        _settings = null;
        _priceFailed = false;
        _typeIds = [];
        SetLoading(false);
        Quantity.Text = Types.Text = Value.Text = "—";
        Retry.Visibility = Visibility.Collapsed;
        SettingsButton.IsEnabled = false;
        SettingsButton.ToolTip = T("Settings");
        _locationsReady = _notified = false;
        UpdateSubscriptions();
        Statistics.IsEnabled = false;
        Table.Clear("");
        ShowRefreshHint();

        try
        {
            var contexts = characters.Select(c => _character != null && c == _character.Character
                ? _character : new CharacterContext(c)).ToArray();
            if (contexts.Length == 0)
            {
                Table.Message = T("NoOwners");
                return;
            }
            SetWaiting(true);
            var sources = new CharacterAssets[contexts.Length];
            int done = 0;
            var parallel = new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = token };
            await Parallel.ForEachAsync(Enumerable.Range(0, contexts.Length), parallel, async (index, ct) =>
            {
                sources[index] = await AssetSnapshotService.LoadAsync(contexts[index], force, ct);
                var count = Interlocked.Increment(ref done);
                if (count % 4 == 0)
                    await Dispatcher.InvokeAsync(() =>
                    {
                        if (!token.IsCancellationRequested) WaitingText.Text = F("Sync", done, contexts.Length);
                    });
            });
            token.ThrowIfCancellationRequested();
            _sources = sources;
            _owners?.IntersectWith(sources.Select(s => s.Context.CharacterId));
            if (_owners?.Count == 0) _owners = null;
            var usable = sources.Where(s => s.Snapshot != null).ToArray();
            UpdateStatus();
            if (usable.Length == 0)
            {
                SettingsButton.IsEnabled = Multi;
                Table.Message = T("Unavailable");
                return;
            }

            var types = await Task.Run(() => AssetCatalog.ReadTypes(usable), token);
            var basic = await Task.Run(() => AssetCatalog.CreateAsync(usable, types, token), token);
            token.ThrowIfCancellationRequested();
            SetCatalog(basic);
            _typeIds = types.Keys.ToArray();
            await RenderAsync(false);
            token.ThrowIfCancellationRequested();
            SetWaiting(false);
            if (_typeIds.Length != 0) _ = LoadPricesAsync();

            await Parallel.ForEachAsync(usable, parallel, async (source, ct) =>
            {
                try { await AssetSnapshotService.EnrichAsync(source, types, force, ct); }
                catch (Exception ex) when (!ct.IsCancellationRequested) { Log.Error(ex); }
            });
            token.ThrowIfCancellationRequested();
            if (usable.Any(s => s.Details.Names.Count != 0 || s.Details.ShipId != 0) || basic.Lines.Any(l => l.Place.Unknown))
            {
                var enriched = await Task.Run(() => AssetCatalog.CreateAsync(usable, types, token), token);
                token.ThrowIfCancellationRequested();
                SetCatalog(enriched);
                if (types.Count != _typeIds.Length)
                {
                    _typeIds = types.Keys.ToArray();
                    if (_pricing != null) _ = LoadPricesAsync();
                }
                await RenderAsync(false);
                token.ThrowIfCancellationRequested();
                Updated?.Invoke();
            }
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Log.Error(ex);
            ShowRefreshHint(T("LoadFailed"));
            if (_catalog == null) Table.Message = T("LoadFailed");
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                SetWaiting(false);
                _locationsReady = true;
                UpdateSubscriptions();
                NotifyStatistics();
            }
        }
    }

    private void SetCatalog(AssetCatalog catalog)
    {
        _catalog = catalog;
        // 筛选快照也被后台查询使用，替换集合，不原地修改。
        if (_places.Count != 0)
            _places = catalog.Places.Select(p => p.Key).Where(_places.Contains).ToHashSet();
        if (_categories.Count != 0)
            _categories = catalog.Categories.Where(_categories.Contains).ToHashSet();
        SettingsButton.IsEnabled = true;
        _settingsWindow?.SetCatalog(catalog);
        UpdateSettingsHint();
    }

    private void UpdateStatus()
    {
        var selected = _sources.Where(s => _owners == null || _owners.Contains(s.Context.CharacterId)).ToArray();
        UpdateSettingsHint();
        var warnings = selected.Where(s => s.Warning != null)
            .Select(s => Multi ? $"{s.Context.Name} · {Describe(s)}" : Describe(s));
        ShowRefreshHint(string.Join(Environment.NewLine, warnings));
    }

    private void ShowRefreshHint(string? warning = null)
    {
        if (string.IsNullOrEmpty(warning))
        {
            RefreshButton.ClearValue(ForegroundProperty);
            RefreshButton.ToolTip = T("Refresh");
            return;
        }
        RefreshButton.SetResourceReference(ForegroundProperty, "SystemFillColorCautionBrush");
        RefreshButton.ToolTip = T("Refresh") + Environment.NewLine + warning;
    }

    internal static string Describe(CharacterAssets source) => source.Warning == null ? "" :
        LanguageService.Get(source.Warning) + " · " + T(source.Snapshot == null ? "Skipped" : "Cached");

    private void SetMode()
    {
        var current = _view switch
        {
            AssetView.Summary => Summary, AssetView.Ships => Ships, AssetView.Analysis => Analysis, _ => Detail
        };
        foreach (var button in new[] { Summary, Detail, Ships, Analysis })
        {
            button.Appearance = button == current ? ControlAppearance.Secondary : ControlAppearance.Transparent;
            button.FontWeight = button == current ? FontWeights.SemiBold : FontWeights.Normal;
        }
        var ships = _view == AssetView.Ships;
        QuantityLabel.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, ships ? "Assets.ShipCount" : "Assets.TotalQuantity");
        TypesLabel.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, ships ? "Assets.ShipTypes" : "Assets.Types");
        ValueLabel.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, ships ? "Assets.FleetValue" : "Assets.TotalValue");
        ValueLabel.ToolTip = ships ? T("FleetHelp") : null;
        Search.SetResourceReference(Wpf.Ui.Controls.TextBox.PlaceholderTextProperty, ships ? "Assets.ShipSearch" : "Assets.Search");
        Search.ToolTip = T(ships ? "ShipSearch" : "Search");
        Table.Configure(Multi, _view);
        if (_view != AssetView.Analysis) Report.Clear();
        Table.Visibility = Visibility.Visible;
    }

    private void ChangeView(object sender, RoutedEventArgs e)
    {
        var next = sender == Summary ? AssetView.Summary : sender == Ships ? AssetView.Ships :
            sender == Analysis ? AssetView.Analysis : AssetView.Detail;
        if (_view == next) return;
        _view = next;
        SetMode();
        _ = RenderAsync(true);
    }

    private void SearchChanged(object sender, TextChangedEventArgs e) => _ = RenderAsync(true, true);

    private void UpdateSettingsHint()
    {
        var items = new List<string>();
        if (Multi) items.Add(F(_owners == null ? "AllOwners" : "Selection", _owners?.Count ?? _sources.Length));
        if (_places.Count == 0 || _catalog == null) items.Add(T("AnyLocation"));
        else items.Add(_places.Count > 3 ? $"{T("Location")} · {F("Selected", _places.Count)}" :
            string.Join(", ", _catalog.Places.Where(p => _places.Contains(p.Key)).Select(p => p.Label)));
        items.Add(_categories.Count switch
        {
            0 => T("AnyCategory"),
            > 3 => $"{T("Category")} · {F("Selected", _categories.Count)}",
            _ => string.Join(", ", _categories)
        });
        if (_settings != null)
            items.Add($"{_settings.Location?.Name} · {T(_settings.SellPriceType.ToString())} × {_settings.SellPercent:0.##}%");
        SettingsButton.ToolTip = string.Join(Environment.NewLine, items);
    }

    private void OpenSettings(object sender, RoutedEventArgs e)
    {
        if (_settingsWindow is { } existing)
        {
            if (existing.Shell.WindowState == WindowState.Minimized) existing.Shell.WindowState = WindowState.Normal;
            existing.Shell.Activate();
            return;
        }
        var dialog = new AssetSettingsWindow(Multi, _sources, _owners, _catalog, _places, _categories, _settings);
        _settingsWindow = dialog;
        dialog.Shell.Closed += (_, _) => _settingsWindow = null;
        dialog.Applied += async () => await ApplySettingsAsync(dialog);
        ShowTool(dialog.Shell, Window.GetWindow(this));
    }

    private async Task ApplySettingsAsync(AssetSettingsWindow dialog)
    {
        var places = dialog.SelectedPlaces;
        var categories = dialog.SelectedCategories;
        var reset = !_places.SetEquals(places) || !_categories.SetEquals(categories) ||
            (_owners == null ? dialog.Owners != null : dialog.Owners == null || !_owners.SetEquals(dialog.Owners));
        _owners = dialog.Owners;
        _places = places;
        _categories = categories;
        if (dialog.Pricing != null)
        {
            _settings = dialog.Pricing;
            if (_pricing != null) _pricing = new(_pricing.Market, _settings);
        }
        UpdateStatus();
        await RenderAsync(reset);
        Updated?.Invoke();
    }

    private async Task RenderAsync(bool reset, bool debounce = false)
    {
        if (_catalog is not { } catalog || _session == null) return;
        RefreshExpiredPrices();
        Cancel(ref _query);
        var token = (_query = new()).Token;
        var filter = new AssetFilter(_owners, Search.Text.Trim(), _categories, _places);
        var view = _view;
        var pricing = _pricing;
        try
        {
            if (debounce) await Task.Delay(200, token);
            var result = await Task.Run(() => view == AssetView.Ships
                ? ShipInventory.Compute(catalog, filter, pricing, token)
                : AssetResults.Compute(catalog.Lines, filter, view is AssetView.Summary or AssetView.Analysis, pricing, token), token);
            token.ThrowIfCancellationRequested();
            _display = result;
            var available = _sources.Any(s => s.Snapshot != null &&
                (_owners == null || _owners.Contains(s.Context.CharacterId)));
            Quantity.Text = available ? result.Quantity.ToString("N0") : "—";
            Types.Text = available ? result.Types.ToString("N0") : "—";
            Value.Text = _priceFailed ? T("PriceFailed") : available ? result.Value?.ToString("N2") ?? "—" : "—";
            Statistics.IsEnabled = available;
            Statistics.SetResourceReference(ForegroundProperty, result.Unknown + result.Historical + result.Missing > 0
                || pricing?.Market.Failed > 0 ? "SystemFillColorCautionBrush" : "TextFillColorSecondaryBrush");
            if (view == AssetView.Analysis && available)
            {
                Table.Visibility = Visibility.Collapsed;
                Report.Visibility = Visibility.Visible;
                await Report.BindAsync(result, reset, token);
            }
            else
            {
                Report.Clear();
                Table.Visibility = Visibility.Visible;
                await Table.BindAsync(result.Ships ?? result.Rows, reset);
            }
            if (!token.IsCancellationRequested) ResultsChanged?.Invoke();
            if (!token.IsCancellationRequested && !available) Table.Message = T("Unavailable");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Log.Error(ex);
            if (!token.IsCancellationRequested)
            {
                Statistics.IsEnabled = false;
                Report.Clear();
                Table.Visibility = Visibility.Visible;
                Table.Clear(T("LoadFailed"));
            }
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                _query?.Dispose();
                _query = null;
                NotifyStatistics();
            }
        }
    }

    // 初次同步、位置补齐、估值可能以任意顺序结束。只对最后一次有效查询通知一次。
    private void NotifyStatistics()
    {
        if (!_active || _notified || !_locationsReady || PricingInProgress || _query != null ||
            _session == null || !Statistics.IsEnabled || _display is not { } result) return;
        _notified = true;
        var title = Multi ? T("Statistics") : $"{_character!.Name} · {T("Statistics")}";
        var summary = F("Unresolved", result.Unknown);
        if (_priceFailed)
            summary += " · " + T("PriceFailed");
        else
            summary += $" · {F("Fallback", result.Historical)} · {F("Missing", result.Missing)}";
        if (_pricing?.Market.Failed is > 0 and var failed) summary += " · " + F("FailedQuotes", failed);
        PageNotifyService.Info(title + Environment.NewLine + summary);
    }

    private void ShowStatistics(object sender, RoutedEventArgs e)
    {
        if (_display == null) return;
        ShowTool(new AssetStatisticsWindow(this, Multi).Shell, Window.GetWindow(this));
    }

    private void Resize(object sender, SizeChangedEventArgs e)
    {
        var width = Host.ActualWidth;
        foreach (var button in new[] { Summary, Detail, Ships, Analysis })
        {
            if (width < 525) button.Padding = new Thickness(5, 4, 5, 4);
            else button.ClearValue(PaddingProperty);
        }
        QuantityBadge.Visibility = TypeBadge.Visibility = PriceBadge.Visibility =
            width >= 850 ? Visibility.Visible : Visibility.Collapsed;
        Quantity.FontSize = Types.FontSize = Value.FontSize = width < 620 ? 15 : width < 850 ? 18 : 21;
    }

    internal void ShowAsset(AssetRow row, Window? owner)
    {
        if (_display == null || _catalog == null) return;
        var tool = row.Ship != null ? new AssetShipWindow(this, row, Multi).Shell :
            row.Line == null ? new AssetRecordsWindow(this, row, _display.Filter, Multi).Shell :
            new AssetLocationWindow(this, row, _display.Filter, Multi).Shell;
        ShowTool(tool, owner);
    }

    internal void ShowTool(ToolWindow tool, Window? owner)
    {
        tool.Owner = owner;
        _tools.Add(tool);
        tool.Closed += (_, _) =>
        {
            _tools.Remove(tool);
            UpdateSubscriptions();
        };
        tool.Show();
    }
}
