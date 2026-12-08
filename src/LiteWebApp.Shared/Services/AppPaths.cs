namespace LiteWebApp.Shared.Services;

public static class AppPaths
{
    public static string DataRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LiteWebAppMaker");

    public static string RegistryFile => Path.Combine(DataRoot, "apps.json");

    public static string IconsDir => Path.Combine(DataRoot, "Icons");

    public static string SharedWebViewDataDir => Path.Combine(DataRoot, "WebViewData");

    public static string StartMenuProgramsDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs");

    public static void EnsureDirectories()
    {
        Directory.CreateDirectory(DataRoot);
        Directory.CreateDirectory(IconsDir);
        Directory.CreateDirectory(SharedWebViewDataDir);
    }

    public static string ResolveRunnerExecutable()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "Runner", "LiteWebApp.Runner.exe"),
            Path.Combine(baseDir, "LiteWebApp.Runner.exe"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "LiteWebApp.Runner", "bin", "x64", "Debug", "net8.0-windows", "win-x64", "LiteWebApp.Runner.exe")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "LiteWebApp.Runner", "bin", "x64", "Release", "net8.0-windows", "win-x64", "LiteWebApp.Runner.exe")),
        };

        foreach (var path in candidates)
        {
            if (File.Exists(path))
            {
                return path;
            }
        }

        return candidates[0];
    }

    public static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "WebApp" : cleaned;
    }

    public static string ResolveIconPath(string? storedIconPath, string appId)
    {
        if (!string.IsNullOrWhiteSpace(storedIconPath))
        {
            if (Path.IsPathRooted(storedIconPath) && File.Exists(storedIconPath))
            {
                return storedIconPath;
            }

            var byFileName = Path.Combine(IconsDir, Path.GetFileName(storedIconPath));
            if (File.Exists(byFileName))
            {
                return byFileName;
            }
        }

        var byId = Path.Combine(IconsDir, $"{appId}.ico");
        return File.Exists(byId) ? byId : string.Empty;
    }
}
