using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using LiteWebApp.Shared.Models;

namespace LiteWebApp.Shared.Services;

/// <summary>
/// Creates and removes Start Menu .lnk shortcuts with explicit AppUserModelID
/// using native Windows COM IShellLinkW + IPropertyStore (no PowerShell/WScript).
/// </summary>
public static class StartMenuShortcutService
{
    public static string CreateOrUpdateStartMenuShortcut(WebAppConfig app, string runnerExePath)
    {
        Directory.CreateDirectory(AppPaths.StartMenuProgramsDir);
        var fileName = AppPaths.SanitizeFileName(app.Name) + ".lnk";
        var shortcutPath = Path.Combine(AppPaths.StartMenuProgramsDir, fileName);

        // If renamed, remove previous shortcut
        if (!string.IsNullOrWhiteSpace(app.ShortcutPath) &&
            !app.ShortcutPath.Equals(shortcutPath, StringComparison.OrdinalIgnoreCase) &&
            File.Exists(app.ShortcutPath))
        {
            TryDeleteFile(app.ShortcutPath);
        }

        var shellLink = (IShellLinkW)new CShellLink();
        try
        {
            shellLink.SetPath(runnerExePath);
            shellLink.SetArguments($"--app \"{app.Id}\"");
            shellLink.SetWorkingDirectory(Path.GetDirectoryName(runnerExePath) ?? AppContext.BaseDirectory);
            shellLink.SetDescription($"{app.Name} (LiteWebApp)");

            var resolvedIcon = AppPaths.ResolveIconPath(app.IconPath, app.Id);
            if (!string.IsNullOrWhiteSpace(resolvedIcon) && File.Exists(resolvedIcon))
            {
                shellLink.SetIconLocation(resolvedIcon, 0);
            }

            if (shellLink is IPropertyStore propStore)
            {
                var key = PropertyKey.AppUserModelId;
                var pv = PropVariant.FromString(app.AppUserModelId);
                try
                {
                    propStore.SetValue(ref key, ref pv);
                    propStore.Commit();
                }
                finally
                {
                    PropVariantClear(ref pv);
                }
            }

            var persistFile = (IPersistFile)shellLink;
            persistFile.Save(shortcutPath, true);
        }
        finally
        {
            Marshal.FinalReleaseComObject(shellLink);
        }

        // Notify Windows Shell so Start Menu refreshes updated icon immediately
        SHChangeNotify(SHCNE_UPDATEITEM, SHCNF_PATHW, shortcutPath, null);

        return shortcutPath;
    }

    public static void RemoveShortcut(string? shortcutPath)
    {
        if (!string.IsNullOrWhiteSpace(shortcutPath))
        {
            TryDeleteFile(shortcutPath);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore locked files
        }
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class CShellLink { }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    private interface IPropertyStore
    {
        uint GetCount(out uint cProps);
        uint GetAt(uint iProp, out PropertyKey pkey);
        uint GetValue(ref PropertyKey key, out PropVariant pv);
        uint SetValue(ref PropertyKey key, ref PropVariant pv);
        uint Commit();
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropertyKey
    {
        public Guid fmtid;
        public uint pid;

        public static readonly PropertyKey AppUserModelId = new()
        {
            fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),
            pid = 5
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort vt;
        public ushort wReserved1;
        public ushort wReserved2;
        public ushort wReserved3;
        public IntPtr ptr1;
        public IntPtr ptr2;

        public static PropVariant FromString(string value) => new()
        {
            vt = 31, // VT_LPWSTR
            ptr1 = Marshal.StringToCoTaskMemUni(value)
        };
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant pvar);

    private const uint SHCNE_UPDATEITEM = 0x00002000;
    private const uint SHCNF_PATHW = 0x0005;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern void SHChangeNotify(uint wEventId, uint uFlags, string? dwItem1, string? dwItem2);
}
