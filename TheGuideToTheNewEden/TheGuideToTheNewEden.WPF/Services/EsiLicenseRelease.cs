namespace TheGuideToTheNewEden.WPF.Services;

/// <summary>
/// **发布内置的 ESI 应用凭据**。
/// <para>
/// 用途：发布时把 EVE 开发者后台的 Client ID / Callback URL / Client Secret 直接编译进程序，
/// 终端用户打开软件即可授权，无需在 <c>Configs/ESILicense.txt</c> 里放任何文件。
/// </para>
/// <para>
/// **三项值不再写在源码里**：在 updatepublisher 界面填写后保存在本机
/// <c>%LocalAppData%\TheGuideToTheNewEden\DevTools\update-publisher.json</c>；
/// 打包脚本发布时把它们生成为 <c>obj</c> 下的 <c>EsiLicenseRelease.g.cs</c>（同名 static readonly 字段），
/// 再编译进 exe。普通 <c>dotnet build</c> 没有传凭据时生成空值，视为“未内置”，
/// 回退到 <c>SettingsService.DataPath\Configs\ESILicense.txt</c>（供开发/运维临时覆盖）。
/// </para>
/// <para>
/// 行序与 <c>ESILicense.txt</c> 一致：ClientId / Callback / ClientSecret。
/// Callback 必须与 EVE 开发者后台登记的 Callback URL 完全一致（欧服必须是本机回环 http 地址，不支持通配端口）。
/// </para>
/// <para>
/// ⚠ 安全提示：值会被写进程序集，拿到程序的人可以提取出来；也不要把本机配置文件提交到公开仓库。
/// </para>
/// </summary>
internal static partial class EsiLicenseRelease
{
    // ClientId / Callback / ClientSecret 由构建目标 GenerateEsiLicenseRelease
    // 生成到 obj 下的同名 partial 类中，不要在这里写死；发布时由 updatepublisher 注入。

    /// <summary>三项都非空才视为已内置；任一项为空则回退 <c>Configs/ESILicense.txt</c>。</summary>
    internal static bool IsConfigured =>
        !string.IsNullOrWhiteSpace(ClientId)
        && !string.IsNullOrWhiteSpace(Callback)
        && !string.IsNullOrWhiteSpace(ClientSecret);

    /// <summary>按 <c>ESILicense.txt</c> 的行序返回：ClientId / Callback / ClientSecret。</summary>
    internal static string[] Lines => [ClientId, Callback, ClientSecret];
}
