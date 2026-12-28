using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;
using TheGuideToTheNewEden.WPF.Services.Characters;
using TheGuideToTheNewEden.WPF.ViewModels.Characters;

namespace TheGuideToTheNewEden.WPF.Views.Pages.Characters;

/// <summary>
/// 角色工作区：左侧信息栏（身份/资产、技能队列、ZKB）+ 右侧子页（实例常驻，切换不丢状态）。
/// </summary>
public partial class CharacterWorkspacePage : Page, IManualAware
{
    /// <summary>子页签顺序 → 手册 id（<see cref="BuildSubTabs"/> 的添加顺序必须与它一致）。</summary>
    private static readonly string[] SubManualIds =
    [
        "characters/overview", "characters/skills", "characters/clone", "characters/wallet",
        "characters/mail", "characters/contract", "characters/industry", "industry/assets",
    ];

    private readonly CharacterWorkspaceViewModel _viewModel;
    private readonly AssetsPage _assets;

    /// <summary>F1：按当前子页签给出该子页的说明书（总览 / 技能 / 克隆 / 钱包 / 邮件 / 合同 / 工业 / 资产）。</summary>
    public string? ManualId
    {
        get
        {
            var index = SubTabs.SelectedIndex;
            return index >= 0 && index < SubManualIds.Length ? SubManualIds[index] : "characters";
        }
    }

    public CharacterWorkspacePage(CharacterCardViewModel card)
    {
        InitializeComponent();

        _viewModel = new CharacterWorkspaceViewModel(card);
        DataContext = _viewModel;

        var context = new CharacterContext(_viewModel.Card.Character);
        _assets = new AssetsPage(context);
        BuildSubTabs(context);
        Loaded += async (_, _) => await _viewModel.LoadAsync();
    }

    private void BuildSubTabs(CharacterContext context)
    {
        SubTabs.Items.Add(CreateTab("Characters.Tab.Overview", new OverviewPage(context)));
        SubTabs.Items.Add(CreateTab("Characters.Tab.Skill", new SkillPage(context)));
        SubTabs.Items.Add(CreateTab("Characters.Tab.Clone", new ClonePage(context)));
        SubTabs.Items.Add(CreateTab("Characters.Tab.Wallet", new WalletPage(context)));
        SubTabs.Items.Add(CreateTab("Characters.Tab.Mail", new MailPage(context)));
        SubTabs.Items.Add(CreateTab("Characters.Tab.Contract", new ContractPage(context)));
        SubTabs.Items.Add(CreateTab("Characters.Tab.Industry", new IndustryPage(context)));
        SubTabs.Items.Add(CreateTab("Nav.IndustryAssets", _assets));
    }

    internal void SelectAssets() => SubTabs.SelectedIndex = Array.IndexOf(SubManualIds, "industry/assets");

    internal void StopAssets() => _assets.Stop();

    private static TabItem CreateTab(string headerKey, object content)
    {
        return new TabItem
        {
            Header = FindString(headerKey),
            Content = content is Page page ? HostInFrame(page) : content,
        };
    }

    private static Frame HostInFrame(Page page) => new()
    {
        Content = page,
        NavigationUIVisibility = NavigationUIVisibility.Hidden,
    };

    private async void RefreshLeftButton_Click(object sender, RoutedEventArgs e)
    {
        await _viewModel.LoadAsync(forceRefresh: true);
    }

    /// <summary>刷新当前子页：优先调用页面的 RefreshAsync（不重建实例），否则退回 Frame.Refresh()。</summary>
    private void RefreshPageButton_Click(object sender, RoutedEventArgs e)
    {
        if (SubTabs.SelectedItem is not TabItem { Content: Frame frame })
        {
            return;
        }

        if (frame.Content is ICharacterSubPage subPage)
        {
            _ = subPage.RefreshAsync();
            return;
        }

        frame.Refresh();
    }

    /// <summary>跳到 Zkillboard 页并直接打开该角色的实体统计标签（此前只跳到占位页）。</summary>
    private void ZkbButton_Click(object sender, RoutedEventArgs e)
    {
        var card = _viewModel.Card;
        Services.KbNavigation.OpenEntity((int)card.CharacterId, Core.DBModels.IdName.CategoryEnum.Character, card.Name);
    }

    private static string FindString(string key) =>
        Application.Current?.TryFindResource(key) as string ?? key;
}
