using System.IO;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TheGuideToTheNewEden.Core.Enums;

namespace TheGuideToTheNewEden.WPF.Services.Finance;

internal sealed record Pilot(long Id, string Name, string Owner, bool Wallet, bool Assets, bool Orders);

internal sealed record Position(long Quantity, decimal Price);
internal sealed record Wealth(decimal Wallet, decimal Goods, decimal Escrow, decimal Listed)
{
    public decimal Total => Wallet + Goods + Escrow + Listed;
    public static Wealth Combine(IEnumerable<Wealth> values) =>
        values.Aggregate(new Wealth(0, 0, 0, 0), (a, b) => new(a.Wallet + b.Wallet, a.Goods + b.Goods,
            a.Escrow + b.Escrow, a.Listed + b.Listed));
}

internal sealed record Snapshot(Pilot Pilot, Wealth Value, Dictionary<int, Position> Positions, int Missing);
internal sealed record DayValue(DateOnly Day, Wealth Value);
internal sealed record Comparison(DayValue[] Days, Dictionary<long, Wealth> Start, decimal Quantity,
    decimal Price, decimal Coverage)
{
    public static Comparison Empty { get; } = new([], [], 0, 0, 0);
    public bool Available => Days.Length > 1;
}

// 日期按本地日历划分，采样时间另存 UTC。逐类型明细只在比较期初、期末时解压。
internal sealed class FinanceHistory(string folder, GameServerType server, string profile)
{
    private SqliteConnection Open()
    {
        var dir = Path.Combine(folder, "Configs", "Finance", server.ToString());
        Directory.CreateDirectory(dir);
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(dir, "history.db"), Pooling = false, DefaultTimeout = 10
        }.ToString());
        try
        {
            db.Open();
            using var init = db.CreateCommand();
            init.CommandText = """
                PRAGMA journal_mode=WAL;
                CREATE TABLE IF NOT EXISTS daily_v1 (
                    pilot INTEGER NOT NULL, owner TEXT NOT NULL, profile TEXT NOT NULL, day INTEGER NOT NULL,
                    captured INTEGER NOT NULL, wallet TEXT NOT NULL, goods TEXT NOT NULL, escrow TEXT NOT NULL,
                    listed TEXT NOT NULL, missing INTEGER NOT NULL, positions BLOB NOT NULL,
                    PRIMARY KEY(pilot,owner,profile,day)
                ) WITHOUT ROWID;
                """;
            init.ExecuteNonQuery();
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    private static byte[] Pack(Dictionary<int, Position> positions)
    {
        using var stream = new MemoryStream();
        using (var gzip = new GZipStream(stream, CompressionLevel.Fastest, true))
            JsonSerializer.Serialize(gzip, positions);
        return stream.ToArray();
    }

    private static Dictionary<int, Position> Unpack(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Dictionary<int, Position>>(gzip) ?? throw new InvalidDataException();
    }

    private void Bind(SqliteCommand cmd, Pilot p)
    {
        cmd.Parameters.AddWithValue("$id", p.Id);
        cmd.Parameters.AddWithValue("$owner", p.Owner);
        cmd.Parameters.AddWithValue("$profile", profile);
    }

    public void Save(IEnumerable<Snapshot> rows, DateTimeOffset sampled, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var db = Open();
        using var transaction = db.BeginTransaction();
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            using var cmd = db.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = """
                INSERT INTO daily_v1 VALUES ($id,$owner,$profile,$day,$utc,$cash,$goods,$escrow,$listed,$missing,$positions)
                ON CONFLICT(pilot,owner,profile,day) DO UPDATE SET
                  captured=excluded.captured,wallet=excluded.wallet,goods=excluded.goods,
                  escrow=excluded.escrow,listed=excluded.listed,missing=excluded.missing,positions=excluded.positions
                WHERE excluded.captured >= daily_v1.captured;
                """;
            Bind(cmd, row.Pilot);
            cmd.Parameters.AddWithValue("$day", DateOnly.FromDateTime(sampled.LocalDateTime).DayNumber);
            cmd.Parameters.AddWithValue("$utc", sampled.UtcTicks);
            cmd.Parameters.AddWithValue("$cash", row.Value.Wallet);
            cmd.Parameters.AddWithValue("$goods", row.Value.Goods);
            cmd.Parameters.AddWithValue("$escrow", row.Value.Escrow);
            cmd.Parameters.AddWithValue("$listed", row.Value.Listed);
            cmd.Parameters.AddWithValue("$missing", row.Missing);
            cmd.Parameters.AddWithValue("$positions", Pack(row.Positions));
            cmd.ExecuteNonQuery();
        }
        token.ThrowIfCancellationRequested();
        transaction.Commit();
    }

    public Comparison Compare(Snapshot[] current, DateOnly today, int period, CancellationToken token)
    {
        if (current.Length == 0) return Comparison.Empty;
        using var db = Open();
        using var transaction = db.BeginTransaction(deferred: true);
        var history = new SortedDictionary<int, Dictionary<long, Wealth>>();
        foreach (var row in current)
        {
            token.ThrowIfCancellationRequested();
            using var cmd = db.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = """
                SELECT day,wallet,goods,escrow,listed FROM daily_v1
                WHERE pilot=$id AND owner=$owner AND profile=$profile AND day >= $from AND day < $to
                """;
            Bind(cmd, row.Pilot);
            cmd.Parameters.AddWithValue("$from", today.DayNumber - period);
            cmd.Parameters.AddWithValue("$to", today.DayNumber);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var day = reader.GetInt32(0);
                if (!history.TryGetValue(day, out var values)) history.Add(day, values = []);
                values.Add(row.Pilot.Id, new(reader.GetDecimal(1), reader.GetDecimal(2), reader.GetDecimal(3), reader.GetDecimal(4)));
            }
        }
        // 同一日期必须包含整个选择范围，不能把新角色的存量算作增长。
        var days = history.Where(p => p.Value.Count == current.Length)
            .Select(p => new DayValue(DateOnly.FromDayNumber(p.Key), Wealth.Combine(p.Value.Values))).ToList();
        if (days.Count == 0) return Comparison.Empty;
        days.Add(new(today, Wealth.Combine(current.Select(p => p.Value))));
        decimal quantity = 0, price = 0, coverage = 0;
        var start = days[0].Day.DayNumber;
        foreach (var row in current)
        {
            token.ThrowIfCancellationRequested();
            using var cmd = db.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = "SELECT positions FROM daily_v1 WHERE pilot=$id AND owner=$owner AND profile=$profile AND day=$day";
            Bind(cmd, row.Pilot);
            cmd.Parameters.AddWithValue("$day", start);
            var before = Unpack((byte[])cmd.ExecuteScalar()!);
            foreach (var (typeId, now) in row.Positions)
            {
                if (!before.Remove(typeId, out var then)) quantity += now.Quantity * now.Price;
                else if (then.Price == 0 || now.Price == 0)
                    coverage += now.Quantity * now.Price - then.Quantity * then.Price;
                else
                {
                    quantity += (now.Quantity - then.Quantity) * then.Price;
                    price += now.Quantity * (now.Price - then.Price);
                }
            }
            quantity -= before.Values.Sum(p => p.Price * p.Quantity);
        }
        return new(days.ToArray(), history[start], quantity, price, coverage);
    }
}
