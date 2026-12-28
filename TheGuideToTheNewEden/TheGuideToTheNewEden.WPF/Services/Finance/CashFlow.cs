using TheGuideToTheNewEden.WPF.Services.Characters;
using TheGuideToTheNewEden.WPF.Services.Home;

namespace TheGuideToTheNewEden.WPF.Services.Finance;

internal sealed record Movement(Pilot Pilot, JournalLine Line)
{
    public long? PairedPilot { get; init; }
    public string Category { get; } = Classify(Line);
    public bool Internal(HashSet<long> selected) => PairedPilot is long other && selected.Contains(other);

    private static string Classify(JournalLine line) => line.Reference switch
    {
        "market_transaction" => line.Amount > 0 ? "Sell" : "Buy",
        "market_escrow" => "OrderMoney",
        "industry_job_tax" or "industry_job_cost" or "industry_job" => "Industry",
        "player_trading" => "PlayerTrade",
        _ => HomeWalletSummaryService.Classify(line.Reference, line.Amount > 0)
    };
}

internal readonly record struct Totals(decimal Income, decimal Expense, decimal TransferIn, decimal TransferOut, decimal Tax)
{
    public decimal Net => Income - Expense;
    public decimal Transfer => TransferIn - TransferOut;
    public decimal Delta => Net + Transfer;
    public Totals Add(decimal amount, string category) => category switch
    {
        "Internal" when amount > 0 => this with { TransferIn = TransferIn + amount },
        "Internal" => this with { TransferOut = TransferOut - amount },
        _ when amount > 0 => this with { Income = Income + amount },
        _ => this with { Expense = Expense - amount, Tax = Tax - (category == "Home.Wallet.Type.Tax" ? amount : 0) }
    };
}

internal sealed record Daily(DateOnly Day, Totals Value);
internal sealed record CashFlow(Totals Total, Dictionary<long, Totals> Roles, Daily[] Days,
    Dictionary<string, decimal> Income, Dictionary<string, decimal> Expenses)
{
    // 只抵消同一秒、双方 ID、方向、金额都吻合的唯一转账。选中单方时仍作为外部收支。
    public static Movement[] Pair(IEnumerable<Movement> source, CancellationToken token)
    {
        var rows = source.OrderByDescending(m => m.Line.Time).ThenByDescending(m => m.Line.Id).ToArray();
        var groups = Enumerable.Range(0, rows.Length)
            .Where(i => rows[i].Line is { Reference: "player_donation", First: > 0, Second: > 0, Amount: not 0 })
            .GroupBy(i =>
            {
                var x = rows[i].Line;
                return (x.First, x.Second, x.Time, Value: Math.Abs(x.Amount));
            });
        foreach (var group in groups)
        {
            token.ThrowIfCancellationRequested();
            if (group.Count() != 2 || group.Key.First == group.Key.Second) continue;
            var i = group.First();
            var j = group.Last();
            if (rows[i].Line.Amount > 0) (i, j) = (j, i);
            if (rows[i].Pilot.Id != group.Key.First || rows[j].Pilot.Id != group.Key.Second ||
                rows[i].Line.Amount + rows[j].Line.Amount != 0) continue;
            rows[i] = rows[i] with { PairedPilot = rows[j].Pilot.Id };
            rows[j] = rows[j] with { PairedPilot = rows[i].Pilot.Id };
        }
        return rows;
    }

    public static CashFlow Build(Movement[] rows, HashSet<long> selected, DateOnly today, int period, CancellationToken token)
    {
        var start = today.AddDays(1 - period);
        var byDay = new Totals[period];
        var roles = new Dictionary<long, Totals>();
        var income = new Dictionary<string, decimal>();
        var expenses = new Dictionary<string, decimal>();
        Totals total = default;
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            if (!selected.Contains(row.Pilot.Id)) continue;
            var index = DateOnly.FromDateTime(row.Line.Time).DayNumber - start.DayNumber;
            if (index < 0 || index >= period) continue;
            var category = row.Internal(selected) ? "Internal" : row.Category;
            var amount = row.Line.Amount;
            total = total.Add(amount, category);
            byDay[index] = byDay[index].Add(amount, category);
            roles[row.Pilot.Id] = roles.GetValueOrDefault(row.Pilot.Id).Add(amount, category);
            if (category == "Internal" || amount == 0) continue;
            var bucket = amount > 0 ? income : expenses;
            bucket[category] = bucket.GetValueOrDefault(category) + Math.Abs(amount);
        }
        return new(total, roles, byDay.Select((t, i) => new Daily(start.AddDays(i), t)).ToArray(), income, expenses);
    }
}
