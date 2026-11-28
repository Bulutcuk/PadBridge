using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Windows.Forms;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;

namespace PadBridge;

public sealed partial class MainForm : Form
{
    // ───────────────────────── Durum ─────────────────────────
    private ViGEmClient? _vigem;
    private IXbox360Controller? _pad;
    private GlobalInput? _input;
    private Thread? _worker;
    private bool _periodRaised, _cleaned;

    private volatile bool _active;
    private volatile bool _quit;
    private volatile bool _ownForeground = true;

    private readonly object _padLock = new();
    private readonly object _accLock = new();
    private int _accDx, _accDy;
    private short _rx, _ry;
    private int _lastX, _lastY;
    private bool _haveLast;
    private IntPtr _parkedFor;

    private readonly HashSet<Keys> _down = new();       // şu an basılı ve yutulmuş tuşlar
    private readonly HashSet<Keys> _swallowed = new();  // down'u yutulan tuşlar (up'ı da yutulmalı)
    private Dictionary<Keys, XboxAction> _map = new();
    private Dictionary<Keys, XboxAction> _footMap = new(), _driveMap = new();
    private volatile bool _driving;
    private bool _f8Held;
    private List<KeyBinding> _driveBindings = new();
    private bool _altHeld, _altTap, _f9Held;

    private readonly List<KeyBinding> _footBindings = new();
    private int _page;                       // 0 = on foot, 1 = driving (page being edited)
    private bool _hotkeyDlg;
    private List<KeyBinding> _bindings => _page == 0 ? _footBindings : _driveBindings;
    private AppSettings _settings = new();

    private static readonly string ConfigDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PadBridge");
    private static readonly string BindingsPath = Path.Combine(ConfigDir, "bindings.json");
    private static readonly string DrivingPath = Path.Combine(ConfigDir, "bindings_driving.json");
    private static readonly string SettingsPath = Path.Combine(ConfigDir, "settings.json");
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private static readonly (XboxAction Action, Xbox360Button Button)[] ButtonTable =
    {
        (XboxAction.A, Xbox360Button.A), (XboxAction.B, Xbox360Button.B),
        (XboxAction.X, Xbox360Button.X), (XboxAction.Y, Xbox360Button.Y),
        (XboxAction.LB, Xbox360Button.LeftShoulder), (XboxAction.RB, Xbox360Button.RightShoulder),
        (XboxAction.LS, Xbox360Button.LeftThumb), (XboxAction.RS, Xbox360Button.RightThumb),
        (XboxAction.DPadUp, Xbox360Button.Up), (XboxAction.DPadDown, Xbox360Button.Down),
        (XboxAction.DPadLeft, Xbox360Button.Left), (XboxAction.DPadRight, Xbox360Button.Right),
        (XboxAction.Start, Xbox360Button.Start), (XboxAction.Back, Xbox360Button.Back),
        (XboxAction.Guide, Xbox360Button.Guide),
    };

    public MainForm()
    {
        Text = "PadBridge";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Bg;
        ForeColor = White;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

        // Küçük ekranlarda/yüksek DPI'da pencere ekrana sığsın (tasarım oranı korunur).
        var wa = (Screen.PrimaryScreen ?? Screen.AllScreens[0]).WorkingArea;
        double fit = Math.Min(1.0, Math.Min(wa.Width * 0.94 / DesignW, wa.Height * 0.94 / DesignH));
        ClientSize = new Size((int)(DesignW * fit), (int)(DesignH * fit));
        MinimumSize = new Size(800, 540);

        LoadSettings();
        ApplyHotkeys();
        LoadBindings();
        RebuildMap();
        InitUi();   // MainForm.Ui.cs

        FormClosing += (_, _) => Cleanup();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            int pref = 2; // DWMWCP_ROUND
            Win.DwmSetWindowAttribute(Handle, 33 /*DWMWA_WINDOW_CORNER_PREFERENCE*/, ref pref, sizeof(int));
        }
        catch { }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        // Kancalar baştan kurulur: böylece Sol Alt ile oyunun içinden de başlatılabilir.
        try
        {
            _input = new GlobalInput { KeyHandler = OnKey, MoveHandler = OnMouseMove };
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Could not install the keyboard/mouse hook.\n\n" + ex.Message,
                "PadBridge", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // ───────────────────────── Giriş işleme ─────────────────────────

    private void ApplyHotkeys()
    {
        Names.HotToggle = _settings.ToggleKey; Names.HotDriving = _settings.DrivingKey; Names.HotExit = _settings.ExitKey;
    }

    private bool OnKey(Keys key, bool down)
    {
        if (_hotkeyDlg) return false;
        // F9: çık (tuş tekrarını yoksay)
        if (key == _settings.ExitKey)
        {
            if (down) { if (!_f9Held) { _f9Held = true; BeginInvoke(new Action(Close)); } }
            else _f9Held = false;
            return false;
        }

        // F8: Driving Mode on/off
        if (key == _settings.DrivingKey)
        {
            if (down) { if (!_f8Held) { _f8Held = true; BeginInvoke(new Action(ToggleDriving)); } }
            else _f8Held = false;
            return false;
        }

        // Sol Alt: yalnızca "dokunma" (Alt+Tab, Alt+Enter gibi kombinasyonlarda tetiklenmez; tuş tekrarında çoklu tetiklenmez).
        if (key == _settings.ToggleKey)
        {
            if (down) { if (!_altHeld) { _altHeld = true; _altTap = true; } }
            else
            {
                bool tap = _altHeld && _altTap;
                _altHeld = false; _altTap = false;
                if (tap) BeginInvoke(new Action(Toggle));
            }
            return false;
        }
        if (down) _altTap = false;

        if (!_active) return false;

        lock (_padLock)
        {
            if (!down)
            {
                // Yalnızca down'u bizim yuttuğumuz tuşun up'ını yut; aksi halde oyunda "takılı tuş" kalır.
                if (!_swallowed.Remove(key)) return false;
                _down.Remove(key);
                ApplyLocked();
                return true;
            }

            if (_swallowed.Contains(key)) return true;                 // otomatik tekrar
            if (_ownForeground || _altHeld || !_map.ContainsKey(key)) return false;

            _swallowed.Add(key);
            _down.Add(key);
            ApplyLocked();
            return true;
        }
    }

    private bool OnMouseMove(int x, int y)
    {
        if (!_active || _ownForeground) { _haveLast = false; return false; }

        bool capture = _settings.CaptureMouse;
        int dx, dy;
        if (capture)
        {
            // Olay yutulduğu için imleç yerinde durur; (x,y) = imleç + hareket.
            Win.GetCursorPos(out var p);
            dx = x - p.X; dy = y - p.Y;
        }
        else
        {
            if (!_haveLast) { _lastX = x; _lastY = y; _haveLast = true; return false; }
            dx = x - _lastX; dy = y - _lastY; _lastX = x; _lastY = y;
        }

        if (dx != 0 || dy != 0)
            lock (_accLock) { _accDx += dx; _accDy += dy; }
        return capture;
    }

    // Tüm sanal kontrolcü durumunu basılı tuşlardan yeniden hesaplar (_padLock altında çağrılmalı).
    private void ApplyLocked()
    {
        if (_pad == null) return;

        var pressed = new HashSet<XboxAction>();
        foreach (var k in _down)
            if (_map.TryGetValue(k, out var a)) pressed.Add(a);

        foreach (var (action, button) in ButtonTable)
            _pad.SetButtonState(button, pressed.Contains(action));

        // Sol analog: aynı anda zıt tuşlar birbirini götürür; çapraz hareket daire içinde kalır.
        float lx = (pressed.Contains(XboxAction.LeftStickRight) ? 1 : 0) - (pressed.Contains(XboxAction.LeftStickLeft) ? 1 : 0);
        float ly = (pressed.Contains(XboxAction.LeftStickUp) ? 1 : 0) - (pressed.Contains(XboxAction.LeftStickDown) ? 1 : 0);
        if (lx != 0 && ly != 0) { lx *= 0.7071f; ly *= 0.7071f; }
        _pad.SetAxisValue(Xbox360Axis.LeftThumbX, (short)Math.Round(lx * 32767));
        _pad.SetAxisValue(Xbox360Axis.LeftThumbY, (short)Math.Round(ly * 32767));
        _pad.SetAxisValue(Xbox360Axis.RightThumbX, _rx);
        _pad.SetAxisValue(Xbox360Axis.RightThumbY, _ry);
        _pad.SetSliderValue(Xbox360Slider.LeftTrigger, pressed.Contains(XboxAction.LT) ? (byte)255 : (byte)0);
        _pad.SetSliderValue(Xbox360Slider.RightTrigger, pressed.Contains(XboxAction.RT) ? (byte)255 : (byte)0);
        _pad.SubmitReport();
    }

    // Fare → sağ analog. Ayrı iş parçacığında ~250 Hz çalışır.
    private void WorkerLoop()
    {
        var sw = Stopwatch.StartNew();
        double last = sw.Elapsed.TotalSeconds;
        double vx = 0, vy = 0;

        while (!_quit)
        {
            Thread.Sleep(4);
            double now = sw.Elapsed.TotalSeconds;
            double dt = Math.Max(0.001, now - last);
            last = now;

            if (!_active) { vx = vy = 0; continue; }

            UpdateForeground();

            int dx, dy;
            lock (_accLock) { dx = _accDx; dy = _accDy; _accDx = 0; _accDy = 0; }

            // Kısa üstel yumuşatma: 1000 Hz fare kuantizasyon titremesini giderir, durunca ~30 ms içinde sıfırlanır.
            double a = 1 - Math.Exp(-dt / 0.008);
            vx += (dx / dt - vx) * a;
            vy += (dy / dt - vy) * a;
            if (Math.Abs(vx) < 15) vx = 0;
            if (Math.Abs(vy) < 15) vy = 0;

            var s = _settings;
            double k = s.Sensitivity / s.FullScalePxPerSec;
            double sx = vx * k;
            double sy = (s.InvertY ? vy : -vy) * k;   // ekran Y aşağı pozitif, analog Y yukarı pozitif
            double mag = Math.Sqrt(sx * sx + sy * sy);

            if (mag < Math.Max(s.Deadzone, 1e-9)) { sx = 0; sy = 0; }
            else
            {
                double m = Math.Min(1.0, mag);
                double outMag = s.InnerDeadzone + (1 - s.InnerDeadzone) * m;   // oyunun iç ölü bölgesini aş
                double f = outMag / mag;
                sx *= f; sy *= f;
            }

            short nrx = (short)Math.Round(Math.Clamp(sx, -1, 1) * 32767);
            short nry = (short)Math.Round(Math.Clamp(sy, -1, 1) * 32767);

            lock (_padLock)
            {
                if (!_active) continue;
                if (nrx != _rx || nry != _ry)
                {
                    _rx = nrx; _ry = nry;
                    ApplyLocked();
                }
            }
        }
    }

    private void UpdateForeground()
    {
        IntPtr h = Win.GetForegroundWindow();
        bool own = h == IntPtr.Zero;
        if (!own)
        {
            Win.GetWindowThreadProcessId(h, out uint pid);
            own = pid == (uint)Environment.ProcessId;
        }
        _ownForeground = own;
        Win.SetCursorHidden(_active && !own && _settings.CaptureMouse);

        if (own) { _parkedFor = IntPtr.Zero; return; }

        // Fareyi hedef pencerenin ortasına bir kez park et (pencere değişince tekrar).
        if (_settings.CaptureMouse && h != _parkedFor && Win.GetWindowRect(h, out var r))
        {
            _parkedFor = h;
            Win.SetCursorPos(r.Left + r.Width / 2, r.Top + r.Height / 2);
            lock (_accLock) { _accDx = 0; _accDy = 0; }
        }
    }

    // ───────────────────────── Başlat / Durdur ─────────────────────────

    private void ToggleDriving()
    {
        _driving = !_driving;
        _page = _driving ? 1 : 0;
        lock (_padLock)
        {
            _down.Clear(); _swallowed.Clear();   // release held keys so nothing sticks across modes
            _map = _driving ? _driveMap : _footMap;
            ApplyLocked();
        }
        Text = "PadBridge" + (_active ? " • ACTIVE" : "") + (_driving ? " • DRIVING" : "");
        Invalidate();
    }

    private void Toggle() { if (_active) Stop(); else Start(); }

    private void Start()
    {
        if (_active) return;
        try
        {
            if (_pad == null)
            {
                _vigem = new ViGEmClient();
                _pad = _vigem.CreateXbox360Controller();
                _pad.AutoSubmitReport = false;   // tüm değişiklikleri tek raporda gönder
                _pad.Connect();
            }
        }
        catch (Exception ex)
        {
            try { _vigem?.Dispose(); } catch { }
            _vigem = null; _pad = null;
            MessageBox.Show(this,
                "Could not start the virtual Xbox controller.\n\nMake sure the ViGEmBus driver is installed.\n\n" + ex.Message,
                "PadBridge", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        ResetState();
        _haveLast = false;
        _parkedFor = IntPtr.Zero;
        UpdateForeground();

        if (_worker == null)
        {
            if (!_periodRaised) { Win.timeBeginPeriod(1); _periodRaised = true; }   // 1 ms zamanlayıcı çözünürlüğü
            _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "MouseToStick", Priority = ThreadPriority.AboveNormal };
            _worker.Start();
        }

        _active = true;
        Text = "PadBridge • ACTIVE" + (_driving ? " • DRIVING" : "");
        Invalidate();
    }

    private void Stop()
    {
        _active = false;
        Win.SetCursorHidden(false);
        ResetState();
        Text = "PadBridge";
        Invalidate();
    }

    private void ResetState()
    {
        lock (_padLock)
        {
            _down.Clear();
            _swallowed.Clear();
            _rx = 0; _ry = 0;
            lock (_accLock) { _accDx = 0; _accDy = 0; }
            ApplyLocked();
        }
    }

    private void Cleanup()
    {
        if (_cleaned) return;
        _cleaned = true;
        _quit = true;
        _active = false;
        Win.SetCursorHidden(false);
        try { _uiTimer.Stop(); _animTimer.Stop(); } catch { }
        try { _worker?.Join(300); } catch { }
        try { ResetState(); } catch { }
        try { _input?.Dispose(); } catch { }
        try { _pad?.Disconnect(); } catch { }
        try { _vigem?.Dispose(); } catch { }
        if (_periodRaised) { try { Win.timeEndPeriod(1); } catch { } }
    }

    // ───────────────────────── Ayarlar / atamalar ─────────────────────────

    private void LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath))
                _settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath)) ?? new AppSettings();
        }
        catch { _settings = new AppSettings(); }
        _settings.Clamp();
    }

    private void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(_settings, JsonOpts));
        }
        catch { }
    }

    private static List<KeyBinding> LoadList(string path, Func<List<KeyBinding>> defaults)
    {
        try
        {
            if (File.Exists(path))
            {
                var l = JsonSerializer.Deserialize<List<KeyBinding>>(File.ReadAllText(path));
                if (l != null) { var c = Names.Sanitize(l); if (c.Count > 0) return c; }
            }
        }
        catch { }
        return defaults();
    }

    private void LoadBindings()
    {
        _footBindings.Clear();
        _footBindings.AddRange(LoadList(BindingsPath, Names.Defaults));
        _driveBindings = LoadList(DrivingPath, Names.DrivingDefaults);
    }

    private void SaveBindings()
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            File.WriteAllText(BindingsPath, JsonSerializer.Serialize(_footBindings, JsonOpts));
            File.WriteAllText(DrivingPath, JsonSerializer.Serialize(_driveBindings, JsonOpts));
        }
        catch { }
    }

    private void RebuildMap()
    {
        var foot = new Dictionary<Keys, XboxAction>();
        foreach (var b in _footBindings) foot[b.Key] = b.Action;
        var drive = new Dictionary<Keys, XboxAction>();
        foreach (var b in _driveBindings) drive[b.Key] = b.Action;
        lock (_padLock) { _footMap = foot; _driveMap = drive; _map = _driving ? drive : foot; }
    }

    private void ShowHotkeys()
    {
        SetListen(ListenMode.None);
        _hotkeyDlg = true;
        try
        {
            using var dlg = new HotkeyDialog(_settings.ToggleKey, _settings.DrivingKey, _settings.ExitKey);
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            _settings.ToggleKey = dlg.Toggle; _settings.DrivingKey = dlg.Driving; _settings.ExitKey = dlg.Exit;
            ApplyHotkeys();
            SaveSettings();
            _footBindings.RemoveAll(b => Names.IsReserved(b.Key));
            _driveBindings.RemoveAll(b => Names.IsReserved(b.Key));
            Commit();
            ShowToast("Hotkeys updated", Green);
        }
        finally { _hotkeyDlg = false; }
    }
}
