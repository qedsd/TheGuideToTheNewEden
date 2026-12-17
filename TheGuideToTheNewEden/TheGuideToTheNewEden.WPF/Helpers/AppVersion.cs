using System.Reflection;

namespace TheGuideToTheNewEden.WPF.Helpers;

/// <summary>应用版本号（主窗口标题与"软件更新"页共用同一来源）。</summary>
public static class AppVersion
{
    /// <summary>
    /// 当前版本号：优先取 <see cref="AssemblyInformationalVersionAttribute"/>（csproj 里
    /// <c>&lt;Version&gt;</c> / <c>&lt;InformationalVersion&gt;</c> 会写进它），否则退回程序集版本。
    /// 形如 <c>1.2.3+abc1234</c>（SourceLink 会附上 commit），这里只取 <c>+</c> 之前的部分。
    /// </summary>
    public static string Current { get; } = Resolve();

    /// <summary>
    /// 程序集文件版本（四段数字，例如 <c>4.0.0.0</c>），用于启动公告等按“文件版本”匹配的场景。
    /// 与 <see cref="Current"/> 不同，这里不包含 <c>-beta.1</c> 这类预发布后缀。
    /// </summary>
    public static Version FileVersion { get; } = ResolveFileVersion();

    /// <summary>"名称 版本"形式，例如 <c>新伊甸漫游指南 1.2.3</c>；名称需由调用方传入（走本地化）。</summary>
    public static string Format(string? displayName)
        => string.IsNullOrWhiteSpace(displayName)
            ? Current
            : $"{displayName} {Current}";

    private static string Resolve()
    {
        var assembly = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();

        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var version = string.IsNullOrWhiteSpace(informational)
            ? assembly.GetName().Version?.ToString()
            : informational;

        if (string.IsNullOrWhiteSpace(version))
        {
            return "Unknown";
        }

        // 去掉 "+<commit>" 这类构建元数据，标题里没必要显示
        var plus = version.IndexOf('+');
        return plus > 0 ? version[..plus] : version;
    }

    private static Version ResolveFileVersion()
    {
        var assembly = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        var text = assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version;
        if (Version.TryParse(text, out var version))
        {
            return Normalize(version);
        }

        return Normalize(assembly.GetName().Version ?? new Version(0, 0, 0, 0));
    }

    private static Version Normalize(Version version) => new(
        Math.Max(0, version.Major),
        Math.Max(0, version.Minor),
        Math.Max(0, version.Build),
        Math.Max(0, version.Revision));
}
