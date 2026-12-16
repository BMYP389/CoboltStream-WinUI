using System.Runtime.InteropServices;
using System.Text.Json;

namespace CoboltStreamWinUI;

// Shared local paths and small file helpers. Data stays on this PC, outside the app folder.
internal static class AppStorage
{
    public static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CoboltStreamWinUI");
    public static string PlaylistsPath => Path.Combine(Folder, "playlists.json");
    public static string SessionPath => Path.Combine(Folder, "session.json");
    public static string UpdateSkipPath => Path.Combine(Folder, "update.skip");
    public static string CacheFolder => Path.Combine(Folder, "cache");
    public static string CatalogCachePath => Path.Combine(CacheFolder, "catalog.json");
    public static string VariousCachePath => Path.Combine(CacheFolder, "various-artists.json");
    public static string AudioCacheFolder => Path.Combine(CacheFolder, "audio");

    public static PlayerSession? ReadSession()
    {
        try
        {
            if (!File.Exists(SessionPath)) return null;
            return JsonSerializer.Deserialize(File.ReadAllText(SessionPath), CatalogJsonContext.Default.PlayerSession);
        }
        catch
        {
            return null;
        }
    }

    public static void WriteAllTextSafe(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        File.WriteAllText(temp, content);
        File.Move(temp, path, true);
    }
}

// Standard Windows file dialogs. They work in an unpackaged desktop app without package identity.
internal static class FileDialog
{
    private const int OFN_OVERWRITEPROMPT = 0x2;
    private const int OFN_NOCHANGEDIR = 0x8;
    private const int OFN_PATHMUSTEXIST = 0x800;
    private const int OFN_FILEMUSTEXIST = 0x1000;
    private const int OFN_EXPLORER = 0x80000;
    private const int OFN_FORCESHOWHIDDEN = 0x10000000;
    private const string Filter = "Playlist backup (*.json)\0*.json\0All files (*.*)\0*.*\0";

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetSaveFileNameW(ref OPENFILENAME ofn);

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetOpenFileNameW(ref OPENFILENAME ofn);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OPENFILENAME
    {
        public int lStructSize;
        public IntPtr hwndOwner;
        public IntPtr hInstance;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpstrFilter;
        public IntPtr lpstrCustomFilter;
        public int nMaxCustFilter;
        public int nFilterIndex;
        public IntPtr lpstrFile;
        public int nMaxFile;
        public IntPtr lpstrFileTitle;
        public int nMaxFileTitle;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpstrInitialDir;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpstrTitle;
        public int Flags;
        public short nFileOffset;
        public short nFileExtension;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpstrDefExt;
        public IntPtr lCustData;
        public IntPtr lpfnHook;
        public IntPtr lpTemplateName;
        public IntPtr pvReserved;
        public int dwReserved;
        public int FlagsEx;
    }

    public static string? ShowSave(IntPtr owner, string title, string defaultFileName)
    {
        const int chars = 1024;
        IntPtr buffer = Marshal.AllocHGlobal(chars * 2);
        try
        {
            string initial = defaultFileName + "\0";
            Marshal.Copy(initial.ToCharArray(), 0, buffer, initial.Length);
            var ofn = new OPENFILENAME
            {
                lStructSize = Marshal.SizeOf(typeof(OPENFILENAME)),
                hwndOwner = owner,
                lpstrFilter = Filter,
                nFilterIndex = 1,
                lpstrFile = buffer,
                nMaxFile = chars,
                lpstrInitialDir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                lpstrTitle = title,
                Flags = OFN_OVERWRITEPROMPT | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR | OFN_EXPLORER | OFN_FORCESHOWHIDDEN,
                lpstrDefExt = "json",
            };
            if (!GetSaveFileNameW(ref ofn)) return null;
            return Marshal.PtrToStringUni(buffer);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public static string? ShowOpen(IntPtr owner, string title)
    {
        const int chars = 1024;
        IntPtr buffer = Marshal.AllocHGlobal(chars * 2);
        try
        {
            Marshal.WriteInt16(buffer, 0);
            var ofn = new OPENFILENAME
            {
                lStructSize = Marshal.SizeOf(typeof(OPENFILENAME)),
                hwndOwner = owner,
                lpstrFilter = Filter,
                nFilterIndex = 1,
                lpstrFile = buffer,
                nMaxFile = chars,
                lpstrInitialDir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                lpstrTitle = title,
                Flags = OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR | OFN_EXPLORER | OFN_FORCESHOWHIDDEN,
            };
            if (!GetOpenFileNameW(ref ofn)) return null;
            return Marshal.PtrToStringUni(buffer);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
