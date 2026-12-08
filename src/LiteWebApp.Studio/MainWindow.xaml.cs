using System.Collections.ObjectModel;
using System.Diagnostics;
using LiteWebApp.Shared.Models;
using LiteWebApp.Shared.Services;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace LiteWebApp.Studio;

public sealed class AppListItem
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Url { get; init; }
    public required string OptimizationSummary { get; init; }
    public ImageSource? IconImage { get; init; }
}

public sealed partial class MainWindow : Window
{
    private readonly ObservableCollection<AppListItem> _items = [];
    private byte[]? _fetchedIconBytes;
    private bool _hasCustomIcon;
    private string? _lastFetchedUrl;

    public MainWindow()
    {
        InitializeComponent();

        if (MicaController.IsSupported())
        {
            SystemBackdrop = new MicaBackdrop();
        }

        AppWindow.Title = "LiteWebApp Studio — 輕量網頁應用程式製作器";
        AppWindow.Resize(new SizeInt32(1080, 740));
        AppsListView.ItemsSource = _items;
        RefreshAppList();
    }

    private void RefreshAppList()
    {
        _items.Clear();
        var data = AppRegistryStore.Load();

        foreach (var app in data.Apps)
        {
            var tags = new List<string>();
            if (app.AutoSuspendOnMinimize) tags.Add($"休眠({app.SuspendDelaySeconds}s)");
            if (app.LowMemoryTarget) tags.Add("背景節能");
            if (app.BlockAdsAndTrackers) tags.Add("去追蹤");
            if (app.BlockWebFonts) tags.Add("擋字型");
            tags.Add(app.IsolateProfile ? "獨立Profile" : "共用登入");
            if (app.DisableGpu) tags.Add("停用GPU");

            var resolvedIcon = AppPaths.ResolveIconPath(app.IconPath, app.Id);
            var previewPath = IconBuilder.GetPreviewPngPath(resolvedIcon);
            BitmapImage? img = null;
            if (!string.IsNullOrWhiteSpace(previewPath) && File.Exists(previewPath))
            {
                img = new BitmapImage
                {
                    CreateOptions = BitmapCreateOptions.IgnoreImageCache,
                    UriSource = new Uri(previewPath)
                };
            }

            _items.Add(new AppListItem
            {
                Id = app.Id,
                Name = app.Name,
                Url = app.Url,
                OptimizationSummary = tags.Count > 0 ? string.Join(" · ", tags) : "標準模式",
                IconImage = img
            });
        }

        AppCountText.Text = $"共 {_items.Count} 個應用程式";
        EmptyStatePanel.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        AppsListView.Visibility = _items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void UrlTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            await FetchSiteMetadataAsync();
        }
    }

    private async void FetchButton_Click(object sender, RoutedEventArgs e)
    {
        await FetchSiteMetadataAsync();
    }

    private async Task FetchSiteMetadataAsync()
    {
        var raw = UrlTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            ShowStatus(InfoBarSeverity.Warning, "請先輸入網址", "例如：https://youtube.com 或 github.com");
            return;
        }

        SetBusy(true, "正在擷取網站標題與圖示...");
        try
        {
            var meta = await SiteMetadataFetcher.FetchAsync(raw);
            UrlTextBox.Text = meta.NormalizedUrl;
            _lastFetchedUrl = meta.NormalizedUrl;
            if (!_hasCustomIcon)
            {
                _fetchedIconBytes = meta.IconBytes;
            }

            if (string.IsNullOrWhiteSpace(NameTextBox.Text))
            {
                NameTextBox.Text = meta.Title;
            }

            // Render temporary preview icon
            if (!_hasCustomIcon)
            {
                var tempPreviewIco = IconBuilder.SaveIconFromBytesOrFallback(
                    meta.IconBytes,
                    "_preview",
                    string.IsNullOrWhiteSpace(NameTextBox.Text) ? meta.Title : NameTextBox.Text);
                UpdateCreateIconPreview(IconBuilder.GetPreviewPngPath(tempPreviewIco));
            }

            ShowStatus(InfoBarSeverity.Informational, "擷取完成", $"已取得「{meta.Title}」的網站資訊，可直接點擊建立。");
        }
        catch (Exception ex)
        {
            ShowStatus(InfoBarSeverity.Error, "網址擷取失敗", ex.Message);
        }
        finally
        {
            SetBusy(false, "建立開始選單應用程式");
        }
    }

    private void PresetComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AutoSuspendToggle is null || PresetComboBox.SelectedItem is not ComboBoxItem item)
        {
            return;
        }

        var tag = item.Tag as string;
        var temp = new WebAppConfig();
        if (Enum.TryParse<OptimizationPreset>(tag, out var preset))
        {
            temp.ApplyPreset(preset);
            AutoSuspendToggle.IsOn = temp.AutoSuspendOnMinimize;
            SuspendDelayBox.Value = temp.SuspendDelaySeconds;
            LowMemoryToggle.IsOn = temp.LowMemoryTarget;
            BlockTrackersToggle.IsOn = temp.BlockAdsAndTrackers;
            BlockFontsToggle.IsOn = temp.BlockWebFonts;
        }
    }

    private async void CreateAppButton_Click(object sender, RoutedEventArgs e)
    {
        var rawUrl = UrlTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            ShowStatus(InfoBarSeverity.Warning, "請輸入網址", "網址不能為空。");
            return;
        }

        SetBusy(true, "正在建立開始選單應用程式...");
        try
        {
            var normalizedUrl = SiteMetadataFetcher.NormalizeUrl(rawUrl);
            string appName = NameTextBox.Text.Trim();
            byte[]? iconBytes = _fetchedIconBytes;

            // Auto-fetch metadata if user clicked Create directly without Fetch
            if (string.IsNullOrWhiteSpace(appName) ||
                (!_hasCustomIcon && !normalizedUrl.Equals(_lastFetchedUrl, StringComparison.OrdinalIgnoreCase)))
            {
                var meta = await SiteMetadataFetcher.FetchAsync(normalizedUrl);
                normalizedUrl = meta.NormalizedUrl;
                if (string.IsNullOrWhiteSpace(appName))
                {
                    appName = meta.Title;
                }
                if (!_hasCustomIcon)
                {
                    iconBytes = meta.IconBytes;
                }
            }

            var runnerExe = AppPaths.ResolveRunnerExecutable();
            if (!File.Exists(runnerExe))
            {
                ShowStatus(InfoBarSeverity.Error, "找不到 Runner 執行核心", $"預期位置：{runnerExe}");
                return;
            }

            var config = new WebAppConfig
            {
                Name = appName,
                Url = normalizedUrl,
                WindowWidth = double.IsNaN(WidthNumberBox.Value) ? 1200 : (int)WidthNumberBox.Value,
                WindowHeight = double.IsNaN(HeightNumberBox.Value) ? 800 : (int)HeightNumberBox.Value,
                AutoSuspendOnMinimize = AutoSuspendToggle.IsOn,
                SuspendDelaySeconds = double.IsNaN(SuspendDelayBox.Value) ? 5 : (int)SuspendDelayBox.Value,
                LowMemoryTarget = LowMemoryToggle.IsOn,
                BlockAdsAndTrackers = BlockTrackersToggle.IsOn,
                BlockWebFonts = BlockFontsToggle.IsOn,
                IsolateProfile = IsolateProfileToggle.IsOn,
                DisableGpu = DisableGpuToggle.IsOn,
                DisableSwipeNavigation = DisableSwipeNavToggle.IsOn,
                MenuOptions = new ContextMenuOptions
                {
                    ShowNavigation = MenuNavCheck.IsChecked == true,
                    ShowCopyPaste = MenuCopyPasteCheck.IsChecked == true,
                    ShowLinkActions = MenuLinkCheck.IsChecked == true,
                    ShowCopyPageUrl = MenuCopyUrlCheck.IsChecked == true,
                    ShowFullscreen = MenuFullscreenCheck.IsChecked == true,
                    ShowMobileMode = MenuMobileCheck.IsChecked == true,
                    ShowZoom = MenuZoomCheck.IsChecked == true,
                    EnableEdgeSwipeMenu = MenuEdgeSwipeCheck.IsChecked == true,
                    EdgeHoverDelayMs = double.IsNaN(EdgeHoverDelayBox.Value)
                        ? 500
                        : Math.Clamp((int)Math.Round(EdgeHoverDelayBox.Value * 1000.0), 100, 3000)
                }
            };

            var savedIconPath = IconBuilder.SaveIconFromBytesOrFallback(iconBytes, config.Id, config.Name);
            config.IconPath = Path.GetFileName(savedIconPath);
            config.ShortcutPath = StartMenuShortcutService.CreateOrUpdateStartMenuShortcut(config, runnerExe);
            AppRegistryStore.UpsertApp(config);

            RefreshAppList();
            ResetForm();
            ShowStatus(
                InfoBarSeverity.Success,
                $"已建立「{config.Name}」",
                "現在已加入 Windows 開始選單，你可以直接從開始選單搜尋啟動，或點擊右側「啟動」按鈕。");
        }
        catch (Exception ex)
        {
            ShowStatus(InfoBarSeverity.Error, "建立失敗", ex.Message);
        }
        finally
        {
            SetBusy(false, "建立開始選單應用程式");
        }
    }

    private void ResetForm()
    {
        UrlTextBox.Text = string.Empty;
        NameTextBox.Text = string.Empty;
        _fetchedIconBytes = null;
        _hasCustomIcon = false;
        _lastFetchedUrl = null;
        IconPreviewImage.Source = null;
        IconPreviewImage.Visibility = Visibility.Collapsed;
        FallbackGlyph.Visibility = Visibility.Visible;
    }

    private void UpdateCreateIconPreview(string previewPngPath)
    {
        IconPreviewImage.Source = new BitmapImage
        {
            CreateOptions = BitmapCreateOptions.IgnoreImageCache,
            UriSource = new Uri(previewPngPath)
        };
        IconPreviewImage.Visibility = Visibility.Visible;
        FallbackGlyph.Visibility = Visibility.Collapsed;
    }

    private async Task<byte[]?> PickIconImageBytesAsync()
    {
        var picker = new FileOpenPicker
        {
            ViewMode = PickerViewMode.Thumbnail,
            SuggestedStartLocation = PickerLocationId.PicturesLibrary
        };
        picker.FileTypeFilter.Add(".png");
        picker.FileTypeFilter.Add(".ico");
        picker.FileTypeFilter.Add(".jpg");
        picker.FileTypeFilter.Add(".jpeg");
        picker.FileTypeFilter.Add(".bmp");
        picker.FileTypeFilter.Add(".gif");

        var hwnd = WindowNative.GetWindowHandle(this);
        InitializeWithWindow.Initialize(picker, hwnd);

        var file = await picker.PickSingleFileAsync();
        if (file is null)
        {
            return null;
        }

        return await File.ReadAllBytesAsync(file.Path);
    }

    private async void PickCreateIconButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var bytes = await PickIconImageBytesAsync();
            if (bytes is null) return;

            CleanupTempPreviewIcons();
            var previewName = $"_preview_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
            if (!IconBuilder.TrySaveCustomIcon(bytes, previewName, out var tempIco))
            {
                ShowStatus(InfoBarSeverity.Warning, "不支援的圖片格式", "請選擇有效的 PNG、ICO、JPG、BMP 或 GIF 圖檔。");
                return;
            }

            _fetchedIconBytes = bytes;
            _hasCustomIcon = true;
            UpdateCreateIconPreview(IconBuilder.GetPreviewPngPath(tempIco));
            ShowStatus(InfoBarSeverity.Informational, "已選取自訂圖示", "建立應用程式時將套用此圖示。");
        }
        catch (Exception ex)
        {
            ShowStatus(InfoBarSeverity.Error, "讀取圖示失敗", ex.Message);
        }
    }

    private async void EditMenuOptionsButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string appId }) return;
        var app = AppRegistryStore.FindById(appId);
        if (app is null) return;

        var opt = app.MenuOptions ?? new ContextMenuOptions();

        var navCheck = new CheckBox { Content = "上一頁／下一頁／重新整理", IsChecked = opt.ShowNavigation };
        var copyPasteCheck = new CheckBox { Content = "複製選取文字／剪下／貼上", IsChecked = opt.ShowCopyPaste };
        var linkCheck = new CheckBox { Content = "連結操作（複製連結／預設瀏覽器開啟）", IsChecked = opt.ShowLinkActions };
        var copyUrlCheck = new CheckBox { Content = "複製當前頁面網址", IsChecked = opt.ShowCopyPageUrl };
        var fullscreenCheck = new CheckBox { Content = "全螢幕 (F11)", IsChecked = opt.ShowFullscreen };
        var mobileCheck = new CheckBox { Content = "手機版網頁", IsChecked = opt.ShowMobileMode };
        var zoomCheck = new CheckBox { Content = "縮放網頁大小", IsChecked = opt.ShowZoom };
        var edgeCheck = new CheckBox
        {
            Content = "最大化／全螢幕時啟用左側邊緣滑出半透明選單（含本次瀏覽紀錄）",
            IsChecked = opt.EnableEdgeSwipeMenu
        };
        var hoverDelayBox = new NumberBox
        {
            Header = "滑鼠靠左邊緣暫留延遲（秒）",
            Value = Math.Round(Math.Clamp(opt.EdgeHoverDelayMs, 100, 3000) / 1000.0, 2),
            Minimum = 0.1,
            Maximum = 3.0,
            SmallChange = 0.1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
        };
        var swipeNavToggle = new ToggleSwitch
        {
            Header = "停用左滑／右滑觸發上一頁／下一頁手勢",
            OnContent = "已停用滑動翻頁",
            OffContent = "允許滑動翻頁",
            IsOn = app.DisableSwipeNavigation
        };

        var panel = new StackPanel { Spacing = 6, MinWidth = 360 };
        panel.Children.Add(new TextBlock
        {
            Text = $"選擇「{app.Name}」要啟用的半透明右鍵選單、側邊滑出面板與手勢設定（下次開啟視窗生效）：",
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
        });
        panel.Children.Add(navCheck);
        panel.Children.Add(copyPasteCheck);
        panel.Children.Add(linkCheck);
        panel.Children.Add(copyUrlCheck);
        panel.Children.Add(fullscreenCheck);
        panel.Children.Add(mobileCheck);
        panel.Children.Add(zoomCheck);
        panel.Children.Add(new Border
        {
            Height = 1,
            Margin = new Thickness(0, 4, 0, 4),
            Background = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"]
        });
        panel.Children.Add(edgeCheck);
        panel.Children.Add(hoverDelayBox);
        panel.Children.Add(swipeNavToggle);

        var scroll = new ScrollViewer
        {
            Content = panel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };

        var dialog = new ContentDialog
        {
            Title = "自訂右鍵、側邊選單與手勢",
            Content = scroll,
            PrimaryButtonText = "儲存",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            app.DisableSwipeNavigation = swipeNavToggle.IsOn;
            app.MenuOptions = new ContextMenuOptions
            {
                ShowNavigation = navCheck.IsChecked == true,
                ShowCopyPaste = copyPasteCheck.IsChecked == true,
                ShowLinkActions = linkCheck.IsChecked == true,
                ShowCopyPageUrl = copyUrlCheck.IsChecked == true,
                ShowFullscreen = fullscreenCheck.IsChecked == true,
                ShowMobileMode = mobileCheck.IsChecked == true,
                ShowZoom = zoomCheck.IsChecked == true,
                EnableEdgeSwipeMenu = edgeCheck.IsChecked == true,
                EdgeHoverDelayMs = double.IsNaN(hoverDelayBox.Value)
                    ? 500
                    : Math.Clamp((int)Math.Round(hoverDelayBox.Value * 1000.0), 100, 3000)
            };
            AppRegistryStore.UpsertApp(app);
            ShowStatus(InfoBarSeverity.Success, $"已更新「{app.Name}」選單與手勢設定", "重新開啟該網頁應用程式後即會套用。");
        }
    }

    private async void ChangeAppIconButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string appId }) return;
        var app = AppRegistryStore.FindById(appId);
        if (app is null) return;

        try
        {
            var bytes = await PickIconImageBytesAsync();
            if (bytes is null) return;

            // Use a versioned filename so Windows Start Menu & Taskbar icon caches refresh immediately
            var newBaseName = $"{app.Id}_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";
            if (!IconBuilder.TrySaveCustomIcon(bytes, newBaseName, out var newIcoPath))
            {
                ShowStatus(InfoBarSeverity.Warning, "不支援的圖片格式", "請選擇有效的 PNG、ICO、JPG、BMP 或 GIF 圖檔。");
                return;
            }

            var oldIcoPath = AppPaths.ResolveIconPath(app.IconPath, app.Id);
            app.IconPath = Path.GetFileName(newIcoPath);

            var runnerExe = AppPaths.ResolveRunnerExecutable();
            if (File.Exists(runnerExe))
            {
                app.ShortcutPath = StartMenuShortcutService.CreateOrUpdateStartMenuShortcut(app, runnerExe);
            }

            AppRegistryStore.UpsertApp(app);

            // Clean up previous icon files after shortcut points to the new versioned .ico
            if (!string.IsNullOrWhiteSpace(oldIcoPath) &&
                !oldIcoPath.Equals(newIcoPath, StringComparison.OrdinalIgnoreCase))
            {
                TryDeleteFile(oldIcoPath);
                TryDeleteFile(IconBuilder.GetPreviewPngPath(oldIcoPath));
            }

            RefreshAppList();
            ShowStatus(
                InfoBarSeverity.Success,
                $"已更新「{app.Name}」圖示",
                "已同步更新開始選單捷徑；若該應用程式正在執行，重新開啟後視窗與工作列圖示即會生效。");
        }
        catch (Exception ex)
        {
            ShowStatus(InfoBarSeverity.Error, "更改圖示失敗", ex.Message);
        }
    }

    private void LaunchAppButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string appId }) return;
        var runnerExe = AppPaths.ResolveRunnerExecutable();
        if (!File.Exists(runnerExe))
        {
            ShowStatus(InfoBarSeverity.Error, "找不到 Runner 執行核心", $"預期位置：{runnerExe}");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = runnerExe,
                Arguments = $"--app \"{appId}\"",
                WorkingDirectory = Path.GetDirectoryName(runnerExe) ?? AppContext.BaseDirectory,
                UseShellExecute = false
            });
        }
        catch (Exception ex)
        {
            ShowStatus(InfoBarSeverity.Error, "啟動失敗", ex.Message);
        }
    }

    private void RebuildShortcutButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string appId }) return;
        var app = AppRegistryStore.FindById(appId);
        if (app is null) return;

        var runnerExe = AppPaths.ResolveRunnerExecutable();
        if (!File.Exists(runnerExe))
        {
            ShowStatus(InfoBarSeverity.Error, "找不到 Runner 執行核心", $"預期位置：{runnerExe}");
            return;
        }

        try
        {
            app.ShortcutPath = StartMenuShortcutService.CreateOrUpdateStartMenuShortcut(app, runnerExe);
            AppRegistryStore.UpsertApp(app);
            ShowStatus(InfoBarSeverity.Success, "已重建開始選單捷徑", $"已更新「{app.Name}」的開始選單捷徑。");
        }
        catch (Exception ex)
        {
            ShowStatus(InfoBarSeverity.Error, "重建失敗", ex.Message);
        }
    }

    private void DeleteAppButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string appId }) return;
        var app = AppRegistryStore.FindById(appId);
        if (app is null) return;

        var resolvedIcon = AppPaths.ResolveIconPath(app.IconPath, app.Id);
        StartMenuShortcutService.RemoveShortcut(app.ShortcutPath);
        TryDeleteFile(resolvedIcon);
        TryDeleteFile(IconBuilder.GetPreviewPngPath(resolvedIcon));
        AppRegistryStore.DeleteApp(appId);

        RefreshAppList();
        ShowStatus(InfoBarSeverity.Informational, "已移除應用程式", $"已刪除「{app.Name}」及其開始選單捷徑。");
    }

    private void OpenStartMenuFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", AppPaths.StartMenuProgramsDir)
            {
                UseShellExecute = true
            });
        }
        catch
        {
            // Ignore shell errors
        }
    }

    private async void EngineSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var data = AppRegistryStore.Load();
        var s = data.GlobalSettings;

        var jsHeapBox = new NumberBox
        {
            Header = "V8 JS 記憶體上限 (MB，8GB 建議 512)",
            Value = s.MaxJsHeapMb,
            Minimum = 128,
            Maximum = 2048,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
        };

        var rendererBox = new NumberBox
        {
            Header = "最大渲染程序數（低功耗雙核建議 4）",
            Value = s.RendererProcessLimit,
            Minimum = 1,
            Maximum = 16,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
        };

        var cacheBox = new NumberBox
        {
            Header = "磁碟快取上限 (MB，128GB SSD 建議 256)",
            Value = s.DiskCacheSizeMb,
            Minimum = 32,
            Maximum = 1024,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
        };

        var gpuToggle = new ToggleSwitch
        {
            Header = "全域停用硬體加速（適合老舊低階內顯）",
            OnContent = "停用 GPU",
            OffContent = "正常",
            IsOn = s.DisableGpu
        };

        var panel = new StackPanel { Spacing = 12, MinWidth = 340 };
        panel.Children.Add(new TextBlock
        {
            Text = "這些參數套用於所有網頁 App 共用的單一 WebView2 瀏覽器核心（需關閉現有網頁 App 後重新開啟生效）。",
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
        });
        panel.Children.Add(jsHeapBox);
        panel.Children.Add(rendererBox);
        panel.Children.Add(cacheBox);
        panel.Children.Add(gpuToggle);

        var dialog = new ContentDialog
        {
            Title = "共用核心資源上限設定",
            Content = panel,
            PrimaryButtonText = "儲存",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            s.MaxJsHeapMb = double.IsNaN(jsHeapBox.Value) ? 512 : (int)jsHeapBox.Value;
            s.RendererProcessLimit = double.IsNaN(rendererBox.Value) ? 4 : (int)rendererBox.Value;
            s.DiskCacheSizeMb = double.IsNaN(cacheBox.Value) ? 256 : (int)cacheBox.Value;
            s.DisableGpu = gpuToggle.IsOn;
            AppRegistryStore.Save(data);

            ShowStatus(InfoBarSeverity.Success, "已儲存核心設定", "下次啟動共用核心時將套用新的資源上限。");
        }
    }

    private void SetBusy(bool busy, string buttonLabel)
    {
        CreateAppButton.IsEnabled = !busy;
        FetchButton.IsEnabled = !busy;
        BusyRing.IsActive = busy;
        BusyRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CreateIcon.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        CreateButtonText.Text = buttonLabel;
    }

    private void ShowStatus(InfoBarSeverity severity, string title, string message)
    {
        StatusInfoBar.Severity = severity;
        StatusInfoBar.Title = title;
        StatusInfoBar.Message = message;
        StatusInfoBar.IsOpen = true;
    }

    private static void CleanupTempPreviewIcons()
    {
        try
        {
            if (!Directory.Exists(AppPaths.IconsDir)) return;
            foreach (var f in Directory.GetFiles(AppPaths.IconsDir, "_preview*"))
            {
                TryDeleteFile(f);
            }
        }
        catch
        {
            // Ignore cleanup errors
        }
    }

    private static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Ignore locked files
        }
    }
}
