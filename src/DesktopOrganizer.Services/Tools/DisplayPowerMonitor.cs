using DesktopOrganizer.Services.Abstractions;
using DesktopOrganizer.Services.Diagnostics;

namespace DesktopOrganizer.Services.Tools;

/// <inheritdoc cref="IDisplayPowerMonitor"/>
/// <remarks>
/// <para>
/// Owns its <b>own</b> hidden listener window (the listeners stay decoupled, same rule as ADR-034 and
/// <see cref="SystemThemeProvider"/>); it exists only while somebody is subscribed. <c>RegisterPowerSettingNotification</c>
/// delivers <c>WM_POWERBROADCAST</c>/<c>PBT_POWERSETTINGCHANGE</c> to that window directly (not as a broadcast), and
/// the system sends the current display state once right after registration.
/// </para>
/// <para>
/// The window procedure does the minimum: on the power message it only records the new state and (re)starts a short
/// <c>WM_TIMER</c>; subscribers run from that timer, never inside <c>WM_POWERBROADCAST</c> itself, so a slow
/// subscriber cannot delay the system's power broadcast. The timer also folds the off/dimmed/on bursts some drivers
/// send into one notification. Everything is wrapped in <c>try</c>/<c>catch</c> and falls through to
/// <c>DefWindowProc</c>.
/// </para>
/// <para>
/// MANUAL VERIFY (Win10 22H2 / Win11 24H2): with a system monitor shown, turn the display off (power plan "turn off
/// the display" set to 1 minute, or <c>SendMessage(HWND_BROADCAST, WM_SYSCOMMAND, SC_MONITORPOWER, 2)</c>) — the
/// sampling thread goes idle (no CPU from the app); move the mouse — the monitor resumes within ~1 s.
/// </para>
/// </remarks>
internal sealed class DisplayPowerMonitor(INativeApi nativeApi, IAppLog? appLog = null) : IDisplayPowerMonitor
{
    /// <summary><c>WM_POWERBROADCAST</c>.</summary>
    internal const int WmPowerBroadcast = 0x0218;

    /// <summary><c>PBT_POWERSETTINGCHANGE</c> (the <c>WM_POWERBROADCAST</c> <c>wParam</c>).</summary>
    internal const int PbtPowerSettingChange = 0x8013;

    /// <summary><c>WM_TIMER</c>.</summary>
    internal const int WmTimer = 0x0113;

    /// <summary>Delay between the power message and the notification (also folds bursts).</summary>
    internal const uint SettleIntervalMs = 250;

    /// <summary><c>GUID_CONSOLE_DISPLAY_STATE</c>: 0 = off, 1 = on, 2 = dimmed.</summary>
    internal static readonly Guid ConsoleDisplayState = new("6FE69556-704A-47A0-8F24-C28D936FDA47");

    /// <summary>Id of the settle timer on the listener window; any non-zero value is fine.</summary>
    internal static readonly IntPtr SettleTimerId = new(0x4450_4D);

    private const string ClassNamePrefix = "DesktopOrganizer.DisplayPowerWatcher.";
    private const string LogSource = "DisplayPowerMonitor";

    // Rooted for the lifetime of the window: the native side only holds an unmanaged thunk.
    private NativeWindowProc? _wndProc;
    private NativeMessageWindow _window;
    private IntPtr _registration;
    private Action<bool>? _handlers;
    private bool _pendingOff;
    private bool _isOff;
    private bool _disposed;

    /// <inheritdoc />
    public event Action<bool>? DisplayOffChanged
    {
        add
        {
            if (_disposed || value is null)
            {
                return;
            }

            _handlers += value;
            if (!_window.IsValid)
            {
                StartListening();
            }
        }

        remove
        {
            _handlers -= value;
            if (_handlers is null)
            {
                StopListening();
            }
        }
    }

    /// <inheritdoc />
    public bool IsDisplayOff => _isOff;

    /// <summary>Gets a value indicating whether the listener window exists (tests).</summary>
    internal bool IsListening => _window.IsValid;

    /// <summary>
    /// The log this instance writes to: the one explicitly supplied, falling back to the process-wide ambient
    /// <see cref="AppLog.Current"/> for tests that construct this type without a log.
    /// </summary>
    private IAppLog Log => appLog ?? AppLog.Current;

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _handlers = null;
        StopListening();
    }

    private void StartListening()
    {
        try
        {
            _wndProc = WndProc;
            _window = nativeApi.CreateMessageWindow(ClassNamePrefix + Guid.NewGuid().ToString("N"), _wndProc);
            if (!_window.IsValid)
            {
                // Degrade to "pause on lock only" — visibly, not silently.
                Log.Warn(LogSource, "ListenerWindowCreateFailed", new KeyValuePair<string, object?>("win32Error", _window.LastError));
                StopListening();
                return;
            }

            _registration = nativeApi.RegisterPowerSettingNotification(_window.Handle, ConsoleDisplayState);
            if (_registration == IntPtr.Zero)
            {
                Log.Warn(LogSource, "RegisterPowerSettingNotificationFailed");
                StopListening();
            }
        }
        catch (Exception ex)
        {
            Log.Error(LogSource, "StartFailed", ex);
            StopListening();
        }
    }

    private void StopListening()
    {
        try
        {
            if (_registration != IntPtr.Zero)
            {
                nativeApi.UnregisterPowerSettingNotification(_registration);
            }

            if (_window.IsValid)
            {
                nativeApi.KillTimer(_window.Handle, SettleTimerId);
            }

            if (_window.HasResources)
            {
                nativeApi.DestroyMessageWindow(_window);
            }
        }
        catch (Exception ex)
        {
            Log.Error(LogSource, "ReleaseFailed", ex);
        }
        finally
        {
            _registration = IntPtr.Zero;
            _window = default;
            _wndProc = null;

            // Nobody listens any more: the next subscriber starts from "on" until the system says otherwise.
            _isOff = false;
            _pendingOff = false;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam)
    {
        // Minimal work, never throw out of a window procedure.
        try
        {
            if (msg == WmPowerBroadcast && wParam == PbtPowerSettingChange)
            {
                if (nativeApi.TryReadPowerSettingDword(lParam, out var setting, out var value) && setting == ConsoleDisplayState)
                {
                    _pendingOff = value == 0;
                    if (!nativeApi.SetTimer(hwnd, SettleTimerId, SettleIntervalMs))
                    {
                        // No timer: deliver right away rather than never.
                        Publish();
                    }
                }
            }
            else if (msg == WmTimer && wParam == SettleTimerId)
            {
                nativeApi.KillTimer(hwnd, SettleTimerId);
                Publish();
            }
        }
        catch (Exception ex)
        {
            Log.Error(LogSource, "WndProcError", ex);
        }

        return nativeApi.DefaultWindowProc(hwnd, msg, wParam, lParam);
    }

    private void Publish()
    {
        if (_pendingOff == _isOff)
        {
            return;
        }

        _isOff = _pendingOff;
        Log.Info(LogSource, "DisplayStateChanged", new KeyValuePair<string, object?>("off", _isOff));
        _handlers?.Invoke(_isOff);
    }
}
