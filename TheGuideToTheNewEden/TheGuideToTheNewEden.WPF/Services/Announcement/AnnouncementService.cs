using System.IO;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Windows;
using Newtonsoft.Json;
using TheGuideToTheNewEden.WPF.Helpers;
using TheGuideToTheNewEden.WPF.Services.Update;
using TheGuideToTheNewEden.WPF.Views.Windows;
using Wpf.Ui.Appearance;

namespace TheGuideToTheNewEden.WPF.Services.Announcement;

/// <summary>
/// 启动公告：从 Gitee 代码仓库获取 <c>announcements.json</c>，按文件版本和频率规则筛选后
/// 逐条展示 Fluent 公告窗口；状态保存在 <c>Configs/AnnouncementsState.json</c>。
/// </summary>
public static class AnnouncementService
{
    public const string ManifestFileName = "announcements.json";

    private const int MaxManifestBytes = 2 * 1024 * 1024;
    private const int MaxImageBytes = 8 * 1024 * 1024;
    private const int ManifestTimeoutSeconds = 8;
    private const int ImageTimeoutSeconds = 12;

    private static readonly HttpClient Http = CreateHttpClient();
    private static bool _checkedThisRun;

    /// <summary>调试/探针用：非空时只请求这一条公告清单地址（不参与正常发布）。</summary>
    public static string? ManifestUrlOverride { get; set; }

    private static string StateFilePath =>
        Path.Combine(SettingsService.DataPath, "Configs", "AnnouncementsState.json");

    /// <summary>最近一次实际展示的公告结果，仅供调试/探针读取。</summary>
    public static IReadOnlyList<AnnouncementDisplayItem> LastShown { get; private set; } = [];

    /// <summary>程序启动时调用一次；网络失败、解析失败或没有符合条件的公告时静默返回。</summary>
    public static async Task CheckAndShowAsync(Window owner, CancellationToken cancellationToken = default)
    {
        if (_checkedThisRun)
        {
            return;
        }

        _checkedThisRun = true;

        try
        {
            var state = LoadState();
            state.LaunchCount++;
            SaveState(state);

            var fetched = await FetchManifestAsync(cancellationToken);
            if (fetched is not { } result)
            {
                return;
            }

            var theme = ThemeService.Theme;
            var language = LanguageService.Value;
            var selections = SelectEligible(
                result.Manifest,
                state,
                AppVersion.FileVersion,
                theme,
                language);
            if (selections.Count == 0)
            {
                return;
            }

            var displays = selections
                .Select((selection, index) => new AnnouncementDisplayItem
                {
                    Item = selection.Item,
                    Content = selection.Content,
                    PublishedAt = result.Manifest.UpdatedAt,
                    Index = index + 1,
                    Total = selections.Count,
                    ResolvedImageUrls = ResolveImageUrls(result.BaseUri, selection.Content, theme),
                })
                .ToList();
            LastShown = displays;

            foreach (var display in displays)
            {
                MarkShown(display.Item, state);
                SaveState(state);

                var window = new AnnouncementWindow(display, owner);
                window.ShowDialog();

                if (window.Result == AnnouncementWindowResult.Skip)
                {
                    Core.Log.Info($"[公告] 跳过公告 {display.Item.Id}：图片加载失败且没有可展示的文字内容");
                    continue;
                }

                if (window.DontShowAgain)
                {
                    MarkDismissed(display.Item, state);
                    SaveState(state);
                }

                if (window.Result != AnnouncementWindowResult.Next)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 退出时取消，不提示。
        }
        catch (Exception ex)
        {
            Core.Log.Error(ex);
        }
    }

    /// <summary>下载公告图片（允许 Gitee raw 的 302 重定向）；失败返回 null，不抛出。</summary>
    public static async Task<byte[]?> DownloadImageAsync(string? url, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(url)
            || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }

        using var timeout = CreateTimeout(cancellationToken, TimeSpan.FromSeconds(ImageTimeoutSeconds));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var response = await Http.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            if (response.Content.Headers.ContentLength is > MaxImageBytes)
            {
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var memory = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
            {
                if (memory.Length + read > MaxImageBytes)
                {
                    return null;
                }

                memory.Write(buffer, 0, read);
            }

            return memory.ToArray();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Core.Log.Warn($"[公告] 图片下载超时：{url}");
            return null;
        }
        catch (Exception ex)
        {
            Core.Log.Warn($"[公告] 图片下载失败：{url} —— {ex.Message}");
            return null;
        }
    }

    /// <summary>只允许通过系统浏览器打开 http/https 链接。</summary>
    public static bool OpenLink(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)
            || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            Core.Log.Warn($"[公告] 忽略非法外链：{url}");
            return false;
        }

        return ShellHelper.TryOpen(uri.AbsoluteUri, out _);
    }

    // ==================================================================
    //  拉取与筛选
    // ==================================================================

    private static IEnumerable<string> GetManifestUrls()
    {
        if (!string.IsNullOrWhiteSpace(ManifestUrlOverride))
        {
            yield return ManifestUrlOverride!;
            yield break;
        }

        var gitee = $"gitee.com/{UpdateService.GiteeOwner}/{UpdateService.GiteeRepository}";
        yield return $"https://{gitee}/raw/master/{ManifestFileName}";
        yield return $"https://{gitee}/raw/main/{ManifestFileName}";

        var github = $"{UpdateService.Owner}/{UpdateService.Repository}";
        yield return $"https://raw.githubusercontent.com/{github}/master/{ManifestFileName}";
        yield return $"https://raw.githubusercontent.com/{github}/main/{ManifestFileName}";
    }

    private static async Task<(AnnouncementManifest Manifest, Uri BaseUri)?> FetchManifestAsync(
        CancellationToken cancellationToken)
    {
        foreach (var url in GetManifestUrls())
        {
            using var timeout = CreateTimeout(cancellationToken, TimeSpan.FromSeconds(ManifestTimeoutSeconds));
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };

                using var response = await Http.SendAsync(request, timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    continue;
                }

                if (response.Content.Headers.ContentLength is > MaxManifestBytes)
                {
                    Core.Log.Warn($"[公告] 清单过大，跳过：{url}");
                    continue;
                }

                var text = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                var manifest = JsonConvert.DeserializeObject<AnnouncementManifest>(text);
                if (manifest?.Items is null)
                {
                    continue;
                }

                NormalizeLanguages(manifest);
                return (manifest, new Uri(url));
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                Core.Log.Warn($"[公告] 获取清单超时：{url}");
            }
            catch (Exception ex)
            {
                Core.Log.Warn($"[公告] 获取清单失败：{url} —— {ex.Message}");
            }
        }

        return null;
    }

    private static void NormalizeLanguages(AnnouncementManifest manifest)
    {
        foreach (var item in manifest.Items)
        {
            if (item is null)
            {
                continue;
            }

            item.Languages = item.Languages is null
                ? new Dictionary<string, AnnouncementLocalizedContent>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, AnnouncementLocalizedContent>(
                    item.Languages,
                    StringComparer.OrdinalIgnoreCase);
        }
    }

    private static List<EligibleAnnouncement> SelectEligible(
        AnnouncementManifest manifest,
        AnnouncementState state,
        Version currentVersion,
        ApplicationTheme theme,
        string currentLanguage)
    {
        var result = new List<EligibleAnnouncement>();
        var now = DateTimeOffset.Now;
        for (var i = 0; i < manifest.Items.Count; i++)
        {
            var item = manifest.Items[i];
            if (item is null
                || !item.Enabled
                || string.IsNullOrWhiteSpace(item.Id)
                || !MatchesTime(item, now)
                || !MatchesVersion(item.Version, currentVersion)
                || !MatchesFrequency(item, state))
            {
                continue;
            }

            var content = ResolveContent(item, currentLanguage);
            if (content is null || !HasDisplayableContent(content, theme))
            {
                continue;
            }

            result.Add(new EligibleAnnouncement(item, content, i));
        }

        return result
            .OrderByDescending(p => p.Item.Priority)
            .ThenBy(p => p.Order)
            .ToList();
    }

    private sealed record EligibleAnnouncement(
        AnnouncementItem Item,
        AnnouncementLocalizedContent Content,
        int Order);

    private static bool HasDisplayableContent(AnnouncementLocalizedContent content, ApplicationTheme theme) =>
        !string.IsNullOrWhiteSpace(content.Title)
        || (content.Body?.Any(p => !string.IsNullOrWhiteSpace(p)) == true)
        || PickImageValues(content, theme).Any();

    private static bool HasAnyContent(AnnouncementLocalizedContent content) =>
        !string.IsNullOrWhiteSpace(content.Title)
        || (content.Body?.Any(p => !string.IsNullOrWhiteSpace(p)) == true)
        || (content.Images?.Any(p => !string.IsNullOrWhiteSpace(p)) == true)
        || (content.ImagesLight?.Any(p => !string.IsNullOrWhiteSpace(p)) == true)
        || (content.ImagesDark?.Any(p => !string.IsNullOrWhiteSpace(p)) == true);

    /// <summary>按当前语言、英文、中文的顺序匹配；都没有时回退旧版单语言字段。</summary>
    private static AnnouncementLocalizedContent? ResolveContent(
        AnnouncementItem item,
        string currentLanguage)
    {
        if (item.Languages is { Count: > 0 })
        {
            foreach (var code in GetLanguageFallbackCodes(currentLanguage))
            {
                if (item.Languages.TryGetValue(code, out var content)
                    && content is not null
                    && HasAnyContent(content))
                {
                    return content;
                }
            }
        }

        var legacy = new AnnouncementLocalizedContent
        {
            Tag = item.Tag,
            Title = item.Title,
            Body = item.Body ?? [],
            Images = item.Images ?? [],
            ImagesLight = item.ImagesLight ?? [],
            ImagesDark = item.ImagesDark ?? [],
            ImageAlt = item.ImageAlt,
            LinkText = item.LinkText,
        };
        return HasAnyContent(legacy) ? legacy : null;
    }

    private static IEnumerable<string> GetLanguageFallbackCodes(string currentLanguage)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(currentLanguage) && seen.Add(currentLanguage.Trim()))
        {
            yield return currentLanguage.Trim();
        }

        if (seen.Add("en-US"))
        {
            yield return "en-US";
        }

        if (seen.Add("zh-CN"))
        {
            yield return "zh-CN";
        }
    }

    /// <summary>主题专属图片按顺序优先，随后回退到通用图片列表。</summary>
    private static IEnumerable<string> PickImageValues(
        AnnouncementLocalizedContent content,
        ApplicationTheme theme)
    {
        var themed = theme == ApplicationTheme.Dark ? content.ImagesDark : content.ImagesLight;
        foreach (var url in themed ?? [])
        {
            if (!string.IsNullOrWhiteSpace(url))
            {
                yield return url.Trim();
            }
        }

        foreach (var url in content.Images ?? [])
        {
            if (!string.IsNullOrWhiteSpace(url))
            {
                yield return url.Trim();
            }
        }
    }

    private static IReadOnlyList<string> ResolveImageUrls(
        Uri manifestUri,
        AnnouncementLocalizedContent content,
        ApplicationTheme theme)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in PickImageValues(content, theme))
        {
            var resolved = ResolveImageUrl(manifestUri, candidate);
            if (resolved is not null && seen.Add(resolved))
            {
                result.Add(resolved);
            }
        }

        return result;
    }

    private static bool MatchesTime(AnnouncementItem item, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(item.ExpiresAt))
        {
            return true;
        }

        if (!DateTimeOffset.TryParse(
                item.ExpiresAt.Trim(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var expiresAt))
        {
            Core.Log.Warn($"[公告] 截止时间无法解析，跳过公告 {item.Id}：{item.ExpiresAt}");
            return false;
        }

        return now < expiresAt;
    }

    private static bool MatchesVersion(AnnouncementVersionRule? rule, Version current)
    {
        if (rule is null)
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(rule.Exact))
        {
            if (!TryParseFileVersion(rule.Exact, out var exact) || current != exact)
            {
                return false;
            }
        }

        if (rule.Major is { } major && current.Major != major)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(rule.After))
        {
            if (!TryParseFileVersion(rule.After, out var after))
            {
                return false;
            }

            if (rule.IncludeAfter ? current < after : current <= after)
            {
                return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(rule.Before))
        {
            if (!TryParseFileVersion(rule.Before, out var before))
            {
                return false;
            }

            if (rule.IncludeBefore ? current > before : current >= before)
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryParseFileVersion(string? text, out Version version)
    {
        version = new Version(0, 0, 0, 0);
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var value = text.Trim();
        if (value.StartsWith('v') || value.StartsWith('V'))
        {
            value = value[1..];
        }

        // 只匹配文件版本；若发布方写了 -beta.1 / +build，截掉后缀后按四段数字解析。
        var suffix = value.IndexOfAny(['-', '+']);
        if (suffix >= 0)
        {
            value = value[..suffix];
        }

        var parts = value.Split('.');
        if (parts.Length is < 1 or > 4)
        {
            return false;
        }

        var numbers = new int[4];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], out var number) || number < 0)
            {
                return false;
            }

            numbers[i] = number;
        }

        version = new Version(numbers[0], numbers[1], numbers[2], numbers[3]);
        return true;
    }

    private static bool MatchesFrequency(AnnouncementItem item, AnnouncementState state)
    {
        var rule = item.Frequency ?? new AnnouncementFrequencyRule();
        var itemState = FindState(item, state);
        if (itemState?.Dismissed == true)
        {
            return false;
        }

        var shownCount = itemState?.ShownCount ?? 0;
        var lastShownLaunch = itemState?.LastShownLaunch ?? 0;

        return NormalizeMode(rule.Mode) switch
        {
            "everynlaunches" => lastShownLaunch == 0
                || state.LaunchCount - lastShownLaunch >= Math.Max(1, rule.Count),
            _ => shownCount < Math.Max(1, rule.Count),
        };
    }

    private static string NormalizeMode(string? mode)
    {
        var normalized = (mode ?? "maxShows").Trim().ToLowerInvariant();
        return normalized switch
        {
            "maxshows" or "max_shows" => "maxshows",
            "everynlaunches" or "every_n_launches" or "interval" => "everynlaunches",
            _ => "maxshows",
        };
    }

    private static AnnouncementItemState? FindState(AnnouncementItem item, AnnouncementState state) =>
        state.Items.TryGetValue(item.Id, out var existing) && existing.Revision == item.Revision
            ? existing
            : null;

    private static AnnouncementItemState EnsureState(AnnouncementItem item, AnnouncementState state)
    {
        if (state.Items.TryGetValue(item.Id, out var existing) && existing.Revision == item.Revision)
        {
            return existing;
        }

        existing = new AnnouncementItemState { Revision = item.Revision };
        state.Items[item.Id] = existing;
        return existing;
    }

    private static void MarkShown(AnnouncementItem item, AnnouncementState state)
    {
        var itemState = EnsureState(item, state);
        itemState.ShownCount++;
        itemState.LastShownAt = DateTimeOffset.Now;
        if (NormalizeMode(item.Frequency?.Mode) == "everynlaunches")
        {
            itemState.LastShownLaunch = state.LaunchCount;
        }
    }

    private static void MarkDismissed(AnnouncementItem item, AnnouncementState state)
        => EnsureState(item, state).Dismissed = true;

    private static string? ResolveImageUrl(Uri manifestUri, string? image)
    {
        if (string.IsNullOrWhiteSpace(image))
        {
            return null;
        }

        var value = image.Trim();
        if (Uri.TryCreate(value, UriKind.Absolute, out var absolute))
        {
            return absolute.Scheme is "http" or "https" ? absolute.AbsoluteUri : null;
        }

        if (!Uri.TryCreate(manifestUri, value, out var relative))
        {
            return null;
        }

        return relative.Scheme is "http" or "https" ? relative.AbsoluteUri : null;
    }

    // ==================================================================
    //  本地状态
    // ==================================================================

    private static AnnouncementState LoadState()
    {
        try
        {
            if (File.Exists(StateFilePath))
            {
                var state = JsonConvert.DeserializeObject<AnnouncementState>(
                    File.ReadAllText(StateFilePath));
                if (state is not null)
                {
                    state.Items = state.Items is null
                        ? new Dictionary<string, AnnouncementItemState>(StringComparer.OrdinalIgnoreCase)
                        : new Dictionary<string, AnnouncementItemState>(state.Items, StringComparer.OrdinalIgnoreCase);
                    return state;
                }
            }
        }
        catch (Exception ex)
        {
            Core.Log.Warn($"[公告] 读取状态文件失败：{ex.Message}");
        }

        return new AnnouncementState();
    }

    private static void SaveState(AnnouncementState state)
    {
        try
        {
            var folder = Path.GetDirectoryName(StateFilePath);
            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }

            var temp = StateFilePath + ".tmp";
            File.WriteAllText(temp, JsonConvert.SerializeObject(state, Formatting.Indented));
            File.Move(temp, StateFilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            Core.Log.Error($"[公告] 写入状态文件失败：{ex}");
        }
    }

    // ==================================================================
    //  HTTP
    // ==================================================================

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.All,
        };
        var client = new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"TheGuideToTheNewEden/{AppVersion.Current}");
        return client;
    }

    private static CancellationTokenSource CreateTimeout(CancellationToken cancellationToken, TimeSpan timeout)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);
        return cts;
    }
}
