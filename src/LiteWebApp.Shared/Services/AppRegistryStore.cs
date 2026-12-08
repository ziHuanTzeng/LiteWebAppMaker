using System.Text.Json;
using LiteWebApp.Shared.Models;

namespace LiteWebApp.Shared.Services;

public static class AppRegistryStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static AppRegistryData Load()
    {
        AppPaths.EnsureDirectories();
        if (!File.Exists(AppPaths.RegistryFile))
        {
            return new AppRegistryData();
        }

        try
        {
            var json = File.ReadAllText(AppPaths.RegistryFile);
            return JsonSerializer.Deserialize<AppRegistryData>(json, JsonOptions) ?? new AppRegistryData();
        }
        catch
        {
            return new AppRegistryData();
        }
    }

    public static void Save(AppRegistryData data)
    {
        AppPaths.EnsureDirectories();
        var json = JsonSerializer.Serialize(data, JsonOptions);
        var tempPath = AppPaths.RegistryFile + ".tmp";
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, AppPaths.RegistryFile, overwrite: true);
    }

    public static WebAppConfig? FindById(string appId)
    {
        var data = Load();
        return data.Apps.FirstOrDefault(a => a.Id.Equals(appId, StringComparison.OrdinalIgnoreCase));
    }

    public static void UpsertApp(WebAppConfig app)
    {
        var data = Load();
        var idx = data.Apps.FindIndex(a => a.Id.Equals(app.Id, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            data.Apps[idx] = app;
        }
        else
        {
            data.Apps.Insert(0, app);
        }
        Save(data);
    }

    public static void DeleteApp(string appId)
    {
        var data = Load();
        data.Apps.RemoveAll(a => a.Id.Equals(appId, StringComparison.OrdinalIgnoreCase));
        Save(data);
    }
}
