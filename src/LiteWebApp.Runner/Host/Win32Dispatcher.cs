using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using LiteWebApp.Runner.Native;

namespace LiteWebApp.Runner.Host;

/// <summary>
/// Minimal Win32 STA SynchronizationContext backed by a hidden HWND_MESSAGE window.
/// Keeps all WebView2 async/await continuations on the Win32 UI thread without WinForms/WPF/WinUI overhead.
/// </summary>
internal sealed class Win32Dispatcher : SynchronizationContext, IDisposable
{
    private const string DispatcherClassName = "LiteWebApp_DispatcherWindow";

    private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _queue = new();
    private readonly Win32.WndProcDelegate _wndProc;
    private readonly IntPtr _hwnd;
    private readonly int _uiThreadId;
    private bool _disposed;

    public Win32Dispatcher()
    {
        _uiThreadId = Environment.CurrentManagedThreadId;
        _wndProc = WndProc;

        var hInstance = Win32.GetModuleHandleW(null);
        var wc = new Win32.WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<Win32.WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = hInstance,
            lpszClassName = DispatcherClassName
        };

        Win32.RegisterClassExW(ref wc);

        _hwnd = Win32.CreateWindowExW(
            0,
            DispatcherClassName,
            string.Empty,
            0,
            0, 0, 0, 0,
            Win32.HWND_MESSAGE,
            IntPtr.Zero,
            hInstance,
            IntPtr.Zero);

        if (_hwnd == IntPtr.Zero)
        {
            throw new InvalidOperationException("Failed to create Win32 dispatcher window.");
        }
    }

    public override void Post(SendOrPostCallback d, object? state)
    {
        if (_disposed) return;
        _queue.Enqueue((d, state));
        Win32.PostMessageW(_hwnd, Win32.WM_APP_DISPATCH, IntPtr.Zero, IntPtr.Zero);
    }

    public override void Send(SendOrPostCallback d, object? state)
    {
        if (Environment.CurrentManagedThreadId == _uiThreadId)
        {
            d(state);
            return;
        }

        using var done = new ManualResetEventSlim(false);
        Exception? captured = null;
        Post(_ =>
        {
            try
            {
                d(state);
            }
            catch (Exception ex)
            {
                captured = ex;
            }
            finally
            {
                done.Set();
            }
        }, null);

        done.Wait();
        if (captured is not null)
        {
            throw captured;
        }
    }

    public void InvokeAsync(Action action) => Post(_ => action(), null);

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == Win32.WM_APP_DISPATCH)
        {
            while (_queue.TryDequeue(out var work))
            {
                work.Callback(work.State);
            }
            return IntPtr.Zero;
        }

        return Win32.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_hwnd != IntPtr.Zero)
        {
            Win32.DestroyWindow(_hwnd);
        }
    }
}
