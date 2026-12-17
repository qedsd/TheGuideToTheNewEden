using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace TheGuideToTheNewEden.DevTools.AnnouncementPublisher;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<AnnouncementEntry> _entries = [];
    private readonly string _repoRoot;
    private AnnouncementEntry? _selected;

    private static readonly JsonSerializerOptions OutputJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly JsonSerializerOptions SettingsJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static string SettingsFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TheGuideToTheNewEden",
        "DevTools",
        "announcement-publisher.json");

    public MainWindow()
    {
        InitializeComponent();

        _repoRoot = LocateRepoRoot();
        RepoPathText.Text = $"仓库根目录：{_repoRoot}";

        var settings = LoadSettings();
        var defaultOutput = Path.Combine(_repoRoot, "announcements.json");
        OutputPathBox.Text = string.IsNullOrWhiteSpace(settings.OutputPath)
            ? defaultOutput
            : settings.OutputPath;

        foreach (var entry in settings.Items)
        {
            EnsureLanguages(entry);
            _entries.Add(entry);
        }

        if (_entries.Count == 0)
        {
            var entry = CreateEntry();
            entry.Id = MakeUniqueId("announcement");
            _entries.Add(entry);
        }

        AnnouncementList.ItemsSource = _entries;
        AnnouncementList.SelectedIndex = Math.Clamp(settings.SelectedIndex, 0, _entries.Count - 1);
        UpdateCountText();
    }

    // ==================================================================
    //  位置、设置与列表管理
    // ==================================================================

    private static string LocateRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 10 && directory is not null; i++, directory = directory.Parent)
        {
            if (IsRepoRoot(directory.FullName))
            {
                return directory.FullName;
            }
        }

        return Directory.GetCurrentDirectory();
    }

    private static bool IsRepoRoot(string path) =>
        Directory.Exists(Path.Combine(path, ".git"))
        || File.Exists(Path.Combine(path, "tools", "packaging", "make-update-package.ps1"));

    private static AnnouncementEntry CreateEntry()
    {
        var entry = new AnnouncementEntry();
        var language = new AnnouncementLanguageEntry { Language = "zh-CN" };
        entry.Languages.Add(language);
        entry.SelectedLanguage = language;
        return entry;
    }

    private static void EnsureLanguages(AnnouncementEntry entry)
    {
        if (entry.Languages.Count == 0)
        {
            // 旧版草稿的单语言字段迁移到 zh-CN。
            entry.Languages.Add(new AnnouncementLanguageEntry
            {
                Language = "zh-CN",
                Tag = entry.Tag,
                Title = entry.Title,
                Body = entry.Body,
                Image = entry.Image,
                ImageLight = entry.ImageLight,
                ImageDark = entry.ImageDark,
                ImageAlt = entry.ImageAlt,
                LinkText = entry.LinkText,
            });
        }

        // 旧字段仅用于迁移，迁移完成后清空，避免后续设置文件继续保存重复数据。
        entry.Tag = string.Empty;
        entry.Title = string.Empty;
        entry.Body = string.Empty;
        entry.Image = string.Empty;
        entry.ImageLight = string.Empty;
        entry.ImageDark = string.Empty;
        entry.ImageAlt = string.Empty;
        entry.LinkText = string.Empty;

        if (entry.SelectedLanguage is null || !entry.Languages.Contains(entry.SelectedLanguage))
        {
            entry.SelectedLanguage = entry.Languages.FirstOrDefault();
        }
    }

    private PublisherSettings LoadSettings()
    {
        try
        {
            if (!File.Exists(SettingsFile))
            {
                return new PublisherSettings();
            }

            var settings = JsonSerializer.Deserialize<PublisherSettings>(
                File.ReadAllText(SettingsFile, Encoding.UTF8));
            if (settings is null)
            {
                return new PublisherSettings();
            }

            settings.Items ??= [];
            return settings;
        }
        catch
        {
            return new PublisherSettings();
        }
    }

    private void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
            var settings = new PublisherSettings
            {
                OutputPath = OutputPathBox.Text.Trim(),
                SelectedIndex = Math.Max(0, AnnouncementList.SelectedIndex),
                Items = _entries.ToList(),
            };
            File.WriteAllText(
                SettingsFile,
                JsonSerializer.Serialize(settings, SettingsJsonOptions),
                new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            Log($"保存设置失败：{ex.Message}");
        }
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        SaveSettings();
    }

    private void OnAnnouncementSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selected = AnnouncementList.SelectedItem as AnnouncementEntry;
        FormRoot.DataContext = _selected;
        FormRoot.IsEnabled = _selected is not null;
    }

    private void OnAddLanguageClick(object sender, RoutedEventArgs e)
    {
        if (_selected is null)
        {
            return;
        }

        var code = NextLanguageCode(_selected);
        var language = new AnnouncementLanguageEntry { Language = code };
        _selected.Languages.Add(language);
        _selected.SelectedLanguage = language;
        Log($"已添加语言内容：{code}");
    }

    private void OnDeleteLanguageClick(object sender, RoutedEventArgs e)
    {
        if (_selected?.SelectedLanguage is not { } language)
        {
            return;
        }

        if (_selected.Languages.Count <= 1)
        {
            MessageBox.Show(this, "至少保留一种语言内容。", "删除语言", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var index = _selected.Languages.IndexOf(language);
        _selected.Languages.Remove(language);
        _selected.SelectedLanguage = _selected.Languages[Math.Clamp(index, 0, _selected.Languages.Count - 1)];
        Log($"已删除语言内容：{language.Language}");
    }

    private static string NextLanguageCode(AnnouncementEntry entry)
    {
        var used = new HashSet<string>(
            entry.Languages.Select(l => l.Language.Trim()),
            StringComparer.OrdinalIgnoreCase);

        if (!used.Contains("en-US"))
        {
            return "en-US";
        }

        if (!used.Contains("zh-CN"))
        {
            return "zh-CN";
        }

        var index = 1;
        while (used.Contains($"language-{index}"))
        {
            index++;
        }

        return $"language-{index}";
    }

    private void OnAddClick(object sender, RoutedEventArgs e)
    {
        var entry = CreateEntry();
        entry.Id = MakeUniqueId("announcement");
        _entries.Add(entry);
        AnnouncementList.SelectedItem = entry;
        UpdateCountText();
        Log($"已新增公告：{entry.Id}");
    }

    private void OnDuplicateClick(object sender, RoutedEventArgs e)
    {
        if (_selected is null)
        {
            return;
        }

        var copy = _selected.Clone();
        copy.Id = MakeUniqueId($"{_selected.Id.Trim()}-copy");
        copy.Revision = "1";
        _entries.Add(copy);
        AnnouncementList.SelectedItem = copy;
        UpdateCountText();
        Log($"已复制公告：{_selected.Id} → {copy.Id}");
    }

    private void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (_selected is null)
        {
            return;
        }

        var index = AnnouncementList.SelectedIndex;
        var id = _selected.Id;
        _entries.Remove(_selected);
        if (_entries.Count > 0)
        {
            AnnouncementList.SelectedIndex = Math.Clamp(index, 0, _entries.Count - 1);
        }
        else
        {
            _selected = null;
            FormRoot.DataContext = null;
            FormRoot.IsEnabled = false;
        }

        UpdateCountText();
        Log($"已删除公告：{id}");
    }

    private void OnMoveUpClick(object sender, RoutedEventArgs e)
    {
        var index = AnnouncementList.SelectedIndex;
        if (index <= 0)
        {
            return;
        }

        _entries.Move(index, index - 1);
        AnnouncementList.SelectedIndex = index - 1;
    }

    private void OnMoveDownClick(object sender, RoutedEventArgs e)
    {
        var index = AnnouncementList.SelectedIndex;
        if (index < 0 || index >= _entries.Count - 1)
        {
            return;
        }

        _entries.Move(index, index + 1);
        AnnouncementList.SelectedIndex = index + 1;
    }

    private string MakeUniqueId(string prefix)
    {
        var baseId = $"{prefix}-{DateTime.Now:yyyyMMddHHmmss}";
        var candidate = baseId;
        var suffix = 2;
        while (_entries.Any(e => string.Equals(e.Id.Trim(), candidate, StringComparison.OrdinalIgnoreCase)))
        {
            candidate = $"{baseId}-{suffix++}";
        }

        return candidate;
    }

    private void UpdateCountText() => CountText.Text = $"{_entries.Count} 条";

    // ==================================================================
    //  输出与生成
    // ==================================================================

    private void OnBrowseOutputClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "选择公告文件输出位置",
            Filter = "JSON 文件 (*.json)|*.json|所有文件 (*.*)|*.*",
            FileName = "announcements.json",
            InitialDirectory = Path.GetDirectoryName(OutputPathBox.Text.Trim()) ?? _repoRoot,
            AddExtension = true,
            DefaultExt = ".json",
        };

        if (dialog.ShowDialog(this) == true)
        {
            OutputPathBox.Text = dialog.FileName;
        }
    }

    private void OnGenerateClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var output = OutputPathBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(output))
            {
                MessageBox.Show(this, "请先填写输出文件路径。", "无法生成", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var errors = ValidateEntries();
            if (errors.Count > 0)
            {
                var message = string.Join(Environment.NewLine, errors.Take(20));
                Log("生成失败：");
                foreach (var error in errors)
                {
                    Log($"  {error}");
                }

                StatusText.Text = "生成失败";
                MessageBox.Show(
                    this,
                    errors.Count > 20 ? message + Environment.NewLine + "……" : message,
                    "请修正公告内容",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            var manifest = BuildManifest();
            var json = JsonSerializer.Serialize(manifest, OutputJsonOptions);
            var folder = Path.GetDirectoryName(output);
            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }

            File.WriteAllText(output, json, new UTF8Encoding(false));
            Log($"已生成：{output}");
            Log($"共 {manifest.Items.Count} 条公告");
            StatusText.Text = $"已生成 {DateTime.Now:HH:mm:ss}";
            SaveSettings();
        }
        catch (Exception ex)
        {
            Log($"生成失败：{ex}");
            StatusText.Text = "生成失败";
            MessageBox.Show(this, ex.Message, "生成失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnPreviewClick(object sender, RoutedEventArgs e)
    {
        if (_selected is null)
        {
            MessageBox.Show(this, "请先在左侧选择一条公告。", "效果预览", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var language = _selected.SelectedLanguage;
        if (language is null
            || (string.IsNullOrWhiteSpace(language.Title)
                && !HasAnyImage(language)
                && SplitLines(language.Body).Count == 0))
        {
            MessageBox.Show(this, "当前公告没有可展示的标题、正文或图片。", "效果预览", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var preview = new AnnouncementPreviewWindow(_selected, language, PreviewDarkCheck.IsChecked == true)
        {
            Owner = this,
        };
        preview.ShowDialog();
    }

    private void OnSaveDraftClick(object sender, RoutedEventArgs e)
    {
        SaveSettings();
        Log("已保存草稿到本地设置");
        StatusText.Text = $"已保存草稿 {DateTime.Now:HH:mm:ss}";
    }

    private void OnOpenFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var output = OutputPathBox.Text.Trim();
            var folder = Path.GetDirectoryName(output);
            if (string.IsNullOrWhiteSpace(folder))
            {
                folder = _repoRoot;
            }

            Directory.CreateDirectory(folder);
            OpenWithShell(folder);
        }
        catch (Exception ex)
        {
            Log($"打开输出目录失败：{ex.Message}");
        }
    }

    private void OnOpenFileClick(object sender, RoutedEventArgs e)
    {
        var output = OutputPathBox.Text.Trim();
        if (!File.Exists(output))
        {
            Log("尚未生成公告文件。");
            MessageBox.Show(this, "尚未生成公告文件。", "打开文件", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        OpenWithShell(output);
    }

    private void OnClearLogClick(object sender, RoutedEventArgs e) => LogBox.Clear();

    private static void OpenWithShell(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch
        {
            // 工具本身只做辅助，打开失败不弹系统错误框。
        }
    }

    private List<string> ValidateEntries()
    {
        var errors = new List<string>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < _entries.Count; i++)
        {
            var entry = _entries[i];
            var id = entry.Id.Trim();
            var label = string.IsNullOrWhiteSpace(id) ? $"第 {i + 1} 条" : $"第 {i + 1} 条（{id}）";

            if (string.IsNullOrWhiteSpace(id))
            {
                errors.Add($"{label}：ID 不能为空");
            }
            else if (!seenIds.Add(id))
            {
                errors.Add($"{label}：ID 重复");
            }

            if (!int.TryParse(entry.Revision.Trim(), out var revision) || revision < 1)
            {
                errors.Add($"{label}：修订号必须是 ≥ 1 的整数");
            }

            if (!int.TryParse(entry.Priority.Trim(), out _))
            {
                errors.Add($"{label}：优先级必须是整数");
            }

            if (entry.Languages.Count == 0)
            {
                errors.Add($"{label}：至少需要一种语言内容");
            }

            var seenLanguages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var languageIndex = 0; languageIndex < entry.Languages.Count; languageIndex++)
            {
                var language = entry.Languages[languageIndex];
                var code = language.Language.Trim();
                var languageLabel = string.IsNullOrWhiteSpace(code)
                    ? $"{label} 第 {languageIndex + 1} 种语言"
                    : $"{label} [{code}]";

                if (string.IsNullOrWhiteSpace(code))
                {
                    errors.Add($"{languageLabel}：语言代码不能为空");
                }
                else if (!seenLanguages.Add(code))
                {
                    errors.Add($"{languageLabel}：语言代码重复");
                }

                if (entry.Enabled
                    && string.IsNullOrWhiteSpace(language.Title)
                    && !HasAnyImage(language)
                    && SplitLines(language.Body).Count == 0)
                {
                    errors.Add($"{languageLabel}：启用的公告语言内容至少需要标题、正文或图片之一");
                }

                ValidateImageUrls(language.Image, $"{languageLabel}：通用图片", errors);
                ValidateImageUrls(language.ImageLight, $"{languageLabel}：浅色图片", errors);
                ValidateImageUrls(language.ImageDark, $"{languageLabel}：深色图片", errors);

                if (!string.IsNullOrWhiteSpace(language.LinkText) && string.IsNullOrWhiteSpace(entry.LinkUrl))
                {
                    errors.Add($"{languageLabel}：填写了按钮文字但没有填写链接 URL");
                }
            }

            if (HasAnyImage(entry)
                && entry.ImageFit?.Trim() is not ("cover" or "contain"))
            {
                errors.Add($"{label}：图片显示方式必须是 cover 或 contain");
            }

            if (!string.IsNullOrWhiteSpace(entry.LinkUrl) && !IsHttpUrl(entry.LinkUrl))
            {
                errors.Add($"{label}：链接 URL 必须是完整的 http/https 地址");
            }

            if (!string.IsNullOrWhiteSpace(entry.VersionExact) && !IsFileVersion(entry.VersionExact))
            {
                errors.Add($"{label}：精确版本格式不正确（例如 4.0.0.0）");
            }

            if (!string.IsNullOrWhiteSpace(entry.VersionMajor)
                && (!int.TryParse(entry.VersionMajor.Trim(), out var major) || major < 0))
            {
                errors.Add($"{label}：大版本必须是整数（例如 4）");
            }

            if (!string.IsNullOrWhiteSpace(entry.VersionAfter) && !IsFileVersion(entry.VersionAfter))
            {
                errors.Add($"{label}：之后版本格式不正确（例如 4.0.0.0）");
            }

            if (!string.IsNullOrWhiteSpace(entry.VersionBefore) && !IsFileVersion(entry.VersionBefore))
            {
                errors.Add($"{label}：之前版本格式不正确（例如 4.1.0.0）");
            }

            if (entry.IncludeAfter && string.IsNullOrWhiteSpace(entry.VersionAfter))
            {
                errors.Add($"{label}：勾选了包含“之后版本”，但没有填写之后版本");
            }

            if (entry.IncludeBefore && string.IsNullOrWhiteSpace(entry.VersionBefore))
            {
                errors.Add($"{label}：勾选了包含“之前版本”，但没有填写之前版本");
            }

            var mode = entry.FrequencyMode ?? "maxShows";
            if (mode is not ("maxShows" or "everyNLaunches"))
            {
                errors.Add($"{label}：弹出频率类型不正确");
            }
            else if (!int.TryParse(entry.FrequencyCount.Trim(), out var count) || count < 1)
            {
                errors.Add($"{label}：弹出次数必须是 ≥ 1 的整数");
            }

            if (entry.HasExpiry)
            {
                if (entry.ExpiresDate is null)
                {
                    errors.Add($"{label}：设置了截止时间但没有选择截止日期");
                }

                if (!TryParseTimeOfDay(entry.ExpiresTime, out _))
                {
                    errors.Add($"{label}：截止时刻格式不正确（请使用 24 小时制，例如 23:59）");
                }
            }
        }

        return errors;
    }

    private GeneratedManifest BuildManifest()
    {
        var manifest = new GeneratedManifest
        {
            Schema = 1,
            UpdatedAt = DateTimeOffset.Now,
            Items = [],
        };

        foreach (var entry in _entries)
        {
            manifest.Items.Add(new GeneratedItem
            {
                Id = entry.Id.Trim(),
                Revision = int.Parse(entry.Revision.Trim()),
                Enabled = entry.Enabled,
                Priority = int.Parse(entry.Priority.Trim()),
                AllowDontShowAgain = entry.AllowDontShowAgain,
                Languages = BuildLanguages(entry),
                ImageFit = !HasAnyImage(entry)
                    ? null
                    : NormalizeImageFit(entry.ImageFit),
                LinkUrl = NullIfEmpty(entry.LinkUrl),
                ExpiresAt = BuildExpiresAt(entry),
                Version = BuildVersion(entry),
                Frequency = BuildFrequency(entry),
            });
        }

        return manifest;
    }

    private static GeneratedVersion? BuildVersion(AnnouncementEntry entry)
    {
        var hasVersion = !string.IsNullOrWhiteSpace(entry.VersionExact)
            || !string.IsNullOrWhiteSpace(entry.VersionMajor)
            || !string.IsNullOrWhiteSpace(entry.VersionAfter)
            || !string.IsNullOrWhiteSpace(entry.VersionBefore);

        if (!hasVersion)
        {
            return null;
        }

        return new GeneratedVersion
        {
            Exact = NullIfEmpty(entry.VersionExact),
            Major = int.TryParse(entry.VersionMajor.Trim(), out var major) ? major : null,
            After = NullIfEmpty(entry.VersionAfter),
            Before = NullIfEmpty(entry.VersionBefore),
            IncludeAfter = !string.IsNullOrWhiteSpace(entry.VersionAfter) && entry.IncludeAfter ? true : null,
            IncludeBefore = !string.IsNullOrWhiteSpace(entry.VersionBefore) && entry.IncludeBefore ? true : null,
        };
    }

    private static DateTimeOffset? BuildExpiresAt(AnnouncementEntry entry)
    {
        if (!entry.HasExpiry
            || entry.ExpiresDate is not { } date
            || !TryParseTimeOfDay(entry.ExpiresTime, out var time))
        {
            return null;
        }

        var local = new DateTime(
            date.Year,
            date.Month,
            date.Day,
            time.Hours,
            time.Minutes,
            time.Seconds,
            DateTimeKind.Local);
        return new DateTimeOffset(local);
    }

    private static bool TryParseTimeOfDay(string? text, out TimeSpan time)
    {
        time = default;
        if (string.IsNullOrWhiteSpace(text)
            || !TimeSpan.TryParse(text.Trim(), CultureInfo.InvariantCulture, out time))
        {
            return false;
        }

        return time >= TimeSpan.Zero && time < TimeSpan.FromDays(1);
    }

    private static GeneratedFrequency BuildFrequency(AnnouncementEntry entry)
    {
        var mode = entry.FrequencyMode == "everyNLaunches"
            ? "everyNLaunches"
            : "maxShows";

        return new GeneratedFrequency
        {
            Mode = mode,
            Count = int.Parse(entry.FrequencyCount.Trim()),
        };
    }

    private static List<string> SplitLines(string? text) =>
        (text ?? string.Empty)
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .ToList();

    private static string? NullIfEmpty(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static bool HasAnyImage(AnnouncementEntry entry) =>
        entry.Languages.Any(HasAnyImage);

    private static bool HasAnyImage(AnnouncementLanguageEntry language) =>
        SplitLines(language.Image).Count > 0
        || SplitLines(language.ImageLight).Count > 0
        || SplitLines(language.ImageDark).Count > 0;

    private static Dictionary<string, GeneratedLanguageContent>? BuildLanguages(AnnouncementEntry entry)
    {
        var result = new Dictionary<string, GeneratedLanguageContent>(StringComparer.OrdinalIgnoreCase);
        foreach (var language in entry.Languages)
        {
            var code = language.Language.Trim();
            if (string.IsNullOrWhiteSpace(code))
            {
                continue;
            }

            var content = BuildLanguageContent(language);
            if (content is not null)
            {
                result[code] = content;
            }
        }

        return result.Count > 0 ? result : null;
    }

    private static GeneratedLanguageContent? BuildLanguageContent(AnnouncementLanguageEntry language)
    {
        var body = SplitLines(language.Body);
        var image = BuildImageList(language.Image);
        var imageLight = BuildImageList(language.ImageLight);
        var imageDark = BuildImageList(language.ImageDark);
        var hasContent = !string.IsNullOrWhiteSpace(language.Tag)
            || !string.IsNullOrWhiteSpace(language.Title)
            || body.Count > 0
            || image is not null
            || imageLight is not null
            || imageDark is not null
            || !string.IsNullOrWhiteSpace(language.ImageAlt)
            || !string.IsNullOrWhiteSpace(language.LinkText);

        if (!hasContent)
        {
            return null;
        }

        return new GeneratedLanguageContent
        {
            Tag = NullIfEmpty(language.Tag),
            Title = NullIfEmpty(language.Title),
            Body = body.Count > 0 ? body : null,
            Images = image,
            ImagesLight = imageLight,
            ImagesDark = imageDark,
            ImageAlt = NullIfEmpty(language.ImageAlt),
            LinkText = NullIfEmpty(language.LinkText),
        };
    }

    private static List<string>? BuildImageList(string? text)
    {
        var lines = SplitLines(text);
        return lines.Count > 0 ? lines : null;
    }

    private static void ValidateImageUrls(string? text, string prefix, List<string> errors)
    {
        var lines = SplitLines(text);
        for (var i = 0; i < lines.Count; i++)
        {
            if (!IsHttpUrl(lines[i]))
            {
                errors.Add($"{prefix}第 {i + 1} 行 URL 必须是完整的 http/https 地址");
            }
        }
    }

    private static string NormalizeImageFit(string? imageFit) =>
        string.Equals(imageFit?.Trim(), "contain", StringComparison.OrdinalIgnoreCase)
            ? "contain"
            : "cover";

    private static bool IsHttpUrl(string? text) =>
        Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private static bool IsFileVersion(string? text)
    {
        var value = text?.Trim() ?? string.Empty;
        if (value.StartsWith('v') || value.StartsWith('V'))
        {
            value = value[1..];
        }

        var parts = value.Split('.');
        if (parts.Length is < 1 or > 4)
        {
            return false;
        }

        return parts.All(p => int.TryParse(p, out var number) && number >= 0);
    }

    private void Log(string message)
    {
        LogBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
        LogBox.ScrollToEnd();
    }

    private sealed class GeneratedManifest
    {
        [JsonPropertyName("schema")]
        public int Schema { get; set; }

        [JsonPropertyName("updatedAt")]
        public DateTimeOffset UpdatedAt { get; set; }

        [JsonPropertyName("items")]
        public List<GeneratedItem> Items { get; set; } = [];
    }

    private sealed class GeneratedItem
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;

        [JsonPropertyName("revision")]
        public int Revision { get; set; }

        [JsonPropertyName("enabled")]
        public bool Enabled { get; set; }

        [JsonPropertyName("priority")]
        public int Priority { get; set; }

        [JsonPropertyName("allowDontShowAgain")]
        public bool AllowDontShowAgain { get; set; }

        [JsonPropertyName("languages")]
        public Dictionary<string, GeneratedLanguageContent>? Languages { get; set; }

        [JsonPropertyName("imageFit")]
        public string? ImageFit { get; set; }

        [JsonPropertyName("linkUrl")]
        public string? LinkUrl { get; set; }

        [JsonPropertyName("expiresAt")]
        public DateTimeOffset? ExpiresAt { get; set; }

        [JsonPropertyName("version")]
        public GeneratedVersion? Version { get; set; }

        [JsonPropertyName("frequency")]
        public GeneratedFrequency? Frequency { get; set; }
    }

    private sealed class GeneratedLanguageContent
    {
        [JsonPropertyName("tag")]
        public string? Tag { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("body")]
        public List<string>? Body { get; set; }

        [JsonPropertyName("image")]
        public List<string>? Images { get; set; }

        [JsonPropertyName("imageLight")]
        public List<string>? ImagesLight { get; set; }

        [JsonPropertyName("imageDark")]
        public List<string>? ImagesDark { get; set; }

        [JsonPropertyName("imageAlt")]
        public string? ImageAlt { get; set; }

        [JsonPropertyName("linkText")]
        public string? LinkText { get; set; }
    }

    private sealed class GeneratedVersion
    {
        [JsonPropertyName("exact")]
        public string? Exact { get; set; }

        [JsonPropertyName("major")]
        public int? Major { get; set; }

        [JsonPropertyName("after")]
        public string? After { get; set; }

        [JsonPropertyName("before")]
        public string? Before { get; set; }

        [JsonPropertyName("includeAfter")]
        public bool? IncludeAfter { get; set; }

        [JsonPropertyName("includeBefore")]
        public bool? IncludeBefore { get; set; }
    }

    private sealed class GeneratedFrequency
    {
        [JsonPropertyName("mode")]
        public string Mode { get; set; } = "maxShows";

        [JsonPropertyName("count")]
        public int Count { get; set; } = 1;
    }
}

public sealed class AnnouncementEntry : INotifyPropertyChanged
{
    private string _id = string.Empty;
    private string _revision = "1";
    private bool _enabled = true;
    private string _priority = "0";
    private ObservableCollection<AnnouncementLanguageEntry> _languages = [];
    private AnnouncementLanguageEntry? _selectedLanguage;
    private string _tag = string.Empty;
    private string _title = string.Empty;
    private bool _allowDontShowAgain;
    private string _body = string.Empty;
    private string _image = string.Empty;
    private string _imageLight = string.Empty;
    private string _imageDark = string.Empty;
    private string _imageAlt = string.Empty;
    private string _imageFit = "cover";
    private string _linkText = string.Empty;
    private string _linkUrl = string.Empty;
    private bool _hasExpiry;
    private DateTime? _expiresDate = DateTime.Today;
    private string _expiresTime = "23:59";
    private string _versionExact = string.Empty;
    private string _versionMajor = string.Empty;
    private string _versionAfter = string.Empty;
    private string _versionBefore = string.Empty;
    private bool _includeAfter;
    private bool _includeBefore;
    private string _frequencyMode = "maxShows";
    private string _frequencyCount = "1";

    public string Id
    {
        get => _id;
        set
        {
            if (Set(ref _id, value))
            {
                OnPropertyChanged(nameof(DisplayName));
            }
        }
    }

    public ObservableCollection<AnnouncementLanguageEntry> Languages
    {
        get => _languages;
        set
        {
            _languages = value ?? [];
            OnPropertyChanged();
            if (_selectedLanguage is null || !_languages.Contains(_selectedLanguage))
            {
                SelectedLanguage = _languages.FirstOrDefault();
            }
        }
    }

    [JsonIgnore]
    public AnnouncementLanguageEntry? SelectedLanguage
    {
        get => _selectedLanguage;
        set
        {
            if (Set(ref _selectedLanguage, value))
            {
                OnPropertyChanged(nameof(DisplayName));
            }
        }
    }

    public string Revision
    {
        get => _revision;
        set => Set(ref _revision, value);
    }

    public bool Enabled
    {
        get => _enabled;
        set => Set(ref _enabled, value);
    }

    public string Priority
    {
        get => _priority;
        set => Set(ref _priority, value);
    }

    public string Tag
    {
        get => _tag;
        set => Set(ref _tag, value);
    }

    public string Title
    {
        get => _title;
        set
        {
            if (Set(ref _title, value))
            {
                OnPropertyChanged(nameof(DisplayName));
            }
        }
    }

    public bool AllowDontShowAgain
    {
        get => _allowDontShowAgain;
        set => Set(ref _allowDontShowAgain, value);
    }

    public string Body
    {
        get => _body;
        set => Set(ref _body, value);
    }

    public string Image
    {
        get => _image;
        set => Set(ref _image, value);
    }

    public string ImageLight
    {
        get => _imageLight;
        set => Set(ref _imageLight, value);
    }

    public string ImageDark
    {
        get => _imageDark;
        set => Set(ref _imageDark, value);
    }

    public string ImageAlt
    {
        get => _imageAlt;
        set => Set(ref _imageAlt, value);
    }

    public string ImageFit
    {
        get => _imageFit;
        set => Set(ref _imageFit, value);
    }

    public string LinkText
    {
        get => _linkText;
        set => Set(ref _linkText, value);
    }

    public string LinkUrl
    {
        get => _linkUrl;
        set => Set(ref _linkUrl, value);
    }

    public bool HasExpiry
    {
        get => _hasExpiry;
        set => Set(ref _hasExpiry, value);
    }

    public DateTime? ExpiresDate
    {
        get => _expiresDate;
        set => Set(ref _expiresDate, value);
    }

    public string ExpiresTime
    {
        get => _expiresTime;
        set => Set(ref _expiresTime, value);
    }

    public string VersionExact
    {
        get => _versionExact;
        set => Set(ref _versionExact, value);
    }

    public string VersionMajor
    {
        get => _versionMajor;
        set => Set(ref _versionMajor, value);
    }

    public string VersionAfter
    {
        get => _versionAfter;
        set => Set(ref _versionAfter, value);
    }

    public string VersionBefore
    {
        get => _versionBefore;
        set => Set(ref _versionBefore, value);
    }

    public bool IncludeAfter
    {
        get => _includeAfter;
        set => Set(ref _includeAfter, value);
    }

    public bool IncludeBefore
    {
        get => _includeBefore;
        set => Set(ref _includeBefore, value);
    }

    public string FrequencyMode
    {
        get => _frequencyMode;
        set => Set(ref _frequencyMode, value);
    }

    public string FrequencyCount
    {
        get => _frequencyCount;
        set => Set(ref _frequencyCount, value);
    }

    [JsonIgnore]
    public string DisplayName
    {
        get
        {
            var id = string.IsNullOrWhiteSpace(Id) ? "(未命名公告)" : Id.Trim();
            var title = SelectedLanguage?.Title;
            if (string.IsNullOrWhiteSpace(title))
            {
                title = Languages.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l.Title))?.Title;
            }

            if (string.IsNullOrWhiteSpace(title))
            {
                title = Title;
            }

            title = string.IsNullOrWhiteSpace(title) ? "(无标题)" : title.Trim();
            return $"{id} — {title}";
        }
    }

    public AnnouncementEntry Clone()
    {
        var copy = new AnnouncementEntry
        {
            Id = Id,
            Revision = Revision,
            Enabled = Enabled,
            Priority = Priority,
            Tag = Tag,
            Title = Title,
            AllowDontShowAgain = AllowDontShowAgain,
            Body = Body,
            Image = Image,
            ImageLight = ImageLight,
            ImageDark = ImageDark,
            ImageAlt = ImageAlt,
            ImageFit = ImageFit,
            LinkText = LinkText,
            LinkUrl = LinkUrl,
            HasExpiry = HasExpiry,
            ExpiresDate = ExpiresDate,
            ExpiresTime = ExpiresTime,
            VersionExact = VersionExact,
            VersionMajor = VersionMajor,
            VersionAfter = VersionAfter,
            VersionBefore = VersionBefore,
            IncludeAfter = IncludeAfter,
            IncludeBefore = IncludeBefore,
            FrequencyMode = FrequencyMode,
            FrequencyCount = FrequencyCount,
        };
        foreach (var language in Languages)
        {
            copy.Languages.Add(language.Clone());
        }

        copy.SelectedLanguage = copy.Languages.FirstOrDefault();
        return copy;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class AnnouncementLanguageEntry : INotifyPropertyChanged
{
    private string _language = string.Empty;
    private string _tag = string.Empty;
    private string _title = string.Empty;
    private string _body = string.Empty;
    private string _image = string.Empty;
    private string _imageLight = string.Empty;
    private string _imageDark = string.Empty;
    private string _imageAlt = string.Empty;
    private string _linkText = string.Empty;

    public string Language
    {
        get => _language;
        set => Set(ref _language, value);
    }

    public string Tag
    {
        get => _tag;
        set => Set(ref _tag, value);
    }

    public string Title
    {
        get => _title;
        set => Set(ref _title, value);
    }

    public string Body
    {
        get => _body;
        set => Set(ref _body, value);
    }

    public string Image
    {
        get => _image;
        set => Set(ref _image, value);
    }

    public string ImageLight
    {
        get => _imageLight;
        set => Set(ref _imageLight, value);
    }

    public string ImageDark
    {
        get => _imageDark;
        set => Set(ref _imageDark, value);
    }

    public string ImageAlt
    {
        get => _imageAlt;
        set => Set(ref _imageAlt, value);
    }

    public string LinkText
    {
        get => _linkText;
        set => Set(ref _linkText, value);
    }

    public AnnouncementLanguageEntry Clone() => new()
    {
        Language = Language,
        Tag = Tag,
        Title = Title,
        Body = Body,
        Image = Image,
        ImageLight = ImageLight,
        ImageDark = ImageDark,
        ImageAlt = ImageAlt,
        LinkText = LinkText,
    };

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }
}

public sealed class PublisherSettings
{
    public string OutputPath { get; set; } = string.Empty;

    public int SelectedIndex { get; set; }

    public List<AnnouncementEntry> Items { get; set; } = [];
}
