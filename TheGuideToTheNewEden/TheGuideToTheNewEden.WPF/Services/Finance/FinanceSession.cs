using System.Collections.Concurrent;
using System.Text;
using TheGuideToTheNewEden.Core;
using TheGuideToTheNewEden.Core.Enums;
using TheGuideToTheNewEden.Core.Models.Character;
using TheGuideToTheNewEden.Core.Services.DB;
using TheGuideToTheNewEden.WPF.Services.Assets;
using TheGuideToTheNewEden.WPF.Services.Business;
using TheGuideToTheNewEden.WPF.Services.Characters;

namespace TheGuideToTheNewEden.WPF.Services.Finance;

internal sealed record Account(Pilot Pilot, decimal? Cash, decimal? Goods = null, decimal? Escrow = null,
    decimal? Listed = null, Snapshot? Sample = null, int Missing = 0, int Historical = 0)
{
    public decimal? Total => Cash + Goods + Escrow + Listed;
}

internal sealed record Trade(Pilot Pilot, MarketFill Fill, string Item, string Place);

internal sealed class FinanceSession
{
    private sealed class Source(CharacterContext context, Pilot pilot, string key, Func<Task<bool>> authorize)
    {
        public CharacterContext Context => context;
        public Pilot Pilot => pilot;
        public string Key => key;
        // 余额、流水、成交和估值等待同一个角色授权任务，不必等待所有角色依次完成。
        public readonly Lazy<Task<bool>> Authorized = new(authorize);
        public decimal? Balance, Escrow;
        public Dictionary<int, long>? Assets, Listed;
        public JournalLine[]? Journal;
        public MarketFill[]? Trades;
    }

    public static Pilot Identify(AuthorizedCharacterData character)
    {
        bool Has(string scope) => character.Scopes?.Contains(scope, StringComparison.OrdinalIgnoreCase) == true;
        return new(character.CharacterID, character.CharacterName, character.CharacterOwnerHash ?? "",
            Has("esi-wallet.read_character_wallet.v1"), Has("esi-assets.read_assets.v1"),
            Has("esi-markets.read_character_orders.v1"));
    }

    private readonly Source[] _sources;
    private readonly Dictionary<long, Source> _byPilot;
    private readonly bool _force;
    private readonly ParallelOptions _options;
    private readonly ParallelOptions _ledgerOptions;
    private readonly CancellationToken _token;
    private readonly SemaphoreSlim _requests = new(5);
    public readonly ConcurrentQueue<(string Name, string Issue)> Issues = new();
    public readonly GameServerType Server;
    public readonly DateTimeOffset Sampled = DateTimeOffset.Now;
    public DateOnly Today => DateOnly.FromDateTime(Sampled.LocalDateTime);
    public FinanceHistory? History { get; private set; }
    public string? MarketName { get; private set; }
    public Pilot[] Pilots { get; }

    public FinanceSession(GameServerType server, AuthorizedCharacterData[] characters, bool force, CancellationToken token)
    {
        Server = server;
        _force = force;
        _token = token;
        _sources = characters.Select(c =>
        {
            var p = Identify(c);
            var context = new CharacterContext(c);
            return new Source(context, p, $"{server}_{Convert.ToHexString(Encoding.UTF8.GetBytes(p.Owner))}",
                () => AuthorizeAsync(context));
        }).ToArray();
        _byPilot = _sources.ToDictionary(s => s.Pilot.Id);
        Pilots = _sources.Select(x => x.Pilot).ToArray();
        _options = new() { MaxDegreeOfParallelism = 4, CancellationToken = token };
        // 长流水翻页不能占满全部请求槽，至少留一个给余额和持仓。
        _ledgerOptions = new() { MaxDegreeOfParallelism = 2, CancellationToken = token };
    }

    private async Task<bool> AuthorizeAsync(CharacterContext context)
    {
        _token.ThrowIfCancellationRequested();
        try
        {
            if (await AssetSnapshotService.AuthenticateAsync(context, _token)) return true;
        }
        catch (Exception ex) when (!_token.IsCancellationRequested) { Log.Error(ex); }
        Issues.Enqueue((context.Name, "AuthError"));
        return false;
    }

    private async Task Request(Source source, string issue, Func<Task> read)
    {
        await _requests.WaitAsync(_token);
        try { await read(); }
        catch (Exception ex) when (!_token.IsCancellationRequested)
        {
            Log.Error(ex);
            Issues.Enqueue((source.Pilot.Name, issue));
        }
        finally { _requests.Release(); }
    }

    public async Task<Account[]> BalancesAsync()
    {
        await Parallel.ForEachAsync(_sources, _options, async (s, ct) =>
        {
            if (!await s.Authorized.Value) return;
            if (!s.Pilot.Wallet) Issues.Enqueue((s.Pilot.Name, "WalletScope"));
            else await Request(s, "CashError", async () =>
                s.Balance = (decimal)await CharacterWalletService.ReadBalanceAsync(s.Context));
        });
        return _sources.Select(s => new Account(s.Pilot, s.Balance)).ToArray();
    }

    public async Task<Movement[]> JournalAsync()
    {
        await Parallel.ForEachAsync(_sources.Where(s => s.Pilot.Wallet), _ledgerOptions, async (s, ct) =>
        {
            if (await s.Authorized.Value) await Request(s, "JournalError", async () =>
                s.Journal = await CharacterWalletService.ReadHistoryAsync(s.Context, s.Key, _force, ct));
        });
        return CashFlow.Pair(_sources.SelectMany(s => (s.Journal ?? []).Select(x => new Movement(s.Pilot, x))), _token);
    }

    public async Task<Trade[]> TradesAsync()
    {
        await Parallel.ForEachAsync(_sources.Where(s => s.Pilot.Wallet), _ledgerOptions, async (s, ct) =>
        {
            if (await s.Authorized.Value) await Request(s, "TradeError", async () =>
                s.Trades = await CharacterWalletService.ReadFillsAsync(s.Context, s.Key, _force, ct));
        });
        var fills = _sources.SelectMany(s => s.Trades ?? []).Where(t => t.TypeId > 0).ToArray();
        Dictionary<int, AssetTypeService.Entry> names = [];
        Dictionary<long, string> locations = [];
        if (fills.Length > 0)
        {
            try { names = AssetTypeService.Query(fills.Select(t => t.TypeId).Distinct()); }
            catch (Exception ex) { Log.Error(ex); }
            try { locations = await LocationNameResolver.ResolveAsync(fills.Select(t => t.LocationId)); }
            catch (Exception ex) { Log.Error(ex); }
        }
        _token.ThrowIfCancellationRequested();
        return _sources.SelectMany(s => (s.Trades ?? []).Where(t => t.TypeId > 0).Select(t => new Trade(s.Pilot, t,
            names.GetValueOrDefault(t.TypeId)?.Name ?? t.TypeId.ToString(),
            locations.GetValueOrDefault(t.LocationId) ?? t.LocationId.ToString()))).ToArray();
    }

    public bool HasJournal(long pilot) => _byPilot[pilot].Journal != null;
    public bool HasTrades(long pilot) => _byPilot[pilot].Trades != null;

    private async ValueTask Inventory(Source s, CancellationToken ct)
    {
        if (!await s.Authorized.Value) return;
        if (!s.Pilot.Orders) Issues.Enqueue((s.Pilot.Name, "OrdersScope"));
        else await Request(s, "OrdersError", async () =>
        {
            var orders = await CharacterOrderService.ReadOrdersAsync(s.Context) ?? throw new InvalidOperationException();
            var personal = orders.Where(o => !o.IsCorporation && o.VolumeRemain > 0).ToArray();
            s.Escrow = personal.Where(o => o.IsBuyOrder == true).Sum(o => (decimal)(o.Escrow ?? 0));
            s.Listed = personal.Where(o => o.IsBuyOrder != true).GroupBy(o => checked((int)o.TypeId))
                .ToDictionary(g => g.Key, g => g.Sum(o => (long)o.VolumeRemain));
        });
        if (!s.Pilot.Assets) Issues.Enqueue((s.Pilot.Name, "AssetsScope"));
        else await Request(s, "AssetsError", async () =>
        {
            var assets = await AssetSnapshotService.LoadAsync(s.Context, _force, ct);
            if (assets.Warning != null || assets.Snapshot == null) { Issues.Enqueue((s.Pilot.Name, "AssetsError")); return; }
            s.Assets = assets.Snapshot.Items.Where(i => i.Flag != "Market")
                .GroupBy(i => i.TypeId).ToDictionary(g => g.Key, g => g.Sum(i => i.Quantity));
        });
    }

    public async Task<Account[]> ValueAsync(Action<string, int, int> progress)
    {
        await Parallel.ForEachAsync(_sources, _options, Inventory);
        if (_sources.All(s => s.Assets == null && s.Listed == null))
            return _sources.Select(s => new Account(s.Pilot, s.Balance, Escrow: s.Escrow)).ToArray();
        var settings = AssetMarket.ReadSettings();
        var ids = _sources.SelectMany(s => (s.Assets ?? []).Keys.Concat((s.Listed ?? []).Keys)).ToHashSet();
        var market = ids.Count > 0 ? await AssetMarket.LoadAsync(ids, settings, progress, _token) : null;
        // 不可交易物品可能没有市场接口响应。已知无市场分组的类型允许按无报价处理，
        // 可交易物品的网络错误则不能写成资产损失。
        var unavailable = ids.Where(id => !market!.HasResponse(id)).ToHashSet();
        if (DBService.MainDbReady && unavailable.Count > 0)
        {
            try
            {
                foreach (var batch in unavailable.ToArray().Chunk(500))
                {
                    _token.ThrowIfCancellationRequested();
                    foreach (var type in InvTypeService.QueryTypes(batch.ToList()))
                        if (type.MarketGroupID == null) unavailable.Remove(type.TypeID);
                }
            }
            catch (Exception ex) when (!_token.IsCancellationRequested) { Log.Error(ex); }
        }
        var loc = settings.Location;
        MarketName = loc?.Name;
        var profile = FormattableString.Invariant($"v1/{loc?.Type}/{loc?.Id}/{settings.SellPriceType}/{settings.SellPercent:R}/{settings.HistoryDay}/{settings.RemoveExtremum}");
        History = new(SettingsService.DataPath, Server, profile);
        var results = new List<Account>();
        foreach (var s in _sources)
        {
            _token.ThrowIfCancellationRequested();
            var positions = new Dictionary<int, Position>();
            bool complete = true;
            var missing = new HashSet<int>();
            var historical = new HashSet<int>();
            decimal? Sum(Dictionary<int, long>? items, bool held)
            {
                if (items == null) return null;
                decimal total = 0;
                foreach (var (typeId, count) in items)
                {
                    var quote = market!.Price(typeId, count, settings);
                    if (unavailable.Contains(typeId)) complete = false;
                    if (quote.Missing) missing.Add(typeId);
                    else if (quote.Historical) historical.Add(typeId);
                    var unit = (decimal)quote.Unit;
                    if (held) positions.Add(typeId, new(count, unit));
                    total += unit * count;
                }
                return total;
            }
            var goods = Sum(s.Assets, true);
            var listed = Sum(s.Listed, false);
            s.Assets = s.Listed = null;
            Snapshot? sample = null;
            if (!complete) Issues.Enqueue((s.Pilot.Name, "QuoteError"));
            else if (s.Balance is { } cash && goods.HasValue && s.Escrow.HasValue && listed.HasValue)
                sample = new(s.Pilot, new(cash, goods.Value, s.Escrow.Value, listed.Value), positions, missing.Count);
            results.Add(new(s.Pilot, s.Balance, goods, s.Escrow, listed, sample, missing.Count, historical.Count));
        }
        var samples = results.Select(a => a.Sample).OfType<Snapshot>().ToArray();
        if (samples.Length > 0 && Today == DateOnly.FromDateTime(DateTime.Today))
        {
            try { History.Save(samples, Sampled, _token); }
            catch (Exception ex) when (!_token.IsCancellationRequested)
            {
                Log.Error(ex);
                Issues.Enqueue(("", "SaveError"));
            }
        }
        return results.ToArray();
    }
}
