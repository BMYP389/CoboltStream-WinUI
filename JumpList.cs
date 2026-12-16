using System.Runtime.InteropServices;
using System.Text;

namespace CoboltStreamWinUI;

// Adds tasks and playlist shortcuts to the taskbar jump list. Unpackaged WinUI apps
// cannot use the UWP JumpList API, so this uses the classic shell COM interfaces.
internal static class JumpList
{
    private static readonly PROPERTYKEY PKEY_Title = new()
    {
        fmtid = new Guid("F29F85E0-4FF9-1068-AB91-08002B27B3D9"),
        pid = 2,
    };

    public static void Update(IReadOnlyList<Playlist> playlists)
    {
        try
        {
            string exe = Environment.ProcessPath ?? "";
            if (exe.Length == 0) return;

            var list = (ICustomDestinationList)new CDestinationList();
            list.SetAppID(App.AppId);
            Guid iid = typeof(IObjectArray).GUID;
            list.BeginList(out uint _, ref iid, out object _);

            var tasks = (IObjectCollection)new CEnumerableObjectCollection();
            tasks.AddObject(CreateLink(exe, "--jump playpause", "Play or pause"));
            tasks.AddObject(CreateLink(exe, "--jump next", "Next"));
            tasks.AddObject(CreateLink(exe, "--jump prev", "Previous"));
            list.AddUserTasks((IObjectArray)tasks);

            var items = (IObjectCollection)new CEnumerableObjectCollection();
            int count = 0;
            foreach (var playlist in playlists)
            {
                if (string.IsNullOrWhiteSpace(playlist.Id) || string.IsNullOrWhiteSpace(playlist.Name)) continue;
                if (count++ >= 8) break;
                items.AddObject(CreateLink(exe, "--jump playlist " + playlist.Id, "Play playlist: " + playlist.Name));
            }
            list.AppendCategory("Playlists", (IObjectArray)items);
            list.CommitList();
        }
        catch
        {
            // The jump list is a bonus; the app still works without it.
        }
    }

    private static object CreateLink(string exe, string arguments, string title)
    {
        var link = (IShellLinkW)new CShellLink();
        link.SetPath(exe);
        link.SetArguments(arguments);
        link.SetDescription(title);
        link.SetIconLocation(exe, 0);
        var store = (IPropertyStore)link;
        InitPropVariantFromString(title, out PropVariant value);
        try
        {
            PROPERTYKEY key = PKEY_Title;
            store.SetValue(ref key, ref value);
            store.Commit();
        }
        finally
        {
            PropVariantClear(ref value);
        }
        return link;
    }

    [ComImport, Guid("77f10cf0-3db5-4966-b520-b7c54fd35ed6")]
    private class CDestinationList
    {
    }

    [ComImport, Guid("2d3468c1-36a7-43b6-ac24-d3f02fd9607a")]
    private class CEnumerableObjectCollection
    {
    }

    [ComImport, Guid("00021401-0000-0000-c000-000000000046")]
    private class CShellLink
    {
    }

    [ComImport, Guid("6332debf-87b5-4670-90c0-5e57b408a49e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICustomDestinationList
    {
        void SetAppID([MarshalAs(UnmanagedType.LPWStr)] string pszAppID);
        void BeginList(out uint pcMinSlots, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);
        void AppendCategory([MarshalAs(UnmanagedType.LPWStr)] string pszCategory, [MarshalAs(UnmanagedType.Interface)] IObjectArray poa);
        void AppendKnownCategory(int category);
        void AddUserTasks([MarshalAs(UnmanagedType.Interface)] IObjectArray poa);
        void CommitList();
        void DeleteList();
        void AbortList();
    }

    [ComImport, Guid("92ca9dcd-5622-4bba-a805-5e9f541bd8c9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IObjectArray
    {
        [PreserveSig] int GetCount(out uint cObjects);
        [PreserveSig] int GetAt(uint iIndex, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);
    }

    [ComImport, Guid("5632b1a4-e38a-400a-928a-d4cd63230295"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IObjectCollection
    {
        [PreserveSig] int GetCount(out uint cObjects);
        [PreserveSig] int GetAt(uint iIndex, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);
        [PreserveSig] int AddObject([MarshalAs(UnmanagedType.Interface)] object punk);
        [PreserveSig] int AddFromArray([MarshalAs(UnmanagedType.Interface)] IObjectArray poaSource);
        [PreserveSig] int RemoveObjectAt(uint uiIndex);
        [PreserveSig] int Clear();
    }

    [ComImport, Guid("000214f9-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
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
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out uint cProps);
        void GetAt(uint iProp, out PROPERTYKEY pkey);
        void GetValue(ref PROPERTYKEY key, out PropVariant pv);
        void SetValue(ref PROPERTYKEY key, ref PropVariant pv);
        void Commit();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort vt;
        public ushort r1;
        public ushort r2;
        public ushort r3;
        public IntPtr p;
        public IntPtr p2;
    }

    [DllImport("propsys.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void InitPropVariantFromString(string psz, out PropVariant ppropvar);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant pvar);
}
