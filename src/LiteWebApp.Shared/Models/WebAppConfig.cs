using System.Text.Json.Serialization;

namespace LiteWebApp.Shared.Models;

public enum OptimizationPreset
{
    UltraLowEnd,
    Balanced,
    Standard
}

public sealed class GlobalRunnerSettings
{
    /// <summary>
    /// V8 JS heap ceiling in MB passed to shared WebView2 environment.
    /// 512 MB avoids frequent GC CPU spikes on low-power CPUs (e.g., Pentium 4425Y) with 8 GB RAM.
    /// </summary>
    public int MaxJsHeapMb { get; set; } = 512;

    /// <summary>
    /// Maximum renderer process count shared across apps.
    /// </summary>
    public int RendererProcessLimit { get; set; } = 4;

    /// <summary>
    /// Disk cache cap in MB. Keeping 256 MB preserves V8 bytecode caches on 128 GB SSDs
    /// so low-power CPUs avoid repeatedly re-parsing JS bundles.
    /// </summary>
    public int DiskCacheSizeMb { get; set; } = 256;

    /// <summary>
    /// Disable GPU acceleration for very old/unstable GPUs.
    /// </summary>
    public bool DisableGpu { get; set; } = false;
}

public sealed class WebAppConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string IconPath { get; set; } = string.Empty;
    public string ShortcutPath { get; set; } = string.Empty;

    public int WindowWidth { get; set; } = 1200;
    public int WindowHeight { get; set; } = 800;
    public double ZoomFactor { get; set; } = 1.0;

    // Low-end optimization toggles (tuned for smooth foreground + 0% CPU minimized on 8GB / 6W CPUs)
    public bool AutoSuspendOnMinimize { get; set; } = true;
    public int SuspendDelaySeconds { get; set; } = 15;
    public bool LowMemoryTarget { get; set; } = true;
    public bool BlockAdsAndTrackers { get; set; } = true;
    public bool BlockWebFonts { get; set; } = false;
    public bool IsolateProfile { get; set; } = false;
    public bool DisableGpu { get; set; } = false;
    public bool DisableSwipeNavigation { get; set; } = true;

    /// <summary>
    /// Configurable right-click menu & left-edge slide-out drawer items.
    /// </summary>
    public ContextMenuOptions MenuOptions { get; set; } = new();

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    [JsonIgnore]
    public string AppUserModelId => $"LiteWebAppMaker.App.{Id}";

    [JsonIgnore]
    public string ProfileName => IsolateProfile ? $"app_{Id}" : "shared_default";

    public void ApplyPreset(OptimizationPreset preset)
    {
        switch (preset)
        {
            case OptimizationPreset.UltraLowEnd:
                AutoSuspendOnMinimize = true;
                SuspendDelaySeconds = 3;
                LowMemoryTarget = true;
                BlockAdsAndTrackers = true;
                BlockWebFonts = true;
                break;
            case OptimizationPreset.Balanced:
                AutoSuspendOnMinimize = true;
                SuspendDelaySeconds = 15;
                LowMemoryTarget = true;
                BlockAdsAndTrackers = true;
                BlockWebFonts = false;
                break;
            case OptimizationPreset.Standard:
                AutoSuspendOnMinimize = false;
                SuspendDelaySeconds = 30;
                LowMemoryTarget = false;
                BlockAdsAndTrackers = false;
                BlockWebFonts = false;
                break;
        }
    }
}

public sealed class ContextMenuOptions
{
    public bool ShowNavigation { get; set; } = true;
    public bool ShowCopyPaste { get; set; } = true;
    public bool ShowLinkActions { get; set; } = true;
    public bool ShowCopyPageUrl { get; set; } = true;
    public bool ShowFullscreen { get; set; } = true;
    public bool ShowMobileMode { get; set; } = true;
    public bool ShowZoom { get; set; } = true;
    public bool EnableEdgeSwipeMenu { get; set; } = true;
    public int EdgeHoverDelayMs { get; set; } = 500;

    public ContextMenuOptions Clone() => new()
    {
        ShowNavigation = ShowNavigation,
        ShowCopyPaste = ShowCopyPaste,
        ShowLinkActions = ShowLinkActions,
        ShowCopyPageUrl = ShowCopyPageUrl,
        ShowFullscreen = ShowFullscreen,
        ShowMobileMode = ShowMobileMode,
        ShowZoom = ShowZoom,
        EnableEdgeSwipeMenu = EnableEdgeSwipeMenu,
        EdgeHoverDelayMs = EdgeHoverDelayMs
    };
}

public sealed class AppRegistryData
{
    public GlobalRunnerSettings GlobalSettings { get; set; } = new();
    public List<WebAppConfig> Apps { get; set; } = [];
}
