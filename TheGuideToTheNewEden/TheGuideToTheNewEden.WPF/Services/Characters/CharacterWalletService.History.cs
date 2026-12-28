using System.IO;
using EVEStandard.Models;

namespace TheGuideToTheNewEden.WPF.Services.Characters;

internal sealed record JournalLine(long Id, DateTime Time, decimal Amount, decimal? Balance, string Reference,
    string? Description, string? Reason, long? First, long? Second, long ContextId);

internal sealed record MarketFill(long Id, DateTime Time, int TypeId, long Quantity, decimal Price, bool Buy,
    long ClientId, long LocationId, long JournalId)
{
    public decimal Total => Price * Quantity;
}

public static partial class CharacterWalletService
{
    // 财务页要区分余额为 0 和接口不可用。让调用方单独处理每项失败。
    internal static async Task<double> ReadBalanceAsync(CharacterContext context) =>
        (await context.Api.Wallet.GetCharacterWalletBalanceAsync(context.Auth))?.Model
            ?? throw new InvalidDataException("Wallet unavailable");

    private static async Task<(List<CharacterWalletJournal> Rows, int Pages)> ReadJournalAsync(
        CharacterContext context, int page)
    {
        var response = await context.Api.Wallet.GetCharacterWalletJournalAsync(context.Auth, page);
        return (response?.Model ?? throw new InvalidDataException("Journal unavailable"), response.MaxPages);
    }

    private static async Task<List<WalletTransaction>> ReadTransactionsAsync(CharacterContext context, long from) =>
        (await context.Api.Wallet.GetCharacterWalletTransactionsAsync(context.Auth, from))?.Model
            ?? throw new InvalidDataException("Transactions unavailable");

    private static DateTime Local(DateTime value) => value.Kind == DateTimeKind.Local ? value :
        DateTime.SpecifyKind(value, DateTimeKind.Utc).ToLocalTime();

    internal static Task<JournalLine[]> ReadHistoryAsync(CharacterContext context, string key, bool force,
        CancellationToken token) => CollectAsync<JournalLine>(context.CharacterId, "journal_" + key, force,
        row => row.Id, row => row.Time, async (page, _) =>
        {
            var (rows, pages) = await ReadJournalAsync(context, page);
            var mapped = rows.Select(p => new JournalLine(p.Id, Local(p.Date), (decimal)(p.Amount ?? 0),
                (decimal?)p.Balance, p.RefType ?? "", p.Description, p.Reason, p.FirstPartyId, p.SecondPartyId,
                p.ContextId)).ToArray();
            return (mapped, pages > 0 && page >= pages);
        }, token);

    internal static Task<MarketFill[]> ReadFillsAsync(CharacterContext context, string key, bool force,
        CancellationToken token) => CollectAsync<MarketFill>(context.CharacterId, "fills_" + key, force,
        row => row.Id, row => row.Time, async (_, cursor) =>
        {
            var rows = await ReadTransactionsAsync(context, cursor);
            // 游标取自原始页，不能在过滤军团交易后推断下一页。
            return (rows.Select(p => new MarketFill(p.TransactionId, Local(p.Date), p.IsPersonal ? checked((int)p.TypeId) : 0,
                p.Quantity, (decimal)p.UnitPrice, p.IsBuy, p.ClientId, p.LocationId, p.JournalRefId)).ToArray(), false);
        }, token);

    private sealed record History<T>(DateTime Updated, T[] Rows);

    // 仅在完整遍历后替换磁盘缓存。ESI 游标页可能重复上一页末条，刷新时遇到完整缓存的重叠区即停止。
    internal static async Task<T[]> CollectAsync<T>(long owner, string key, bool force, Func<T, long> id,
        Func<T, DateTime> date, Func<int, long, Task<(T[] Rows, bool Last)>> read, CancellationToken token) where T : class
    {
        var cutoff = DateTime.Today.AddDays(-29);
        CharacterCache.TryGet<History<T>>(owner, key, out var previous);
        if (!force && previous != null && previous.Updated.ToLocalTime().Date == DateTime.Today && previous.Updated > DateTime.UtcNow - Ttl)
            return previous.Rows.Where(x => date(x) >= cutoff).ToArray();

        var result = new Dictionary<long, T>();
        if (previous != null)
            foreach (var row in previous.Rows)
                if (date(row) >= cutoff) result[id(row)] = row;
        var newest = previous?.Rows.FirstOrDefault();
        long cursor = 0;
        for (var page = 1; ; page++)
        {
            token.ThrowIfCancellationRequested();
            var (rows, last) = await read(page, cursor);
            token.ThrowIfCancellationRequested();
            if (rows.Length == 0) break;
            var covered = false;
            foreach (var row in rows)
            {
                if (date(row) < cutoff) { covered = true; continue; }
                if (newest != null && id(row) == id(newest)) covered = true;
                result[id(row)] = row;
            }
            var next = id(rows[^1]);
            if (last || covered || next == cursor && rows.Length == 1) break;
            if (next == cursor) throw new InvalidDataException("Wallet page did not advance");
            cursor = next;
        }
        var values = result.Values.OrderByDescending(date).ThenByDescending(id).ToArray();
        token.ThrowIfCancellationRequested();
        CharacterCache.Set(owner, key, new History<T>(DateTime.UtcNow, values), TimeSpan.FromDays(31));
        return values;
    }
}
