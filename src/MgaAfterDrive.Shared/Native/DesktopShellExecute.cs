using System.ComponentModel;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace MgaAfterDrive.Native;

/// <summary>
/// デスクトップのシェル（エクスプローラー）経由で起動する。
/// 本アプリが管理者権限で動いていても、起動先は通常権限になる。
/// </summary>
internal static class DesktopShellExecute
{
    private const int CsidlDesktop = 0;
    private const int SwcDesktop = 8;
    private const int SwfoNeedDispatch = 1;
    private const uint SvgioBackground = 0;
    private const int SwShowNormal = 1;
    private const int ShellReadyAttempts = 20;
    private static readonly TimeSpan ShellReadyInterval = TimeSpan.FromMilliseconds(500);

    private static readonly Guid ClsidShellWindows = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
    private static readonly Guid SidTopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    private static readonly Guid IidShellBrowser = typeof(IShellBrowser).GUID;
    private static readonly Guid IidDispatch = new("00020400-0000-0000-C000-000000000046");

    public static void Execute(string file, string arguments, string workingDirectory)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            ExecuteWithRetry(file, arguments, workingDirectory);
            return;
        }

        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                ExecuteWithRetry(file, arguments, workingDirectory);
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        })
        {
            IsBackground = true,
            Name = "DesktopShellExecute",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    private static void ExecuteWithRetry(string file, string arguments, string workingDirectory)
    {
        for (var attempt = 1; ; attempt++)
        {
            var shell = TryGetShell(out var failure);
            if (shell is not null)
            {
                try
                {
                    InvokeShellExecute(shell, file, arguments, workingDirectory);
                    return;
                }
                finally
                {
                    Release(shell);
                }
            }

            if (attempt >= ShellReadyAttempts)
            {
                throw new InvalidOperationException(
                    $"通常権限で起動するためのエクスプローラーに接続できませんでした: {failure}");
            }

            Thread.Sleep(ShellReadyInterval);
        }
    }

    private static object? TryGetShell(out string failure)
    {
        failure = string.Empty;
        object? shellWindows = null;
        object? desktop = null;
        IShellBrowser? browser = null;
        IShellView? view = null;
        object? folderView = null;

        try
        {
            var shellWindowsType = Type.GetTypeFromCLSID(ClsidShellWindows, throwOnError: true)!;
            shellWindows = Activator.CreateInstance(shellWindowsType);
            object location = CsidlDesktop;
            object? root = null;
            desktop = ((IShellWindows)shellWindows!).FindWindowSW(
                ref location,
                ref root,
                SwcDesktop,
                out var hwnd,
                SwfoNeedDispatch);
            if (desktop is null)
            {
                failure = "デスクトップが見つかりません。";
                return null;
            }

            browser = (IShellBrowser)((IComServiceProvider)desktop).QueryService(SidTopLevelBrowser, IidShellBrowser);
            browser.QueryActiveShellView(out view);
            view.GetItemObject(SvgioBackground, IidDispatch, out folderView);

            var shell = folderView.GetType().InvokeMember(
                "Application",
                BindingFlags.GetProperty,
                binder: null,
                folderView,
                args: null);
            if (shell is null)
            {
                failure = "シェルを取得できません。";
                return null;
            }

            GetWindowThreadProcessId(new IntPtr(hwnd), out var shellProcessId);
            if (shellProcessId != 0)
            {
                AllowSetForegroundWindow(shellProcessId);
            }

            return shell;
        }
        catch (Exception ex) when (IsComFailure(ex))
        {
            failure = Unwrap(ex).Message;
            return null;
        }
        finally
        {
            Release(folderView);
            Release(view);
            Release(browser);
            Release(desktop);
            Release(shellWindows);
        }
    }

    private static void InvokeShellExecute(object shell, string file, string arguments, string workingDirectory)
    {
        try
        {
            shell.GetType().InvokeMember(
                "ShellExecute",
                BindingFlags.InvokeMethod,
                binder: null,
                shell,
                [file, arguments, workingDirectory, string.Empty, SwShowNormal]);
        }
        catch (Exception ex) when (IsComFailure(ex))
        {
            var error = Unwrap(ex);
            throw new Win32Exception(error.HResult, error.Message);
        }
    }

    private static bool IsComFailure(Exception ex) =>
        ex is COMException
            or InvalidCastException
            or TargetInvocationException
            or MissingMemberException
            or UnauthorizedAccessException
            or FileNotFoundException
            or ArgumentException;

    private static Exception Unwrap(Exception ex) =>
        ex is TargetInvocationException { InnerException: { } inner } ? inner : ex;

    private static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value))
        {
            Marshal.ReleaseComObject(value);
        }
    }

    [ComImport]
    [Guid("85CB6900-4D95-11cf-960C-0080C7F4EE85")]
    [InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IShellWindows
    {
        int Count { get; }

        [return: MarshalAs(UnmanagedType.IDispatch)]
        object Item(object index);

        [return: MarshalAs(UnmanagedType.IUnknown)]
        object NewEnum();

        int Register([MarshalAs(UnmanagedType.IDispatch)] object pid, int hwnd, int swClass);

        int RegisterPending(
            int threadId,
            [In] ref object location,
            [In] ref object root,
            int swClass);

        void Revoke(int cookie);

        void OnNavigate(int cookie, [In] ref object location);

        void OnActivated(int cookie, [MarshalAs(UnmanagedType.VariantBool)] bool active);

        [return: MarshalAs(UnmanagedType.IDispatch)]
        object? FindWindowSW(
            ref object location,
            ref object? root,
            int swClass,
            out int hwnd,
            int swFlags);
    }

    [ComImport]
    [Guid("6D5140C1-7436-11CE-8034-00AA006009FA")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IComServiceProvider
    {
        [return: MarshalAs(UnmanagedType.Interface)]
        object QueryService(in Guid service, in Guid riid);
    }

    [ComImport]
    [Guid("000214E2-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        void GetWindow();

        void ContextSensitiveHelp();

        void InsertMenusSB();

        void SetMenuSB();

        void RemoveMenusSB();

        void SetStatusTextSB();

        void EnableModelessSB();

        void TranslateAcceleratorSB();

        void BrowseObject();

        void GetViewStateStream();

        void GetControlWindow();

        void SendControlMsg();

        void QueryActiveShellView(out IShellView shellView);
    }

    [ComImport]
    [Guid("000214E3-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellView
    {
        void GetWindow();

        void ContextSensitiveHelp();

        void TranslateAccelerator();

        void EnableModeless();

        void UIActivate();

        void Refresh();

        void CreateViewWindow();

        void DestroyViewWindow();

        void GetCurrentInfo();

        void AddPropertySheetPages();

        void SaveViewState();

        void SelectItem();

        void GetItemObject(
            uint item,
            in Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out object value);
    }

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
