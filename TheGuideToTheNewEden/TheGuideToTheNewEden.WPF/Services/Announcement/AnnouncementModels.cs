using Newtonsoft.Json;

namespace TheGuideToTheNewEden.WPF.Services.Announcement;

/// <summary>Gitee 公告文件根对象（<c>announcements.json</c>）。</summary>
public sealed class AnnouncementManifest
{
    [JsonProperty("schema")]
    public int Schema { get; set; } = 1;

    [JsonProperty("updatedAt")]
    public DateTimeOffset? UpdatedAt { get; set; }

    [JsonProperty("items")]
    public List<AnnouncementItem> Items { get; set; } = [];
}

/// <summary>一条启动公告；多个公告按 priority 降序、文件顺序排队展示。</summary>
public sealed class AnnouncementItem
{
    [JsonProperty("id")]
    public string Id { get; set; } = string.Empty;

    /// <summary>内容修订号；同 id 改内容时递增，可让之前关闭过的公告重新生效。</summary>
    [JsonProperty("revision")]
    public int Revision { get; set; } = 1;

    [JsonProperty("enabled")]
    public bool Enabled { get; set; } = true;

    [JsonProperty("priority")]
    public int Priority { get; set; }

    /// <summary>按语言枚举字符串区分的公告内容（图片与文字）；键不做固定语言限制。</summary>
    [JsonProperty("languages")]
    public Dictionary<string, AnnouncementLocalizedContent> Languages { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    // 以下为旧版单语言字段，仅在没有匹配语言时作为兼容兜底。
    [JsonProperty("tag")]
    public string? Tag { get; set; }

    [JsonProperty("title")]
    public string? Title { get; set; }

    /// <summary>正文段落；兼容字符串（按换行拆成段落）。</summary>
    [JsonProperty("body")]
    [JsonConverter(typeof(AnnouncementStringListConverter))]
    public List<string> Body { get; set; } = [];

    /// <summary>通用图片列表；兼容旧版单个字符串，按顺序尝试。</summary>
    [JsonProperty("image")]
    [JsonConverter(typeof(AnnouncementStringListConverter))]
    public List<string> Images { get; set; } = [];

    /// <summary>浅色主题优先使用的图片列表；为空时回退到 <see cref="Images"/>。</summary>
    [JsonProperty("imageLight")]
    [JsonConverter(typeof(AnnouncementStringListConverter))]
    public List<string> ImagesLight { get; set; } = [];

    /// <summary>深色主题优先使用的图片列表；为空时回退到 <see cref="Images"/>。</summary>
    [JsonProperty("imageDark")]
    [JsonConverter(typeof(AnnouncementStringListConverter))]
    public List<string> ImagesDark { get; set; } = [];

    [JsonProperty("imageAlt")]
    public string? ImageAlt { get; set; }

    /// <summary>
    /// 图片展示方式：cover（裁切铺满，默认）/ contain（完整显示，留白）。
    /// </summary>
    [JsonProperty("imageFit")]
    public string? ImageFit { get; set; }

    [JsonProperty("linkText")]
    public string? LinkText { get; set; }

    [JsonProperty("linkUrl")]
    public string? LinkUrl { get; set; }

    /// <summary>是否允许用户在弹窗中勾选“不再显示此公告”；默认不允许。</summary>
    [JsonProperty("allowDontShowAgain")]
    public bool AllowDontShowAgain { get; set; }

    /// <summary>截止时间（ISO 8601，可带时区，例如 2026-12-31T23:59:59+08:00）；到期后不再展示。</summary>
    [JsonProperty("expiresAt")]
    public string? ExpiresAt { get; set; }

    [JsonProperty("version")]
    public AnnouncementVersionRule? Version { get; set; }

    [JsonProperty("frequency")]
    public AnnouncementFrequencyRule? Frequency { get; set; }
}

/// <summary>某一种语言下的公告文字与图片。</summary>
public sealed class AnnouncementLocalizedContent
{
    [JsonProperty("tag")]
    public string? Tag { get; set; }

    [JsonProperty("title")]
    public string? Title { get; set; }

    [JsonProperty("body")]
    [JsonConverter(typeof(AnnouncementStringListConverter))]
    public List<string> Body { get; set; } = [];

    [JsonProperty("image")]
    [JsonConverter(typeof(AnnouncementStringListConverter))]
    public List<string> Images { get; set; } = [];

    [JsonProperty("imageLight")]
    [JsonConverter(typeof(AnnouncementStringListConverter))]
    public List<string> ImagesLight { get; set; } = [];

    [JsonProperty("imageDark")]
    [JsonConverter(typeof(AnnouncementStringListConverter))]
    public List<string> ImagesDark { get; set; } = [];

    [JsonProperty("imageAlt")]
    public string? ImageAlt { get; set; }

    [JsonProperty("linkText")]
    public string? LinkText { get; set; }
}

/// <summary>按“文件版本”（四段数字，如 4.0.0.0，不含 beta.1 后缀）匹配版本。</summary>
public sealed class AnnouncementVersionRule
{
    /// <summary>只匹配这个版本，如 4.0.0.0。</summary>
    [JsonProperty("exact")]
    public string? Exact { get; set; }

    /// <summary>匹配指定大版本的所有版本，如 4 表示所有 4.x。</summary>
    [JsonProperty("major")]
    public int? Major { get; set; }

    /// <summary>匹配该版本之后（默认不包含该版本；includeAfter=true 时包含）。</summary>
    [JsonProperty("after")]
    public string? After { get; set; }

    /// <summary>匹配该版本之前（默认不包含该版本；includeBefore=true 时包含）。</summary>
    [JsonProperty("before")]
    public string? Before { get; set; }

    [JsonProperty("includeAfter")]
    public bool IncludeAfter { get; set; }

    [JsonProperty("includeBefore")]
    public bool IncludeBefore { get; set; }
}

public sealed class AnnouncementFrequencyRule
{
    /// <summary><c>maxShows</c> / <c>everyNLaunches</c>；最多 N 次展示，N=1 即只展示一次。</summary>
    [JsonProperty("mode")]
    public string Mode { get; set; } = "maxShows";

    [JsonProperty("count")]
    public int Count { get; set; } = 1;
}

/// <summary>
/// 本次启动实际需要展示的公告（公告 + 解析后的图片地址 + 队列信息）。
/// </summary>
public sealed class AnnouncementDisplayItem
{
    public required AnnouncementItem Item { get; init; }

    public required AnnouncementLocalizedContent Content { get; init; }

    /// <summary>发布时间（取公告清单 updatedAt）；为空时不显示发布时间。</summary>
    public DateTimeOffset? PublishedAt { get; init; }

    public int Index { get; init; }

    public int Total { get; init; }

    public IReadOnlyList<string> ResolvedImageUrls { get; init; } = [];
}

public enum AnnouncementWindowResult
{
    Close,
    Next,
    Skip,
}

/// <summary>公告频率/已读状态的持久化文件（Configs/AnnouncementsState.json）。</summary>
public sealed class AnnouncementState
{
    [JsonProperty("schema")]
    public int Schema { get; set; } = 1;

    /// <summary>应用启动次数（每启动一次 +1，供 everyNLaunches 使用）。</summary>
    [JsonProperty("launchCount")]
    public int LaunchCount { get; set; }

    [JsonProperty("items")]
    public Dictionary<string, AnnouncementItemState> Items { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class AnnouncementItemState
{
    [JsonProperty("revision")]
    public int Revision { get; set; }

    [JsonProperty("shownCount")]
    public int ShownCount { get; set; }

    /// <summary>用户主动勾选“不再显示”后的永久忽略标记。</summary>
    [JsonProperty("dismissed")]
    public bool Dismissed { get; set; }

    [JsonProperty("lastShownLaunch")]
    public int LastShownLaunch { get; set; }

    [JsonProperty("lastShownAt")]
    public DateTimeOffset? LastShownAt { get; set; }
}

/// <summary>字符串列表兼容 JSON 字符串（按行拆分）与字符串数组两种写法。</summary>
public sealed class AnnouncementStringListConverter : JsonConverter<List<string>>
{
    public override List<string> ReadJson(
        JsonReader reader,
        Type objectType,
        List<string>? existingValue,
        bool hasExistingValue,
        JsonSerializer serializer)
    {
        if (reader.TokenType == JsonToken.Null)
        {
            return [];
        }

        if (reader.TokenType == JsonToken.String)
        {
            var text = (string?)reader.Value ?? string.Empty;
            return text
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Trim())
                .Where(p => p.Length > 0)
                .ToList();
        }

        var list = serializer.Deserialize<List<string>>(reader);
        return list?
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim())
            .ToList() ?? [];
    }

    public override void WriteJson(JsonWriter writer, List<string>? value, JsonSerializer serializer)
        => serializer.Serialize(writer, value ?? []);
}
