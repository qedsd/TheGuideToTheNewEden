using TheGuideToTheNewEden.Core.Models.GamePreviews;

namespace TheGuideToTheNewEden.WPF.Services.GamePreview;

/// <summary>
/// 多开预览保存设置的名称恢复 / 复制。
/// <para>
/// EVE 在启动（标题先只有 "EVE"）、角色选择 / 切换和新角色加载期间，窗口标题会短暂没有角色名。
/// 旧版本此时把当前配置改名为 <c>*Untitled[角色名]</c>；标题恢复后 / 下次启动时只按正式角色名找配置，
/// 就会找不到最新配置（或拿到同名的旧备份），表现为“每次启动都恢复默认”。
/// </para>
/// <para>
/// 现在角色暂时无名时保持配置名不变（继续保存到原角色名下）；<c>*Untitled[角色名]</c> 只作为
/// 旧版本遗留数据兼容读取：没有正式同名配置时把最近的那份接回正式角色名。
/// </para>
/// </summary>
public static class PreviewSettingRecovery
{
    private const string UntitledPrefix = "*Untitled[";
    private const string UntitledSuffix = "]";

    public static string? NormalizeCharacterName(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public static bool NamesEqual(string? left, string? right)
    {
        var a = NormalizeCharacterName(left);
        var b = NormalizeCharacterName(right);
        return a is not null && b is not null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>解析旧版占位名 <c>*Untitled[角色名]</c>；非此格式返回 false。</summary>
    public static bool TryGetUntitledOrigin(string? storedName, out string originalName)
    {
        originalName = string.Empty;
        var name = NormalizeCharacterName(storedName);
        if (name is null
            || !name.StartsWith(UntitledPrefix, StringComparison.Ordinal)
            || !name.EndsWith(UntitledSuffix, StringComparison.Ordinal)
            || name.Length <= UntitledPrefix.Length + UntitledSuffix.Length)
        {
            return false;
        }

        var origin = name[UntitledPrefix.Length..^UntitledSuffix.Length].Trim();
        if (origin.Length == 0 || origin.StartsWith('*'))
        {
            return false;
        }

        originalName = origin;
        return true;
    }

    /// <summary>是否有该角色的已保存配置（含旧版 *Untitled 遗留名）。</summary>
    public static bool HasSaved(IList<PreviewItem> items, string? characterName)
    {
        var name = NormalizeCharacterName(characterName);
        if (name is null)
        {
            return false;
        }

        foreach (var item in items)
        {
            if (item.ProcessInfo is not null)
            {
                continue;
            }

            if (NamesEqual(item.Name, name)
                || (TryGetUntitledOrigin(item.Name, out var origin) && NamesEqual(origin, name)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 按正式角色名找已保存配置。没有正式同名项时，兼容取最近一个 <c>*Untitled[角色名]</c>（列表末尾）
    /// 并把它改回正式名；<paramref name="promoted"/> 表示发生了旧数据修复。
    /// </summary>
    public static PreviewItem? FindSaved(IList<PreviewItem> items, string? characterName, out bool promoted)
    {
        promoted = false;
        var name = NormalizeCharacterName(characterName);
        if (name is null)
        {
            return null;
        }

        var canonical = items.FirstOrDefault(p => p.ProcessInfo is null && NamesEqual(p.Name, name));
        if (canonical is not null)
        {
            return canonical;
        }

        for (var i = items.Count - 1; i >= 0; i--)
        {
            var candidate = items[i];
            if (candidate.ProcessInfo is not null)
            {
                continue;
            }

            if (TryGetUntitledOrigin(candidate.Name, out var origin) && NamesEqual(origin, name))
            {
                candidate.Name = name;
                promoted = true;
                return candidate;
            }
        }

        return null;
    }

    /// <summary>
    /// 启动时把“只有旧版 *Untitled[角色名]、没有正式同名项”的配置接回正式名；
    /// 同名多份时取列表最后一个（最后活动的配置会排在后面）。
    /// </summary>
    public static bool PromoteOrphanedSettings(IList<PreviewItem> items)
    {
        var changed = false;
        var origins = new List<string>();
        foreach (var item in items)
        {
            if (item.ProcessInfo is not null
                || !TryGetUntitledOrigin(item.Name, out var origin)
                || origins.Any(p => NamesEqual(p, origin)))
            {
                continue;
            }

            origins.Add(origin);
        }

        foreach (var origin in origins)
        {
            if (items.Any(p => p.ProcessInfo is null && NamesEqual(p.Name, origin)))
            {
                continue;
            }

            for (var i = items.Count - 1; i >= 0; i--)
            {
                var candidate = items[i];
                if (candidate.ProcessInfo is not null)
                {
                    continue;
                }

                if (TryGetUntitledOrigin(candidate.Name, out var candidateOrigin)
                    && NamesEqual(candidateOrigin, origin))
                {
                    candidate.Name = origin;
                    changed = true;
                    break;
                }
            }
        }

        return changed;
    }

    /// <summary>
    /// 当前活动进程刚恢复为同角色名时，移除与之重复的已保存项（同名项或同角色的 *Untitled 遗留项）。
    /// 传入的 <paramref name="keep"/> 是正在运行、包含最新修改的那一份。
    /// </summary>
    public static void RemoveOtherSaved(IList<PreviewItem> items, PreviewItem keep, string? characterName)
    {
        var name = NormalizeCharacterName(characterName);
        if (name is null)
        {
            return;
        }

        for (var i = items.Count - 1; i >= 0; i--)
        {
            var candidate = items[i];
            if (ReferenceEquals(candidate, keep) || candidate.ProcessInfo is not null)
            {
                continue;
            }

            if (NamesEqual(candidate.Name, name)
                || (TryGetUntitledOrigin(candidate.Name, out var origin) && NamesEqual(origin, name)))
            {
                items.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// 正在运行的预览遇到窗口标题变化时，决定继续 / 切换到哪份配置。
    /// <list type="bullet">
    ///   <item>标题暂时解析不出角色名（启动时只有 "EVE"、角色加载 / 选择界面）：保持原配置不动，
    ///   <b>不改名成 *Untitled</b>，期间的拖动 / 外观修改留在原角色名下；</item>
    ///   <item>回到同一角色（或旧版 *Untitled[该角色]）：继续用当前运行的配置（最新修改），
    ///   并清掉同名的旧重复项；</item>
    ///   <item>换成别的角色：按“同进程切换角色沿用设置”决定复制当前外观还是新建默认，
    ///   该角色已有保存配置时仍优先用它的已保存配置。</item>
    /// </list>
    /// </summary>
    public static PreviewItem SwitchActiveSetting(PreviewSetting setting, PreviewItem previous, string? characterName)
    {
        // 先解开旧配置与进程的绑定：否则它之后永远匹配不到（已经不在该进程上），列表会越积越多。
        previous.ProcessInfo = null;

        var name = NormalizeCharacterName(characterName);
        if (name is null)
        {
            return previous;
        }

        if (NamesEqual(previous.Name, name)
            || (TryGetUntitledOrigin(previous.Name, out var origin) && NamesEqual(origin, name)))
        {
            previous.Name = name;
            RemoveOtherSaved(setting.PreviewItems, previous, name);
            if (!setting.PreviewItems.Contains(previous))
            {
                setting.PreviewItems.Add(previous);
            }

            return previous;
        }

        var saved = FindSaved(setting.PreviewItems, name, out _);
        PreviewItem next;
        if (saved is not null)
        {
            next = saved;
        }
        else
        {
            next = setting.SwitchCharacterKeepSetting
                ? CopyVisualSettings(previous, name)
                : new PreviewItem { Name = name };
        }

        if (!setting.PreviewItems.Contains(next))
        {
            setting.PreviewItems.Add(next);
        }

        return next;
    }

    /// <summary>
    /// 同进程切换角色时“沿用设置”使用的完整外观复制（含显示区域裁剪、角色名叠加外观、
    /// 预警 / 战斗开关与叠加层字体）。只改配置名并清掉运行态绑定，不把旧对象当成另一份配置。
    /// </summary>
    public static PreviewItem CopyVisualSettings(PreviewItem source, string name) => new()
    {
        Name = name,
        OverlapOpacity = source.OverlapOpacity,
        WinX = source.WinX,
        WinY = source.WinY,
        WinW = source.WinW,
        WinH = source.WinH,
        CropEnabled = source.CropEnabled,
        CropX = source.CropX,
        CropY = source.CropY,
        CropW = source.CropW,
        CropH = source.CropH,
        LockAspectRatio = source.LockAspectRatio,
        HideOnForeground = source.HideOnForeground,
        Highlight = source.Highlight,
        HighlightColor = source.HighlightColor,
        TitleHighlightColor = source.TitleHighlightColor,
        TitleNormalColor = source.TitleNormalColor,
        HighlightMarginLeft = source.HighlightMarginLeft,
        HighlightMarginTop = source.HighlightMarginTop,
        HighlightMarginRight = source.HighlightMarginRight,
        HighlightMarginBottom = source.HighlightMarginBottom,
        NameOverlayFontFamily = source.NameOverlayFontFamily,
        NameOverlayFontSize = source.NameOverlayFontSize,
        NameOverlayFollowScale = source.NameOverlayFollowScale,
        NameOverlayScaleFactor = source.NameOverlayScaleFactor,
        NameOverlayBackgroundColor = source.NameOverlayBackgroundColor,
        NameOverlayBackgroundColorHighlight = source.NameOverlayBackgroundColorHighlight,
        NameOverlayForegroundColor = source.NameOverlayForegroundColor,
        RespondGlobalHotKey = source.RespondGlobalHotKey,
        ShowPreviewWindow = source.ShowPreviewWindow,
        ShowPreviewWindowMode = source.ShowPreviewWindowMode,
        ShowIntelAlert = source.ShowIntelAlert,
        ShowCombatInfo = source.ShowCombatInfo,
        AlertOverlayFontFamily = source.AlertOverlayFontFamily,
        AlertOverlayFontSize = source.AlertOverlayFontSize,
        AlertOverlayFollowScale = source.AlertOverlayFollowScale,
        AlertOverlayScaleFactor = source.AlertOverlayScaleFactor,
        HotKey = source.HotKey,
    };
}
