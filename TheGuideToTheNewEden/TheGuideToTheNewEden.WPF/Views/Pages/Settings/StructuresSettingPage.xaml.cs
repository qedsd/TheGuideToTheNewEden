using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using TheGuideToTheNewEden.Core.Models.Character;
using TheGuideToTheNewEden.Core.Models.Universe;
using TheGuideToTheNewEden.WPF.Services;
using TheGuideToTheNewEden.WPF.Services.Characters;

namespace TheGuideToTheNewEden.WPF.Views.Pages.Settings;

/// <summary>
/// 玩家建筑（市场结构）管理：本地列表的增删、按角色资产/克隆搜索可用建筑。
/// 按结构 ID 添加时会用当前角色（没有角色时回退默认角色）的授权经 ESI 解析名称与所在星系/星域
/// （需 <c>esi-universe.read_structures.v1</c> 权限）；已缓存过的结构直接命中本地缓存。
/// </summary>
public partial class StructuresSettingPage : Page
{
    private readonly ObservableCollection<Structure> _candidates = [];
    private readonly ICollectionView _candidateView;
    private CancellationTokenSource? _searchCts;
    private bool _isSearching;
    private int _searchVersion;

    public StructuresSettingPage()
    {
        InitializeComponent();

        AddedGrid.ItemsSource = StructureService.GetMarketStrutures();

        _candidateView = CollectionViewSource.GetDefaultView(_candidates);
        _candidateView.Filter = FilterCandidate;
        SearchGrid.ItemsSource = _candidateView;
        FilterBox.TextChanged += (_, _) => _candidateView.Refresh();

        CharacterBox.ItemsSource = CharacterStore.Characters;
        CharacterBox.SelectedItem = CharacterStore.Characters.FirstOrDefault();
        CharacterBox.SelectionChanged += OnCharacterSelectionChanged;

        RemoveButton.Click += (_, _) => RemoveSelected();
        AddByIdButton.Click += async (_, _) => await AddByIdAsync();
        SearchButton.Click += async (_, _) => await SearchAsync();
        CancelSearchButton.Click += (_, _) => _searchCts?.Cancel();
        AddSelectedButton.Click += (_, _) => AddSelected();
        Unloaded += (_, _) => _searchCts?.Cancel();
    }

    private void RemoveSelected()
    {
        var selected = AddedGrid.SelectedItems.OfType<Structure>().ToList();
        if (selected.Count == 0)
        {
            return;
        }

        StructureService.Remove(selected);
        AddedGrid.Items.Refresh();
    }

    private void OnCharacterSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSearching)
        {
            return;
        }

        _candidates.Clear();
        _candidateView.Refresh();
        SetStatus(string.Empty);
    }

    private async Task SearchAsync()
    {
        if (_isSearching)
        {
            return;
        }

        if (CharacterBox.SelectedItem is not AuthorizedCharacterData character)
        {
            SetStatus(FindString("StructuresSettingPage_NoCharacter"));
            return;
        }

        var includeAssets = AssetCheckBox.IsChecked == true;
        var includeClones = CloneCheckBox.IsChecked == true;
        if (!includeAssets && !includeClones)
        {
            SetStatus(FindString("StructuresSettingPage_NoSource"));
            return;
        }

        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        var cts = _searchCts;
        var version = ++_searchVersion;

        SetSearching(true);
        _candidates.Clear();
        _candidateView.Refresh();
        SetStatus(FindString("StructuresSettingPage_Searching"));
        try
        {
            var excluded = StructureService.GetMarketStrutures().Select(p => p.Id).ToHashSet();
            var options = new StructureSearchOptions
            {
                IncludeAssets = includeAssets,
                IncludeClones = includeClones,
            };
            var progress = new Progress<StructureSearchProgress>(p => OnSearchProgress(version, p));
            var result = await CharacterStructureService.SearchAsync(character, options, progress, cts.Token, excluded);
            if (cts.IsCancellationRequested)
            {
                SetStatus(FindString("StructuresSettingPage_SearchCanceled"));
                return;
            }

            ApplySearchResult(result);
        }
        catch (OperationCanceledException)
        {
            SetStatus(FindString("StructuresSettingPage_SearchCanceled"));
        }
        catch (Exception ex)
        {
            Core.Log.Error(ex);
            SetStatus(FindString("StructuresSettingPage_SearchFailed"));
            PageNotifyService.Error(FindString("StructuresSettingPage_SearchFailed"));
        }
        finally
        {
            if (ReferenceEquals(_searchCts, cts))
            {
                _searchVersion++;
                _searchCts = null;
                SetSearching(false);
                cts.Dispose();
            }
        }
    }

    private void OnSearchProgress(int version, StructureSearchProgress progress)
    {
        if (!_isSearching || version != _searchVersion)
        {
            return;
        }

        switch (progress.Stage)
        {
            case StructureSearchStage.Collecting:
                SetStatus(FindString("StructuresSettingPage_Searching"));
                break;
            case StructureSearchStage.Resolving:
                SetStatus(LanguageService.Format("StructuresSettingPage_Resolving", progress.Completed, progress.Total));
                break;
        }
    }

    private void ApplySearchResult(StructureSearchResult result)
    {
        _candidates.Clear();
        foreach (var structure in result.Structures)
        {
            _candidates.Add(structure);
        }

        _candidateView.Refresh();

        var messages = new List<string>();
        if (result.TokenInvalid)
        {
            PageNotifyService.Error(FindString("StructuresSettingPage_TokenInvalid"));
            SetStatus(FindString("StructuresSettingPage_TokenInvalid"));
            return;
        }

        if (result.AssetsScopeMissing)
        {
            messages.Add(FindString("StructuresSettingPage_AssetsScopeMissing"));
        }

        if (result.ClonesScopeMissing)
        {
            messages.Add(FindString("StructuresSettingPage_ClonesScopeMissing"));
        }

        if (result.ReadStructuresScopeMissing)
        {
            messages.Add(FindString("StructuresSettingPage_ReadStructuresScopeMissing"));
        }

        if (result.AssetRequestFailed)
        {
            messages.Add(FindString("StructuresSettingPage_AssetRequestFailed"));
        }

        if (result.CloneRequestFailed)
        {
            messages.Add(FindString("StructuresSettingPage_CloneRequestFailed"));
        }

        if (result.AccessDeniedCount > 0)
        {
            messages.Add(LanguageService.Format("StructuresSettingPage_AccessDeniedMessage", result.AccessDeniedCount));
        }

        string summary;
        if (result.TotalIds == 0)
        {
            summary = FindString("StructuresSettingPage_NoResult");
        }
        else if (result.FailedCount > 0)
        {
            summary = LanguageService.Format(
                "StructuresSettingPage_SearchDoneWithFailures",
                result.Structures.Count,
                result.FailedCount);
        }
        else
        {
            summary = LanguageService.Format("StructuresSettingPage_SearchDone", result.Structures.Count);
        }

        if (messages.Count == 0)
        {
            SetStatus(summary);
        }
        else
        {
            SetStatus(string.Join(Environment.NewLine, messages.Prepend(summary)));
        }

        if (result.FailedCount > 0)
        {
            var notification = result.AccessDeniedCount switch
            {
                0 => LanguageService.Format("StructuresSettingPage_ResolveFailedNotify", result.FailedCount),
                _ when result.AccessDeniedCount == result.FailedCount
                    => LanguageService.Format("StructuresSettingPage_AccessDeniedNotify", result.FailedCount),
                _ => LanguageService.Format(
                    "StructuresSettingPage_AccessDeniedMixedNotify",
                    result.FailedCount,
                    result.AccessDeniedCount),
            };
            PageNotifyService.Error(notification);
        }
    }

    private void AddSelected()
    {
        if (_isSearching)
        {
            return;
        }

        var selected = SearchGrid.SelectedItems.OfType<Structure>().ToList();
        if (selected.Count == 0)
        {
            SetStatus(FindString("StructuresSettingPage_NoSelection"));
            return;
        }

        var characterId = (CharacterBox.SelectedItem as AuthorizedCharacterData)?.CharacterID ?? 0;
        var added = StructureService.AddRange(selected, characterId);
        AddedGrid.Items.Refresh();

        if (added > 0)
        {
            foreach (var structure in selected)
            {
                _candidates.Remove(structure);
            }

            _candidateView.Refresh();
        }

        SetStatus(added > 0
            ? LanguageService.Format("StructuresSettingPage_AddedCount", added)
            : FindString("StructuresSettingPage_AlreadyAdded"));
    }

    private async Task AddByIdAsync()
    {
        if (!long.TryParse(StructureIdBox.Text?.Trim(), out var id) || id <= 0)
        {
            SetStatus(FindString("Settings.Structures.InvalidId"));
            return;
        }

        if (StructureService.GetMarketStrutures().Any(p => p.Id == id))
        {
            SetStatus(FindString("StructuresSettingPage_AlreadyAdded"));
            return;
        }

        AddByIdButton.IsEnabled = false;
        try
        {
            // 先命中本地缓存（Structures.json），未命中则用当前角色经 ESI 解析
            var structure = CharacterBox.SelectedItem is AuthorizedCharacterData character
                ? await StructureService.QueryStructureAsync(id, character.CharacterID)
                : await StructureService.QueryStructureAsync(id);
            if (structure is null)
            {
                PageNotifyService.Error(FindString("Settings.Structures.ResolveFailed"));
                SetStatus(FindString("Settings.Structures.ResolveFailed"));
                return;
            }

            var characterId = (CharacterBox.SelectedItem as AuthorizedCharacterData)?.CharacterID ?? 0;
            var added = StructureService.AddRange([structure], characterId);
            AddedGrid.Items.Refresh();

            if (added > 0)
            {
                StructureIdBox.Text = string.Empty;
                foreach (var candidate in _candidates.Where(p => p.Id == id).ToList())
                {
                    _candidates.Remove(candidate);
                }

                _candidateView.Refresh();
            }

            SetStatus(added > 0
                ? LanguageService.Format("StructuresSettingPage_AddedCount", 1)
                : FindString("StructuresSettingPage_AlreadyAdded"));
        }
        finally
        {
            AddByIdButton.IsEnabled = true;
        }
    }

    private bool FilterCandidate(object obj)
    {
        if (obj is not Structure structure)
        {
            return false;
        }

        var keyword = FilterBox.Text?.Trim();
        if (string.IsNullOrEmpty(keyword))
        {
            return true;
        }

        return structure.Id.ToString().Contains(keyword, StringComparison.OrdinalIgnoreCase)
            || (structure.Name?.Contains(keyword, StringComparison.OrdinalIgnoreCase) ?? false)
            || (structure.SolarSystemName?.Contains(keyword, StringComparison.OrdinalIgnoreCase) ?? false)
            || (structure.RegionName?.Contains(keyword, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private void SetSearching(bool searching)
    {
        _isSearching = searching;
        SearchButton.Visibility = searching ? Visibility.Collapsed : Visibility.Visible;
        CancelSearchButton.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
        CancelSearchButton.IsEnabled = searching;
        CharacterBox.IsEnabled = !searching;
        AssetCheckBox.IsEnabled = !searching;
        CloneCheckBox.IsEnabled = !searching;
        AddSelectedButton.IsEnabled = !searching;
        AddByIdButton.IsEnabled = !searching;
    }

    private void SetStatus(string text) => SearchStatusText.Text = text;

    private static string FindString(string key) =>
        Application.Current?.TryFindResource(key) as string ?? key;
}
