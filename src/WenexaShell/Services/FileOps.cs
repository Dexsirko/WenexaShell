using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using WenexaShell.Core;
using ComDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace WenexaShell.Services;

// =====================================================================================
//  Interop Shell (IShellItem, IFileOperation, IContextMenu...) pour « Fichiers Wenexa »
// =====================================================================================

internal static class ShellApi
{
    public static readonly Guid IID_IShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");
    public static readonly Guid IID_IShellItem2 = new("7e9fb0d3-919f-4307-ab2e-9b1860310c93");
    public static readonly Guid IID_IShellFolder = new("000214E6-0000-0000-C000-000000000046");
    public static readonly Guid IID_IContextMenu = new("000214e4-0000-0000-c000-000000000046");
    public static readonly Guid IID_IEnumShellItems = new("70629033-e363-4a28-a567-0db78006e6d7");
    public static readonly Guid IID_IDataObject = new("0000010e-0000-0000-C000-000000000046");
    public static readonly Guid IID_IImageFactory = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");
    public static readonly Guid BHID_EnumItems = new("94f60519-2850-4924-aa5a-d15e84868039");
    public static readonly Guid BHID_DataObject = new("B8C0BD9F-ED24-455c-83E6-D5390C4FE8C4");
    public static readonly Guid CLSID_FileOperation = new("3ad05575-8857-4850-9277-11b85bdb8e09");
    public static readonly Guid CLSID_ShellLink = new("00021401-0000-0000-C000-000000000046");

    public const uint SIGDN_NORMALDISPLAY = 0, SIGDN_DESKTOPABSOLUTEPARSING = 0x80028000, SIGDN_FILESYSPATH = 0x80058000;
    public const uint SFGAO_FOLDER = 0x20000000, SFGAO_FILESYSTEM = 0x40000000;

    [StructLayout(LayoutKind.Sequential)] public struct PROPERTYKEY { public Guid fmtid; public uint pid; public PROPERTYKEY(Guid g, uint p) { fmtid = g; pid = p; } }
    [StructLayout(LayoutKind.Sequential)] public struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellItem
    {
        void BindToHandler(IntPtr pbc, [In] ref Guid bhid, [In] ref Guid riid, out IntPtr ppv);
        void GetParent(out IShellItem ppsi);
        void GetDisplayName(uint sigdnName, out IntPtr ppszName);
        void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        void Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [ComImport, Guid("7e9fb0d3-919f-4307-ab2e-9b1860310c93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellItem2
    {
        void BindToHandler(IntPtr pbc, [In] ref Guid bhid, [In] ref Guid riid, out IntPtr ppv);
        void GetParent(out IShellItem ppsi);
        void GetDisplayName(uint sigdnName, out IntPtr ppszName);
        void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        void Compare(IShellItem psi, uint hint, out int piOrder);
        void GetPropertyStore(int flags, [In] ref Guid riid, out IntPtr ppv);
        void GetPropertyStoreWithCreateObject(int flags, IntPtr punk, [In] ref Guid riid, out IntPtr ppv);
        void GetPropertyStoreForKeys(IntPtr keys, uint cKeys, int flags, [In] ref Guid riid, out IntPtr ppv);
        void GetPropertyDescriptionList([In] ref PROPERTYKEY keyType, [In] ref Guid riid, out IntPtr ppv);
        void Update(IntPtr pbc);
        void GetProperty([In] ref PROPERTYKEY key, IntPtr ppropvar);
        void GetCLSID([In] ref PROPERTYKEY key, out Guid pclsid);
        void GetFileTime([In] ref PROPERTYKEY key, out long pft);
        void GetInt32([In] ref PROPERTYKEY key, out int pi);
        void GetString([In] ref PROPERTYKEY key, [MarshalAs(UnmanagedType.LPWStr)] out string ppsz);
        void GetUInt32([In] ref PROPERTYKEY key, out uint pui);
        void GetUInt64([In] ref PROPERTYKEY key, out ulong pull);
        void GetBool([In] ref PROPERTYKEY key, out int pf);
    }

    [ComImport, Guid("70629033-e363-4a28-a567-0db78006e6d7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IEnumShellItems
    {
        [PreserveSig] int Next(uint celt, [MarshalAs(UnmanagedType.Interface)] out IShellItem rgelt, out uint fetched);
        void Skip(uint celt);
        void Reset();
        void Clone(out IEnumShellItems ppenum);
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm);
    }

    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IFileOperation
    {
        void Advise(IFileOperationProgressSink pfops, out uint pdwCookie);
        void Unadvise(uint dwCookie);
        void SetOperationFlags(uint dwOperationFlags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string pszMessage);
        void SetProgressDialog(IntPtr popd);
        void SetProperties(IntPtr pproparray);
        void SetOwnerWindow(IntPtr hwndOwner);
        void ApplyPropertiesToItem(IShellItem psiItem);
        void ApplyPropertiesToItems(IntPtr punkItems);
        void RenameItem(IShellItem psiItem, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, IFileOperationProgressSink? pfopsItem);
        void RenameItems(IntPtr pUnkItems, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName);
        void MoveItem(IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName, IFileOperationProgressSink? pfopsItem);
        void MoveItems(IntPtr punkItems, IShellItem psiDestinationFolder);
        void CopyItem(IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszCopyName, IFileOperationProgressSink? pfopsItem);
        void CopyItems(IntPtr punkItems, IShellItem psiDestinationFolder);
        void DeleteItem(IShellItem psiItem, IFileOperationProgressSink? pfopsItem);
        void DeleteItems(IntPtr punkItems);
        void NewItem(IShellItem psiDestinationFolder, uint dwFileAttributes, [MarshalAs(UnmanagedType.LPWStr)] string pszName, [MarshalAs(UnmanagedType.LPWStr)] string? pszTemplateName, IFileOperationProgressSink? pfopsItem);
        void PerformOperations();
        [return: MarshalAs(UnmanagedType.Bool)] bool GetAnyOperationsAborted();
    }

    [ComImport, Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IFileOperationProgressSink
    {
        void StartOperations();
        void FinishOperations(int hrResult);
        void PreRenameItem(uint dwFlags, IShellItem psiItem, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName);
        void PostRenameItem(uint dwFlags, IShellItem psiItem, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, int hrRename, IShellItem psiNewlyCreated);
        void PreMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName);
        void PostMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, int hrMove, IShellItem psiNewlyCreated);
        void PreCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName);
        void PostCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, int hrCopy, IShellItem psiNewlyCreated);
        void PreDeleteItem(uint dwFlags, IShellItem psiItem);
        void PostDeleteItem(uint dwFlags, IShellItem psiItem, int hrDelete, IShellItem psiNewlyCreated);
        void PreNewItem(uint dwFlags, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName);
        void PostNewItem(uint dwFlags, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, [MarshalAs(UnmanagedType.LPWStr)] string pszTemplateName, uint dwFileAttributes, int hrNew, IShellItem psiNewItem);
        void UpdateProgress(uint iWorkTotal, uint iWorkSoFar);
        void ResetTimer();
        void PauseTimer();
        void ResumeTimer();
    }

    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellFolder
    {
        void ParseDisplayName(IntPtr hwnd, IntPtr pbc, [MarshalAs(UnmanagedType.LPWStr)] string name, ref uint eaten, out IntPtr ppidl, ref uint attrs);
        void EnumObjects(IntPtr hwnd, int flags, out IntPtr enumIDList);
        void BindToObject(IntPtr pidl, IntPtr pbc, [In] ref Guid riid, out IntPtr ppv);
        void BindToStorage(IntPtr pidl, IntPtr pbc, [In] ref Guid riid, out IntPtr ppv);
        [PreserveSig] int CompareIDs(IntPtr lParam, IntPtr pidl1, IntPtr pidl2);
        void CreateViewObject(IntPtr hwndOwner, [In] ref Guid riid, out IntPtr ppv);
        void GetAttributesOf(uint cidl, [In, MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl, ref uint rgfInOut);
        void GetUIObjectOf(IntPtr hwndOwner, uint cidl, [In, MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl, [In] ref Guid riid, IntPtr rgfReserved, out IntPtr ppv);
        void GetDisplayNameOf(IntPtr pidl, uint flags, IntPtr pName);
        void SetNameOf(IntPtr hwnd, IntPtr pidl, [MarshalAs(UnmanagedType.LPWStr)] string name, uint flags, out IntPtr ppidlOut);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct CMINVOKECOMMANDINFOEX
    {
        public int cbSize;
        public uint fMask;
        public IntPtr hwnd;
        public IntPtr lpVerb;
        public IntPtr lpParameters;
        public IntPtr lpDirectory;
        public int nShow;
        public uint dwHotKey;
        public IntPtr hIcon;
        public IntPtr lpTitle;
        public IntPtr lpVerbW;
        public IntPtr lpParametersW;
        public IntPtr lpDirectoryW;
        public IntPtr lpTitleW;
        public POINT ptInvoke;
    }

    [ComImport, Guid("000214e4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);
        [PreserveSig] int GetCommandString(UIntPtr idcmd, uint uflags, IntPtr reserved, IntPtr commandstring, int cch);
    }

    [ComImport, Guid("000214f4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IContextMenu2
    {
        [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);
        [PreserveSig] int GetCommandString(UIntPtr idcmd, uint uflags, IntPtr reserved, IntPtr commandstring, int cch);
        [PreserveSig] int HandleMenuMsg(uint uMsg, IntPtr wParam, IntPtr lParam);
    }

    [ComImport, Guid("bcfce0a0-ec17-11d0-8d10-00a0c90f2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IContextMenu3
    {
        [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);
        [PreserveSig] int GetCommandString(UIntPtr idcmd, uint uflags, IntPtr reserved, IntPtr commandstring, int cch);
        [PreserveSig] int HandleMenuMsg(uint uMsg, IntPtr wParam, IntPtr lParam);
        [PreserveSig] int HandleMenuMsg2(uint uMsg, IntPtr wParam, IntPtr lParam, out IntPtr plResult);
    }

    [ComImport, Guid("F04061AC-1659-4a3f-A954-775AA57FC083"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAssocHandler
    {
        void GetName([MarshalAs(UnmanagedType.LPWStr)] out string ppsz);
        void GetUIName([MarshalAs(UnmanagedType.LPWStr)] out string ppsz);
        void GetIconLocation([MarshalAs(UnmanagedType.LPWStr)] out string ppszPath, out int pIndex);
        [PreserveSig] int IsRecommended();
        void MakeDefault([MarshalAs(UnmanagedType.LPWStr)] string pszDescription);
        void Invoke(ComDataObject pdo);
        void CreateInvoker(ComDataObject pdo, out IntPtr ppInvoker);
    }

    [ComImport, Guid("973810ae-9599-4b88-9e4d-6ee98c9552da"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IEnumAssocHandlers
    {
        [PreserveSig] int Next(uint celt, [MarshalAs(UnmanagedType.Interface)] out IAssocHandler rgelt, out uint pceltFetched);
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellLinkW
    {
        [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    public static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, [In] ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItem ppv);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    public static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, [In] ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);
    [DllImport("shell32.dll", PreserveSig = false)]
    public static extern void SHCreateItemFromIDList(IntPtr pidl, [In] ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItem ppv);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern int SHParseDisplayName(string name, IntPtr pbc, out IntPtr ppidl, uint sfgaoIn, out uint psfgaoOut);
    [DllImport("shell32.dll")] public static extern int SHGetIDListFromObject([MarshalAs(UnmanagedType.IUnknown)] object punk, out IntPtr ppidl);
    [DllImport("shell32.dll")] public static extern int SHBindToParent(IntPtr pidl, [In] ref Guid riid, out IntPtr ppv, out IntPtr ppidlLast);
    [DllImport("shell32.dll")] public static extern int SHBindToObject(IntPtr psf, IntPtr pidl, IntPtr pbc, [In] ref Guid riid, out IntPtr ppv);
    [DllImport("shell32.dll")] public static extern uint ILGetSize(IntPtr pidl);
    [DllImport("shell32.dll")] public static extern void ILFree(IntPtr pidl);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    public static extern void SHAssocEnumHandlers(string pszExtra, int afFilter, out IEnumAssocHandlers ppEnumHandler);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint dwFlags);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO info);
    [DllImport("shell32.dll")] public static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHOpenWithDialog(IntPtr hwnd, ref OPENASINFO info);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    public static extern void SHGetKnownFolderPath([In] ref Guid rfid, uint flags, IntPtr token, out IntPtr path);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr SHGetFileInfo(string path, uint attrs, ref SHFILEINFO info, uint size, uint flags);
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] public static extern int StrCmpLogicalW(string a, string b);
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] public static extern int SHLoadIndirectString(string src, StringBuilder outBuf, int cch, IntPtr reserved);
    [DllImport("ole32.dll")] public static extern void CoTaskMemFree(IntPtr p);

    [DllImport("user32.dll")] public static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] public static extern bool DestroyMenu(IntPtr h);
    [DllImport("user32.dll")] public static extern uint TrackPopupMenuEx(IntPtr hmenu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);
    [DllImport("gdi32.dll")] public static extern int GetObject(IntPtr h, int size, out BITMAP bm);
    [DllImport("gdi32.dll")] public static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint lines, [Out] byte[] bits, ref BITMAPINFOHEADER bi, uint usage);
    [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);

    [StructLayout(LayoutKind.Sequential)] public struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct OPENASINFO { public string pcszFile; public string? pcszClass; public int oaifInFlags; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct SHFILEINFO
    {
        public IntPtr hIcon; public int iIcon; public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }
    [StructLayout(LayoutKind.Sequential)] public struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }
    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER { public int biSize, biWidth, biHeight; public ushort biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant; }

    public static string? TakeString(IntPtr p)
    {
        if (p == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUni(p); } finally { CoTaskMemFree(p); }
    }

    public static IShellItem? Item(string path)
    {
        try { var iid = IID_IShellItem; SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out IShellItem i); return i; }
        catch { return null; }
    }

    public static IShellItem? Item(byte[] pidl)
    {
        IntPtr p = ToPidl(pidl);
        try { var iid = IID_IShellItem; SHCreateItemFromIDList(p, ref iid, out var i); return i; }
        catch { return null; }
        finally { Marshal.FreeCoTaskMem(p); }
    }

    public static string? PathOf(IShellItem? item)
    {
        if (item == null) return null;
        try { item.GetDisplayName(SIGDN_FILESYSPATH, out IntPtr p); return TakeString(p); } catch { return null; }
    }

    public static byte[]? PidlOf(object shellObject)
    {
        if (SHGetIDListFromObject(shellObject, out IntPtr p) != 0 || p == IntPtr.Zero) return null;
        try { return FromPidl(p); } finally { ILFree(p); }
    }

    public static byte[]? PidlOf(string path)
    {
        if (SHParseDisplayName(path, IntPtr.Zero, out IntPtr p, 0, out _) != 0 || p == IntPtr.Zero) return null;
        try { return FromPidl(p); } finally { ILFree(p); }
    }

    public static byte[] FromPidl(IntPtr p)
    {
        int n = (int)ILGetSize(p);
        var b = new byte[n];
        Marshal.Copy(p, b, 0, n);
        return b;
    }

    /// <summary>Copie un PIDL en memoire non geree (a liberer avec Marshal.FreeCoTaskMem).</summary>
    public static IntPtr ToPidl(byte[] b)
    {
        IntPtr p = Marshal.AllocCoTaskMem(b.Length + 2);
        Marshal.Copy(b, 0, p, b.Length);
        Marshal.WriteInt16(p, b.Length, 0);
        return p;
    }

    public static BitmapSource? ToBitmap(IntPtr hbm)
    {
        if (GetObject(hbm, Marshal.SizeOf<BITMAP>(), out var bm) == 0) return null;
        int w = bm.bmWidth, h = Math.Abs(bm.bmHeight);
        if (w <= 0 || h <= 0 || w > 4096 || h > 4096) return null;
        var bi = new BITMAPINFOHEADER { biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        var bits = new byte[w * h * 4];
        IntPtr dc = GetDC(IntPtr.Zero);
        try { if (GetDIBits(dc, hbm, 0, (uint)h, bits, ref bi, 0) == 0) return null; }
        finally { ReleaseDC(IntPtr.Zero, dc); }
        bool hasAlpha = false;
        for (int i = 3; i < bits.Length; i += 4) if (bits[i] != 0) { hasAlpha = true; break; }
        var src = BitmapSource.Create(w, h, 96, 96, hasAlpha ? PixelFormats.Pbgra32 : PixelFormats.Bgr32, null, bits, w * 4);
        src.Freeze();
        return src;
    }
}

// =====================================================================================
//  Operations sur les fichiers (IFileOperation : progression, corbeille, conflits de Windows)
// =====================================================================================

/// <summary>Resultat d'une operation : utile pour selectionner les nouveaux elements et pour annuler (Ctrl+Z).</summary>
public sealed class FileOpResult
{
    public List<(string From, string To)> Moved { get; } = [];
    public List<(string From, string To)> Copied { get; } = [];
    /// <summary>Elements mis a la corbeille : chemin d'origine et chemin physique dans $Recycle.Bin.</summary>
    public List<(string Original, string? Recycled)> Recycled { get; } = [];
    public List<string> Deleted { get; } = [];
    public bool Aborted { get; set; }
    public string? Error { get; set; }
}

public static class FileOps
{
    private const uint FOF_SILENT = 0x4, FOF_RENAMEONCOLLISION = 0x8, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40,
        FOF_NOCONFIRMMKDIR = 0x200, FOF_WANTNUKEWARNING = 0x4000, FOFX_RECYCLEONDELETE = 0x80000, FOFX_SHOWELEVATIONPROMPT = 0x40000,
        FOFX_ADDUNDORECORD = 0x20000000;

    /// <summary>Copie des elements dans un dossier (meme dossier : « - Copie » comme l'Explorateur).</summary>
    public static Task<FileOpResult> CopyAsync(IntPtr owner, IReadOnlyList<string> sources, string destDir)
    {
        bool same = sources.Any(s => SameDir(Path.GetDirectoryName(s), destDir));
        uint flags = FOF_ALLOWUNDO | FOF_NOCONFIRMMKDIR | FOFX_SHOWELEVATIONPROMPT | FOFX_ADDUNDORECORD | (same ? FOF_RENAMEONCOLLISION : 0);
        return Run(owner, flags, (op, sink) =>
        {
            var dest = ShellApi.Item(destDir) ?? throw new IOException("Dossier de destination introuvable");
            foreach (var s in sources) if (ShellApi.Item(s) is { } it) op.CopyItem(it, dest, null, null);
        });
    }

    public static Task<FileOpResult> MoveAsync(IntPtr owner, IReadOnlyList<string> sources, string destDir)
    {
        var list = sources.Where(s => !SameDir(Path.GetDirectoryName(s), destDir)).ToList();
        if (list.Count == 0) return Task.FromResult(new FileOpResult());
        return Run(owner, FOF_ALLOWUNDO | FOF_NOCONFIRMMKDIR | FOFX_SHOWELEVATIONPROMPT | FOFX_ADDUNDORECORD, (op, sink) =>
        {
            var dest = ShellApi.Item(destDir) ?? throw new IOException("Dossier de destination introuvable");
            foreach (var s in list) if (ShellApi.Item(s) is { } it) op.MoveItem(it, dest, null, null);
        });
    }

    /// <summary>Deplace un element vers un dossier en lui donnant un nom (utilise par l'annulation).</summary>
    public static Task<FileOpResult> MoveAsAsync(IntPtr owner, IReadOnlyList<(string From, string ToPath)> moves) =>
        Run(owner, FOF_ALLOWUNDO | FOF_NOCONFIRMMKDIR | FOFX_SHOWELEVATIONPROMPT, (op, sink) =>
        {
            foreach (var (from, to) in moves)
                if (ShellApi.Item(from) is { } it && ShellApi.Item(Path.GetDirectoryName(to)!) is { } dest)
                    op.MoveItem(it, dest, Path.GetFileName(to), null);
        });

    /// <summary>Vers la corbeille (Windows demande confirmation seulement si la corbeille est impossible).</summary>
    public static Task<FileOpResult> RecycleAsync(IntPtr owner, IReadOnlyList<string> paths) =>
        Run(owner, FOF_ALLOWUNDO | FOFX_RECYCLEONDELETE | FOF_NOCONFIRMATION | FOF_WANTNUKEWARNING | FOFX_SHOWELEVATIONPROMPT | FOFX_ADDUNDORECORD, (op, sink) =>
        {
            foreach (var p in paths) if (ShellApi.Item(p) is { } it) op.DeleteItem(it, null);
        });

    /// <summary>Suppression definitive (la confirmation est demandee avant, par l'appelant).</summary>
    public static Task<FileOpResult> DeleteAsync(IntPtr owner, IReadOnlyList<string> paths) =>
        Run(owner, FOF_NOCONFIRMATION | FOFX_SHOWELEVATIONPROMPT, (op, sink) =>
        {
            foreach (var p in paths) if (ShellApi.Item(p) is { } it) op.DeleteItem(it, null);
        });

    private static bool SameDir(string? a, string? b) =>
        a != null && b != null && string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>Chaque operation tourne sur son propre fil STA : l'interface reste fluide, Windows affiche sa progression.</summary>
    private static Task<FileOpResult> Run(IntPtr owner, uint flags, Action<ShellApi.IFileOperation, Sink> fill)
    {
        var tcs = new TaskCompletionSource<FileOpResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = new Thread(() =>
        {
            var result = new FileOpResult();
            var sink = new Sink(result);
            ShellApi.IFileOperation? op = null;
            try
            {
                op = (ShellApi.IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(ShellApi.CLSID_FileOperation)!)!;
                op.SetOperationFlags(flags);
                if (owner != IntPtr.Zero) op.SetOwnerWindow(owner);
                op.Advise(sink, out uint cookie);
                fill(op, sink);
                try { op.PerformOperations(); }
                catch (COMException ex) when ((uint)ex.HResult == 0x80270000 || (uint)ex.HResult == 0x800704C7) { result.Aborted = true; } // COPYENGINE_E_USER_CANCELLED / ERROR_CANCELLED
                try { result.Aborted |= op.GetAnyOperationsAborted(); } catch { }
                try { op.Unadvise(cookie); } catch { }
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
                Log.Error("Operation sur les fichiers", ex);
            }
            finally { if (op != null) try { Marshal.FinalReleaseComObject(op); } catch { } }
            tcs.TrySetResult(result);
        }) { IsBackground = true, Name = "Wenexa fichiers" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return tcs.Task;
    }

    [ComVisible(true)]
    private sealed class Sink(FileOpResult r) : ShellApi.IFileOperationProgressSink
    {
        public void StartOperations() { }
        public void FinishOperations(int hrResult) { }
        public void PreRenameItem(uint f, ShellApi.IShellItem i, string n) { }
        public void PostRenameItem(uint f, ShellApi.IShellItem i, string n, int hr, ShellApi.IShellItem created) { }
        public void PreMoveItem(uint f, ShellApi.IShellItem i, ShellApi.IShellItem d, string n) { }
        public void PostMoveItem(uint f, ShellApi.IShellItem i, ShellApi.IShellItem d, string n, int hr, ShellApi.IShellItem created)
        {
            if (hr < 0) return;
            var from = ShellApi.PathOf(i); var to = ShellApi.PathOf(created);
            if (from != null && to != null) lock (r) r.Moved.Add((from, to));
        }
        public void PreCopyItem(uint f, ShellApi.IShellItem i, ShellApi.IShellItem d, string n) { }
        public void PostCopyItem(uint f, ShellApi.IShellItem i, ShellApi.IShellItem d, string n, int hr, ShellApi.IShellItem created)
        {
            if (hr < 0) return;
            var from = ShellApi.PathOf(i); var to = ShellApi.PathOf(created);
            if (from != null && to != null) lock (r) r.Copied.Add((from, to));
        }
        public void PreDeleteItem(uint f, ShellApi.IShellItem i) { }
        public void PostDeleteItem(uint f, ShellApi.IShellItem i, int hr, ShellApi.IShellItem created)
        {
            if (hr < 0) return;
            var p = ShellApi.PathOf(i);
            if (p == null) return;
            lock (r)
            {
                if (created != null) r.Recycled.Add((p, ShellApi.PathOf(created)));
                else r.Deleted.Add(p);
            }
        }
        public void PreNewItem(uint f, ShellApi.IShellItem d, string n) { }
        public void PostNewItem(uint f, ShellApi.IShellItem d, string n, string t, uint a, int hr, ShellApi.IShellItem i) { }
        public void UpdateProgress(uint total, uint done) { }
        public void ResetTimer() { }
        public void PauseTimer() { }
        public void ResumeTimer() { }
    }

    // ------------------------------------------------------------------ petites operations directes

    /// <summary>Renomme (sans fenetre de Windows). Renvoie le nouveau chemin, ou leve une exception lisible.</summary>
    public static string Rename(string path, string newName)
    {
        newName = newName.Trim();
        if (newName.Length == 0) throw new IOException("Le nom ne peut pas être vide.");
        if (newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new IOException("Un nom ne peut pas contenir \\ / : * ? \" < > |");
        if (newName.EndsWith('.') || newName.EndsWith(' ')) newName = newName.TrimEnd('.', ' ');
        var dir = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) ?? throw new IOException("Impossible de renommer ce dossier.");
        var target = Path.Combine(dir, newName);
        if (string.Equals(target, path, StringComparison.Ordinal)) return path;
        bool caseOnly = string.Equals(target, path, StringComparison.OrdinalIgnoreCase);
        bool isDir = Directory.Exists(path);
        if (!caseOnly && (File.Exists(target) || Directory.Exists(target))) throw new IOException($"« {newName} » existe déjà ici.");
        if (isDir)
        {
            if (caseOnly)
            {
                var tmp = Path.Combine(dir, newName + ".~wx" + Environment.TickCount64);
                Directory.Move(path, tmp);
                Directory.Move(tmp, target);
            }
            else Directory.Move(path, target);
        }
        else File.Move(path, target);
        return target;
    }

    public static string UniqueName(string dir, string baseName, string ext = "")
    {
        string p = Path.Combine(dir, baseName + ext);
        for (int i = 2; File.Exists(p) || Directory.Exists(p); i++) p = Path.Combine(dir, $"{baseName} ({i}){ext}");
        return p;
    }

    public static string NewFolder(string dir)
    {
        var p = UniqueName(dir, "Nouveau dossier");
        Directory.CreateDirectory(p);
        return p;
    }

    public static string NewTextFile(string dir)
    {
        var p = UniqueName(dir, "Nouveau document texte", ".txt");
        File.WriteAllBytes(p, []);
        return p;
    }

    // ------------------------------------------------------------------ ouvrir

    /// <summary>Ouvre un fichier avec son application par defaut (propose « Ouvrir avec » si aucune).</summary>
    public static void Open(string path, IntPtr owner)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) ?? "" });
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1155) { OpenWithDialog(path, owner); } // pas d'association
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { } // annule (UAC)
        catch (Exception ex) { Log.Error("Ouverture " + path, ex); throw; }
    }

    public static void OpenWithDialog(string path, IntPtr owner)
    {
        var info = new ShellApi.OPENASINFO { pcszFile = path, pcszClass = null, oaifInFlags = 0x1 | 0x2 | 0x4 }; // ALLOW_REGISTRATION | REGISTER_EXT | EXEC
        ShellApi.SHOpenWithDialog(owner, ref info);
    }

    /// <summary>Ouvre un dossier dans l'Explorateur de Windows (verbe « explore » : ne repasse jamais par Fichiers Wenexa).</summary>
    public static void OpenInExplorer(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "explore" }); }
        catch
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error("Explorateur " + path, ex); }
        }
    }

    /// <summary>Terminal configure (Apps.Terminal, wt.exe par defaut) ouvert dans ce dossier.</summary>
    public static void OpenTerminal(string dir)
    {
        string term = App.Config?.Apps.Terminal is { Length: > 0 } t ? Environment.ExpandEnvironmentVariables(t.Trim()) : "wt.exe";
        try
        {
            string exe = term, args = "";
            if (term.StartsWith('"')) { int e = term.IndexOf('"', 1); if (e > 0) { exe = term[1..e]; args = term[(e + 1)..].Trim(); } }
            else { int sp = term.IndexOf(' '); if (sp > 0 && !File.Exists(term)) { exe = term[..sp]; args = term[(sp + 1)..]; } }
            if (Path.GetFileNameWithoutExtension(exe).Equals("wt", StringComparison.OrdinalIgnoreCase))
                args = $"-d \"{dir.TrimEnd('\\')}{(dir.EndsWith(":\\") ? "\\" : "")}\" {args}".Trim();
            Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true, WorkingDirectory = dir });
        }
        catch (Exception ex)
        {
            Log.Error("Terminal dans " + dir, ex);
            try { Process.Start(new ProcessStartInfo("powershell.exe") { UseShellExecute = true, WorkingDirectory = dir }); } catch { }
        }
    }

    /// <summary>Feuille de proprietes de Windows (un ou plusieurs elements).</summary>
    public static void Properties(IntPtr owner, IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        if (!ShellMenu.InvokeVerb(owner, paths, "properties"))
            Log.Info("Proprietes indisponibles pour " + paths[0]);
    }

    // ------------------------------------------------------------------ infos

    private static readonly Dictionary<string, string> TypeNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Nom du type (« Document texte »...), d'apres l'extension (rapide, mis en cache).</summary>
    public static string TypeName(string ext, bool dir)
    {
        if (dir) return "Dossier de fichiers";
        string key = ext.Length == 0 ? "." : ext;
        lock (TypeNames) if (TypeNames.TryGetValue(key, out var n)) return n;
        string name = "";
        try
        {
            var info = new ShellApi.SHFILEINFO();
            ShellApi.SHGetFileInfo("x" + ext, 0x80, ref info, (uint)Marshal.SizeOf<ShellApi.SHFILEINFO>(), 0x400 | 0x10); // TYPENAME | USEFILEATTRIBUTES
            name = info.szTypeName ?? "";
        }
        catch { }
        if (name.Length == 0) name = ext.Length > 1 ? "Fichier " + ext[1..].ToUpperInvariant() : "Fichier";
        lock (TypeNames) TypeNames[key] = name;
        return name;
    }

    /// <summary>Nom affiche par Windows (dossiers localises : « Téléchargements », lecteurs...).</summary>
    public static string? DisplayName(string path)
    {
        try
        {
            var info = new ShellApi.SHFILEINFO();
            if (ShellApi.SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<ShellApi.SHFILEINFO>(), 0x200) == IntPtr.Zero) return null;
            return string.IsNullOrEmpty(info.szDisplayName) ? null : info.szDisplayName;
        }
        catch { return null; }
    }

    public static int CompareNatural(string a, string b) => ShellApi.StrCmpLogicalW(a, b);

    /// <summary>Cible d'un raccourci .lnk (null si ce n'est pas un chemin).</summary>
    public static string? ShortcutTarget(string lnk)
    {
        object? obj = null;
        try
        {
            obj = Activator.CreateInstance(Type.GetTypeFromCLSID(ShellApi.CLSID_ShellLink)!);
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)obj!).Load(lnk, 0);
            var sb = new StringBuilder(1024);
            if (((ShellApi.IShellLinkW)obj).GetPath(sb, sb.Capacity, IntPtr.Zero, 0) != 0) return null;
            var s = sb.ToString();
            return s.Length == 0 ? null : s;
        }
        catch { return null; }
        finally { if (obj != null) try { Marshal.ReleaseComObject(obj); } catch { } }
    }

    public static string? KnownFolder(Guid id)
    {
        try { ShellApi.SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out IntPtr p); return ShellApi.TakeString(p); }
        catch { return null; }
    }

    public static string Downloads => KnownFolder(new Guid("374DE290-123F-4565-9164-39C4925E467B"))
                                      ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    public static string HumanSize(long bytes)
    {
        var fr = System.Globalization.CultureInfo.GetCultureInfo("fr-FR");
        if (bytes < 1024) return bytes + " o";
        string[] u = ["Ko", "Mo", "Go", "To", "Po"];
        double v = bytes;
        int i = -1;
        do { v /= 1024; i++; } while (v >= 1024 && i < u.Length - 1);
        return v.ToString(v < 10 ? "0.#" : "0", fr) + " " + u[i];
    }
}

// =====================================================================================
//  Presse-papiers compatible avec l'Explorateur (CF_HDROP + Preferred DropEffect)
// =====================================================================================

public static class FileClipboard
{
    private const int DROPEFFECT_COPY = 1, DROPEFFECT_MOVE = 2, DROPEFFECT_LINK = 4;

    public static void Set(IReadOnlyList<string> paths, bool cut)
    {
        if (paths.Count == 0) return;
        var data = new DataObject();
        var list = new StringCollection();
        foreach (var p in paths) list.Add(p);
        data.SetFileDropList(list);
        data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(cut ? DROPEFFECT_MOVE : DROPEFFECT_COPY | DROPEFFECT_LINK)));
        for (int i = 0; i < 5; i++)
        {
            try { Clipboard.SetDataObject(data, true); return; }
            catch (COMException) { Thread.Sleep(40); } // presse-papiers occupe par une autre appli
        }
    }

    /// <summary>Fichiers du presse-papiers et s'il s'agit d'un « couper ».</summary>
    public static (List<string> Paths, bool Cut) Get()
    {
        try
        {
            if (!Clipboard.ContainsFileDropList()) return ([], false);
            var paths = Clipboard.GetFileDropList().Cast<string>().ToList();
            bool cut = false;
            if (Clipboard.GetData("Preferred DropEffect") is MemoryStream ms && ms.Length >= 4)
            {
                var b = new byte[4];
                ms.Position = 0;
                ms.ReadExactly(b, 0, 4);
                cut = (BitConverter.ToInt32(b, 0) & DROPEFFECT_MOVE) != 0;
            }
            return (paths, cut);
        }
        catch { return ([], false); }
    }

    public static bool HasFiles() { try { return Clipboard.ContainsFileDropList(); } catch { return false; } }

    public static void Clear() { try { Clipboard.Clear(); } catch { } }
}

// =====================================================================================
//  Menu contextuel natif de Windows (IContextMenu) : extensions 7-Zip, Git, etc.
// =====================================================================================

public static class ShellMenu
{
    private const uint CMF_NORMAL = 0, CMF_EXTENDEDVERBS = 0x100, CMF_CANRENAME = 0x10;
    private const uint TPM_RETURNCMD = 0x100, TPM_RIGHTBUTTON = 0x2;
    private const uint CMIC_MASK_UNICODE = 0x4000, CMIC_MASK_PTINVOKE = 0x20000000, CMIC_MASK_FLAG_NO_UI = 0x400, CMIC_MASK_ASYNCOK = 0x100000;
    private const uint FirstId = 1, LastId = 0x7FFF;

    private static ShellApi.IContextMenu2? _cm2;
    private static ShellApi.IContextMenu3? _cm3;

    /// <summary>A appeler depuis le WndProc de la fenetre qui affiche le menu (sous-menus « Envoyer vers », « Ouvrir avec »...).</summary>
    public static IntPtr HandleMessage(int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        const int WM_INITMENUPOPUP = 0x117, WM_DRAWITEM = 0x2B, WM_MEASUREITEM = 0x2C, WM_MENUCHAR = 0x120;
        if (msg is not (WM_INITMENUPOPUP or WM_DRAWITEM or WM_MEASUREITEM or WM_MENUCHAR)) return IntPtr.Zero;
        try
        {
            if (_cm3 != null && _cm3.HandleMenuMsg2((uint)msg, w, l, out IntPtr res) == 0) { handled = true; return res; }
            if (_cm2 != null && _cm2.HandleMenuMsg((uint)msg, w, l) == 0) { handled = true; return IntPtr.Zero; }
        }
        catch { }
        return IntPtr.Zero;
    }

    /// <summary>
    /// Affiche le menu natif pour ces elements (chemins ou PIDL absolus) au point d'ecran donne.
    /// Renvoie le verbe choisi s'il doit etre traite par l'appelant (« rename »), sinon null.
    /// </summary>
    public static string? Show(IntPtr hwnd, IReadOnlyList<string> paths, Point screen, bool extended)
    {
        var pidls = paths.Select(ShellApi.PidlOf).Where(p => p != null).Cast<byte[]>().ToList();
        return ShowPidls(hwnd, pidls, screen, extended);
    }

    public static string? ShowPidls(IntPtr hwnd, IReadOnlyList<byte[]> pidls, Point screen, bool extended)
    {
        if (pidls.Count == 0) return null;
        var menu = Build(hwnd, pidls, out var cleanup);
        if (menu == null) { cleanup(); return null; }
        return Track(hwnd, menu, screen, extended, cleanup);
    }

    /// <summary>Menu natif du fond d'un dossier (Nouveau, Affichage, extensions...).</summary>
    public static void ShowBackground(IntPtr hwnd, string folder, Point screen)
    {
        var pidl = ShellApi.PidlOf(folder);
        if (pidl == null) return;
        IntPtr abs = ShellApi.ToPidl(pidl), psfPtr = IntPtr.Zero, cmPtr = IntPtr.Zero;
        try
        {
            var iid = ShellApi.IID_IShellFolder;
            if (ShellApi.SHBindToObject(IntPtr.Zero, abs, IntPtr.Zero, ref iid, out psfPtr) != 0 || psfPtr == IntPtr.Zero) return;
            var psf = (ShellApi.IShellFolder)Marshal.GetObjectForIUnknown(psfPtr);
            var cmIid = ShellApi.IID_IContextMenu;
            psf.CreateViewObject(hwnd, ref cmIid, out cmPtr);
            var cm = (ShellApi.IContextMenu)Marshal.GetObjectForIUnknown(cmPtr);
            Track(hwnd, cm, screen, false, () => { });
            Marshal.ReleaseComObject(cm);
            Marshal.ReleaseComObject(psf);
        }
        catch (Exception ex) { Log.Error("Menu natif du dossier", ex); }
        finally
        {
            if (cmPtr != IntPtr.Zero) Marshal.Release(cmPtr);
            if (psfPtr != IntPtr.Zero) Marshal.Release(psfPtr);
            Marshal.FreeCoTaskMem(abs);
        }
    }

    /// <summary>Execute un verbe (« properties », « undelete », « delete »...) sans afficher de menu.</summary>
    public static bool InvokeVerb(IntPtr hwnd, IReadOnlyList<string> paths, string verb, bool noUi = false)
    {
        var pidls = paths.Select(ShellApi.PidlOf).Where(p => p != null).Cast<byte[]>().ToList();
        return InvokeVerbPidls(hwnd, pidls, verb, noUi);
    }

    public static bool InvokeVerbPidls(IntPtr hwnd, IReadOnlyList<byte[]> pidls, string verb, bool noUi = false)
    {
        if (pidls.Count == 0) return false;
        var cm = Build(hwnd, pidls, out var cleanup);
        if (cm == null) { cleanup(); return false; }
        IntPtr hmenu = ShellApi.CreatePopupMenu();
        IntPtr a = Marshal.StringToHGlobalAnsi(verb), w = Marshal.StringToHGlobalUni(verb);
        try
        {
            cm.QueryContextMenu(hmenu, 0, FirstId, LastId, CMF_NORMAL);
            var info = new ShellApi.CMINVOKECOMMANDINFOEX
            {
                cbSize = Marshal.SizeOf<ShellApi.CMINVOKECOMMANDINFOEX>(),
                fMask = CMIC_MASK_UNICODE | (noUi ? CMIC_MASK_FLAG_NO_UI : 0),
                hwnd = hwnd, lpVerb = a, lpVerbW = w, nShow = 1,
            };
            return cm.InvokeCommand(ref info) == 0;
        }
        catch (Exception ex) { Log.Error("Verbe " + verb, ex); return false; }
        finally
        {
            Marshal.FreeHGlobal(a); Marshal.FreeHGlobal(w);
            ShellApi.DestroyMenu(hmenu);
            try { Marshal.ReleaseComObject(cm); } catch { }
            cleanup();
        }
    }

    private static ShellApi.IContextMenu? Build(IntPtr hwnd, IReadOnlyList<byte[]> pidls, out Action cleanup)
    {
        var abs = pidls.Select(ShellApi.ToPidl).ToList();
        IntPtr parentPtr = IntPtr.Zero;
        cleanup = () =>
        {
            if (parentPtr != IntPtr.Zero) Marshal.Release(parentPtr);
            foreach (var p in abs) Marshal.FreeCoTaskMem(p);
        };
        try
        {
            var iid = ShellApi.IID_IShellFolder;
            if (ShellApi.SHBindToParent(abs[0], ref iid, out parentPtr, out _) != 0 || parentPtr == IntPtr.Zero) return null;
            var parent = (ShellApi.IShellFolder)Marshal.GetObjectForIUnknown(parentPtr);
            // tous les elements doivent avoir le meme parent (l'appelant ne donne que ceux d'un meme dossier)
            var children = new List<IntPtr>();
            foreach (var p in abs)
            {
                if (ShellApi.SHBindToParent(p, ref iid, out IntPtr other, out IntPtr last) != 0) continue;
                Marshal.Release(other);
                children.Add(last);
            }
            if (children.Count == 0) return null;
            var cmIid = ShellApi.IID_IContextMenu;
            parent.GetUIObjectOf(hwnd, (uint)children.Count, children.ToArray(), ref cmIid, IntPtr.Zero, out IntPtr cmPtr);
            var cm = (ShellApi.IContextMenu)Marshal.GetObjectForIUnknown(cmPtr);
            Marshal.Release(cmPtr);
            return cm;
        }
        catch (Exception ex) { Log.Error("Menu natif", ex); return null; }
    }

    private static string? Track(IntPtr hwnd, ShellApi.IContextMenu cm, Point screen, bool extended, Action cleanup)
    {
        IntPtr hmenu = ShellApi.CreatePopupMenu();
        string? verbOut = null;
        try
        {
            cm.QueryContextMenu(hmenu, 0, FirstId, LastId, CMF_NORMAL | CMF_CANRENAME | (extended ? CMF_EXTENDEDVERBS : 0));
            _cm2 = cm as ShellApi.IContextMenu2;
            _cm3 = cm as ShellApi.IContextMenu3;
            uint id = ShellApi.TrackPopupMenuEx(hmenu, TPM_RETURNCMD | TPM_RIGHTBUTTON, (int)screen.X, (int)screen.Y, hwnd, IntPtr.Zero);
            _cm2 = null; _cm3 = null;
            if (id < FirstId) return null;
            string verb = Verb(cm, id - FirstId);
            if (verb.Equals("rename", StringComparison.OrdinalIgnoreCase)) return "rename"; // renommage en place chez nous
            var info = new ShellApi.CMINVOKECOMMANDINFOEX
            {
                cbSize = Marshal.SizeOf<ShellApi.CMINVOKECOMMANDINFOEX>(),
                fMask = CMIC_MASK_UNICODE | CMIC_MASK_PTINVOKE | CMIC_MASK_ASYNCOK,
                hwnd = hwnd,
                lpVerb = (IntPtr)(id - FirstId),
                lpVerbW = (IntPtr)(id - FirstId),
                nShow = 1,
                ptInvoke = new ShellApi.POINT { X = (int)screen.X, Y = (int)screen.Y },
            };
            int hr = cm.InvokeCommand(ref info);
            if (hr != 0) Log.Info($"Menu natif : commande {verb} -> 0x{hr:X8}");
            verbOut = verb.Length > 0 ? verb : null;
            return verbOut is "delete" or "cut" or "paste" ? verbOut : null;
        }
        catch (Exception ex) { Log.Error("Menu natif", ex); return null; }
        finally
        {
            _cm2 = null; _cm3 = null;
            ShellApi.DestroyMenu(hmenu);
            cleanup();
        }
    }

    private static string Verb(ShellApi.IContextMenu cm, uint offset)
    {
        IntPtr buf = Marshal.AllocHGlobal(1024);
        try
        {
            Marshal.WriteInt16(buf, 0);
            if (cm.GetCommandString((UIntPtr)offset, 4 /* GCS_VERBW */, IntPtr.Zero, buf, 500) == 0) return Marshal.PtrToStringUni(buf) ?? "";
        }
        catch { }
        finally { Marshal.FreeHGlobal(buf); }
        return "";
    }
}

// =====================================================================================
//  « Ouvrir avec » : applications proposees par Windows pour une extension
// =====================================================================================

public sealed record OpenWithApp(string Name, string? IconPath, object Handler);

public static class OpenWith
{
    public static List<OpenWithApp> For(string ext)
    {
        var list = new List<OpenWithApp>();
        if (string.IsNullOrEmpty(ext)) return list;
        try
        {
            ShellApi.SHAssocEnumHandlers(ext, 1 /* ASSOC_FILTER_RECOMMENDED */, out var e);
            while (e.Next(1, out var h, out uint n) == 0 && n == 1)
            {
                try
                {
                    h.GetUIName(out string name);
                    string? icon = null;
                    try { h.GetIconLocation(out string ip, out _); icon = ip; } catch { }
                    if (icon != null && icon.StartsWith('@'))
                    {
                        var sb = new StringBuilder(1024);
                        icon = ShellApi.SHLoadIndirectString(icon, sb, sb.Capacity, IntPtr.Zero) == 0 ? sb.ToString() : null;
                    }
                    if (!string.IsNullOrWhiteSpace(name) && list.All(a => a.Name != name)) list.Add(new OpenWithApp(name, icon, h));
                }
                catch { }
                if (list.Count >= 12) break;
            }
        }
        catch (Exception ex) { Log.Error("Ouvrir avec " + ext, ex); }
        return list;
    }

    public static void Invoke(OpenWithApp app, IReadOnlyList<string> paths)
    {
        if (app.Handler is not ShellApi.IAssocHandler h) return;
        foreach (var path in paths)
        {
            IntPtr doPtr = IntPtr.Zero;
            try
            {
                var item = ShellApi.Item(path);
                if (item == null) continue;
                var bhid = ShellApi.BHID_DataObject; var iid = ShellApi.IID_IDataObject;
                item.BindToHandler(IntPtr.Zero, ref bhid, ref iid, out doPtr);
                var data = (ComDataObject)Marshal.GetObjectForIUnknown(doPtr);
                h.Invoke(data);
            }
            catch (Exception ex) { Log.Error("Ouvrir avec " + app.Name, ex); }
            finally { if (doPtr != IntPtr.Zero) Marshal.Release(doPtr); }
        }
    }
}

// =====================================================================================
//  Corbeille
// =====================================================================================

public sealed record TrashEntry(string Name, string PhysicalPath, string OriginalFolder, DateTime Deleted, long Size, bool IsFolder, byte[] Pidl);

public static class RecycleBin
{
    private static readonly Guid RecycleProps = new("9B174B33-40FF-11D2-A27E-00C04FC30871");
    private static readonly Guid SizeProps = new("B725F130-47EF-101A-A5F1-02608C9EEBAC");

    public static List<TrashEntry> List(CancellationToken ct = default)
    {
        var list = new List<TrashEntry>();
        IntPtr enumPtr = IntPtr.Zero;
        try
        {
            var bin = ShellApi.Item("shell:RecycleBinFolder");
            if (bin == null) return list;
            var bhid = ShellApi.BHID_EnumItems; var iid = ShellApi.IID_IEnumShellItems;
            bin.BindToHandler(IntPtr.Zero, ref bhid, ref iid, out enumPtr);
            var e = (ShellApi.IEnumShellItems)Marshal.GetObjectForIUnknown(enumPtr);
            var kFrom = new ShellApi.PROPERTYKEY(RecycleProps, 2);
            var kDate = new ShellApi.PROPERTYKEY(RecycleProps, 3);
            var kSize = new ShellApi.PROPERTYKEY(SizeProps, 12);
            while (!ct.IsCancellationRequested && e.Next(1, out var item, out uint n) == 0 && n == 1)
            {
                try
                {
                    item.GetDisplayName(ShellApi.SIGDN_NORMALDISPLAY, out IntPtr pn);
                    string display = ShellApi.TakeString(pn) ?? "?";
                    // selon la version de Windows, le nom affiche est le chemin d'origine complet
                    string name = display.Contains('\\') ? Path.GetFileName(display) : display;
                    string phys = ShellApi.PathOf(item) ?? "";
                    item.GetAttributes(ShellApi.SFGAO_FOLDER, out uint attrs);
                    bool folder = (attrs & ShellApi.SFGAO_FOLDER) != 0 && Directory.Exists(phys);
                    string from = ""; DateTime when = DateTime.MinValue; long size = 0;
                    if (item is ShellApi.IShellItem2 i2)
                    {
                        try { i2.GetString(ref kFrom, out from); } catch { }
                        try { i2.GetFileTime(ref kDate, out long ft); when = DateTime.FromFileTime(ft); } catch { }
                        try { i2.GetUInt64(ref kSize, out ulong s); size = (long)s; } catch { }
                    }
                    if (string.IsNullOrEmpty(from) && display.Contains('\\')) from = Path.GetDirectoryName(display) ?? "";
                    if (size == 0 && !folder && File.Exists(phys)) try { size = new FileInfo(phys).Length; } catch { }
                    // le nom affiche masque parfois l'extension : on la reprend du fichier physique
                    string ext = Path.GetExtension(phys);
                    if (!folder && ext.Length > 0 && !name.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) name += ext;
                    var pidl = ShellApi.PidlOf(item);
                    if (pidl != null) list.Add(new TrashEntry(name, phys, from ?? "", when, size, folder, pidl));
                }
                catch { }
                finally { Marshal.ReleaseComObject(item); }
            }
            Marshal.ReleaseComObject(e);
        }
        catch (Exception ex) { Log.Error("Corbeille", ex); }
        finally { if (enumPtr != IntPtr.Zero) Marshal.Release(enumPtr); }
        return list;
    }

    public static bool Restore(IntPtr hwnd, IReadOnlyList<byte[]> pidls) => ShellMenu.InvokeVerbPidls(hwnd, pidls, "undelete", noUi: true);

    /// <summary>Restaure des elements d'apres leur chemin physique dans $Recycle.Bin (annulation d'une suppression).</summary>
    public static int RestorePhysical(IntPtr hwnd, IReadOnlyCollection<string> recycledPaths)
    {
        var set = new HashSet<string>(recycledPaths, StringComparer.OrdinalIgnoreCase);
        var pidls = List().Where(e => set.Contains(e.PhysicalPath)).Select(e => e.Pidl).ToList();
        return pidls.Count > 0 && Restore(hwnd, pidls) ? pidls.Count : 0;
    }

    public static bool DeleteForever(IntPtr hwnd, IReadOnlyList<byte[]> pidls) => ShellMenu.InvokeVerbPidls(hwnd, pidls, "delete", noUi: true);

    /// <summary>Vide la corbeille (sans la confirmation de Windows : l'appelant a deja demande).</summary>
    public static void Empty(IntPtr hwnd) => ShellApi.SHEmptyRecycleBin(hwnd, null, 0x1 /* NOCONFIRMATION */);

    /// <summary>Nombre d'elements et taille totale (-1 si inconnu).</summary>
    public static (long Count, long Size) Query()
    {
        var info = new ShellApi.SHQUERYRBINFO { cbSize = Marshal.SizeOf<ShellApi.SHQUERYRBINFO>() };
        return ShellApi.SHQueryRecycleBin(null, ref info) == 0 ? (info.i64NumItems, info.i64Size) : (-1, -1);
    }
}

// =====================================================================================
//  Fichiers Wenexa par defaut pour les dossiers (reversible, avec sauvegarde)
// =====================================================================================

/// <summary>
/// Fait ouvrir les dossiers et les lecteurs par Fichiers Wenexa au lieu de l'Explorateur
/// (HKCU\Software\Classes\Directory\shell et Drive\shell, verbe par defaut « WenexaFiles »).
/// Les valeurs precedentes sont sauvegardees dans %AppData%\WenexaShell\files-default-backup.json.
/// Les dossiers virtuels (Ce PC, Panneau de configuration...) restent a l'Explorateur.
/// </summary>
public static class FileManagerDefault
{
    private const string Verb = "WenexaFiles";
    private static readonly string[] Classes = ["Directory", "Drive"];
    private static string BackupFile => Path.Combine(Paths.ConfigDir, "files-default-backup.json");

    public static bool IsSet()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Directory\shell");
            return string.Equals(k?.GetValue(null) as string, Verb, StringComparison.Ordinal);
        }
        catch { return false; }
    }

    /// <summary>Commande enregistree : « "WenexaShell.exe" msg files.open "%1" ».</summary>
    public static string CommandLine(string exe) => $"\"{exe}\" msg files.open \"%1\"";

    public static void Set(bool enable, string? exePath = null)
    {
        exePath ??= Environment.ProcessPath ?? throw new InvalidOperationException("Chemin de WenexaShell.exe inconnu");
        if (enable)
        {
            var backup = new Dictionary<string, string?>();
            if (File.Exists(BackupFile))
                try { backup = JsonSerializer.Deserialize<Dictionary<string, string?>>(File.ReadAllText(BackupFile)) ?? backup; } catch { }
            foreach (var cls in Classes)
            {
                using var shell = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{cls}\shell");
                var prev = shell.GetValue(null) as string;
                if (!backup.ContainsKey(cls) && prev != Verb) backup[cls] = prev; // on garde la toute premiere valeur
                using (var v = shell.CreateSubKey(Verb))
                {
                    v.SetValue(null, "Ouvrir dans Fichiers Wenexa");
                    v.SetValue("Icon", $"\"{exePath}\",0");
                    using var cmd = v.CreateSubKey("command");
                    cmd.SetValue(null, CommandLine(exePath));
                }
                shell.SetValue(null, Verb);
            }
            Directory.CreateDirectory(Paths.ConfigDir);
            File.WriteAllText(BackupFile, JsonSerializer.Serialize(backup));
        }
        else
        {
            Dictionary<string, string?> backup = new();
            if (File.Exists(BackupFile))
                try { backup = JsonSerializer.Deserialize<Dictionary<string, string?>>(File.ReadAllText(BackupFile)) ?? backup; } catch { }
            foreach (var cls in Classes)
            {
                using var shell = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{cls}\shell", writable: true);
                if (shell == null) continue;
                if (string.Equals(shell.GetValue(null) as string, Verb, StringComparison.Ordinal))
                {
                    if (backup.TryGetValue(cls, out var prev) && !string.IsNullOrEmpty(prev)) shell.SetValue(null, prev);
                    else shell.DeleteValue("", throwOnMissingValue: false);
                }
                try { shell.DeleteSubKeyTree(Verb, throwOnMissingSubKey: false); } catch { }
            }
            try { File.Delete(BackupFile); } catch { }
        }
        ShellApi.SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>
    /// Chemin recu de la ligne de commande : « "C:\" » arrive en « C:" » (antislash + guillemet),
    /// on remet donc les lecteurs d'aplomb et on retire les guillemets.
    /// </summary>
    public static string NormalizeArg(string arg)
    {
        var p = arg.Trim().Trim('"').Trim();
        if (p.Length == 2 && p[1] == ':') p += "\\";
        return p;
    }
}
