using System.Windows;
using TheGuideToTheNewEden.WPF.Views.Windows;
using System.Windows.Controls;
using TheGuideToTheNewEden.WPF.Services;
using TheGuideToTheNewEden.WPF.Services.Assets;
using TheGuideToTheNewEden.WPF.Services.Business;
using PriceType = TheGuideToTheNewEden.Core.Models.Market.ScalperSetting.PriceType;

namespace TheGuideToTheNewEden.WPF.Controls.Assets;

public partial class AssetSettingsWindow : System.Windows.Controls.UserControl
{
    internal ToolWindow Shell { get; }

    private static readonly PriceType[] SellModes = [PriceType.SellTop, PriceType.SellTop5, PriceType.SellAvailable];
    private static string T(string key) => LanguageService.Get("Assets." + key);

    internal HashSet<long>? Owners { get; private set; }
    internal HashSet<PlaceKey> SelectedPlaces => _places.Where(c => c.Checked).Select(c => c.Key).ToHashSet();
    internal HashSet<string> SelectedCategories => _categories.Where(c => c.Checked).Select(c => c.Key).ToHashSet();
    internal AppraisalSetting? Pricing { get; private set; }

    private sealed class Choice
    {
        public required AssetOwner Owner { get; init; }
        public required string Warning { get; init; }
        public required string Status { get; init; }
        public bool Checked { get; set; }
    }

    private sealed class Option<T>(T key, string label, bool selected)
    {
        public T Key => key;
        public string Label => label;
        public bool Checked { get; set; } = selected;
        public Thickness Indent => key is PlaceKey { Id: not null } ? new Thickness(16, 0, 0, 0) : default;
    }

    private readonly Choice[] _choices;
    private Option<PlaceKey>[] _places = [];
    private Option<string>[] _categories = [];

    internal AssetSettingsWindow(bool multi, CharacterAssets[] sources, HashSet<long>? owners,
        AssetCatalog? catalog, HashSet<PlaceKey> places, HashSet<string> categories, AppraisalSetting? pricing)
    {
        InitializeComponent();
        Shell = AssetTools.Create(this, "Assets.Settings", multi ? 1000 : 700, 620, multi ? 800 : 560, 452);
        _choices = multi ? sources.Select(s => new Choice
        {
            Owner = new(s.Context.CharacterId, s.Context.Name),
            Status = s.Warning == null ? s.Context.Name : $"{s.Context.Name} · {AssetBrowser.Describe(s)}",
            Warning = s.Warning == null ? "" : T(s.Snapshot == null ? "Skipped" : "Cached"),
            Checked = owners == null || owners.Contains(s.Context.CharacterId)
        }).ToArray() : [];
        if (multi)
        {
            ListOwners();
            Loaded += (_, _) => FindOwner.Focus();
        }
        else
        {
            OwnerSection.Visibility = Visibility.Collapsed;
            OwnerColumn.Width = new GridLength(0);
            Loaded += (_, _) => FindPlace.Focus();
        }
        SetCatalog(catalog, places, categories);
        Modes.ItemsSource = SellModes.Select(m => T(m.ToString())).ToArray();
        if (pricing != null) SetPricing(pricing);
        else Market.Text = catalog?.Lines.Count > 0 ? T("Pricing") : "—";
    }

    // 后台补齐建筑信息时保留用户尚未应用的选择。
    internal void SetCatalog(AssetCatalog? catalog, HashSet<PlaceKey>? places = null, HashSet<string>? categories = null)
    {
        places ??= SelectedPlaces;
        categories ??= SelectedCategories;
        _places = catalog?.Places.Select(p => new Option<PlaceKey>(p.Key, p.Label, places.Contains(p.Key))).ToArray() ?? [];
        _categories = catalog?.Categories.Select(c => new Option<string>(c, c, categories.Contains(c))).ToArray() ?? [];
        ListPlaces();
        ListCategories();
        UpdateFilters();
    }

    private void ListPlaces()
    {
        var place = FindPlace.Text.Trim();
        Places.ItemsSource = _places.Where(c => c.Label.Contains(place, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    private void ListCategories()
    {
        var category = FindCategory.Text.Trim();
        Categories.ItemsSource = _categories.Where(c => c.Label.Contains(category, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    private void UpdateFilters()
    {
        var locations = _places.Count(c => c.Checked);
        var categories = _categories.Count(c => c.Checked);
        PlaceCount.Text = locations == 0 ? T("AnyLocation") : LanguageService.Format("Assets.Selected", locations);
        CategoryCount.Text = categories == 0 ? T("AnyCategory") : LanguageService.Format("Assets.Selected", categories);
    }

    private void FindFilters(object sender, TextChangedEventArgs e)
    {
        if (sender == FindPlace) ListPlaces();
        else ListCategories();
    }
    private void CountFilters(object sender, RoutedEventArgs e) => UpdateFilters();

    private void ResetPlaces(object sender, RoutedEventArgs e)
    {
        foreach (var item in _places) item.Checked = false;
        FindPlace.Clear();
        Places.Items.Refresh();
        UpdateFilters();
    }

    private void ResetCategories(object sender, RoutedEventArgs e)
    {
        foreach (var item in _categories) item.Checked = false;
        FindCategory.Clear();
        Categories.Items.Refresh();
        UpdateFilters();
    }

    internal void SetPricing(AppraisalSetting pricing)
    {
        if (Pricing != null) return;
        Pricing = pricing;
        Modes.IsEnabled = Percent.IsEnabled = true;
        Market.Text = pricing.Location?.Name ?? "—";
        Modes.SelectedIndex = Array.IndexOf(SellModes, pricing.SellPriceType);
        Percent.Text = pricing.SellPercent.ToString();
    }

    private void ListOwners()
    {
        var text = FindOwner.Text.Trim();
        OwnerList.ItemsSource = _choices.Where(c => c.Owner.Name.Contains(text,
            StringComparison.OrdinalIgnoreCase)).ToArray();
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        var count = _choices.Count(c => c.Checked);
        SelectedCount.Text = $"{count} / {_choices.Length}";
        Confirm.IsEnabled = count != 0;
    }

    private void CountOwners(object sender, RoutedEventArgs e) => UpdateSelection();
    private void FindOwners(object sender, TextChangedEventArgs e) => ListOwners();
    private void CheckAll(object sender, RoutedEventArgs e) => SelectAll(true);
    private void UncheckAll(object sender, RoutedEventArgs e) => SelectAll(false);

    private void SelectAll(bool check)
    {
        foreach (var c in _choices) c.Checked = check;
        ListOwners();
    }

    internal event Action? Applied;

    private void Apply(object sender, RoutedEventArgs e)
    {
        if (!TryApply()) return;
        Shell.Close();
        Applied?.Invoke();
    }

    private void PercentChanged(object sender, TextChangedEventArgs e) => PriceError.Visibility = Visibility.Collapsed;

    private bool TryApply()
    {
        if (_choices.Length > 0)
        {
            var ids = _choices.Where(c => c.Checked).Select(c => c.Owner.Id).ToHashSet();
            if (ids.Count == 0) return false;
            Owners = ids.Count == _choices.Length ? null : ids;
        }
        if (Pricing is { } settings && Modes.SelectedIndex >= 0)
        {
            if (!double.TryParse(Percent.Text, out var percent) || !double.IsFinite(percent) || percent is < 0 or > 10000)
            {
                PriceError.Visibility = Visibility.Visible;
                Percent.Focus();
                Percent.SelectAll();
                return false;
            }
            Pricing = new()
            {
                Location = settings.Location, HistoryDay = settings.HistoryDay, RemoveExtremum = settings.RemoveExtremum,
                SellPriceType = SellModes[Modes.SelectedIndex], SellPercent = percent
            };
        }
        return true;
    }
}
