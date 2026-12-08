using LiteWebApp.Runner.Host;
using LiteWebApp.Runner.Native;
using LiteWebApp.Shared.Models;
using LiteWebApp.Shared.Services;

namespace LiteWebApp.Runner;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var launchTarget = ParseArgs(args);
        if (launchTarget is null)
        {
            Win32.MessageBoxW(
                IntPtr.Zero,
                "請透過 LiteWebApp Studio 建立應用程式，並從開始選單啟動。\n\n手動測試用法：LiteWebApp.Runner.exe --url https://example.com",
                "LiteWebApp Runner",
                0x40);
            return 0;
        }

        var registry = AppRegistryStore.Load();
        bool disableGpu = registry.GlobalSettings.DisableGpu || launchTarget.DisableGpu;

        using var ipc = SingleInstanceIpc.Acquire(disableGpu);
        if (!ipc.IsPrimaryInstance)
        {
            // Hand off to the already-running lightweight shared host and exit immediately
            var payload = launchTarget.IsAdHocUrl
                ? $"URL|{launchTarget.Url}|{launchTarget.Name}"
                : $"APP|{launchTarget.Id}";

            if (ipc.TrySendLaunchRequestAsync(payload).GetAwaiter().GetResult())
            {
                return 0;
            }
        }

        using var dispatcher = new Win32Dispatcher();
        SynchronizationContext.SetSynchronizationContext(dispatcher);

        var host = new SharedWebViewHost(registry.GlobalSettings, disableGpu);

        if (ipc.IsPrimaryInstance)
        {
            ipc.StartListening(message =>
            {
                dispatcher.InvokeAsync(() => _ = HandleIpcMessageAsync(host, message));
            });
        }

        dispatcher.InvokeAsync(() => _ = host.OpenOrFocusAppAsync(launchTarget.Config));

        // Pure Win32 message loop
        while (Win32.GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            Win32.TranslateMessage(ref msg);
            Win32.DispatchMessageW(ref msg);
        }

        return 0;
    }

    private static async Task HandleIpcMessageAsync(SharedWebViewHost host, string message)
    {
        if (message.StartsWith("APP|", StringComparison.Ordinal))
        {
            var appId = message[4..].Trim();
            var cfg = AppRegistryStore.FindById(appId);
            if (cfg is not null)
            {
                await host.OpenOrFocusAppAsync(cfg);
            }
        }
        else if (message.StartsWith("URL|", StringComparison.Ordinal))
        {
            var parts = message.Split('|', 3);
            if (parts.Length >= 2)
            {
                var url = SiteMetadataFetcher.NormalizeUrl(parts[1]);
                var name = parts.Length >= 3 && !string.IsNullOrWhiteSpace(parts[2]) ? parts[2] : new Uri(url).Host;
                var adHoc = CreateAdHocConfig(url, name);
                await host.OpenOrFocusAppAsync(adHoc);
            }
        }
    }

    private sealed record LaunchTarget(string Id, string Url, string Name, bool DisableGpu, bool IsAdHocUrl, WebAppConfig Config);

    private static LaunchTarget? ParseArgs(string[] args)
    {
        string? appId = null;
        string? url = null;
        string? name = null;

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].Equals("--app", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                appId = args[++i];
            }
            else if (args[i].Equals("--url", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                url = args[++i];
            }
            else if (args[i].Equals("--name", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                name = args[++i];
            }
        }

        if (!string.IsNullOrWhiteSpace(appId))
        {
            var config = AppRegistryStore.FindById(appId);
            if (config is null)
            {
                Win32.MessageBoxW(
                    IntPtr.Zero,
                    $"找不到應用程式設定（ID: {appId}），可能已被移除。",
                    "LiteWebApp Runner",
                    0x30);
                return null;
            }
            return new LaunchTarget(config.Id, config.Url, config.Name, config.DisableGpu, false, config);
        }

        if (!string.IsNullOrWhiteSpace(url))
        {
            try
            {
                var normalized = SiteMetadataFetcher.NormalizeUrl(url);
                var title = string.IsNullOrWhiteSpace(name) ? new Uri(normalized).Host : name.Trim();
                var config = CreateAdHocConfig(normalized, title);
                return new LaunchTarget(config.Id, config.Url, config.Name, config.DisableGpu, true, config);
            }
            catch
            {
                return null;
            }
        }

        return null;
    }

    private static WebAppConfig CreateAdHocConfig(string url, string name)
    {
        var cfg = new WebAppConfig
        {
            Id = "adhoc_" + Math.Abs(url.GetHashCode(StringComparison.OrdinalIgnoreCase)).ToString("x"),
            Name = name,
            Url = url,
            IsolateProfile = false
        };
        cfg.ApplyPreset(OptimizationPreset.Balanced);
        return cfg;
    }
}
