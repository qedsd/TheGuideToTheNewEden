using System.Windows;
using System.Windows.Controls;
using TheGuideToTheNewEden.Core;
using TheGuideToTheNewEden.Core.Enums;
using TheGuideToTheNewEden.Core.Models.Character;
using TheGuideToTheNewEden.WPF.Services;
using TheGuideToTheNewEden.WPF.Services.Assets;
using TheGuideToTheNewEden.WPF.Services.Characters;
using TheGuideToTheNewEden.WPF.Services.Settings;
using Wpf.Ui.Controls;
using UserControl = System.Windows.Controls.UserControl;

namespace TheGuideToTheNewEden.WPF.Controls.Assets;

public partial class AssetBrowser : UserControl
{
    private readonly CharacterContext? _character;
    private bool Multi => _character == null;
    private bool _grouped = true;
    private AssetSettingsWindow? _settingsWindow;
    private HashSet<PlaceKey> _places = [];
    private HashSet<string> _categories = [];
    private bool _waiting, _locationsReady, _notified;
    private CancellationTokenSource? _session, _query;
    private AssetCatalog? _catalog;
    private AssetResults? _display;
    private CharacterAssets[] _sources = [];
    private HashSet<long>? _owners;
    private GameServerType? _server;
    private string? _language;
    private (AuthorizedCharacterData Character, string? Scopes)[] _roster = [];
    private bool _active, _watching, _refreshQueued;

    internal event Action? Updated;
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

        // 导航和角色子页签会复用页面。首屏还未完成时沿用原请求，不重新取数。
        if (!_locationsReady && _catalog == null) ShowWaiting();
        NotifyStatistics();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _active = false;
        _settingsWindow?.Close();
        HideWaiting();
        UpdateSubscriptions();
    }

    private IEnumerable<(AuthorizedCharacterData Character, string? Scopes)> CurrentRoster() =>
        CharacterStore.Characters.Where(c => _character == null || c.CharacterID == _character.CharacterId)
            .Select(c => (c, (string?)c.Scopes));

    private bool IsCurrent() => _session != null && _server == GameServerSelectorService.Value &&
        _language == LanguageService.Value && _roster.SequenceEqual(CurrentRoster());

    // 离开后只在同步或估值仍运行时监听切服等变更。任务结束即解除静态事件引用。
    private void UpdateSubscriptions()
    {
        var watch = _active || (_session != null && (!_locationsReady || PricingInProgress));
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
        _settingsWindow?.Close();
        HideWaiting();
        UpdateSubscriptions();
    }

    private void ShowWaiting()
    {
        if (_waiting || !_active) return;
        _waiting = true;
        PageNotifyService.ShowWaiting(T("Loading"));
    }

    private void HideWaiting()
    {
        if (!_waiting) return;
        _waiting = false;
        PageNotifyService.HideWaiting();
    }

    private async void RefreshClick(object sender, RoutedEventArgs e) => await RefreshAsync(true);

    internal async Task RefreshAsync(bool force)
    {
        Stop();
        var token = (_session = new()).Token;
        _language = LanguageService.Value;
        _roster = CurrentRoster().ToArray();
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
            var contexts = _roster.Select(c => _character != null && c.Character == _character.Character
                ? _character : new CharacterContext(c.Character)).ToArray();
            if (contexts.Length == 0)
            {
                Table.Message = T("NoOwners");
                return;
            }
            ShowWaiting();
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
                        if (_waiting && !token.IsCancellationRequested) PageNotifyService.UpdateWaiting(F("Sync", done, contexts.Length));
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
            HideWaiting();
            if (_typeIds.Length != 0) _ = LoadPricesAsync(force);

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
                HideWaiting();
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
        Detail.Appearance = _grouped ? ControlAppearance.Transparent : ControlAppearance.Secondary;
        Summary.Appearance = _grouped ? ControlAppearance.Secondary : ControlAppearance.Transparent;
        Detail.FontWeight = _grouped ? FontWeights.Normal : FontWeights.SemiBold;
        Summary.FontWeight = _grouped ? FontWeights.SemiBold : FontWeights.Normal;
        Table.Configure(Multi, _grouped);
    }

    private void ChangeView(object sender, RoutedEventArgs e)
    {
        if (_grouped == (sender == Summary)) return;
        _grouped = !_grouped;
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

    private async void OpenSettings(object sender, RoutedEventArgs e)
    {
        var dialog = new AssetSettingsWindow(Multi, _sources, _owners, _catalog, _places, _categories, _settings)
            { Owner = Window.GetWindow(this) };
        _settingsWindow = dialog;
        try
        {
            if (dialog.ShowDialog() != true) return;
        }
        finally { _settingsWindow = null; }
        await ApplySettingsAsync(dialog);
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
    }

    private async Task RenderAsync(bool reset, bool debounce = false)
    {
        if (_catalog is not { } catalog || _session == null) return;
        Cancel(ref _query);
        var token = (_query = new()).Token;
        var filter = new AssetFilter(_owners, Search.Text.Trim(), _categories, _places);
        var grouped = _grouped;
        var pricing = _pricing;
        try
        {
            if (debounce) await Task.Delay(200, token);
            var result = await Task.Run(() => AssetResults.Compute(catalog.Lines, filter, grouped, pricing, token), token);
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
            await Table.BindAsync(result.Rows, reset);
            if (!token.IsCancellationRequested && !available) Table.Message = T("Unavailable");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Log.Error(ex);
            if (!token.IsCancellationRequested)
            {
                Statistics.IsEnabled = false;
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
        new AssetStatisticsWindow(this, Multi) { Owner = Window.GetWindow(this) }.ShowDialog();
    }

    private void Resize(object sender, SizeChangedEventArgs e)
    {
        var width = Host.ActualWidth;
        QuantityBadge.Visibility = TypeBadge.Visibility = PriceBadge.Visibility =
            width >= 850 ? Visibility.Visible : Visibility.Collapsed;
        Quantity.FontSize = Types.FontSize = Value.FontSize = width < 620 ? 15 : width < 850 ? 18 : 21;
    }

    internal void ShowAsset(AssetRow row, Window owner)
    {
        if (_display == null || _catalog == null) return;
        if (row.Line == null)
            new AssetRecordsWindow(this, row, _display.Filter, Multi) { Owner = owner }.ShowDialog();
        else
            new AssetLocationWindow(this, row, _display.Filter, Multi) { Owner = owner }.ShowDialog();
    }
}
