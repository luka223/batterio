using System.ComponentModel;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Batterio.Core;
using Batterio.Core.Abstractions;

namespace Batterio.App.Windows;

/// <summary>Displays an on-screen CAPS badge in a chosen screen corner while Caps Lock is enabled.</summary>
public interface ICapsLockOverlayService : IAsyncDisposable
{
    Task StartAsync(CancellationToken cancellationToken = default);

    Task StopAsync(CancellationToken cancellationToken = default);

    /// <summary>Updates whether the overlay is enabled and which corner it appears in. Safe to call from any thread.</summary>
    void UpdateSettings(bool enabled, CapsLockOverlayCorner corner);
}

/// <summary>
/// Hosts a click-through, topmost layered window that appears while Caps Lock is toggled on.
/// When disabled, no polling timer runs and the overlay stays hidden.
/// </summary>
public sealed class CapsLockOverlayService : ICapsLockOverlayService
{
    private const nuint PollTimerId = 3;
    private const uint PollIntervalMilliseconds = 100;
    private const uint UpdateMessage = Win32Native.WM_APP + 3;

    private readonly IBatterioLog _log;
    private readonly object _gate = new();
    private bool _enabled;
    private CapsLockOverlayCorner _corner = CapsLockOverlayCorner.TopRight;
    private OverlayRun? _run;
    private int _updatePending;
    private int _disposeRequested;

    public CapsLockOverlayService(IBatterioLog log)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        Task readiness;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeRequested) != 0, this);
            if (_run is { } existing)
            {
                readiness = existing.Ready.Task;
            }
            else
            {
                var run = new OverlayRun
                {
                    ClassName = $"Batterio.CapsLockOverlay.{Environment.ProcessId}.{Guid.NewGuid():N}"
                };
                run.Thread = new Thread(() => MessageLoop(run))
                {
                    IsBackground = true,
                    Name = "Batterio Caps Lock overlay"
                };
                _run = run;
                try
                {
                    run.Thread.Start();
                }
                catch (Exception exception)
                {
                    _run = null;
                    run.Ready.TrySetException(exception);
                    run.Completion.TrySetResult(true);
                }

                readiness = run.Ready.Task;
            }
        }

        return cancellationToken.CanBeCanceled ? readiness.WaitAsync(cancellationToken) : readiness;
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        OverlayRun? run;
        lock (_gate)
        {
            run = _run;
            if (run is null)
            {
                return;
            }

            run.RequestStop();
        }

        var controller = run.Controller;
        if (controller != 0 && !Win32Native.PostMessage(controller, Win32Native.WM_CLOSE, 0, 0))
        {
            _log.Log(BatterioLogLevel.Warning, "Windows did not accept the Caps Lock overlay shutdown message.");
        }

        await run.Completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public void UpdateSettings(bool enabled, CapsLockOverlayCorner corner)
    {
        OverlayRun? run;
        lock (_gate)
        {
            _enabled = enabled;
            _corner = Enum.IsDefined(corner) ? corner : CapsLockOverlayCorner.TopRight;
            run = _run;
        }

        var controller = run?.Controller ?? 0;
        if (controller == 0 || Interlocked.Exchange(ref _updatePending, 1) != 0)
        {
            return;
        }

        if (!Win32Native.PostMessage(controller, UpdateMessage, 0, 0))
        {
            Volatile.Write(ref _updatePending, 0);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposeRequested, 1) == 0)
        {
            try
            {
                await StopAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                _log.Log(BatterioLogLevel.Warning, "Caps Lock overlay disposal encountered an error.", exception);
            }
        }
    }

    private void MessageLoop(OverlayRun run)
    {
        try
        {
            run.Instance = Win32Native.GetModuleHandle(null);
            run.WindowProcedure = (window, message, wParam, lParam) =>
                HandleMessage(run, window, message, wParam, lParam);

            var windowClass = new Win32Native.WindowClass
            {
                Size = (uint)Marshal.SizeOf<Win32Native.WindowClass>(),
                Instance = run.Instance,
                WindowProcedure = run.WindowProcedure,
                ClassName = run.ClassName
            };
            run.ClassAtom = Win32Native.RegisterClassEx(ref windowClass);
            if (run.ClassAtom == 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not register the Caps Lock overlay window class.");
            }

            var controller = Win32Native.CreateWindowEx(
                Win32Native.WS_EX_TOOLWINDOW | Win32Native.WS_EX_NOACTIVATE,
                run.ClassName,
                "Batterio Caps Lock overlay controller",
                Win32Native.WS_POPUP,
                0, 0, 0, 0, 0, 0, run.Instance, 0);
            if (controller == 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not create the Caps Lock overlay controller window.");
            }

            run.Controller = controller;
            run.Ready.TrySetResult(true);
            if (run.StopRequested)
            {
                Win32Native.PostMessage(controller, Win32Native.WM_CLOSE, 0, 0);
            }
            else
            {
                Refresh(run, forcePlacementCheck: true);
            }

            while (true)
            {
                var result = Win32Native.GetMessage(out var message, 0, 0, 0);
                if (result == -1)
                {
                    throw new InvalidOperationException("The Caps Lock overlay message loop could not retrieve a Windows message.");
                }

                if (result == 0)
                {
                    break;
                }

                Win32Native.TranslateMessage(ref message);
                Win32Native.DispatchMessage(ref message);
                if (run.FatalException is { } fatal)
                {
                    throw fatal;
                }
            }
        }
        catch (Exception exception)
        {
            run.Failure = run.FatalException ?? exception;
            _log.Log(BatterioLogLevel.Error, "The Caps Lock overlay failed and has been disabled.", run.Failure);
        }
        finally
        {
            CleanupNativeResources(run);

            if (!run.Ready.Task.IsCompleted)
            {
                run.Ready.TrySetException(run.Failure ??
                    new InvalidOperationException("The Caps Lock overlay stopped before it became ready."));
            }

            run.Completion.TrySetResult(true);
            lock (_gate)
            {
                if (ReferenceEquals(_run, run))
                {
                    _run = null;
                }
            }
        }
    }

    private void CleanupNativeResources(OverlayRun run)
    {
        TryCleanup(() => StopPollTimer(run), "Could not cancel the Caps Lock overlay timer.");
        TryCleanup(() => DestroyOverlay(run), "Could not destroy the Caps Lock overlay window.");
        TryCleanup(() =>
        {
            var controller = run.Controller;
            run.Controller = 0;
            if (controller != 0 && Win32Native.IsWindow(controller))
            {
                Win32Native.DestroyWindow(controller);
            }
        }, "Could not destroy the Caps Lock overlay controller window.");
        TryCleanup(() =>
        {
            if (run.ClassAtom != 0)
            {
                Win32Native.UnregisterClass(run.ClassName, run.Instance);
                run.ClassAtom = 0;
            }
        }, "Could not unregister the Caps Lock overlay window class.");
    }

    private void TryCleanup(Action cleanup, string message)
    {
        try
        {
            cleanup();
        }
        catch (Exception exception)
        {
            _log.Log(BatterioLogLevel.Warning, message, exception);
        }
    }

    private nint HandleMessage(OverlayRun run, nint window, uint message, nuint wParam, nint lParam)
    {
        try
        {
            switch (message)
            {
                case UpdateMessage:
                    Volatile.Write(ref _updatePending, 0);
                    Refresh(run, forcePlacementCheck: true);
                    return 0;
                case Win32Native.WM_TIMER when wParam == PollTimerId:
                    Refresh(run, forcePlacementCheck: false);
                    return 0;
                case Win32Native.WM_SETTINGCHANGE:
                case Win32Native.WM_DISPLAYCHANGE:
                case Win32Native.WM_DPICHANGED:
                case Win32Native.WM_THEMECHANGED:
                    Refresh(run, forcePlacementCheck: true);
                    return Win32Native.DefWindowProc(window, message, wParam, lParam);
                case Win32Native.WM_MOUSEACTIVATE when window == run.Overlay:
                    return Win32Native.MA_NOACTIVATE;
                case Win32Native.WM_CLOSE when window == run.Controller:
                    run.RequestStop();
                    Win32Native.DestroyWindow(window);
                    return 0;
                case Win32Native.WM_DESTROY:
                    if (window == run.Controller)
                    {
                        Win32Native.PostQuitMessage(0);
                    }
                    else if (window == run.Overlay)
                    {
                        run.ForgetOverlay();
                    }

                    return 0;
                default:
                    return Win32Native.DefWindowProc(window, message, wParam, lParam);
            }
        }
        catch (Exception exception)
        {
            run.FatalException ??= exception;
            try
            {
                Win32Native.PostQuitMessage(0);
            }
            catch
            {
                // The loop observes the fatal exception on its next iteration.
            }

            return 0;
        }
    }

    private (bool Enabled, CapsLockOverlayCorner Corner) CurrentSettings()
    {
        lock (_gate)
        {
            return (_enabled, _corner);
        }
    }

    private void Refresh(OverlayRun run, bool forcePlacementCheck)
    {
        try
        {
            RefreshCore(run, forcePlacementCheck);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            var signature = $"{exception.GetType().Name}:{exception.Message}";
            if (!string.Equals(run.LastRefreshError, signature, StringComparison.Ordinal))
            {
                run.LastRefreshError = signature;
                _log.Log(BatterioLogLevel.Warning, "Updating the Caps Lock overlay failed; it will be retried.", exception);
            }

            HideOverlay(run);
            run.Rendered = null;
        }
    }

    private void RefreshCore(OverlayRun run, bool forcePlacementCheck)
    {
        var (enabled, corner) = CurrentSettings();
        if (!enabled)
        {
            StopPollTimer(run);
            HideOverlay(run);
            run.LastRefreshError = null;
            return;
        }

        EnsurePollTimer(run);

        var capsLockOn = (Win32Native.GetKeyState(Win32Native.VK_CAPITAL) & 1) != 0;
        if (!capsLockOn)
        {
            HideOverlay(run);
            run.LastRefreshError = null;
            return;
        }

        // Fast path on timer ticks when the overlay is already visible and nothing changed.
        if (!forcePlacementCheck && run.Visible && run.PlacedCorner == corner &&
            run.Overlay != 0 && Win32Native.IsWindow(run.Overlay))
        {
            return;
        }

        if (!TryGetPrimaryMonitor(out var workArea, out var dpi))
        {
            HideOverlay(run);
            return;
        }

        var overlay = EnsureOverlay(run);
        var scale = dpi / 96d;
        var lightTheme = TaskbarStripRenderer.IsLightTaskbar();
        var key = new RenderKey(scale, lightTheme);

        if (run.Rendered is null || !run.Rendered.Equals(key))
        {
            using var bitmap = CapsLockOverlayRenderer.Render(scale, lightTheme);
            PushBitmap(overlay, bitmap);
            run.Width = bitmap.Width;
            run.Height = bitmap.Height;
            run.Rendered = key;
        }

        var (x, y) = CapsLockOverlayRenderer.CalculatePosition(workArea, run.Width, run.Height, corner, scale);
        var needsPlacement = !run.Visible ||
                             run.PlacedCorner != corner ||
                             run.X != x ||
                             run.Y != y ||
                             run.PlacedWidth != run.Width ||
                             run.PlacedHeight != run.Height;
        if (needsPlacement)
        {
            if (!Win32Native.SetWindowPos(
                    overlay,
                    Win32Native.HWND_TOPMOST,
                    x,
                    y,
                    run.Width,
                    run.Height,
                    Win32Native.SWP_NOACTIVATE | Win32Native.SWP_SHOWWINDOW))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not position the Caps Lock overlay.");
            }

            run.X = x;
            run.Y = y;
            run.PlacedWidth = run.Width;
            run.PlacedHeight = run.Height;
            run.PlacedCorner = corner;
            run.Visible = true;
        }

        run.LastRefreshError = null;
    }

    private static bool TryGetPrimaryMonitor(out Win32Native.Rect workArea, out uint dpi)
    {
        workArea = default;
        dpi = 96;
        var monitor = Win32Native.MonitorFromPoint(new Win32Native.Point { X = 0, Y = 0 }, Win32Native.MONITOR_DEFAULTTOPRIMARY);
        if (monitor == 0)
        {
            return false;
        }

        var info = new Win32Native.MonitorInfo { Size = (uint)Marshal.SizeOf<Win32Native.MonitorInfo>() };
        if (!Win32Native.GetMonitorInfo(monitor, ref info))
        {
            return false;
        }

        workArea = info.Work;
        if (workArea.Right <= workArea.Left || workArea.Bottom <= workArea.Top)
        {
            return false;
        }

        try
        {
            if (Win32Native.GetDpiForMonitor(monitor, Win32Native.MDT_EFFECTIVE_DPI, out var dpiX, out _) == 0 && dpiX > 0)
            {
                dpi = dpiX;
            }
        }
        catch (DllNotFoundException)
        {
            dpi = 96;
        }
        catch (EntryPointNotFoundException)
        {
            dpi = 96;
        }

        return true;
    }

    private static void EnsurePollTimer(OverlayRun run)
    {
        if (run.TimerActive || run.Controller == 0)
        {
            return;
        }

        if (Win32Native.SetTimer(run.Controller, PollTimerId, PollIntervalMilliseconds, 0) == 0)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not create the Caps Lock overlay timer.");
        }

        run.TimerActive = true;
    }

    private static void StopPollTimer(OverlayRun run)
    {
        if (!run.TimerActive)
        {
            return;
        }

        run.TimerActive = false;
        if (run.Controller != 0)
        {
            Win32Native.KillTimer(run.Controller, PollTimerId);
        }
    }

    private static nint EnsureOverlay(OverlayRun run)
    {
        if (run.Overlay != 0 && !Win32Native.IsWindow(run.Overlay))
        {
            run.ForgetOverlay();
        }

        if (run.Overlay != 0)
        {
            return run.Overlay;
        }

        var overlay = Win32Native.CreateWindowEx(
            Win32Native.WS_EX_LAYERED |
            Win32Native.WS_EX_TRANSPARENT |
            Win32Native.WS_EX_TOPMOST |
            Win32Native.WS_EX_TOOLWINDOW |
            Win32Native.WS_EX_NOACTIVATE,
            run.ClassName,
            "Batterio Caps Lock overlay",
            Win32Native.WS_POPUP,
            0, 0, 0, 0, 0, 0, run.Instance, 0);
        if (overlay == 0)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not create the Caps Lock overlay window.");
        }

        run.Overlay = overlay;
        run.Rendered = null;
        run.Visible = false;
        return overlay;
    }

    private static void PushBitmap(nint overlay, System.Drawing.Bitmap bitmap)
    {
        var width = bitmap.Width;
        var height = bitmap.Height;
        var screenDc = Win32Native.GetDC(0);
        var memoryDc = Win32Native.CreateCompatibleDC(screenDc);
        nint section = 0;
        nint previous = 0;
        try
        {
            if (screenDc == 0 || memoryDc == 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not create a device context for the Caps Lock overlay.");
            }

            var header = new Win32Native.BitmapInfoHeader
            {
                Size = (uint)Marshal.SizeOf<Win32Native.BitmapInfoHeader>(),
                Width = width,
                Height = -height,
                Planes = 1,
                BitCount = 32,
                Compression = Win32Native.BI_RGB
            };
            section = Win32Native.CreateDIBSection(memoryDc, ref header, Win32Native.DIB_RGB_COLORS, out var bits, 0, 0);
            if (section == 0 || bits == 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not create the Caps Lock overlay surface.");
            }

            CopyPremultipliedPixels(bitmap, bits);
            previous = Win32Native.SelectObject(memoryDc, section);

            var size = new Win32Native.Size { Width = width, Height = height };
            var source = new Win32Native.Point();
            var blend = new Win32Native.BlendFunction
            {
                BlendOp = Win32Native.AC_SRC_OVER,
                SourceConstantAlpha = 255,
                AlphaFormat = Win32Native.AC_SRC_ALPHA
            };
            if (!Win32Native.UpdateLayeredWindow(overlay, screenDc, 0, ref size, memoryDc, ref source, 0, ref blend, Win32Native.ULW_ALPHA))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not update the Caps Lock overlay.");
            }
        }
        finally
        {
            if (previous != 0)
            {
                Win32Native.SelectObject(memoryDc, previous);
            }

            if (section != 0)
            {
                Win32Native.DeleteObject(section);
            }

            if (memoryDc != 0)
            {
                Win32Native.DeleteDC(memoryDc);
            }

            if (screenDc != 0)
            {
                Win32Native.ReleaseDC(0, screenDc);
            }
        }
    }

    private static void CopyPremultipliedPixels(System.Drawing.Bitmap bitmap, nint destination)
    {
        var rectangle = new System.Drawing.Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var data = bitmap.LockBits(rectangle, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try
        {
            var rowBytes = bitmap.Width * 4;
            for (var row = 0; row < bitmap.Height; row++)
            {
                unsafe
                {
                    Buffer.MemoryCopy(
                        (byte*)data.Scan0 + (long)row * data.Stride,
                        (byte*)destination + (long)row * rowBytes,
                        rowBytes,
                        rowBytes);
                }
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    private static void HideOverlay(OverlayRun run)
    {
        if (run.Overlay != 0 && run.Visible)
        {
            Win32Native.ShowWindow(run.Overlay, Win32Native.SW_HIDE);
        }

        run.Visible = false;
    }

    private static void DestroyOverlay(OverlayRun run)
    {
        var overlay = run.Overlay;
        run.ForgetOverlay();
        if (overlay != 0 && Win32Native.IsWindow(overlay))
        {
            Win32Native.DestroyWindow(overlay);
        }
    }

    private sealed record RenderKey(double Scale, bool LightTheme);

    private sealed class OverlayRun
    {
        private int _stopRequested;

        public readonly TaskCompletionSource<bool> Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<bool> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Thread Thread = null!;
        public string ClassName = string.Empty;
        public Win32Native.WindowProcedure? WindowProcedure;
        public nint Instance;
        public ushort ClassAtom;
        public volatile nint Controller;
        public nint Overlay;
        public bool TimerActive;
        public Exception? Failure;
        public Exception? FatalException;

        // Layout state, touched only on the overlay thread.
        public RenderKey? Rendered;
        public bool Visible;
        public int Width;
        public int Height;
        public int X;
        public int Y;
        public int PlacedWidth;
        public int PlacedHeight;
        public CapsLockOverlayCorner PlacedCorner;
        public string? LastRefreshError;

        public bool StopRequested => Volatile.Read(ref _stopRequested) != 0;

        public void RequestStop() => Interlocked.Exchange(ref _stopRequested, 1);

        public void ForgetOverlay()
        {
            Overlay = 0;
            Rendered = null;
            Visible = false;
            Width = 0;
            Height = 0;
            PlacedWidth = 0;
            PlacedHeight = 0;
        }
    }
}
