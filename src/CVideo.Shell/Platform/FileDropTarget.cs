using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace CVideo.Shell.Platform;

/// <summary>
/// 主窗文件拖放:对顶级窗 HWND 注册 OLE IDropTarget,Explorer 拖视频文件进来
/// 即回调文件路径(在线优先产品下本地播放的唯一入口——拖入即播)。
/// 纯 Win32 OLE,不依赖框架拖放管线。
/// </summary>
internal static class FileDropTarget
{
    private static readonly Dictionary<nint, DropTargetImpl> Registered = new();

    /// <summary>注册;重复注册同窗先撤销。失败静默(拖放缺失不拦主流程)。</summary>
    public static void Register(nint hwnd, Action<string[]> onFiles)
    {
        if (hwnd == nint.Zero || onFiles is null)
        {
            return;
        }

        Unregister(hwnd);
        var impl = new DropTargetImpl(onFiles);
        // RegisterDragDrop 要求调用线程已 OLE 初始化;已初始化时返回 RPC_E_CHANGED_MODE 之类的非 0,不影响已注册态。
        Ole32.OleInitialize(nint.Zero);
        var hr = Ole32.RegisterDragDrop(hwnd, impl);
        try { System.IO.File.AppendAllText(@"D:/github/my/cvideo-debug/drop-reg.log", "RegisterDragDrop hwnd=" + hwnd + " hr=" + hr + System.Environment.NewLine); } catch { }
        if (hr == 0)
        {
            Registered[hwnd] = impl;
        }
    }

    public static void Unregister(nint hwnd)
    {
        if (hwnd != nint.Zero && Registered.Remove(hwnd, out var impl))
        {
            Ole32.RevokeDragDrop(hwnd);
            impl.Dispose();
        }
    }

    private sealed class DropTargetImpl : MockIDropTarget, IDisposable
    {
        private readonly Action<string[]> _onFiles;

        public DropTargetImpl(Action<string[]> onFiles) => _onFiles = onFiles;

        public override int DragEnter(nint pDataObj, uint grfKeyState, Ole32.POINT pt, ref uint pdwEffect)
        {
            pdwEffect = (uint)(Ole32.DROPEFFECT_COPY | Ole32.DROPEFFECT_MOVE);
            return 0;
        }

        public override int DragOver(uint grfKeyState, Ole32.POINT pt, ref uint pdwEffect)
        {
            pdwEffect = (uint)(Ole32.DROPEFFECT_COPY | Ole32.DROPEFFECT_MOVE);
            return 0;
        }

        public override void DragLeave()
        {
        }

        public override int Drop(nint pDataObj, uint grfKeyState, Ole32.POINT pt, ref uint pdwEffect)
        {
            pdwEffect = (uint)Ole32.DROPEFFECT_COPY;
            var files = Ole32.TryGetDroppedFiles(pDataObj);
            if (files.Length > 0)
            {
                AwUi.Post(() => _onFiles(files));
            }

            return 0;
        }

        public void Dispose() { }
    }
}

/// <summary>IDropTarget 基类:显式 IUnknown 由 COM 互操作生成,子类只覆写四方法。</summary>
[ComVisible(true)]
internal abstract class MockIDropTarget : Ole32.IDropTarget
{
    public abstract int DragEnter(nint pDataObj, uint grfKeyState, Ole32.POINT pt, ref uint pdwEffect);
    public abstract int DragOver(uint grfKeyState, Ole32.POINT pt, ref uint pdwEffect);
    public abstract void DragLeave();
    public abstract int Drop(nint pDataObj, uint grfKeyState, Ole32.POINT pt, ref uint pdwEffect);
}

internal static class Ole32
{
    public const uint DROPEFFECT_NONE = 0;
    public const uint DROPEFFECT_COPY = 1;
    public const uint DROPEFFECT_MOVE = 2;
    public const short CF_HDROP = 15;

    [DllImport("ole32.dll")]
    public static extern int OleInitialize(nint reserved);

    [DllImport("ole32.dll")]
    public static extern int RegisterDragDrop(nint hwnd, IDropTarget dropTarget);

    [DllImport("ole32.dll")]
    public static extern int RevokeDragDrop(nint hwnd);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint DragQueryFileW(nint hDrop, uint index, char[]? buffer, uint bufferChars);

    [DllImport("shell32.dll")]
    public static extern bool DragFinish(nint hDrop);

    [DllImport("ole32.dll")]
    public static extern int ReleaseStgMedium(ref STGMEDIUM medium);

    public static string[] TryGetDroppedFiles(nint pDataObj)
    {
        try
        {
            var dataObj = Marshal.GetObjectForIUnknown(pDataObj);
            return TryGetFromManaged(dataObj);
        }
        catch
        {
            return [];
        }
    }

    private static string[] TryGetFromManaged(object dataObj)
    {
        // 系统 IDataObject(System.Runtime.InteropServices.ComTypes.IDataObject):
        // 拖来的对象经 RCW 暴露为该接口,GetData(CF_HDROP) 取 HGLOBAL 再 DragQueryFileW。
        if (dataObj is not System.Runtime.InteropServices.ComTypes.IDataObject ido)
        {
            return [];
        }

        var fmt = new FORMATETC
        {
            cfFormat = CF_HDROP,
            dwAspect = DVASPECT.DVASPECT_CONTENT,
            lindex = -1,
            tymed = TYMED.TYMED_HGLOBAL,
        };
        var medium = new STGMEDIUM();
        try
        {
            ido.GetData(ref fmt, out medium);
            if (medium.tymed != TYMED.TYMED_HGLOBAL || medium.unionmember == nint.Zero)
            {
                return [];
            }

            var count = DragQueryFileW(medium.unionmember, 0xFFFFFFFF, null, 0);
            var files = new string[count];
            for (var i = 0u; i < count; i++)
            {
                var len = DragQueryFileW(medium.unionmember, i, null, 0) + 1;
                var buffer = new char[len];
                DragQueryFileW(medium.unionmember, i, buffer, (uint)len);
                files[i] = new string(buffer, 0, (int)len - 1);
            }

            return files;
        }
        catch
        {
            return [];
        }
        finally
        {
            ReleaseStgMedium(ref medium);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [ComVisible(true)]
    [ComImport]
    [Guid("00000122-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IDropTarget
    {
        [PreserveSig]
        int DragEnter(nint pDataObj, uint grfKeyState, POINT pt, ref uint pdwEffect);

        [PreserveSig]
        int DragOver(uint grfKeyState, POINT pt, ref uint pdwEffect);

        void DragLeave();

        [PreserveSig]
        int Drop(nint pDataObj, uint grfKeyState, POINT pt, ref uint pdwEffect);
    }
}
