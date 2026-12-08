using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using LiteWebApp.Runner.Native;
using LiteWebApp.Shared.Filtering;
using LiteWebApp.Shared.Models;
using LiteWebApp.Shared.Services;
using Microsoft.Web.WebView2.Core;

namespace LiteWebApp.Runner.Host;

/// <summary>
/// Minimalist Win32 HWND hosting a single WebView2 controller with:
/// - Independent AppUserModelID & taskbar icon
/// - Aggressive minimize auto-suspend + working set trim
/// - Zero-extension native ad/tracker/font blocking
/// - Multi-profile isolation inside the shared CoreWebView2Environment
/// </summary>
internal sealed class WebAppWindow : IDisposable
{
    private const string MobileUserAgent =
        "Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Mobile Safari/537.36";

    private sealed class SessionHistoryEntry
    {
        public required string Url { get; set; }
        public required string Title { get; set; }
        public required string Time { get; set; }
    }

    private const int MaxSessionHistory = 50;

    private readonly WebAppConfig _config;
    private readonly CoreWebView2Environment _environment;
    private readonly string _runnerExePath;
    private readonly Action<WebAppWindow> _onClosed;
    private readonly Win32.WndProcDelegate _wndProc;
    private readonly string _ipcToken = Guid.NewGuid().ToString("N");
    private readonly List<SessionHistoryEntry> _sessionHistory = [];

    private IntPtr _hwnd;
    private IntPtr _bigIcon;
    private IntPtr _smallIcon;
    private CoreWebView2Controller? _controller;
    private CoreWebView2? _webView;
    private string _defaultUserAgent = string.Empty;

    private CancellationTokenSource? _suspendCts;
    private bool _isSuspended;
    private bool _isWindowFullscreen;
    private bool _isManualFullscreen;
    private bool _isHtmlFullscreen;
    private bool _isMobileMode;
    private bool _overlayReady;
    private IntPtr _savedStyle;
    private Win32.WINDOWPLACEMENT _savedPlacement;
    private bool _disposed;

    private ContextMenuOptions MenuOptions => _config.MenuOptions ??= new ContextMenuOptions();

    public string AppId => _config.Id;
    public IntPtr Handle => _hwnd;

    public WebAppWindow(
        WebAppConfig config,
        CoreWebView2Environment environment,
        string runnerExePath,
        string windowClassName,
        Action<WebAppWindow> onClosed)
    {
        _config = config;
        _environment = environment;
        _runnerExePath = runnerExePath;
        _onClosed = onClosed;
        _wndProc = WndProc;

        CreateNativeWindow(windowClassName);
    }

    private void CreateNativeWindow(string className)
    {
        var hInstance = Win32.GetModuleHandleW(null);
        int width = Math.Clamp(_config.WindowWidth, 400, 3840);
        int height = Math.Clamp(_config.WindowHeight, 300, 2160);

        _hwnd = Win32.CreateWindowExW(
            0,
            className,
            string.IsNullOrWhiteSpace(_config.Name) ? "LiteWebApp" : _config.Name,
            Win32.WS_OVERLAPPEDWINDOW | Win32.WS_CLIPCHILDREN,
            Win32.CW_USEDEFAULT,
            Win32.CW_USEDEFAULT,
            width,
            height,
            IntPtr.Zero,
            IntPtr.Zero,
            hInstance,
            IntPtr.Zero);

        if (_hwnd == IntPtr.Zero)
        {
            throw new InvalidOperationException("Failed to create Win32 application window.");
        }

        // Attach window instance pointer via SharedWebViewHost registry
        SharedWebViewHost.RegisterHwnd(_hwnd, _wndProc);

        // Distinct taskbar identity & relaunch metadata
        var resolvedIcon = AppPaths.ResolveIconPath(_config.IconPath, _config.Id);
        Win32.SetWindowAppUserModelProperties(
            _hwnd,
            _config.AppUserModelId,
            $"\"{_runnerExePath}\" --app \"{_config.Id}\"",
            _config.Name,
            resolvedIcon);

        Win32.ApplySystemThemeToTitleBar(_hwnd);
        ApplyWindowIcon(resolvedIcon);

        Win32.ShowWindow(_hwnd, Win32.SW_SHOWNORMAL);
        Win32.UpdateWindow(_hwnd);
    }

    private void ApplyWindowIcon(string? iconPath)
    {
        if (string.IsNullOrWhiteSpace(iconPath) || !File.Exists(iconPath))
        {
            return;
        }

        _bigIcon = Win32.LoadImageW(IntPtr.Zero, iconPath, Win32.IMAGE_ICON, 48, 48, Win32.LR_LOADFROMFILE);
        _smallIcon = Win32.LoadImageW(IntPtr.Zero, iconPath, Win32.IMAGE_ICON, 16, 16, Win32.LR_LOADFROMFILE);

        if (_bigIcon != IntPtr.Zero)
        {
            Win32.SendMessageW(_hwnd, Win32.WM_SETICON, new IntPtr(Win32.ICON_BIG), _bigIcon);
        }
        if (_smallIcon != IntPtr.Zero)
        {
            Win32.SendMessageW(_hwnd, Win32.WM_SETICON, new IntPtr(Win32.ICON_SMALL), _smallIcon);
        }
    }

    public async Task InitializeWebViewAsync()
    {
        var controllerOptions = _environment.CreateCoreWebView2ControllerOptions();
        controllerOptions.ProfileName = _config.ProfileName;

        _controller = await _environment.CreateCoreWebView2ControllerAsync(_hwnd, controllerOptions);
        if (_disposed)
        {
            _controller.Close();
            return;
        }

        _webView = _controller.CoreWebView2;

        // Strip heavy/unneeded browser UI modules
        var settings = _webView.Settings;
        _defaultUserAgent = settings.UserAgent;
        settings.AreDevToolsEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsSwipeNavigationEnabled = !_config.DisableSwipeNavigation;
        settings.AreBrowserAcceleratorKeysEnabled = true;
        settings.AreDefaultContextMenusEnabled = true;
        settings.IsBuiltInErrorPageEnabled = true;
        settings.IsWebMessageEnabled = true;

        // Keep foreground window at Normal memory target for buttery smooth scrolling
        // on low-power CPUs (avoids GC/image re-decode stutters); switch to Low when backgrounded.
        _webView.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;

        // Zero-extension native ad/tracker/font blocker
        if (_config.BlockAdsAndTrackers || _config.BlockWebFonts)
        {
            _webView.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            _webView.WebResourceRequested += OnWebResourceRequested;
        }

        // Inject translucent frosted-glass right-click menu + left-edge slide-out drawer
        var displayName = string.IsNullOrWhiteSpace(_config.Name) ? "LiteWebApp" : _config.Name;
        await _webView.AddScriptToExecuteOnDocumentCreatedAsync(OverlayScript.Build(_ipcToken, displayName));

        _webView.NavigationStarting += OnNavigationStarting;
        _webView.NavigationCompleted += OnNavigationCompleted;
        _webView.SourceChanged += OnSourceChanged;
        _webView.DocumentTitleChanged += OnDocumentTitleChanged;
        _webView.WebMessageReceived += OnWebMessageReceived;
        _webView.NewWindowRequested += OnNewWindowRequested;
        _webView.ContextMenuRequested += OnContextMenuRequested;
        _webView.ContainsFullScreenElementChanged += OnContainsFullScreenElementChanged;
        _controller.AcceleratorKeyPressed += OnAcceleratorKeyPressed;
        _controller.ZoomFactorChanged += OnZoomFactorChanged;

        ResizeController();
        _controller.ZoomFactor = Math.Clamp(_config.ZoomFactor, 0.5, 3.0);
        _controller.IsVisible = true;
        _webView.Navigate(_config.Url);
    }

    public void FocusWindow()
    {
        if (_hwnd == IntPtr.Zero) return;
        if (Win32.IsIconic(_hwnd))
        {
            Win32.ShowWindow(_hwnd, Win32.SW_RESTORE);
        }
        Win32.SetForegroundWindow(_hwnd);
        ResumeIfSuspended();
    }

    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri) &&
            TrackerBlockList.ShouldBlock(uri, _config.BlockAdsAndTrackers, _config.BlockWebFonts))
        {
            e.Response = _environment.CreateWebResourceResponse(Stream.Null, 204, "No Content", string.Empty);
        }
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var targetUri))
        {
            return;
        }

        // Allow explicit sized popups (e.g., OAuth login windows) to open normally
        if (e.WindowFeatures.HasSize)
        {
            return;
        }

        if (Uri.TryCreate(_config.Url, UriKind.Absolute, out var appUri) &&
            IsSameRootDomain(appUri.Host, targetUri.Host))
        {
            e.Handled = true;
            _webView?.Navigate(targetUri.AbsoluteUri);
            return;
        }

        // External target="_blank" link -> open in system default browser
        if (targetUri.Scheme is "http" or "https")
        {
            e.Handled = true;
            try
            {
                Process.Start(new ProcessStartInfo(targetUri.AbsoluteUri) { UseShellExecute = true });
            }
            catch
            {
                // Ignore shell launch errors
            }
        }
    }

    private static bool IsSameRootDomain(string hostA, string hostB)
    {
        if (hostA.Equals(hostB, StringComparison.OrdinalIgnoreCase)) return true;
        var aParts = hostA.Split('.');
        var bParts = hostB.Split('.');
        if (aParts.Length < 2 || bParts.Length < 2) return false;
        return aParts[^1].Equals(bParts[^1], StringComparison.OrdinalIgnoreCase) &&
               aParts[^2].Equals(bParts[^2], StringComparison.OrdinalIgnoreCase);
    }

    private void OnAcceleratorKeyPressed(object? sender, CoreWebView2AcceleratorKeyPressedEventArgs e)
    {
        if (e.KeyEventKind is not (CoreWebView2KeyEventKind.KeyDown or CoreWebView2KeyEventKind.SystemKeyDown))
        {
            return;
        }

        bool ctrl = (Win32.GetKeyState(Win32.VK_CONTROL) & 0x8000) != 0;
        bool alt = (Win32.GetKeyState(Win32.VK_MENU) & 0x8000) != 0;
        int vk = (int)e.VirtualKey;

        if (vk == Win32.VK_F5 || (ctrl && vk == Win32.VK_R))
        {
            e.Handled = true;
            _webView?.Reload();
        }
        else if (alt && vk == Win32.VK_LEFT)
        {
            e.Handled = true;
            if (_webView?.CanGoBack == true) _webView.GoBack();
        }
        else if (alt && vk == Win32.VK_RIGHT)
        {
            e.Handled = true;
            if (_webView?.CanGoForward == true) _webView.GoForward();
        }
        else if (vk == Win32.VK_F11)
        {
            e.Handled = true;
            ToggleManualFullscreen();
        }
    }

    private void OnContainsFullScreenElementChanged(object? sender, object e)
    {
        if (_webView is null || _disposed) return;
        _isHtmlFullscreen = _webView.ContainsFullScreenElement;
        ApplyFullscreenState(_isManualFullscreen || _isHtmlFullscreen);
    }

    private void ToggleManualFullscreen()
    {
        if (_isWindowFullscreen)
        {
            _isManualFullscreen = false;
            if (_isHtmlFullscreen && _webView is not null)
            {
                _isHtmlFullscreen = false;
                _ = _webView.ExecuteScriptAsync("if (document.fullscreenElement) { document.exitFullscreen().catch(() => {}); }");
            }
            ApplyFullscreenState(false);
        }
        else
        {
            _isManualFullscreen = true;
            ApplyFullscreenState(true);
        }
    }

    private void ApplyFullscreenState(bool shouldBeFullscreen)
    {
        if (_hwnd == IntPtr.Zero || _isWindowFullscreen == shouldBeFullscreen)
        {
            return;
        }

        if (shouldBeFullscreen)
        {
            _savedStyle = Win32.GetWindowLongPtr(_hwnd, Win32.GWL_STYLE);
            _savedPlacement = new Win32.WINDOWPLACEMENT
            {
                length = (uint)Marshal.SizeOf<Win32.WINDOWPLACEMENT>()
            };
            Win32.GetWindowPlacement(_hwnd, ref _savedPlacement);

            var monitor = Win32.MonitorFromWindow(_hwnd, Win32.MONITOR_DEFAULTTONEAREST);
            var mi = new Win32.MONITORINFO { cbSize = (uint)Marshal.SizeOf<Win32.MONITORINFO>() };
            if (Win32.GetMonitorInfoW(monitor, ref mi))
            {
                var newStyle = (uint)_savedStyle.ToInt64() & ~Win32.WS_OVERLAPPEDWINDOW;
                Win32.SetWindowLongPtr(_hwnd, Win32.GWL_STYLE, new IntPtr(newStyle | Win32.WS_POPUP));
                Win32.SetWindowPos(
                    _hwnd,
                    Win32.HWND_TOP,
                    mi.rcMonitor.Left,
                    mi.rcMonitor.Top,
                    mi.rcMonitor.Width,
                    mi.rcMonitor.Height,
                    Win32.SWP_NOOWNERZORDER | Win32.SWP_FRAMECHANGED);
                _isWindowFullscreen = true;
                ResizeController();
                SyncOverlayState();
            }
        }
        else
        {
            Win32.SetWindowLongPtr(_hwnd, Win32.GWL_STYLE, _savedStyle);
            Win32.SetWindowPlacement(_hwnd, ref _savedPlacement);
            Win32.SetWindowPos(
                _hwnd,
                IntPtr.Zero,
                0,
                0,
                0,
                0,
                Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOOWNERZORDER | Win32.SWP_FRAMECHANGED);
            _isWindowFullscreen = false;
            ResizeController();
            SyncOverlayState();
        }
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (e.IsRedirected) return;

        // Keep overlay ready on same-document hash changes
        if (_webView is not null &&
            Uri.TryCreate(_webView.Source, UriKind.Absolute, out var cur) &&
            Uri.TryCreate(e.Uri, UriKind.Absolute, out var next) &&
            Uri.Compare(cur, next, UriComponents.SchemeAndServer | UriComponents.PathAndQuery, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0)
        {
            return;
        }

        _overlayReady = false;
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (_webView is null || _disposed) return;

        if (_overlayReady)
        {
            SyncOverlayState();
        }
        else
        {
            try
            {
                _webView.PostWebMessageAsJson("{\"type\":\"ping\"}");
            }
            catch
            {
                // Built-in error/PDF page with no overlay script
            }
        }
    }

    private void OnSourceChanged(object? sender, CoreWebView2SourceChangedEventArgs e)
    {
        if (_webView is null || _disposed) return;
        RecordHistoryUrl(_webView.Source, _webView.DocumentTitle);
        SyncOverlayState();
    }

    private void OnDocumentTitleChanged(object? sender, object e)
    {
        if (_webView is null || _disposed) return;
        var currentUrl = _webView.Source;
        var title = _webView.DocumentTitle;
        if (string.IsNullOrWhiteSpace(title)) return;

        if (_sessionHistory.Count > 0 &&
            _sessionHistory[^1].Url.Equals(currentUrl, StringComparison.OrdinalIgnoreCase))
        {
            _sessionHistory[^1].Title = title;
        }
        else
        {
            RecordHistoryUrl(currentUrl, title);
        }

        SyncOverlayState();
    }

    private void OnZoomFactorChanged(object? sender, object e)
    {
        SyncOverlayState();
    }

    private void RecordHistoryUrl(string? url, string? title)
    {
        if (string.IsNullOrWhiteSpace(url) ||
            !(url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
              url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        var cleanTitle = string.IsNullOrWhiteSpace(title) ? url : title.Trim();
        var now = DateTime.Now.ToString("HH:mm");

        if (_sessionHistory.Count > 0 &&
            _sessionHistory[^1].Url.Equals(url, StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(title))
            {
                _sessionHistory[^1].Title = cleanTitle;
            }
            return;
        }

        _sessionHistory.Add(new SessionHistoryEntry
        {
            Url = url,
            Title = cleanTitle,
            Time = now
        });

        while (_sessionHistory.Count > MaxSessionHistory)
        {
            _sessionHistory.RemoveAt(0);
        }
    }

    private object BuildOverlayStateObject()
    {
        var opt = MenuOptions;
        bool isEdgeAllowed = _isWindowFullscreen || (_hwnd != IntPtr.Zero && Win32.IsZoomed(_hwnd));
        int zoomPercent = (int)Math.Round((_controller?.ZoomFactor ?? 1.0) * 100);

        return new
        {
            isFullscreen = _isWindowFullscreen,
            isMobileMode = _isMobileMode,
            isEdgeMenuAllowed = isEdgeAllowed,
            disableSwipeNavigation = _config.DisableSwipeNavigation,
            zoomPercent,
            canGoBack = _webView?.CanGoBack == true,
            canGoForward = _webView?.CanGoForward == true,
            pageUrl = _webView?.Source ?? _config.Url,
            options = new
            {
                showNavigation = opt.ShowNavigation,
                showCopyPaste = opt.ShowCopyPaste,
                showLinkActions = opt.ShowLinkActions,
                showCopyPageUrl = opt.ShowCopyPageUrl,
                showFullscreen = opt.ShowFullscreen,
                showMobileMode = opt.ShowMobileMode,
                showZoom = opt.ShowZoom,
                enableEdgeSwipeMenu = opt.EnableEdgeSwipeMenu,
                edgeHoverDelayMs = Math.Clamp(opt.EdgeHoverDelayMs, 50, 5000)
            },
            history = _sessionHistory.Select(h => new
            {
                url = h.Url,
                title = h.Title,
                time = h.Time
            }).ToArray()
        };
    }

    private void SyncOverlayState()
    {
        if (!_overlayReady || _webView is null || _disposed) return;

        try
        {
            var json = JsonSerializer.Serialize(new
            {
                type = "syncState",
                state = BuildOverlayStateObject()
            });
            _webView.PostWebMessageAsJson(json);
        }
        catch
        {
            // Ignore transient navigation state errors
        }
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (_webView is null || _disposed) return;

        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            if (!root.TryGetProperty("token", out var tokenProp) ||
                !string.Equals(tokenProp.GetString(), _ipcToken, StringComparison.Ordinal))
            {
                return;
            }

            if (!root.TryGetProperty("action", out var actionProp)) return;
            var action = actionProp.GetString();

            switch (action)
            {
                case "overlayReady":
                    _overlayReady = true;
                    SyncOverlayState();
                    break;

                case "goBack":
                    if (_webView.CanGoBack) _webView.GoBack();
                    break;

                case "goForward":
                    if (_webView.CanGoForward) _webView.GoForward();
                    break;

                case "reload":
                    _webView.Reload();
                    break;

                case "goHome":
                    _webView.Navigate(_config.Url);
                    break;

                case "navigate":
                    if (root.TryGetProperty("url", out var navUrlProp))
                    {
                        var url = navUrlProp.GetString();
                        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                            uri.Scheme is "http" or "https")
                        {
                            _webView.Navigate(uri.AbsoluteUri);
                        }
                    }
                    break;

                case "copyPageUrl":
                    if (!string.IsNullOrWhiteSpace(_webView.Source))
                    {
                        Win32.SetClipboardText(_webView.Source);
                    }
                    break;

                case "copyText":
                    if (root.TryGetProperty("text", out var textProp))
                    {
                        var text = textProp.GetString();
                        if (!string.IsNullOrEmpty(text))
                        {
                            Win32.SetClipboardText(text);
                        }
                    }
                    break;

                case "cut":
                    Win32.SendCtrlShortcut((byte)Win32.VK_X);
                    break;

                case "paste":
                    Win32.SendCtrlShortcut((byte)Win32.VK_V);
                    break;

                case "openExternal":
                    if (root.TryGetProperty("url", out var extUrlProp))
                    {
                        var extUrl = extUrlProp.GetString();
                        if (Uri.TryCreate(extUrl, UriKind.Absolute, out var uri) &&
                            uri.Scheme is "http" or "https")
                        {
                            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
                        }
                    }
                    break;

                case "toggleFullscreen":
                    ToggleManualFullscreen();
                    break;

                case "toggleMobileMode":
                    _ = ToggleMobileModeAsync();
                    break;

                case "zoomDelta":
                    if (root.TryGetProperty("delta", out var deltaProp))
                    {
                        SetZoomFactor((_controller?.ZoomFactor ?? 1.0) + deltaProp.GetDouble());
                    }
                    break;

                case "zoomSet":
                    if (root.TryGetProperty("zoom", out var zoomProp))
                    {
                        SetZoomFactor(zoomProp.GetDouble());
                    }
                    break;
            }
        }
        catch
        {
            // Ignore malformed messages
        }
    }

    private void OnContextMenuRequested(object? sender, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        var opt = MenuOptions;

        if (_overlayReady && _webView is not null)
        {
            e.Handled = true;

            var target = e.ContextMenuTarget;
            var payload = JsonSerializer.Serialize(new
            {
                type = "showContextMenu",
                fallbackX = e.Location.X,
                fallbackY = e.Location.Y,
                hasSelection = target.HasSelection,
                selectionText = target.HasSelection ? target.SelectionText : string.Empty,
                hasLink = target.HasLinkUri,
                linkUri = target.HasLinkUri ? target.LinkUri : string.Empty,
                isEditable = target.IsEditable,
                state = BuildOverlayStateObject()
            });

            _webView.PostWebMessageAsJson(payload);
            return;
        }

        // Fallback to native menu on built-in PDF viewer / error pages where DOM overlay is unavailable
        var menuItems = e.MenuItems;
        bool addedAny = false;

        void EnsureSeparator()
        {
            if (!addedAny)
            {
                menuItems.Add(_environment.CreateContextMenuItem(
                    string.Empty,
                    null,
                    CoreWebView2ContextMenuItemKind.Separator));
                addedAny = true;
            }
        }

        if (opt.ShowCopyPageUrl)
        {
            EnsureSeparator();
            var copyUrlItem = _environment.CreateContextMenuItem(
                "複製當前頁面網址",
                null,
                CoreWebView2ContextMenuItemKind.Command);
            copyUrlItem.CustomItemSelected += (_, _) =>
            {
                DispatchToUi(() =>
                {
                    if (!string.IsNullOrWhiteSpace(_webView?.Source))
                    {
                        Win32.SetClipboardText(_webView.Source);
                    }
                });
            };
            menuItems.Add(copyUrlItem);
        }

        if (opt.ShowFullscreen)
        {
            EnsureSeparator();
            var fullscreenItem = _environment.CreateContextMenuItem(
                "全螢幕 (F11)",
                null,
                CoreWebView2ContextMenuItemKind.CheckBox);
            fullscreenItem.IsChecked = _isWindowFullscreen;
            fullscreenItem.CustomItemSelected += (_, _) => DispatchToUi(ToggleManualFullscreen);
            menuItems.Add(fullscreenItem);
        }

        if (opt.ShowMobileMode)
        {
            EnsureSeparator();
            var mobileModeItem = _environment.CreateContextMenuItem(
                "手機版網頁",
                null,
                CoreWebView2ContextMenuItemKind.CheckBox);
            mobileModeItem.IsChecked = _isMobileMode;
            mobileModeItem.CustomItemSelected += (_, _) => DispatchToUi(() => _ = ToggleMobileModeAsync());
            menuItems.Add(mobileModeItem);
        }

        if (opt.ShowZoom)
        {
            EnsureSeparator();
            menuItems.Add(CreateZoomSubmenu());
        }
    }

    private CoreWebView2ContextMenuItem CreateZoomSubmenu()
    {
        double currentZoom = _controller?.ZoomFactor ?? 1.0;
        int currentPercent = (int)Math.Round(currentZoom * 100);

        var submenu = _environment.CreateContextMenuItem(
            $"縮放網頁 ({currentPercent}%)",
            null,
            CoreWebView2ContextMenuItemKind.Submenu);

        var zoomInItem = _environment.CreateContextMenuItem("放大 (+10%)", null, CoreWebView2ContextMenuItemKind.Command);
        zoomInItem.CustomItemSelected += (_, _) => DispatchToUi(() => SetZoomFactor((_controller?.ZoomFactor ?? 1.0) + 0.1));

        var zoomOutItem = _environment.CreateContextMenuItem("縮小 (-10%)", null, CoreWebView2ContextMenuItemKind.Command);
        zoomOutItem.CustomItemSelected += (_, _) => DispatchToUi(() => SetZoomFactor((_controller?.ZoomFactor ?? 1.0) - 0.1));

        var resetZoomItem = _environment.CreateContextMenuItem("重設為 100%", null, CoreWebView2ContextMenuItemKind.Command);
        resetZoomItem.CustomItemSelected += (_, _) => DispatchToUi(() => SetZoomFactor(1.0));

        submenu.Children.Add(zoomInItem);
        submenu.Children.Add(zoomOutItem);
        submenu.Children.Add(resetZoomItem);
        submenu.Children.Add(_environment.CreateContextMenuItem(string.Empty, null, CoreWebView2ContextMenuItemKind.Separator));

        int[] presets = [75, 90, 100, 110, 125, 150];
        foreach (var preset in presets)
        {
            double factor = preset / 100.0;
            var presetItem = _environment.CreateContextMenuItem($"{preset}%", null, CoreWebView2ContextMenuItemKind.Radio);
            presetItem.IsChecked = Math.Abs(currentPercent - preset) <= 2;
            presetItem.CustomItemSelected += (_, _) => DispatchToUi(() => SetZoomFactor(factor));
            submenu.Children.Add(presetItem);
        }

        return submenu;
    }

    private void DispatchToUi(Action action)
    {
        var sync = SynchronizationContext.Current;
        if (sync is not null)
        {
            sync.Post(_ => action(), null);
        }
        else
        {
            action();
        }
    }

    private void SetZoomFactor(double targetZoom)
    {
        if (_controller is null || _disposed) return;

        double clamped = Math.Round(Math.Clamp(targetZoom, 0.5, 3.0), 2);
        _controller.ZoomFactor = clamped;
        _config.ZoomFactor = clamped;
        SyncOverlayState();

        // Persist zoom level for registered apps so it is remembered next launch
        if (!_config.Id.StartsWith("adhoc_", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var existing = AppRegistryStore.FindById(_config.Id);
                if (existing is not null)
                {
                    existing.ZoomFactor = clamped;
                    AppRegistryStore.UpsertApp(existing);
                }
            }
            catch
            {
                // Ignore persistence errors
            }
        }
    }

    private async Task ToggleMobileModeAsync()
    {
        if (_webView is null || _disposed) return;

        _isMobileMode = !_isMobileMode;
        string targetUa = _isMobileMode ? MobileUserAgent : _defaultUserAgent;
        _webView.Settings.UserAgent = targetUa;

        try
        {
            if (_isMobileMode)
            {
                var overridePayload = JsonSerializer.Serialize(new
                {
                    userAgent = MobileUserAgent,
                    platform = "Android",
                    userAgentMetadata = new
                    {
                        brands = new[]
                        {
                            new { brand = "Chromium", version = "131" },
                            new { brand = "Not_A Brand", version = "24" }
                        },
                        fullVersionList = new[]
                        {
                            new { brand = "Chromium", version = "131.0.0.0" },
                            new { brand = "Not_A Brand", version = "24.0.0.0" }
                        },
                        platform = "Android",
                        platformVersion = "14.0.0",
                        architecture = "",
                        model = "Pixel 8",
                        mobile = true
                    }
                });
                await _webView.CallDevToolsProtocolMethodAsync("Emulation.setUserAgentOverride", overridePayload);
                await _webView.CallDevToolsProtocolMethodAsync("Emulation.setTouchEmulationEnabled", "{\"enabled\":true}");
            }
            else
            {
                var desktopPayload = JsonSerializer.Serialize(new
                {
                    userAgent = _defaultUserAgent,
                    platform = "Win32"
                });
                await _webView.CallDevToolsProtocolMethodAsync("Emulation.setUserAgentOverride", desktopPayload);
                await _webView.CallDevToolsProtocolMethodAsync("Emulation.setTouchEmulationEnabled", "{\"enabled\":false}");
            }
        }
        catch
        {
            // Fallback gracefully: Settings.UserAgent has already been updated
        }

        if (!_disposed)
        {
            _webView?.Reload();
        }
    }

    private void ResizeController()
    {
        if (_controller is null || _hwnd == IntPtr.Zero) return;
        if (Win32.GetClientRect(_hwnd, out var rect))
        {
            _controller.Bounds = new Rectangle(0, 0, Math.Max(1, rect.Width), Math.Max(1, rect.Height));
        }
    }

    private void ScheduleSuspend()
    {
        if (!_config.AutoSuspendOnMinimize || _webView is null || _controller is null || _isSuspended)
        {
            return;
        }

        CancelPendingSuspend();
        var cts = new CancellationTokenSource();
        _suspendCts = cts;
        int delayMs = Math.Clamp(_config.SuspendDelaySeconds, 1, 300) * 1000;

        _ = SuspendAfterDelayAsync(delayMs, cts.Token);
    }

    private async Task SuspendAfterDelayAsync(int delayMs, CancellationToken ct)
    {
        try
        {
            await Task.Delay(delayMs, ct);
            if (ct.IsCancellationRequested || _disposed || !Win32.IsIconic(_hwnd))
            {
                return;
            }

            if (_controller is not null && _webView is not null && !_isSuspended)
            {
                _controller.IsVisible = false;
                bool suspended = await _webView.TrySuspendAsync();
                if (suspended)
                {
                    _isSuspended = true;
                    Win32.EmptyWorkingSet(Win32.GetCurrentProcess());
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Window was restored before delay elapsed
        }
        catch
        {
            // Ignore transient suspend failures
        }
    }

    private void ResumeIfSuspended()
    {
        CancelPendingSuspend();
        if (_controller is null || _webView is null) return;

        if (_isSuspended)
        {
            _webView.Resume();
            _isSuspended = false;
        }
        _controller.IsVisible = true;
        ResizeController();
    }

    private void CancelPendingSuspend()
    {
        if (_suspendCts is not null)
        {
            _suspendCts.Cancel();
            _suspendCts.Dispose();
            _suspendCts = null;
        }
    }

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case Win32.WM_SIZE:
                int sizeType = (int)(wParam.ToInt64() & 0xFFFF);
                if (sizeType == Win32.SIZE_MINIMIZED)
                {
                    ScheduleSuspend();
                }
                else
                {
                    ResumeIfSuspended();
                    SyncOverlayState();
                }
                return IntPtr.Zero;

            case Win32.WM_ACTIVATE:
                int activeState = (int)(wParam.ToInt64() & 0xFFFF);
                if (activeState != Win32.WA_INACTIVE)
                {
                    ResumeIfSuspended();
                    if (_webView is not null)
                    {
                        _webView.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
                    }
                    _controller?.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
                }
                else if (_config.LowMemoryTarget && _webView is not null && !_isSuspended)
                {
                    // Gently lower memory target while unfocused to leave resources for the active app
                    _webView.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
                }
                break;

            case Win32.WM_SETFOCUS:
                _controller?.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
                return IntPtr.Zero;

            case Win32.WM_DPICHANGED:
                var suggested = Marshal.PtrToStructure<Win32.RECT>(lParam);
                Win32.SetWindowPos(
                    hWnd,
                    IntPtr.Zero,
                    suggested.Left,
                    suggested.Top,
                    suggested.Width,
                    suggested.Height,
                    Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
                ResizeController();
                return IntPtr.Zero;

            case Win32.WM_CLOSE:
                Win32.DestroyWindow(hWnd);
                return IntPtr.Zero;

            case Win32.WM_DESTROY:
                Dispose();
                _onClosed(this);
                return IntPtr.Zero;
        }

        return Win32.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        CancelPendingSuspend();

        if (_webView is not null)
        {
            _webView.NavigationStarting -= OnNavigationStarting;
            _webView.NavigationCompleted -= OnNavigationCompleted;
            _webView.SourceChanged -= OnSourceChanged;
            _webView.DocumentTitleChanged -= OnDocumentTitleChanged;
            _webView.WebMessageReceived -= OnWebMessageReceived;
            _webView.WebResourceRequested -= OnWebResourceRequested;
            _webView.NewWindowRequested -= OnNewWindowRequested;
            _webView.ContextMenuRequested -= OnContextMenuRequested;
            _webView.ContainsFullScreenElementChanged -= OnContainsFullScreenElementChanged;
            _webView = null;
        }

        if (_controller is not null)
        {
            _controller.AcceleratorKeyPressed -= OnAcceleratorKeyPressed;
            _controller.ZoomFactorChanged -= OnZoomFactorChanged;
            _controller.Close();
            _controller = null;
        }

        if (_hwnd != IntPtr.Zero)
        {
            Win32.ClearWindowAppUserModelProperties(_hwnd);
            SharedWebViewHost.UnregisterHwnd(_hwnd);
            _hwnd = IntPtr.Zero;
        }

        if (_bigIcon != IntPtr.Zero)
        {
            Win32.DestroyIcon(_bigIcon);
            _bigIcon = IntPtr.Zero;
        }
        if (_smallIcon != IntPtr.Zero)
        {
            Win32.DestroyIcon(_smallIcon);
            _smallIcon = IntPtr.Zero;
        }
    }
}
