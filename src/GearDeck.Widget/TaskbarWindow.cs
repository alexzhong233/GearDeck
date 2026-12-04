using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using GearDeck.Metrics;
using SkiaSharp;

namespace GearDeck.Widget;

internal sealed class TaskbarWindow : IDisposable
{
    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const int WsChild = 0x40000000;
    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsVisible = 0x10000000;
    private const int WsClipSiblings = 0x04000000;
    private const int WsCaption = 0x00C00000;
    private const int WsThickFrame = 0x00040000;
    private const int WsExLayered = 0x00080000;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const int WsExAppWindow = 0x00040000;
    private const int WsExTopMost = 0x00000008;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoRedraw = 0x0008;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;
    private const uint SwpShowWindow = 0x0040;
    private const uint UlwAlpha = 0x00000002;
    private const uint GwHwndNext = 2;
    private const uint GwHwndPrev = 3;
    private const uint EventSystemForeground = 0x0003;
    private const uint EventSystemCaptureEnd = 0x0009;
    private const uint WineventOutOfContext = 0x0000;
    private const uint WineventSkipOwnProcess = 0x0002;
    private const uint MonitorDefaultToNearest = 2;
    private const int DwmwaCloaked = 14;
    private const int QunsBusy = 2;
    private const int QunsRunningD3dFullScreen = 3;
    private const int WmDestroy = 0x0002;
    private const int WmDisplayChange = 0x007E;
    private const int WmMouseActivate = 0x0021;
    private const int WmTimer = 0x0113;
    private const int WmMouseMove = 0x0200;
    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;
    private const int WmMouseLeave = 0x02A3;
    private const int WmUser = 0x0400;
    private const int WmFallbackReevaluate = WmUser + 42;
    private const int WmStateChanged = WmUser + 43;
    private const int WmForegroundChanged = WmUser + 44;
    private const uint TimerIdMain = 1;
    private const uint TimerIdHover = 2;
    private const uint TimerIdZOrder = 3;
    private const int MaNoActivate = 3;
    private const int SwHide = 0;
    private const uint TmeLeave = 0x00000002;
    private const int TtmAddToolW = WmUser + 50;
    private const int TtmUpdateTipTextW = WmUser + 57;
    private const uint TtfIdIsHwnd = 0x0001;
    private const uint TtfSubclass = 0x0010;

    private static readonly IntPtr HwndTopMost = new(-1);
    private static readonly IntPtr HwndNoTopMost = new(-2);
    private static readonly string StatePath = Path.Combine(Program.BaseDir, "widget-state.json");

    private readonly string _className;
    private readonly Program.Win32WndProc _wndProc;
    private readonly IntPtr _hInstance;
    private IntPtr _hwnd;
    private IntPtr _tooltipHwnd;
    private string _currentTip = "";
    private bool _trackingLeave;
    private bool _disposed;

    private WidgetState _state = new();
    private WidgetLayout? _layout;
    private List<Block> _blocks = [];

    private IntPtr _attachedTray;
    private bool _usingChildMode;
    private bool _childLayeredFailed;
    private bool _floatingMode;
    private bool _loggedRenderOk;
    private bool _loggedNoTray;
    private bool _hiddenByFullscreen;

    private int _width = 180;
    private int _height = 40;
    private int _relX;
    private int _relY;
    private int _floatX = -1;
    private int _floatY = -1;
    private int _trayLeft;
    private int _trayTop;
    private int _lastTrayW;
    private int _lastTrayH;
    private int _lastLeftAnchor;
    private int _lastRightBoundary;
    private double _lastScale = 1.0;

    private int _appliedX = int.MinValue;
    private int _appliedY = int.MinValue;
    private int _appliedW;
    private int _appliedH;
    private bool _appliedTopMost;

    private DateTime _lastStateWriteUtc = DateTime.MinValue;
    private long _lastStateLength = -1;
    private long _lastStateSeq = -1;
    private long _lastStatsTick;
    private readonly long _startTick;
    private long _lastTrimTick;
    private bool _initialTrimDone;
    private long _cachedLightTick;
    private bool _cachedLightVal = true;
    private static long s_win11CenteredTick;
    private static bool s_win11CenteredVal;
    private static IntPtr s_win11CenteredTray;
    private IntPtr _dibScreenDc;
    private IntPtr _dibMemDc;
    private IntPtr _hDib;
    private IntPtr _oldDibBmp;
    private IntPtr _dibBitsPtr;
    private int _dibW;
    private int _dibH;
    private SystemMetricsSnapshot _metrics = new();
    private bool _lastLight = true;
    private int _hover = -1;
    private long _monitorHoverSince;
    private bool _monitorHoverSent;
    private bool _dirtyRender = true;

    private bool _dragging;
    private bool _moved;
    private POINT _dragCursorStart;
    private int _dragWinStartX;
    private int _dragWinStartY;
    private long _localPositionOverrideUntil;
    private readonly bool _testMode;
    private WinEventDelegate? _winEventProc;
    private IntPtr _hookFg;
    private IntPtr _hookCapture;
    private uint _trayPid;
    private long _lastZCheckTick;
    private long _lastBounceTick;
    private bool _hasRendered;
    private bool _everShown;
    private bool _frameChangedPending;
    private int[]? _zOrderDelays;
    private int _zOrderStep;
    private FileSystemWatcher? _stateWatcher;
    private int _stateNotifyPending;
    private int _fgNotifyPending;
    private uint _mainTimerMs;

    public IntPtr Handle => _hwnd;
    private bool IsHandleCreated => _hwnd != IntPtr.Zero && !_disposed;

    public TaskbarWindow(bool testMode = false)
    {
        _testMode = testMode;
        _childLayeredFailed = !testMode;
        _startTick = Environment.TickCount64;
        _lastTrimTick = _startTick;
        _lastLight = IsLightCached();

        _hInstance = Program.GetModuleHandleW(null);
        _className = $"GearDeckWidgetWnd_{Guid.NewGuid():N}";
        _wndProc = WndProc;

        var wc = new Program.WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<Program.WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = _hInstance,
            hCursor = LoadCursorW(IntPtr.Zero, new IntPtr(32512) /* IDC_ARROW */),
            lpszClassName = _className,
        };
        Program.RegisterClassExW(ref wc);

        int exStyle = WsExLayered | WsExToolWindow | WsExNoActivate;
        _hwnd = Program.CreateWindowExW(
            exStyle,
            _className,
            "GearDeck Widget",
            WsPopup | (testMode ? WsVisible : 0),
            0, 0, _width, _height,
            IntPtr.Zero, IntPtr.Zero, _hInstance, IntPtr.Zero);

        if (!_testMode && _hwnd != IntPtr.Zero)
        {
            InitTooltip();
            EnsureWinEventHooks();
            StartStateWatcher();
            ReadStateIfChanged();
            if (_state.Monitor)
            {
                _metrics = SystemMetricsEngine.Sample(SystemMetricsEngine.FromMetricIds(_state.MonitorTop, _state.MonitorBottom));
                _lastStatsTick = Environment.TickCount64;
            }
            EnsureModeAndPosition(forceRender: true);
            UpdateMainTimerCadence();
            ScheduleZOrderBurst(150, 500, 1200);
        }
    }

    public void RunMessageLoop()
    {
        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            Program.TranslateMessage(ref msg);
            Program.DispatchMessageW(ref msg);
        }
    }

    private void InitTooltip()
    {
        _tooltipHwnd = Program.CreateWindowExW(
            WsExTopMost,
            "tooltips_class32",
            "",
            unchecked((int)0x80000000) | 0x01 /* TTS_ALWAYSTIP */,
            0, 0, 0, 0,
            _hwnd, IntPtr.Zero, _hInstance, IntPtr.Zero);

        if (_tooltipHwnd == IntPtr.Zero) return;

        var ti = new TOOLINFOW
        {
            cbSize = Marshal.SizeOf<TOOLINFOW>(),
            uFlags = TtfIdIsHwnd | TtfSubclass,
            hwnd = _hwnd,
            uId = _hwnd,
            lpszText = IntPtr.Zero,
        };
        IntPtr mem = Marshal.AllocHGlobal(ti.cbSize);
        try
        {
            Marshal.StructureToPtr(ti, mem, false);
            SendMessageW(_tooltipHwnd, TtmAddToolW, IntPtr.Zero, mem);
        }
        finally
        {
            Marshal.FreeHGlobal(mem);
        }
    }

    private void SetTipText(string text)
    {
        text ??= "";
        if (string.Equals(_currentTip, text, StringComparison.Ordinal))
            return;
        _currentTip = text;
        if (_tooltipHwnd == IntPtr.Zero) return;

        IntPtr textPtr = Marshal.StringToHGlobalUni(text);
        var ti = new TOOLINFOW
        {
            cbSize = Marshal.SizeOf<TOOLINFOW>(),
            uFlags = TtfIdIsHwnd | TtfSubclass,
            hwnd = _hwnd,
            uId = _hwnd,
            lpszText = textPtr,
        };
        IntPtr mem = Marshal.AllocHGlobal(ti.cbSize);
        try
        {
            Marshal.StructureToPtr(ti, mem, false);
            SendMessageW(_tooltipHwnd, TtmUpdateTipTextW, IntPtr.Zero, mem);
        }
        finally
        {
            Marshal.FreeHGlobal(mem);
            Marshal.FreeHGlobal(textPtr);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WmMouseActivate:
                return new IntPtr(MaNoActivate);

            case WmTimer:
                if (!_testMode)
                {
                    long tid = wParam.ToInt64();
                    if (tid == TimerIdMain)
                        TickLoop();
                    else if (tid == TimerIdHover)
                        HandleHoverTimer();
                    else if (tid == TimerIdZOrder)
                        HandleZOrderTimer();
                }
                return IntPtr.Zero;

            case WmFallbackReevaluate:
                EnsureModeAndPosition(forceRender: true);
                return IntPtr.Zero;

            case WmStateChanged:
                Interlocked.Exchange(ref _stateNotifyPending, 0);
                if (ReadStateIfChanged())
                {
                    _dirtyRender = true;
                    UpdateMainTimerCadence();
                    EnsureModeAndPosition(forceRender: false);
                }
                return IntPtr.Zero;

            case WmForegroundChanged:
                Interlocked.Exchange(ref _fgNotifyPending, 0);
                if (!_testMode)
                {
                    EnsureModeAndPosition(forceRender: false, forceZCheck: true);
                    if (_state.Embedded)
                        ScheduleZOrderBurst(60, 220);
                }
                return IntPtr.Zero;

            case 0x02E0 /* WM_DPICHANGED */:
            case WmDisplayChange:
                _dirtyRender = true;
                EnsureModeAndPosition(forceRender: true, forceZCheck: true);
                return IntPtr.Zero;

            case 0x001A /* WM_SETTINGCHANGE */:
            case 0x031A /* WM_THEMECHANGED */:
                _cachedLightTick = 0;
                s_win11CenteredTick = 0;
                _dirtyRender = true;
                return IntPtr.Zero;

            case WmLButtonDown:
                HandleMouseDown();
                return IntPtr.Zero;

            case WmMouseMove:
            {
                if (!_trackingLeave)
                {
                    var tme = new TRACKMOUSEEVENT
                    {
                        cbSize = (uint)Marshal.SizeOf<TRACKMOUSEEVENT>(),
                        dwFlags = TmeLeave,
                        hwndTrack = hwnd,
                    };
                    TrackMouseEvent(ref tme);
                    _trackingLeave = true;
                }
                int lp = lParam.ToInt32();
                int x = unchecked((short)(lp & 0xFFFF));
                int y = unchecked((short)((lp >> 16) & 0xFFFF));
                HandleMouseMove(x, y);
                return IntPtr.Zero;
            }

            case WmMouseLeave:
                _trackingLeave = false;
                HandleMouseLeave();
                return IntPtr.Zero;

            case WmLButtonUp:
            {
                int lp = lParam.ToInt32();
                int x = unchecked((short)(lp & 0xFFFF));
                int y = unchecked((short)((lp >> 16) & 0xFFFF));
                HandleMouseUp(x, y);
                return IntPtr.Zero;
            }

            case WmDestroy:
                KillTimer(hwnd, TimerIdMain);
                KillTimer(hwnd, TimerIdHover);
                KillTimer(hwnd, TimerIdZOrder);
                if (!_testMode)
                    PostQuitMessage(0);
                return IntPtr.Zero;
        }
        return Program.DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void StartStateWatcher()
    {
        if (_stateWatcher != null || !IsHandleCreated) return;
        try
        {
            Directory.CreateDirectory(Program.BaseDir);
            _stateWatcher = new FileSystemWatcher(Program.BaseDir, "widget-state.json")
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime,
                IncludeSubdirectories = false,
                EnableRaisingEvents = true,
            };
            FileSystemEventHandler onChanged = (_, _) =>
            {
                if (!IsHandleCreated) return;
                if (Interlocked.Exchange(ref _stateNotifyPending, 1) == 0)
                    PostMessageW(_hwnd, WmStateChanged, IntPtr.Zero, IntPtr.Zero);
            };
            RenamedEventHandler onRenamed = (_, _) =>
            {
                if (!IsHandleCreated) return;
                if (Interlocked.Exchange(ref _stateNotifyPending, 1) == 0)
                    PostMessageW(_hwnd, WmStateChanged, IntPtr.Zero, IntPtr.Zero);
            };
            _stateWatcher.Changed += onChanged;
            _stateWatcher.Created += onChanged;
            _stateWatcher.Renamed += onRenamed;
        }
        catch { }
    }

    private void UpdateMainTimerCadence()
    {
        if (!IsHandleCreated || _testMode) return;
        uint desired = _state.Monitor ? 1000u : 3000u;
        if (desired == _mainTimerMs) return;
        _mainTimerMs = desired;
        SetTimer(_hwnd, TimerIdMain, desired, IntPtr.Zero);
    }

    private void HandleHoverTimer()
    {
        KillTimer(Handle, TimerIdHover);
        if (_testMode || !_state.FlyoutOnHover || _dragging || _monitorHoverSent || _hover < 0 || _hover >= _blocks.Count)
            return;

        _monitorHoverSent = true;
        var hb = _blocks[_hover];
        var pt = new POINT { X = hb.Bounds.X, Y = hb.Bounds.Y };
        ClientToScreen(Handle, ref pt);
        string cmd = hb.Kind == BlockKind.Monitor
            ? "__monitor_hover__"
            : $"__group_hover__:{hb.GroupId}";
        WriteCommand(cmd, pt.X, pt.Y, hb.Bounds.Width, hb.Bounds.Height);
    }

    private void EnsureWinEventHooks()
    {
        if (_winEventProc != null) return;
        _winEventProc = OnWinEvent;
        _hookFg = SetWinEventHook(EventSystemForeground, EventSystemForeground, IntPtr.Zero, _winEventProc, 0, 0, WineventOutOfContext | WineventSkipOwnProcess);
        _hookCapture = SetWinEventHook(EventSystemCaptureEnd, EventSystemCaptureEnd, IntPtr.Zero, _winEventProc, 0, 0, WineventOutOfContext | WineventSkipOwnProcess);
    }

    private static bool IsPopupFlyoutOpen()
        => FindWindow(null, "GearDeck Flyout") != IntPtr.Zero
           || FindWindow(null, "GearDeck Monitor") != IntPtr.Zero;

    private void OnWinEvent(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (!IsHandleCreated || _testMode || _usingChildMode || IsPopupFlyoutOpen())
            return;
        if (eventType == EventSystemCaptureEnd)
        {
            if (!_state.Embedded || hwnd == IntPtr.Zero || _trayPid == 0)
                return;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid != _trayPid)
                return;
        }
        if (Interlocked.Exchange(ref _fgNotifyPending, 1) == 0)
            PostMessageW(Handle, WmForegroundChanged, IntPtr.Zero, IntPtr.Zero);
    }

    private void ScheduleZOrderBurst(params int[] delaysMs)
    {
        if (!IsHandleCreated || _testMode || delaysMs.Length == 0) return;
        _zOrderDelays = delaysMs;
        _zOrderStep = 0;
        SetTimer(Handle, TimerIdZOrder, (uint)Math.Max(16, delaysMs[0]), IntPtr.Zero);
    }

    private void HandleZOrderTimer()
    {
        KillTimer(Handle, TimerIdZOrder);
        if (!IsHandleCreated || _testMode) return;
        EnsureModeAndPosition(forceRender: false, forceZCheck: true);
        if (_zOrderDelays != null && ++_zOrderStep < _zOrderDelays.Length)
            SetTimer(Handle, TimerIdZOrder, (uint)Math.Max(16, _zOrderDelays[_zOrderStep]), IntPtr.Zero);
        else
            _zOrderDelays = null;
    }

    private void TickLoop()
    {
        if (ReadStateIfChanged())
        {
            SystemMetricsEngine.HwInfoBridgeEnabled = _state.HwInfoBridge;
            _dirtyRender = true;
            UpdateMainTimerCadence();
        }

        long now = Environment.TickCount64;
        if (_state.Monitor && (_lastStatsTick == 0 || now - _lastStatsTick >= 1000))
        {
            _metrics = SystemMetricsEngine.Sample(SystemMetricsEngine.FromMetricIds(_state.MonitorTop, _state.MonitorBottom));
            _lastStatsTick = now;
            _dirtyRender = true;
        }

        bool light = IsLightCached();
        if (light != _lastLight)
        {
            _lastLight = light;
            _dirtyRender = true;
        }

        EnsureModeAndPosition(forceRender: false);

        if ((!_initialTrimDone && now - _startTick >= 2500)
            || (_initialTrimDone && now - _lastTrimTick >= 300_000))
        {
            _initialTrimDone = true;
            _lastTrimTick = now;
            TrimWorkingSet();
        }
    }

    private bool ReadStateIfChanged()
    {
        try
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    var fi = new FileInfo(StatePath);
                    if (!fi.Exists) return false;
                    var writeUtc = fi.LastWriteTimeUtc;
                    long len = fi.Length;

                    if (writeUtc == _lastStateWriteUtc && len == _lastStateLength)
                        return false;

                    var json = File.ReadAllText(StatePath);
                    var parsed = JsonSerializer.Deserialize<WidgetState>(json);
                    if (parsed == null) return false;

                    if (parsed.Seq != 0 && parsed.Seq == _lastStateSeq &&
                        writeUtc == _lastStateWriteUtc && len == _lastStateLength)
                        return false;

                    _lastStateWriteUtc = writeUtc;
                    _lastStateLength = len;
                    _lastStateSeq = parsed.Seq;

                    if (Environment.TickCount64 < _localPositionOverrideUntil)
                    {
                        parsed.Align = _state.Align;
                        parsed.Offset = _state.Offset;
                        parsed.FloatX = _state.FloatX;
                        parsed.FloatY = _state.FloatY;
                    }
                    _state = parsed;
                    Program.SetDebugLogEnabled(parsed.Debug);
                    return true;
                }
                catch (IOException) when (attempt == 0)
                {
                    Thread.Sleep(25);
                }
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    private void EnsureModeAndPosition(bool forceRender, bool forceZCheck = false)
    {
        if (!IsHandleCreated) return;

        if (!_state.Embedded)
        {
            EnsureFloatingMode(forceRender);
            return;
        }

        IntPtr tray = FindWindow("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero) tray = FindWindow("Shell_SecondaryTrayWnd", null);
        if (tray == IntPtr.Zero)
        {
            if (!_loggedNoTray)
            {
                _loggedNoTray = true;
                Program.Log("waiting for Shell_TrayWnd");
            }
            return;
        }
        _loggedNoTray = false;
        GetWindowThreadProcessId(tray, out _trayPid);

        if (!GetWindowRect(tray, out var trayRect)) return;
        int trayW = trayRect.Right - trayRect.Left;
        int trayH = trayRect.Bottom - trayRect.Top;
        if (trayW <= 0 || trayH <= 0) return;

        if (!_testMode && !_childLayeredFailed &&
            FindWindowEx(tray, IntPtr.Zero, "Windows.UI.Composition.DesktopWindowContentBridge", null) != IntPtr.Zero)
        {
            _childLayeredFailed = true;
            Program.Log("Win11 taskbar detected -> using TopMost layered mode");
        }

        if (!_childLayeredFailed)
        {
            if (!_usingChildMode || _attachedTray != tray || !IsWindow(_attachedTray))
                AttachToTray(tray);
        }
        if (_childLayeredFailed && (_usingChildMode || !_floatingMode))
        {
            DetachToTopMost();
            _floatingMode = true;
            _appliedX = int.MinValue;
            _dirtyRender = true;
        }

        uint dpi = GetDpiForWindow(tray);
        if (dpi == 0) dpi = 96;
        double scale = dpi / 96.0;
        bool horizontal = trayW >= trayH;
        if (Math.Abs(scale - _lastScale) > 0.01) _dirtyRender = true;

        if (_dirtyRender || _layout == null || forceRender)
        {
            _layout = TaskbarRenderer.BuildLayout(_state, scale, horizontal ? trayH : trayW, _metrics);
            _blocks = _layout.Blocks;
            _width = _layout.Width;
            _height = _layout.Height;
        }

        int leftAnchor = (int)Math.Round(8 * scale);
        int rightBoundary = trayW - (int)Math.Round(160 * scale);
        if (horizontal)
        {
            if (IsWin11CenteredWithWidgets(tray))
                leftAnchor = (int)Math.Round(168 * scale);

            bool gotNotify = false;
            var notify = FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null);
            if (notify != IntPtr.Zero && GetWindowRect(notify, out var nr) && nr.Right > nr.Left && nr.Left > trayRect.Left + trayW / 2)
            {
                rightBoundary = nr.Left - trayRect.Left;
                gotNotify = true;
            }

            if (!gotNotify)
            {
                var rebar = FindWindowEx(tray, IntPtr.Zero, "ReBarWindow32", null);
                if (rebar != IntPtr.Zero && GetWindowRect(rebar, out var rr) && rr.Right > trayRect.Left + trayW / 2)
                    rightBoundary = rr.Right - trayRect.Left;
            }
        }

        _trayLeft = trayRect.Left;
        _trayTop = trayRect.Top;
        _lastTrayW = trayW;
        _lastTrayH = trayH;
        _lastLeftAnchor = leftAnchor;
        _lastRightBoundary = rightBoundary;
        _lastScale = scale;

        if (!_dragging)
        {
            if (Environment.TickCount64 < _localPositionOverrideUntil)
            {
                _relX = Math.Clamp(_relX, 0, Math.Max(0, trayW - _width));
                _relY = horizontal ? Math.Max(0, (trayH - _height) / 2) : Math.Clamp(_relY, 0, Math.Max(0, trayH - _height));
            }
            else if (horizontal)
            {
                _relX = WidgetLayoutRules.ComputeHorizontalRelX(_state.Align, _state.Offset, leftAnchor, rightBoundary, _width, trayW, scale);
                _relY = Math.Max(0, (trayH - _height) / 2);
            }
            else
            {
                _relX = Math.Max(0, (trayW - _width) / 2);
                _relY = WidgetLayoutRules.ComputeVerticalRelY(_state.Align, _state.Offset, _height, trayH, scale);
            }
        }

        if (_usingChildMode)
        {
            if (_appliedX != _relX || _appliedY != _relY || _appliedW != _width || _appliedH != _height || _appliedTopMost)
            {
                SetWindowPos(Handle, IntPtr.Zero, _relX, _relY, _width, _height, SwpNoActivate | SwpShowWindow);
                _appliedX = _relX; _appliedY = _relY; _appliedW = _width; _appliedH = _height; _appliedTopMost = false;
            }
            else if (GetWindow(Handle, GwHwndPrev) != IntPtr.Zero)
            {
                SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
            }
            if (_dirtyRender || forceRender)
                RenderCurrent();
        }
        else
        {
            if (IsFullscreenForegroundOnMonitor(tray, trayRect))
            {
                if (!_hiddenByFullscreen)
                {
                    ShowWindow(Handle, SwHide);
                    _hiddenByFullscreen = true;
                }
                return;
            }

            int sx = _trayLeft + _relX;
            int sy = _trayTop + _relY;
            if (_hiddenByFullscreen)
                _dirtyRender = true;
            if (!_hasRendered || _dirtyRender || forceRender)
                RenderCurrent();

            bool flyoutOpen = IsPopupFlyoutOpen();
            long now = Environment.TickCount64;
            bool behindTray = false;
            if (!flyoutOpen && (forceZCheck || now - _lastZCheckTick >= 800))
            {
                _lastZCheckTick = now;
                behindTray = !IsWindowAbove(Handle, tray);
            }
            bool needShow = _hiddenByFullscreen || !_everShown || !IsWindowVisible(Handle);
            bool needPos = _appliedX != sx || _appliedY != sy || _appliedW != _width || _appliedH != _height || !_appliedTopMost || _frameChangedPending;
            if (!flyoutOpen && (needShow || behindTray || needPos))
            {
                uint swpFlags = SwpNoActivate
                    | (needShow ? SwpShowWindow : 0u)
                    | (_frameChangedPending ? SwpFrameChanged : 0u);
                SetWindowPos(Handle, HwndTopMost, sx, sy, _width, _height, swpFlags);
                if (behindTray && !IsWindowAbove(Handle, tray) && now - _lastBounceTick >= 1000)
                {
                    _lastBounceTick = now;
                    SetWindowPos(Handle, HwndNoTopMost, 0, 0, 0, 0, SwpNoActivate | SwpNoMove | SwpNoSize | SwpNoRedraw);
                    SetWindowPos(Handle, HwndTopMost, sx, sy, _width, _height, SwpNoActivate | SwpNoMove | SwpNoSize | SwpNoRedraw);
                }
                _appliedX = sx; _appliedY = sy; _appliedW = _width; _appliedH = _height;
                _appliedTopMost = true;
                _hiddenByFullscreen = false;
                _everShown = true;
                _frameChangedPending = false;
            }
        }
    }

    private void EnsureFloatingMode(bool forceRender)
    {
        if (_usingChildMode || !_floatingMode)
        {
            DetachToTopMost();
            _floatingMode = true;
            _appliedX = int.MinValue;
            _dirtyRender = true;
        }

        uint dpi = GetDpiForWindow(Handle);
        if (dpi == 0) dpi = 96;
        double scale = dpi / 96.0;
        if (Math.Abs(scale - _lastScale) > 0.01) _dirtyRender = true;
        _lastScale = scale;

        if (_dirtyRender || _layout == null || forceRender)
        {
            _layout = TaskbarRenderer.BuildLayout(_state, scale, maxHeightPx: 0, _metrics);
            _blocks = _layout.Blocks;
            _width = _layout.Width;
            _height = _layout.Height;
        }

        if (!_dragging)
        {
            if (Environment.TickCount64 >= _localPositionOverrideUntil)
            {
                if (_state.FloatX >= -10000 && _state.FloatX != -1 && _state.FloatY >= -10000 && _state.FloatY != -1)
                {
                    _floatX = _state.FloatX;
                    _floatY = _state.FloatY;
                }
                else
                {
                    var wa = GetPrimaryWorkArea();
                    _floatX = wa.Right - _width - (int)Math.Round(24 * scale);
                    _floatY = wa.Bottom - _height - (int)Math.Round(24 * scale);
                }
            }
            var vs = GetVirtualScreen();
            _floatX = Math.Clamp(_floatX, vs.Left, Math.Max(vs.Left, vs.Right - _width));
            _floatY = Math.Clamp(_floatY, vs.Top, Math.Max(vs.Top, vs.Bottom - _height));
        }

        var widgetRect = new RECT { Left = _floatX, Top = _floatY, Right = _floatX + _width, Bottom = _floatY + _height };
        IntPtr mon = MonitorFromRect(ref widgetRect, MonitorDefaultToNearest);
        IntPtr tray = FindWindow("Shell_TrayWnd", null);
        if (IsFullscreenOnMonitor(mon, tray, default, checkTrayAutoHide: false))
        {
            if (!_hiddenByFullscreen)
            {
                ShowWindow(Handle, SwHide);
                _hiddenByFullscreen = true;
            }
            return;
        }
        if (_hiddenByFullscreen)
            _dirtyRender = true;

        if (!_hasRendered || _dirtyRender || forceRender)
            RenderCurrent();

        bool needShow = _hiddenByFullscreen || !_everShown || !IsWindowVisible(Handle);
        if (needShow || _frameChangedPending || _appliedX != _floatX || _appliedY != _floatY || _appliedW != _width || _appliedH != _height || !_appliedTopMost)
        {
            uint swpFlags = SwpNoActivate
                | (needShow ? SwpShowWindow : 0u)
                | (_frameChangedPending ? SwpFrameChanged : 0u);
            SetWindowPos(Handle, HwndTopMost, _floatX, _floatY, _width, _height, swpFlags);
            _appliedX = _floatX; _appliedY = _floatY; _appliedW = _width; _appliedH = _height;
            _appliedTopMost = true;
            _hiddenByFullscreen = false;
            _everShown = true;
            _frameChangedPending = false;
        }
    }

    private void AttachToTray(IntPtr tray)
    {
        _floatingMode = false;
        SetParent(Handle, tray);
        if (GetParent(Handle) != tray)
        {
            Program.Log($"SetParent failed err={Marshal.GetLastWin32Error()}");
            _childLayeredFailed = true;
            _usingChildMode = false;
            _attachedTray = IntPtr.Zero;
            return;
        }
        int style = GetWindowLong(Handle, GwlStyle);
        style = (style & ~(WsPopup | WsCaption | WsThickFrame)) | WsChild | WsVisible | WsClipSiblings;
        SetWindowLong(Handle, GwlStyle, style);

        int ex = GetWindowLong(Handle, GwlExStyle);
        int targetEx = (ex & ~(WsExAppWindow | WsExTopMost)) | WsExLayered | WsExToolWindow | WsExNoActivate;
        SetWindowLong(Handle, GwlExStyle, targetEx & ~WsExLayered);
        SetWindowLong(Handle, GwlExStyle, targetEx);

        _attachedTray = tray;
        _usingChildMode = true;
        _appliedX = int.MinValue;
        _dirtyRender = true;
    }

    internal bool AttachTestParent(IntPtr parentTray, WidgetState sampleState)
    {
        _state = sampleState;
        _lastLight = true;
        _metrics = new SystemMetricsSnapshot
        {
            CpuPercent = 14,
            RamPercent = 48,
            MemUsedGb = 15.4,
            MemTotalGb = 32.0,
        };
        _lastScale = 1.5;

        AttachToTray(parentTray);
        _layout = TaskbarRenderer.BuildLayout(_state, _lastScale, maxHeightPx: 72, _metrics);
        _blocks = _layout.Blocks;
        _width = _layout.Width;
        _height = _layout.Height;
        _relX = 40;
        _relY = 6;
        SetWindowPos(Handle, IntPtr.Zero, _relX, _relY, _width, _height, SwpNoActivate | SwpShowWindow);

        using var bmp = TaskbarRenderer.RenderBitmap(_layout, _lastLight, _state.Embedded, _lastScale, -1, _metrics);
        return ApplyBitmapToWindow(bmp, allowFallback: false);
    }

    private void DetachToTopMost()
    {
        if (_usingChildMode)
            SetParent(Handle, IntPtr.Zero);
        int style = GetWindowLong(Handle, GwlStyle);
        style = (style & ~(WsChild | WsCaption | WsThickFrame)) | WsPopup;
        SetWindowLong(Handle, GwlStyle, style);

        int ex = GetWindowLong(Handle, GwlExStyle);
        int targetEx = (ex & ~(WsExAppWindow | WsExTopMost)) | WsExLayered | WsExToolWindow | WsExNoActivate;
        SetWindowLong(Handle, GwlExStyle, targetEx);

        _usingChildMode = false;
        _attachedTray = IntPtr.Zero;
        _appliedTopMost = false;
        _frameChangedPending = true;
    }

    private void RenderCurrent()
    {
        if (!IsHandleCreated) return;
        _layout ??= TaskbarRenderer.BuildLayout(_state, _lastScale, _state.Embedded && _lastTrayH > 0 ? (_lastTrayW >= _lastTrayH ? _lastTrayH : _lastTrayW) : 0, _metrics);
        _blocks = _layout.Blocks;
        _width = _layout.Width;
        _height = _layout.Height;

        using var bmp = TaskbarRenderer.RenderBitmap(_layout, _lastLight, _state.Embedded, _lastScale, _hover, _metrics);
        ApplyBitmapToWindow(bmp, allowFallback: true);
        _dirtyRender = false;
    }

    private void ReleaseCachedDib()
    {
        if (_oldDibBmp != IntPtr.Zero && _dibMemDc != IntPtr.Zero)
            Program.SelectObject(_dibMemDc, _oldDibBmp);
        _oldDibBmp = IntPtr.Zero;
        if (_hDib != IntPtr.Zero)
        {
            Program.DeleteObject(_hDib);
            _hDib = IntPtr.Zero;
        }
        if (_dibMemDc != IntPtr.Zero)
        {
            Program.DeleteDC(_dibMemDc);
            _dibMemDc = IntPtr.Zero;
        }
        if (_dibScreenDc != IntPtr.Zero)
        {
            Program.ReleaseDC(IntPtr.Zero, _dibScreenDc);
            _dibScreenDc = IntPtr.Zero;
        }
        _dibBitsPtr = IntPtr.Zero;
        _dibW = 0;
        _dibH = 0;
    }

    private bool ApplyBitmapToWindow(SKBitmap bmp, bool allowFallback)
    {
        if (_dibScreenDc == IntPtr.Zero || _dibMemDc == IntPtr.Zero || _hDib == IntPtr.Zero
            || _dibBitsPtr == IntPtr.Zero || _dibW != bmp.Width || _dibH != bmp.Height)
        {
            ReleaseCachedDib();
            _dibScreenDc = Program.GetDC(IntPtr.Zero);
            _dibMemDc = Program.CreateCompatibleDC(_dibScreenDc);
            var bmi = new Program.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<Program.BITMAPINFOHEADER>(),
                biWidth = bmp.Width,
                biHeight = -bmp.Height, // top-down matching SKBitmap memory layout
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0,
            };
            _hDib = Program.CreateDIBSection(_dibMemDc, ref bmi, 0, out _dibBitsPtr, IntPtr.Zero, 0);
            if (_hDib == IntPtr.Zero || _dibBitsPtr == IntPtr.Zero)
            {
                ReleaseCachedDib();
                return false;
            }
            _oldDibBmp = Program.SelectObject(_dibMemDc, _hDib);
            _dibW = bmp.Width;
            _dibH = bmp.Height;
        }

        int rowBytes = bmp.Width * 4;
        using var pixmap = bmp.PeekPixels();
        if (pixmap == null || !pixmap.ReadPixels(pixmap.Info, _dibBitsPtr, rowBytes, 0, 0))
            return false;

        var size = new SIZE { cx = bmp.Width, cy = bmp.Height };
        var ptSrc = new POINT { X = 0, Y = 0 };
        var blend = new BLENDFUNCTION
        {
            BlendOp = 0,
            BlendFlags = 0,
            SourceConstantAlpha = 255,
            AlphaFormat = 1,
        };

        bool ok;
        if (_usingChildMode)
        {
            ok = UpdateLayeredWindow(Handle, _dibScreenDc, IntPtr.Zero, ref size, _dibMemDc, ref ptSrc, 0, ref blend, UlwAlpha);
            if (!ok && _attachedTray != IntPtr.Zero)
            {
                var ptDst = new POINT { X = _relX, Y = _relY };
                ClientToScreen(_attachedTray, ref ptDst);
                ok = UpdateLayeredWindowWithPos(Handle, _dibScreenDc, ref ptDst, ref size, _dibMemDc, ref ptSrc, 0, ref blend, UlwAlpha);
            }
        }
        else
        {
            var ptDst = new POINT
            {
                X = _state.Embedded ? _trayLeft + _relX : _floatX,
                Y = _state.Embedded ? _trayTop + _relY : _floatY,
            };
            ok = UpdateLayeredWindowWithPos(Handle, _dibScreenDc, ref ptDst, ref size, _dibMemDc, ref ptSrc, 0, ref blend, UlwAlpha);
            if (!ok)
                ok = UpdateLayeredWindow(Handle, _dibScreenDc, IntPtr.Zero, ref size, _dibMemDc, ref ptSrc, 0, ref blend, UlwAlpha);
        }

        if (!ok)
        {
            int err = Marshal.GetLastWin32Error();
            Program.Log($"UpdateLayeredWindow failed err={err} child={_usingChildMode}");
            if (allowFallback && _usingChildMode && !_childLayeredFailed)
            {
                _childLayeredFailed = true;
                PostMessageW(Handle, WmFallbackReevaluate, IntPtr.Zero, IntPtr.Zero);
            }
            return false;
        }

        _hasRendered = true;
        if (!_loggedRenderOk)
        {
            _loggedRenderOk = true;
            int px = _state.Embedded ? _relX : _floatX;
            int py = _state.Embedded ? _relY : _floatY;
            Program.Log($"rendered ok: mode={(_usingChildMode ? "child" : "topmost")} size={bmp.Width}x{bmp.Height} scale={_lastScale:F2} pos=({px},{py}) blocks={_blocks.Count}");
        }
        return true;
    }

    private void HandleMouseDown()
    {
        KillTimer(Handle, TimerIdHover);
        _dragging = true;
        _moved = false;
        GetCursorPos(out _dragCursorStart);
        _dragWinStartX = _state.Embedded ? _relX : _floatX;
        _dragWinStartY = _state.Embedded ? _relY : _floatY;
        SetCapture(Handle);
    }

    private void HandleMouseMove(int x, int y)
    {
        if (_dragging)
        {
            GetCursorPos(out var cur);
            int dx = cur.X - _dragCursorStart.X;
            int dy = cur.Y - _dragCursorStart.Y;
            int threshold = Math.Max(4, (int)Math.Round(4 * _lastScale));
            bool vertical = _state.Embedded && _lastTrayH > _lastTrayW;
            if (!_moved && (Math.Abs(dx) >= threshold || ((!_state.Embedded || vertical) && Math.Abs(dy) >= threshold)))
                _moved = true;

            if (_moved)
            {
                if (_state.Embedded)
                {
                    if (!vertical)
                    {
                        _relX = Math.Clamp(_dragWinStartX + dx, 0, Math.Max(0, _lastTrayW - _width));
                    }
                    else
                    {
                        _relY = Math.Clamp(_dragWinStartY + dy, 0, Math.Max(0, _lastTrayH - _height));
                    }
                    if (_usingChildMode)
                    {
                        SetWindowPos(Handle, IntPtr.Zero, _relX, _relY, 0, 0, SwpNoActivate | SwpNoSize | SwpNoZOrder);
                        _appliedX = _relX; _appliedY = _relY;
                    }
                    else
                    {
                        int sx = _trayLeft + _relX;
                        int sy = _trayTop + _relY;
                        SetWindowPos(Handle, HwndTopMost, sx, sy, 0, 0, SwpNoActivate | SwpNoSize);
                        _appliedX = sx; _appliedY = sy;
                    }
                }
                else
                {
                    var vs = GetVirtualScreen();
                    _floatX = Math.Clamp(_dragWinStartX + dx, vs.Left, Math.Max(vs.Left, vs.Right - _width));
                    _floatY = Math.Clamp(_dragWinStartY + dy, vs.Top, Math.Max(vs.Top, vs.Bottom - _height));
                    SetWindowPos(Handle, HwndTopMost, _floatX, _floatY, 0, 0, SwpNoActivate | SwpNoSize);
                    _appliedX = _floatX; _appliedY = _floatY;
                }
                return;
            }
        }

        int hit = _blocks.FindIndex(b => b.Bounds.Contains(x, y));
        if (hit != _hover)
        {
            _hover = hit;
            _monitorHoverSince = Environment.TickCount64;
            _monitorHoverSent = false;
            if (_state.FlyoutOnHover && hit >= 0)
                SetTimer(Handle, TimerIdHover, 180, IntPtr.Zero);
            else
                KillTimer(Handle, TimerIdHover);

            if (_state.FlyoutOnHover || (hit >= 0 && _blocks[hit].Kind == BlockKind.Monitor))
                SetTipText("");
            else
                SetTipText(hit >= 0 ? _blocks[hit].Tip : "");
            RenderCurrent();
        }
    }

    private void HandleMouseLeave()
    {
        KillTimer(Handle, TimerIdHover);
        _monitorHoverSent = false;
        if (_hover != -1)
        {
            _hover = -1;
            SetTipText("");
            RenderCurrent();
        }
    }

    private void HandleMouseUp(int x, int y)
    {
        ReleaseCapture();
        _dragging = false;
        if (_moved)
        {
            _moved = false;
            SavePosition();
            return;
        }

        var hit = _blocks.FirstOrDefault(b => b.Bounds.Contains(x, y));
        try
        {
            if (hit != null)
            {
                var pt = new POINT { X = hit.Bounds.X, Y = hit.Bounds.Y };
                ClientToScreen(Handle, ref pt);
                WriteCommand(hit.GroupId, pt.X, pt.Y, hit.Bounds.Width, hit.Bounds.Height);
            }

            bool mainRunning = false;
            if (Mutex.TryOpenExisting(@"Local\GearDeck.SingleInstance", out var existing))
            {
                mainRunning = true;
                existing.Dispose();
            }
            if (!mainRunning && !string.IsNullOrWhiteSpace(_state.MainExe) && File.Exists(_state.MainExe))
                Process.Start(new ProcessStartInfo(_state.MainExe) { UseShellExecute = true });
        }
        catch { }
    }

    private void SavePosition()
    {
        try
        {
            _localPositionOverrideUntil = Environment.TickCount64 + 2500;
            if (_state.Embedded)
            {
                if (_lastTrayW >= _lastTrayH)
                {
                    bool left = (_relX + _width / 2) < (_lastTrayW / 2);
                    _state.Align = left ? "left" : "right";
                    _state.Offset = WidgetLayoutRules.ComputeHorizontalOffsetDip(
                        _state.Align, _relX, _lastLeftAnchor, _lastRightBoundary, _width, _lastScale);
                }
                else
                {
                    bool top = (_relY + _height / 2) < (_lastTrayH / 2);
                    _state.Align = top ? "left" : "right";
                    _state.Offset = WidgetLayoutRules.ComputeVerticalOffsetDip(
                        _state.Align, _relY, _height, _lastTrayH, _lastScale);
                }
            }
            else
            {
                _state.FloatX = _floatX;
                _state.FloatY = _floatY;
            }

            var path = Path.Combine(Program.BaseDir, "widget-position.json");
            var tmpPath = path + ".tmp";
            Directory.CreateDirectory(Program.BaseDir);
            File.WriteAllText(tmpPath, JsonSerializer.Serialize(new
            {
                Seq = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Align = _state.Align,
                Offset = _state.Offset,
                FloatX = _state.FloatX,
                FloatY = _state.FloatY,
            }));
            File.Move(tmpPath, path, overwrite: true);
        }
        catch { }
    }

    private static void WriteCommand(string groupId, int x, int y, int w, int h)
    {
        try
        {
            var path = Path.Combine(Program.BaseDir, "widget-command.json");
            var tmpPath = path + ".tmp";
            Directory.CreateDirectory(Program.BaseDir);
            File.WriteAllText(tmpPath, JsonSerializer.Serialize(new
            {
                GroupId = groupId,
                Seq = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                X = x,
                Y = y,
                W = w,
                H = h,
            }));
            File.Move(tmpPath, path, overwrite: true);
        }
        catch { }
    }

    private static RECT GetPrimaryWorkArea()
    {
        var rc = new RECT();
        if (SystemParametersInfoW(0x0030 /* SPI_GETWORKAREA */, 0, ref rc, 0) && rc.Right > rc.Left && rc.Bottom > rc.Top)
            return rc;
        return new RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1040 };
    }

    private static RECT GetVirtualScreen()
    {
        int left = GetSystemMetrics(76 /* SM_XVIRTUALSCREEN */);
        int top = GetSystemMetrics(77 /* SM_YVIRTUALSCREEN */);
        int w = GetSystemMetrics(78 /* SM_CXVIRTUALSCREEN */);
        int h = GetSystemMetrics(79 /* SM_CYVIRTUALSCREEN */);
        if (w <= 0 || h <= 0)
            return new RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1080 };
        return new RECT { Left = left, Top = top, Right = left + w, Bottom = top + h };
    }

    private static bool IsWin11CenteredWithWidgets(IntPtr tray)
    {
        long now = Environment.TickCount64;
        if (s_win11CenteredTick != 0 && s_win11CenteredTray == tray && now - s_win11CenteredTick < 5000)
            return s_win11CenteredVal;

        bool result = false;
        try
        {
            if (FindWindowEx(tray, IntPtr.Zero, "Windows.UI.Composition.DesktopWindowContentBridge", null) != IntPtr.Zero)
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", writable: false);
                bool centered = key?.GetValue("TaskbarAl") is not int al || al != 0;
                bool widgetsOn = key?.GetValue("TaskbarDa") is not int da || da != 0;
                result = centered && widgetsOn;
            }
        }
        catch { result = false; }

        s_win11CenteredTray = tray;
        s_win11CenteredVal = result;
        s_win11CenteredTick = now;
        return result;
    }

    private static bool IsWindowAbove(IntPtr candidateAbove, IntPtr referenceBelow)
    {
        IntPtr cur = GetWindow(referenceBelow, GwHwndPrev);
        for (int steps = 0; cur != IntPtr.Zero && steps < 256; steps++)
        {
            if (cur == candidateAbove) return true;
            cur = GetWindow(cur, GwHwndPrev);
        }
        return false;
    }

    private bool IsFullscreenForegroundOnMonitor(IntPtr tray, RECT trayRect)
    {
        IntPtr mon = MonitorFromWindow(tray, MonitorDefaultToNearest);
        return IsFullscreenOnMonitor(mon, tray, trayRect, checkTrayAutoHide: true);
    }

    private bool IsFullscreenOnMonitor(IntPtr mon, IntPtr tray, RECT trayRect, bool checkTrayAutoHide)
    {
        try
        {
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(mon, ref mi)) return false;

            if (checkTrayAutoHide && WidgetLayoutRules.IsTrayAutoHidden(
                    trayRect.Left, trayRect.Top, trayRect.Right, trayRect.Bottom,
                    mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom))
                return true;

            bool taskbarReservesSpace = WidgetLayoutRules.DoesTaskbarReserveSpace(
                mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right, mi.rcWork.Bottom,
                mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom);

            uint trayPid = _trayPid;
            if (trayPid == 0 && tray != IntPtr.Zero)
                GetWindowThreadProcessId(tray, out trayPid);

            bool sysD3dFullscreen = false;
            bool sysBusyFullscreen = false;
            if (SHQueryUserNotificationState(out int quns) == 0)
            {
                sysD3dFullscreen = quns == QunsRunningD3dFullScreen;
                sysBusyFullscreen = quns == QunsBusy;
            }

            IntPtr fg = GetForegroundWindow();
            if (checkTrayAutoHide && (fg == tray || fg == Handle))
                return false;

            bool scanMonitorZOrder = false;
            if (fg == IntPtr.Zero)
            {
                IntPtr primaryRef = tray != IntPtr.Zero ? tray : Handle;
                if (sysD3dFullscreen && mon == MonitorFromWindow(primaryRef, MonitorDefaultToNearest))
                    return true;
                scanMonitorZOrder = true;
            }
            else if (MonitorFromWindow(fg, MonitorDefaultToNearest) != mon)
            {
                scanMonitorZOrder = true;
            }
            else
            {
                if (EvaluateCandidateFullscreen(
                        fg, mi, trayPid, taskbarReservesSpace,
                        isSystemFullscreen: sysD3dFullscreen || sysBusyFullscreen,
                        out bool isOverlay, out bool isShellPopup, out bool isDesktop))
                    return true;

                if (isDesktop || isShellPopup)
                    return false;
                if (isOverlay)
                    scanMonitorZOrder = true;
                else
                    return false;
            }

            if (!scanMonitorZOrder)
                return false;

            IntPtr cur = GetTopWindow(IntPtr.Zero);
            for (int steps = 0; cur != IntPtr.Zero && steps < 64; steps++)
            {
                if (cur != Handle && cur != tray && MonitorFromWindow(cur, MonitorDefaultToNearest) == mon)
                {
                    if (EvaluateCandidateFullscreen(
                            cur, mi, trayPid, taskbarReservesSpace,
                            isSystemFullscreen: false,
                            out bool isOverlay, out bool isShellPopup, out bool isDesktop))
                        return true;

                    if (isDesktop)
                        return false;
                    if (!isOverlay && !isShellPopup)
                        return false;
                }
                cur = GetWindow(cur, GwHwndNext);
            }

            return false;
        }
        catch { return false; }
    }

    private static bool EvaluateCandidateFullscreen(
        IntPtr hwnd,
        MONITORINFO mi,
        uint trayPid,
        bool taskbarReservesSpace,
        bool isSystemFullscreen,
        out bool isOverlay,
        out bool isShellPopup,
        out bool isDesktop)
    {
        isOverlay = false;
        isShellPopup = false;
        isDesktop = false;

        if (!IsWindowVisible(hwnd) || IsIconic(hwnd))
        {
            isOverlay = true;
            return false;
        }

        if (DwmGetWindowAttribute(hwnd, DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
        {
            isOverlay = true;
            return false;
        }

        var sb = new StringBuilder(128);
        int len = GetClassName(hwnd, sb, sb.Capacity);
        string className = len > 0 ? sb.ToString(0, len) : "";

        GetWindowThreadProcessId(hwnd, out uint hwndPid);
        bool sameProcessAsTray = hwndPid != 0 && hwndPid == trayPid;

        if (WidgetLayoutRules.IsDesktopClass(className))
        {
            isDesktop = true;
            return false;
        }

        int style = GetWindowLong(hwnd, GwlStyle);
        int exStyle = GetWindowLong(hwnd, GwlExStyle);
        if (WidgetLayoutRules.IsOverlayExStyle(exStyle))
        {
            isOverlay = true;
            return false;
        }

        if (WidgetLayoutRules.IsExcludedShellWindow(className, sameProcessAsTray, null))
        {
            isShellPopup = true;
            return false;
        }

        RECT rect;
        int dwmBounds = DwmGetWindowAttribute(hwnd, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out rect, Marshal.SizeOf<RECT>());
        if ((dwmBounds != 0 || rect.Right <= rect.Left || rect.Bottom <= rect.Top) && !GetWindowRect(hwnd, out rect))
            return false;

        bool isMaximized = IsZoomed(hwnd);
        if (!WidgetLayoutRules.ShouldTreatAsFullscreen(
                className, sameProcessAsTray, style, exStyle, isVisible: true, isCloaked: false,
                rect.Left, rect.Top, rect.Right, rect.Bottom,
                mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom,
                isMaximized: isMaximized,
                processName: null,
                taskbarReservesSpace: taskbarReservesSpace,
                isSystemFullscreen: isSystemFullscreen))
            return false;

        string? procName = null;
        if (hwndPid != 0)
        {
            try
            {
                using var p = Process.GetProcessById((int)hwndPid);
                procName = p.ProcessName;
            }
            catch { }
        }

        if (!WidgetLayoutRules.ShouldTreatAsFullscreen(
                className, sameProcessAsTray, style, exStyle, isVisible: true, isCloaked: false,
                rect.Left, rect.Top, rect.Right, rect.Bottom,
                mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom,
                isMaximized: isMaximized,
                processName: procName,
                taskbarReservesSpace: taskbarReservesSpace,
                isSystemFullscreen: isSystemFullscreen))
        {
            isShellPopup = true;
            return false;
        }

        return true;
    }

    private bool IsLightCached()
    {
        long now = Environment.TickCount64;
        if (_cachedLightTick != 0 && now - _cachedLightTick < 5000)
            return _cachedLightVal;

        _cachedLightVal = IsLight();
        _cachedLightTick = now;
        return _cachedLightVal;
    }

    private static void TrimWorkingSet()
    {
        try
        {
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
        }
        catch { }
    }

    private static bool IsLight()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", writable: false);
            return key?.GetValue("SystemUsesLightTheme") is int v && v != 0;
        }
        catch { return true; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_stateWatcher != null)
        {
            try { _stateWatcher.EnableRaisingEvents = false; _stateWatcher.Dispose(); } catch { }
            _stateWatcher = null;
        }
        ReleaseCachedDib();
        if (_hookFg != IntPtr.Zero) { UnhookWinEvent(_hookFg); _hookFg = IntPtr.Zero; }
        if (_hookCapture != IntPtr.Zero) { UnhookWinEvent(_hookCapture); _hookCapture = IntPtr.Zero; }
        _winEventProc = null;
        if (_tooltipHwnd != IntPtr.Zero) { Program.DestroyWindow(_tooltipHwnd); _tooltipHwnd = IntPtr.Zero; }
        if (_hwnd != IntPtr.Zero)
        {
            KillTimer(_hwnd, TimerIdMain);
            KillTimer(_hwnd, TimerIdHover);
            KillTimer(_hwnd, TimerIdZOrder);
            Program.DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
        Program.UnregisterClassW(_className, _hInstance);
        GC.KeepAlive(_wndProc);
    }

    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern bool SetProcessWorkingSetSize(IntPtr hProcess, IntPtr dwMinimumWorkingSetSize, IntPtr dwMaximumWorkingSetSize);

    private delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? cls, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? title);
    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int pquns);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetParent(IntPtr child, IntPtr parent);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll")] private static extern IntPtr GetTopWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref RECT lprc, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hWinEventHook);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref POINT lpPoint);
    [DllImport("user32.dll")] private static extern IntPtr SetCapture(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT lpEventTrack);
    [DllImport("user32.dll")] private static extern IntPtr SetTimer(IntPtr hWnd, uint nIDEvent, uint uElapse, IntPtr lpTimerFunc);
    [DllImport("user32.dll")] private static extern bool KillTimer(IntPtr hWnd, uint uIDEvent);
    [DllImport("user32.dll")] private static extern int GetMessageW(out Program.MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int nExitCode);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageW(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadCursorW(IntPtr hInstance, IntPtr lpCursorName);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
    [DllImport("user32.dll")] private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, ref RECT pvParam, uint fWinIni);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UpdateLayeredWindow(
        IntPtr hwnd, IntPtr hdcDst, IntPtr pptDst, ref SIZE psize, IntPtr hdcSrc,
        ref POINT pptSrc, uint crKey, ref BLENDFUNCTION pblend, uint dwFlags);

    [DllImport("user32.dll", EntryPoint = "UpdateLayeredWindow", SetLastError = true)]
    private static extern bool UpdateLayeredWindowWithPos(
        IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc,
        ref POINT pptSrc, uint crKey, ref BLENDFUNCTION pblend, uint dwFlags);

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TRACKMOUSEEVENT
    {
        public uint cbSize;
        public uint dwFlags;
        public IntPtr hwndTrack;
        public uint dwHoverTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOOLINFOW
    {
        public int cbSize;
        public uint uFlags;
        public IntPtr hwnd;
        public IntPtr uId;
        public RECT rect;
        public IntPtr hinst;
        public IntPtr lpszText;
        public IntPtr lParam;
        public IntPtr lpReserved;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BLENDFUNCTION
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }
}
