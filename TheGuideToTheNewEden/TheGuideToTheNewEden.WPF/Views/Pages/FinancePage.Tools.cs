using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TheGuideToTheNewEden.WPF.Controls.Finance;
using TheGuideToTheNewEden.WPF.Services;
using TheGuideToTheNewEden.WPF.Services.Finance;
using TheGuideToTheNewEden.WPF.Views.Windows;
using static TheGuideToTheNewEden.WPF.Controls.Finance.FinanceUi;

namespace TheGuideToTheNewEden.WPF.Views.Pages;

public partial class FinancePage
{
    private readonly HashSet<ToolWindow> _tools = [];
    private ToolWindow? _settings;
    private string Preference => $"Finance.{_session!.Server}";

    private void ReadSelection(FinanceSession session)
    {
        var days = SettingsService.GetInt(Preference + ".Period", 7);
        _period = days is 7 or 14 or 30 ? days : 7;
        var ids = SettingsService.GetValue(Preference + ".Pilots")?.Split(',').ToHashSet();
        _selected = session.Pilots.Where(p => ids == null || ids.Contains(p.Id.ToString())).Select(p => p.Id).ToHashSet();
        if (_selected.Count == 0) _selected = session.Pilots.Select(p => p.Id).ToHashSet();
    }

    private ToolWindow Tool(string title, FrameworkElement content, int height = 480)
    {
        var shell = new ToolWindow(new UserControl { Content = content, Padding = new(20, 12, 20, 18) },
            showTopmostButton: true, showInTaskbar: false, width: 550, height: height)
        {
            MinWidth = 400, MinHeight = 280, Owner = Window.GetWindow(this), ManualId = "finance",
            DisplayTitle = title, SystemTitle = title, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        _tools.Add(shell);
        shell.Closed += (_, _) => _tools.Remove(shell);
        shell.KeyDown += (_, e) => { if (e.Key == Key.Escape) shell.Close(); };
        return shell;
    }

    private void CloseTools()
    {
        foreach (var tool in _tools.ToArray()) tool.Close();
    }

    private void ShowSettings()
    {
        if (_settings != null) { _settings.Activate(); return; }
        var panel = new DockPanel();
        var apply = new Wpf.Ui.Controls.Button
        {
            Content = T("Apply"), HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 12, 0, 0),
            Appearance = Wpf.Ui.Controls.ControlAppearance.Primary, Width = 105
        };
        DockPanel.SetDock(apply, Dock.Bottom);
        panel.Children.Add(apply);
        var header = new StackPanel();
        DockPanel.SetDock(header, Dock.Top);
        header.Children.Add(Label(T("Range"), 15, true));
        int[] days = [7, 14, 30];
        var range = new ComboBox { ItemsSource = days.Select(d => F("Period", d)), SelectedIndex = Array.IndexOf(days, _period), Margin = new(0, 8, 0, 16) };
        header.Children.Add(range);
        var row = new DockPanel { Margin = new(0, 0, 0, 8) };
        var pilots = _session!.Pilots;
        var list = new StackPanel();
        var checks = pilots.Select(p => new CheckBox { Content = p.Name, IsChecked = _selected.Contains(p.Id), Tag = p.Id }).ToArray();
        var count = Label("", 14, true);
        void Update()
        {
            var n = checks.Count(c => c.IsChecked == true);
            apply.IsEnabled = n > 0;
            count.Text = T("Pilot") + $"    {n} / {checks.Length}";
        }
        foreach (var check in checks)
        {
            check.Click += (_, _) => Update();
            list.Children.Add(check);
        }
        foreach (var (key, value) in new[] { ("None", false), ("SelectAll", true) })
        {
            var link = Link(T(key), () => { foreach (var c in checks) c.IsChecked = value; Update(); });
            DockPanel.SetDock(link, Dock.Right);
            row.Children.Add(link);
        }
        row.Children.Add(count);
        Update();
        header.Children.Add(row);
        panel.Children.Add(header);
        panel.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var shell = _settings = Tool(T("Settings"), panel, 540);
        shell.Closed += (_, _) => _settings = null;
        apply.Click += (_, _) =>
        {
            var selected = checks.Where(c => c.IsChecked == true).Select(c => (long)c.Tag).ToHashSet();
            var period = days[range.SelectedIndex];
            if (_period == period && selected.SetEquals(_selected)) { shell.Close(); return; }
            _period = period;
            _selected = selected;
            SettingsService.SetInt(Preference + ".Period", period);
            SettingsService.SetValue(Preference + ".Pilots", selected.Count == pilots.Length ? null : string.Join(",", selected));
            CloseTools();
            ApplySelection();
        };
        shell.Show();
    }

    private static void Detail(StackPanel panel, string key, string value, Action? link = null)
    {
        var row = new DockPanel { Margin = new(0, 6, 0, 6) };
        var caption = Label(T(key), 14, false, Sub);
        caption.Width = 148;
        row.Children.Add(caption);
        var text = Label(value, 14, false, link == null ? null : Accent);
        text.TextWrapping = TextWrapping.Wrap;
        if (link != null) Click(text, link);
        row.Children.Add(text);
        panel.Children.Add(row);
    }

    private void DetailsWindow(string title, StackPanel content, params (string Label, int Tab, Drill Target)[] actions)
    {
        var host = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(buttons, Dock.Bottom);
        host.Children.Add(buttons);
        host.Children.Add(new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var shell = Tool(title, host, 520);
        foreach (var action in actions)
        {
            var button = new Wpf.Ui.Controls.Button { Content = T(action.Label), Margin = new(10, 8, 0, 0) };
            button.Click += (_, _) => { shell.Close(); Navigate(action.Tab, action.Target); };
            buttons.Children.Add(button);
        }
        shell.Show();
    }

    private void ShowPilot(Pilot pilot)
    {
        var account = _accounts.First(a => a.Pilot == pilot);
        var panel = new StackPanel();
        Detail(panel, "Balance", Money(account.Cash));
        Detail(panel, "Goods", Money(account.Goods));
        Detail(panel, "Escrow", Money(account.Escrow));
        Detail(panel, "Listed", Money(account.Listed));
        Detail(panel, "Total", Money(account.Total));
        if (_pricing) Detail(panel, "Pricing", _priceNote);
        else Detail(panel, "Quotes", F("QuotesNote", account.Historical, account.Missing));
        foreach (var issue in _session!.Issues.Where(x => x.Name == pilot.Name)) Detail(panel, "Status", T(issue.Issue));
        DetailsWindow(pilot.Name + "  ·  ISK", panel, ("Journal", 3, new(pilot.Id)), ("Trades", 4, new(pilot.Id)));
    }

    private void ShowMovement(Movement row)
    {
        var x = row.Line;
        var panel = new StackPanel();
        Detail(panel, "Pilot", row.Pilot.Name);
        Detail(panel, "LocalTime", x.Time.ToString("yyyy-MM-dd HH:mm:ss"));
        Detail(panel, "Category", T(row.Internal(_selected) ? "Internal" : row.Category) + "   " + x.Reference);
        Detail(panel, "Amount", Signed(x.Amount) + " ISK");
        Detail(panel, "After", Money(x.Balance));
        Detail(panel, "JournalId", x.Id.ToString());
        if (x.First != null || x.Second != null) Detail(panel, "Parties", $"{x.First}  →  {x.Second}");
        if (x.ContextId > 0) Detail(panel, "Context", x.ContextId.ToString());
        if (x.Description != null) Detail(panel, "Memo", x.Description);
        if (x.Reason != null) Detail(panel, "Reason", x.Reason);
        if (x.Reference == "market_transaction")
            DetailsWindow(T("JournalDetails"), panel, ("RelatedTrade", 4, new(row.Pilot.Id, Journal: x.Id, Period: _journal.Days)));
        else DetailsWindow(T("JournalDetails"), panel);
    }

    private void ShowTrade(Trade row)
    {
        var x = row.Fill;
        var panel = new StackPanel();
        Detail(panel, "Pilot", row.Pilot.Name);
        Detail(panel, "LocalTime", x.Time.ToString("yyyy-MM-dd HH:mm:ss"));
        Detail(panel, "Item", row.Item, () => ItemDetailWindow.ShowItem(x.TypeId));
        Detail(panel, "Side", T(x.Buy ? "Buy" : "Sell"));
        Detail(panel, "Unit", Money(x.Price) + " ISK");
        Detail(panel, "Quantity", Money(x.Quantity));
        Detail(panel, "Turnover", Money(x.Total) + " ISK");
        Detail(panel, "Place", row.Place);
        Detail(panel, "Client", x.ClientId.ToString());
        Detail(panel, "TradeId", x.Id.ToString());
        Detail(panel, "JournalId", x.JournalId.ToString());
        if (x.JournalId > 0)
            DetailsWindow(T("Trades"), panel, ("RelatedJournal", 3, new(row.Pilot.Id, Journal: x.JournalId, Period: _trades.Days)));
        else DetailsWindow(T("Trades"), panel);
    }

    private void ShowRules()
    {
        var panel = new StackPanel();
        var s = _session!;
        foreach (var issue in s.Issues) Detail(panel, "Status", issue.Name + "  " + T(issue.Issue));
        if (s.MarketName != null) Detail(panel, "Market", s.MarketName);
        if (!_pricing) Detail(panel, "Quotes", F("QuotesNote", SelectedAccounts.Sum(a => a.Historical), SelectedAccounts.Sum(a => a.Missing)));
        foreach (var key in new[] { "Total", "Pricing", "Flows", "Trades", "Wealth" })
        {
            var heading = Label(T(key), 15, true);
            heading.Margin = new(0, 14, 0, 5);
            panel.Children.Add(heading);
            var paragraph = Label(T(key + "Rule"), 14, false, Sub);
            paragraph.TextWrapping = TextWrapping.Wrap;
            panel.Children.Add(paragraph);
        }
        DetailsWindow(T("Rules"), panel);
    }
}
