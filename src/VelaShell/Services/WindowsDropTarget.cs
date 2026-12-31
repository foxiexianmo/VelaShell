using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using VelaShell.Core.Logging;

namespace VelaShell.Services;

/// <summary>只接管明确命中桌面或资源管理器文件列表背景的复制。图标、导航树和虚拟文件夹交给 Shell。</summary>
[SupportedOSPlatform("windows")]
internal static partial class WindowsDropTarget
{
    private static readonly ILogger Log = AppLog.For("RemoteDragOut");
    private static int _resolving;

    internal static bool HitsWindow(nint window, int x, int y) =>
        GetAncestor(WindowFromPoint(new(x, y)), 2) == window;

    internal static string? Resolve(nint target)
    {
        if (!GetCursorPos(out var point)) return null;
        nint hit = WindowFromPoint(point);
        nint view = Ancestor(hit, "SHELLDLL_DefView");
        if (view == 0 || target == 0 || (target != hit && !IsChild(target, hit))) return null;
        nint root = GetAncestor(view, 2);
        string kind = ClassName(root);
        if (kind is not ("Progman" or "WorkerW" or "CabinetWClass" or "ExploreWClass")) return null;

        // OLE 的 QueryContinueDrag 需要同步返回。限制跨进程查询时间，不让失去响应的窗口卡住拖动。
        if (Interlocked.Exchange(ref _resolving, 1) != 0) return null;
        var lookup = Task.Run(() =>
        {
            try
            {
                if (!IsBackground(point)) return null;
                if (kind is "Progman" or "WorkerW")
                {
                    GetWindowThreadProcessId(GetShellWindow(), out uint shell);
                    GetWindowThreadProcessId(view, out uint owner);
                    return shell != 0 && shell == owner ? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory) : null;
                }
                var path = ExplorerPath(view);
                return Directory.Exists(path) ? path : null;
            }
            catch (Exception ex)
            {
                Log.LogDebug("Using Shell drop handling: {Error}", ex.Message);
                return null;
            }
            finally { Volatile.Write(ref _resolving, 0); }
        });
        if (!lookup.Wait(500) || lookup.Result is not { Length: > 0 } path ||
            !Path.IsPathFullyQualified(path) || !GetCursorPos(out var now) ||
            now.X != point.X || now.Y != point.Y || WindowFromPoint(now) != hit) return null;
        return path;
    }

    internal static string? ExplorerPath(nint view)
    {
        // 同一顶层 HWND 可能有多个标签。部分 Shell 窗口没有可用的 IDispatch 属性，直接查询视图。
        var windows = (IShellWindows)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"), true)!)!;
        try
        {
            int count = windows.GetCount();
            for (int i = 0; i < count; i++)
            {
                object? window = windows.Item(i);
                if (window is null) continue;
                try
                {
                    if (window is IServiceProvider provider && PathForView(provider, view) is { } path) return path;
                }
                catch (COMException) { /* 窗口可能已关闭。 */ }
                finally { Marshal.ReleaseComObject(window); }
            }
            return null;
        }
        finally { Marshal.ReleaseComObject(windows); }
    }

    private static unsafe string? PathForView(IServiceProvider window, nint view)
    {
        Guid service = new("4C96BE40-915C-11CF-99D3-00AA004AE837"), browserId = new("000214E2-0000-0000-C000-000000000046");
        if (window.QueryService(in service, in browserId, out nint browser) < 0 || browser == 0) return null;
        try
        {
            // IShellBrowser::QueryActiveShellView，随后 IOleWindow::GetWindow (ShObjIdl_core.h)。
            var query = (delegate* unmanaged[Stdcall]<nint, nint*, int>)(*(nint**)browser)[15];
            nint active = 0;
            if (query(browser, &active) < 0 || active == 0) return null;
            try
            {
                var getWindow = (delegate* unmanaged[Stdcall]<nint, nint*, int>)(*(nint**)active)[3];
                nint hwnd = 0;
                if (getWindow(active, &hwnd) < 0 || hwnd != view) return null;
                Guid iid = new("CDE725B0-CCC9-4519-917E-325D72FAB4CE");
                if (Marshal.QueryInterface(active, in iid, out nint folderView) < 0) return null;
                try { return FolderPath(folderView); }
                finally { Marshal.Release(folderView); }
            }
            finally { Marshal.Release(active); }
        }
        finally { Marshal.Release(browser); }
    }

    internal static unsafe string? FolderPath(nint folderView)
    {
        // IFolderView::GetFolder(IPersistFolder2) → GetCurFolder。虚拟目录没有文件系统路径。
        var getFolder = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)(*(nint**)folderView)[5];
        Guid iid = new("1AC3D9F0-175C-11D1-95BE-00609797EA4F");
        nint folder = 0;
        if (getFolder(folderView, &iid, &folder) < 0 || folder == 0) return null;
        try
        {
            var getId = (delegate* unmanaged[Stdcall]<nint, nint*, int>)(*(nint**)folder)[5];
            nint id = 0;
            if (getId(folder, &id) < 0 || id == 0) return null;
            try
            {
                char* path = stackalloc char[1024];
                return SHGetPathFromIDListEx(id, path, 1024, 0) ? new string(path) : null;
            }
            finally { Marshal.FreeCoTaskMem(id); }
        }
        finally { Marshal.Release(folder); }
    }

    internal static bool IsBackground(Point point)
    {
        var automation = (IAutomation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("FF48DBA4-60EF-4201-AA87-54103EEF594E"), true)!)!;
        try
        {
            var element = automation.ElementFromPoint(point);
            try
            {
                // UIA_ControlTypePropertyId: List 或 DataGrid。命中子项时不能假定落点是父目录。
                return element.GetCurrentPropertyValue(30003) is 50008 or 50028;
            }
            finally { Marshal.ReleaseComObject(element); }
        }
        finally { Marshal.ReleaseComObject(automation); }
    }

    private static nint Ancestor(nint child, string name)
    {
        for (nint current = child; current != 0; current = GetAncestor(current, 1))
            if (ClassName(current) == name) return current;
        return 0;
    }

    private static unsafe string ClassName(nint hwnd)
    {
        char* buffer = stackalloc char[128];
        int count = GetClassName(hwnd, buffer, 128);
        return new string(buffer, 0, count);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct Point(int x, int y)
    {
        internal readonly int X = x, Y = y;
    }

    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IShellWindows
    {
        int GetCount();
        [return: MarshalAs(UnmanagedType.IDispatch)] object? Item([MarshalAs(UnmanagedType.Struct)] object index);
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        [PreserveSig] int QueryService(in Guid service, in Guid iid, out nint value);
    }

    // UIAutomationClient.h 中按接口顺序保留前置槽位，只调用下面两个方法。
    [ComImport, Guid("30CBE57D-D9D0-452A-AB13-7AC5AC4825EE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAutomation
    {
        void CompareElements();
        void CompareRuntimeIds();
        void GetRootElement();
        void ElementFromHandle();
        IElement ElementFromPoint(Point point);
    }

    [ComImport, Guid("D22108AA-8AC5-49A5-837B-37BBB3D7591E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IElement
    {
        void SetFocus();
        void GetRuntimeId();
        void FindFirst();
        void FindAll();
        void FindFirstBuildCache();
        void FindAllBuildCache();
        void BuildUpdatedCache();
        [return: MarshalAs(UnmanagedType.Struct)] object GetCurrentPropertyValue(int property);
    }

    [LibraryImport("shell32.dll", EntryPoint = "SHGetPathFromIDListEx", StringMarshalling = StringMarshalling.Utf16, SetLastError = false)]
    [return: MarshalAs(UnmanagedType.Bool)] private static unsafe partial bool SHGetPathFromIDListEx(nint id, char* path, uint length, uint flags);
    [LibraryImport("user32.dll", EntryPoint = "GetCursorPos", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetCursorPos(out Point point);
    [LibraryImport("user32.dll", EntryPoint = "WindowFromPoint", SetLastError = false)]
    private static partial nint WindowFromPoint(Point point);
    [LibraryImport("user32.dll", EntryPoint = "GetAncestor", SetLastError = false)]
    private static partial nint GetAncestor(nint window, uint mode);
    [LibraryImport("user32.dll", EntryPoint = "GetShellWindow", SetLastError = false)]
    private static partial nint GetShellWindow();
    [LibraryImport("user32.dll", EntryPoint = "GetWindowThreadProcessId", SetLastError = true)]
    private static partial uint GetWindowThreadProcessId(nint hwnd, out uint process);
    [LibraryImport("user32.dll", EntryPoint = "IsChild", SetLastError = false)]
    [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsChild(nint parent, nint child);
    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static unsafe partial int GetClassName(nint hwnd, char* name, int length);
}
