using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using LiteWebApp.Runner.Native;
using LiteWebApp.Shared.Models;
using LiteWebApp.Shared.Services;
using Microsoft.Web.WebView2.Core;

namespace LiteWebApp.Runner.Host;

/// <summary>
/// Manages one shared CoreWebView2Environment across all launched web app windows.
/// Exits the process completely when the last window closes (0% background overhead).
/// </summary>
internal sealed class SharedWebViewHost
{
    private const string AppWindowClassName = "LiteWebApp_HostWindow";

    private static readonly ConcurrentDictionary<IntPtr, Win32.WndProcDelegate> HwndTable = new();
    private static readonly Win32.WndProcDelegate StaticWndProc = DispatchWndProc;
    private static bool _classRegistered;

    private readonly Dictionary<string, WebAppWindow> _openWindows = new(StringComparer.OrdinalIgnoreCase);
    private readonly GlobalRunnerSettings _globalSettings;
    private readonly bool _disableGpu;
    private readonly string _runnerExePath;

    private CoreWebView2Environment? _environment;

    public SharedWebViewHost(GlobalRunnerSettings globalSettings, bool disableGpu)
    {
        _globalSettings = globalSettings;
        _disableGpu = disableGpu;
        _runnerExePath = Environment.ProcessPath ?? AppPaths.ResolveRunnerExecutable();
        EnsureWindowClassRegistered();
    }

    public static void RegisterHwnd(IntPtr hwnd, Win32.WndProcDelegate proc) => HwndTable[hwnd] = proc;
    public static void UnregisterHwnd(IntPtr hwnd) => HwndTable.TryRemove(hwnd, out _);

    private static IntPtr DispatchWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (HwndTable.TryGetValue(hWnd, out var proc))
        {
            return proc(hWnd, msg, wParam, lParam);
        }
        return Win32.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private static void EnsureWindowClassRegistered()
    {
        if (_classRegistered) return;
        var hInstance = Win32.GetModuleHandleW(null);
        var wc = new Win32.WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<Win32.WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(StaticWndProc),
            hInstance = hInstance,
            hCursor = Win32.LoadCursorW(IntPtr.Zero, new IntPtr(Win32.IDC_ARROW)),
            hbrBackground = new IntPtr(Win32.COLOR_WINDOW + 1),
            lpszClassName = AppWindowClassName
        };

        Win32.RegisterClassExW(ref wc);
        _classRegistered = true;
    }

    private async Task<CoreWebView2Environment> GetOrCreateEnvironmentAsync()
    {
        if (_environment is not null)
        {
            return _environment;
        }

        AppPaths.EnsureDirectories();
        var userDataFolder = _disableGpu
            ? Path.Combine(AppPaths.SharedWebViewDataDir, "NoGpu")
            : Path.Combine(AppPaths.SharedWebViewDataDir, "Default");
        Directory.CreateDirectory(userDataFolder);

        var args = BuildLowEndChromiumArguments();
        var options = new CoreWebView2EnvironmentOptions(additionalBrowserArguments: args)
        {
            AllowSingleSignOnUsingOSPrimaryAccount = true
        };

        _environment = await CoreWebView2Environment.CreateAsync(
            browserExecutableFolder: null,
            userDataFolder: userDataFolder,
            options: options);

        return _environment;
    }

    private string BuildLowEndChromiumArguments()
    {
        int jsHeapMb = Math.Clamp(_globalSettings.MaxJsHeapMb, 96, 2048);
        int rendererLimit = Math.Clamp(_globalSettings.RendererProcessLimit, 1, 16);
        long diskCacheBytes = (long)Math.Clamp(_globalSettings.DiskCacheSizeMb, 8, 512) * 1024L * 1024L;
        long mediaCacheBytes = Math.Max(8L * 1024L * 1024L, diskCacheBytes / 2);

        var flags = new List<string>
        {
            $"--js-flags=--max-old-space-size={jsHeapMb}",
            $"--renderer-process-limit={rendererLimit}",
            $"--disk-cache-size={diskCacheBytes}",
            $"--media-cache-size={mediaCacheBytes}",
            "--disable-background-networking",
            "--disable-sync",
            "--disable-component-update",
            "--disable-domain-reliability",
            "--disable-features=msEdgeSidebarV2,msHubApps,msSmartScreenProtection,Translate"
        };

        if (_disableGpu || _globalSettings.DisableGpu)
        {
            flags.Add("--disable-gpu");
            flags.Add("--disable-gpu-compositing");
        }

        return string.Join(' ', flags);
    }

    public async Task OpenOrFocusAppAsync(WebAppConfig config)
    {
        if (_openWindows.TryGetValue(config.Id, out var existing))
        {
            existing.FocusWindow();
            return;
        }

        try
        {
            var env = await GetOrCreateEnvironmentAsync();
            var window = new WebAppWindow(config, env, _runnerExePath, AppWindowClassName, OnWindowClosed);
            _openWindows[config.Id] = window;
            await window.InitializeWebViewAsync();
        }
        catch (Exception ex)
        {
            Win32.MessageBoxW(
                IntPtr.Zero,
                $"無法啟動網頁應用程式「{config.Name}」：\n{ex.Message}",
                "LiteWebApp Runner",
                0x10);

            if (_openWindows.Count == 0)
            {
                Win32.PostQuitMessage(1);
            }
        }
    }

    private void OnWindowClosed(WebAppWindow window)
    {
        _openWindows.Remove(window.AppId);
        if (_openWindows.Count == 0)
        {
            // Clean exit: 0% background footprint once all web apps are closed
            Win32.PostQuitMessage(0);
        }
    }
}
