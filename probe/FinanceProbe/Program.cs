using System.Diagnostics;
using System.IO;
using TheGuideToTheNewEden.Core.Enums;
using TheGuideToTheNewEden.Core.Models.Character;
using TheGuideToTheNewEden.WPF.Services;
using TheGuideToTheNewEden.WPF.Services.Characters;
using TheGuideToTheNewEden.WPF.Services.Finance;

// 离线回归：只使用临时目录和模拟角色，不访问用户配置或 ESI。
var folder = Directory.CreateTempSubdirectory("NewEden-Finance-");
try
{
    typeof(DataPathService).GetProperty(nameof(DataPathService.Current))!.SetValue(null, folder.FullName);
    var a = new Pilot(101, "A", "a", true, true, true);
    var b = a with { Id = 102, Name = "B", Owner = "b" };
    TestHistory(a, b, folder.FullName);
    TestFlows(a, b);
    await TestPaging(a, b);
    await TestPermissions();
}
finally
{
    folder.Delete(recursive: true);
}

static void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException(name);
    Console.WriteLine("PASS  " + name);
}

static void TestHistory(Pilot a, Pilot b, string folder)
{
    var now = new DateTimeOffset(DateTime.Today.AddHours(12));
    var today = DateOnly.FromDateTime(now.LocalDateTime);
    var store = new FinanceHistory(folder, GameServerType.Tranquility, "sell");
    Snapshot first = new(a, new(101.01m, 600.06m, 50, 100), new() { [34] = new(6, 100.01m) }, 0);
    Snapshot last = new(a, new(103.99m, 1500.50m, 40, 90), new() { [34] = new(10, 150.05m) }, 0);
    store.Save([first], now.AddDays(-3), default);
    store.Save([last], now.AddDays(-3).AddMinutes(-1), default);
    store.Save([first], now.AddDays(-2), default);
    store.Save([last], now.AddDays(-2).AddMinutes(1), default);
    var result = new FinanceHistory(folder, GameServerType.Tranquility, "sell").Compare([last], today, 7, default);
    Check(result.Days.Length == 3 && result.Start[a.Id].Wallet == 101.01m && result.Days[1].Value.Wallet == 103.99m,
        "daily upsert rejects stale samples and leaves gaps");
    Check(result.Quantity == 400.04m && result.Price == 500.40m &&
        result.Price + result.Quantity == last.Value.Goods - first.Value.Goods, "position and price decomposition");
    Check(!store.Compare([last, last with { Pilot = b }], today, 7, default).Available, "common dates only");
    Check(!store.Compare([last with { Pilot = a with { Owner = "other" } }], today, 7, default).Available, "ownership isolation");
    Check(!new FinanceHistory(folder, GameServerType.Tranquility, "other").Compare([last], today, 7, default).Available, "price settings isolation");
    Check(!new FinanceHistory(folder, GameServerType.Serenity, "sell").Compare([last], today, 7, default).Available, "server isolation");
    Snapshot noPrice = new(a, new(103.99m, 0, 40, 90), new() { [34] = new(10, 0) }, 1);
    var coverage = store.Compare([noPrice], today, 7, default);
    Check(coverage.Price == 0 && coverage.Quantity == 0 && coverage.Coverage == -600.06m, "unpriced item separated from market changes");

    IEnumerable<Snapshot> BrokenBatch()
    {
        yield return last with { Pilot = b };
        throw new InvalidDataException();
    }
    try { store.Save(BrokenBatch(), now.AddDays(-1), default); }
    catch (InvalidDataException) { }
    Check(!store.Compare([last with { Pilot = b }], today, 7, default).Available, "failed transaction rollback");
}

static void TestFlows(Pilot a, Pilot b)
{
    var today = DateOnly.FromDateTime(DateTime.Today);
    JournalLine line = new(12, DateTime.Today, 100, 1800, "player_donation", "Transfer", null, a.Id, b.Id, 0);
    Movement[] transfers = [new(a, line with { Amount = -100 }), new(b, line)];
    var pairs = CashFlow.Pair(transfers, default);
    var flow = CashFlow.Build(pairs, [a.Id, b.Id], today, 7, default);
    Check(flow.Total == new Totals(0, 0, 100, 100, 0) && flow.Roles[a.Id].Delta == -100, "internal transfer offset");
    Check(CashFlow.Build(pairs, [a.Id], today, 7, default).Total.Expense == 100, "single pilot scope");
    Check(CashFlow.Pair([.. transfers, transfers[0]], default).All(x => x.PairedPilot == null), "ambiguous transfer left unmatched");
    var watch = Stopwatch.StartNew();
    var rows = CashFlow.Pair(Enumerable.Range(0, 100_000).Select(i => new Movement(a,
        line with { Id = i, Amount = i % 2 == 0 ? 10 : -1, Reference = i % 2 == 0 ? "market_transaction" : "transaction_tax" })), default);
    var totals = CashFlow.Build(rows, [a.Id], today, 30, default).Total;
    Check(totals.Net == 450_000 && totals.Tax == 50_000 && totals.Expense == 50_000,
        $"100,000 entries, fees counted once ({watch.ElapsedMilliseconds} ms)");
}

static async Task TestPaging(Pilot a, Pilot b)
{
    JournalLine line = new(12, DateTime.Today, 100, 1800, "player_donation", null, null, a.Id, b.Id, 0);
    var calls = 0;
    Task<(JournalLine[], bool)> Read(int page, long cursor)
    {
        calls++;
        return Task.FromResult<(JournalLine[], bool)>(page switch
        {
            1 => ([line, line with { Id = 11 }], false),
            2 when cursor == 11 => ([line with { Id = 11 }, line with { Id = 10 }], false),
            _ => ([], true)
        });
    }
    Task<JournalLine[]> Collect(bool force) => CharacterWalletService.CollectAsync<JournalLine>(
        a.Id, "test", force, x => x.Id, x => x.Time, Read, default);
    Check((await Collect(false)).Length == 3 && calls == 3, "cursor pagination with overlap");
    await Collect(false);
    Check(calls == 3, "warm cache");
    await Collect(true);
    Check(calls == 4, "incremental refresh");
}

static async Task TestPermissions()
{
    var pilot = new AuthorizedCharacterData { CharacterID = 100, CharacterName = "No grants",
        CharacterOwnerHash = "owner", Scopes = "", ExpiresOn = DateTime.UtcNow.AddHours(1) };
    var session = new FinanceSession(GameServerType.Tranquility, [pilot], false, default);
    var balances = await session.BalancesAsync();
    Check(balances[0].Cash == null && session.Issues.Any(x => x.Issue == "WalletScope"), "missing permission is not zero balance");
    Check((await session.JournalAsync()).Length == 0 && (await session.TradesAsync()).Length == 0 &&
        !session.HasJournal(pilot.CharacterID) && !session.HasTrades(pilot.CharacterID), "unauthorized ledgers unavailable");
}
