using System.Windows.Controls;
using TheGuideToTheNewEden.WPF.Controls.Assets;
using TheGuideToTheNewEden.WPF.Services.Characters;
using TheGuideToTheNewEden.WPF.Views.Pages.Characters;

namespace TheGuideToTheNewEden.WPF.Views.Pages;

public sealed class AssetsPage : Page, ICharacterSubPage
{
    private readonly CharacterContext? _context;
    private AssetBrowser Browser => (AssetBrowser)(Content ??= new AssetBrowser(_context));
    public AssetsPage() : this(null) { }

    internal AssetsPage(CharacterContext? context)
    {
        // 禁用 NavigationView 的整页滚动容器，由表格占用剩余高度并自行滚动。
        ScrollViewer.SetCanContentScroll(this, false);
        _context = context;
        Loaded += (_, _) => _ = Browser;
    }

    public Task RefreshAsync(bool forceRefresh = true) => Browser.RefreshAsync(forceRefresh);

    internal void Stop() => (Content as AssetBrowser)?.Stop();
}
