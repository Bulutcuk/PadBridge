using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;

namespace PadBridge;

// Arayüz: tıklanabilir Xbox kontrolcüsü + seçili tuş paneli + ayarlar.
// Tüm çizim 1536x1024'lük "tasarım" koordinatlarında yapılır ve pencere boyutuna ölçeklenir.
public sealed partial class MainForm
{
    // ───────────────────────── Renkler ─────────────────────────
    // Palette sampled from the controller / logo artwork: neon purple on the left, gold on the right.
    private static readonly Color Bg = Color.FromArgb(14, 8, 28);
    private static readonly Color Violet = Color.FromArgb(176, 76, 255);
    private static readonly Color VioletSoft = Color.FromArgb(208, 156, 255);
    private static readonly Color Purple = Color.FromArgb(140, 52, 255);
    private static readonly Color Gold = Color.FromArgb(255, 178, 36);
    private static readonly Color Amber = Color.FromArgb(255, 146, 44);
    private static readonly Color White = Color.FromArgb(250, 246, 255);
    private static readonly Color Muted = Color.FromArgb(176, 160, 204);
    private static readonly Color Green = Color.FromArgb(57, 225, 131);

    private const int DesignW = 1536;
    private const int TopExtra = 20;                 // extra header height above the original 0..72 bar (room for the big logo)
    private const int DesignH = 1024 + TopExtra;

    private enum ListenMode { None, Replace, Add }

    private enum Hk
    {
        Start, Slider, Capture, Invert, Reset,
        Change, Add, Clear, Cancel, RemoveKey, MouseChip, Page, Hotkeys,
        Min, Max, Close
    }

    // ───────────────────────── Durum ─────────────────────────
    private Bitmap? _bg;
    private Image? _logo;
    private Bitmap? _ctrlSrc, _ctrlCache;           // controller artwork + cached device-size copy
    private readonly Dictionary<(int, bool), Font> _fonts = new();
    private System.Windows.Forms.Timer _uiTimer = null!;
    private System.Windows.Forms.Timer _animTimer = null!;
    private string _lastFooter = "";

    private readonly List<(RectangleF R, Hk K, int Tag)> _hits = new();
    private (Hk K, int Tag)? _hoverHit;
    private XboxAction? _sel = XboxAction.A;     // seçili Xbox tuşu
    private XboxAction? _hover;                  // fare altındaki Xbox tuşu
    private ListenMode _listen = ListenMode.None;
    private float _phase;                        // dinleme animasyonu
    private string _toast = "";
    private Color _toastColor = Color.White;
    private DateTime _toastUntil = DateTime.MinValue;
    private bool _draggingSlider;
    private static readonly RectangleF SliderD = new(1104, 748, 384, 28);

    private void InitUi()
    {
        GtaFonts.Load();
        LoadLogo();
        LoadController();

        MouseMove += MainForm_MouseMove;
        MouseDown += MainForm_MouseDown;
        MouseUp += MainForm_MouseUp;
        MouseLeave += (_, _) =>
        {
            if (_hover != null || _hoverHit != null) { _hover = null; _hoverHit = null; Invalidate(); }
        };

        _uiTimer = new System.Windows.Forms.Timer { Interval = 250 };
        _uiTimer.Tick += (_, _) =>
        {
            bool dirty = false;
            string f = FooterText();
            if (f != _lastFooter) { _lastFooter = f; dirty = true; }
            if (_toast.Length > 0 && DateTime.UtcNow > _toastUntil) { _toast = ""; dirty = true; }
            if (dirty) Invalidate();
        };
        _uiTimer.Start();

        _animTimer = new System.Windows.Forms.Timer { Interval = 40 };
        _animTimer.Tick += (_, _) => { _phase += 0.3f; Invalidate(); };
    }

    private string FooterText() => !_active
        ? $"Ready • Press START or tap {Names.KeyName(_settings.ToggleKey)} while in-game"
        : _ownForeground
            ? "Active • Switch to the game window — input is not captured yet"
            : $"Active • Capturing input • Tap {Names.KeyName(_settings.ToggleKey)} to stop";

    // ───────────────────────── Ölçekleme yardımcıları ─────────────────────────
    private float UiScale => ClientSize.Width <= 0 || ClientSize.Height <= 0
        ? 1f : Math.Min(ClientSize.Width / (float)DesignW, ClientSize.Height / (float)DesignH);

    private PointF UiOffsetF => new(
        (ClientSize.Width - DesignW * UiScale) / 2f,
        (ClientSize.Height - DesignH * UiScale) / 2f + TopExtra * UiScale);

    private RectangleF RF(float x, float y, float w, float h)
    {
        var o = UiOffsetF; var s = UiScale;
        return new RectangleF(o.X + x * s, o.Y + y * s, w * s, h * s);
    }

    private Rectangle RefRect(int x, int y, int w, int h) => Rectangle.Round(RF(x, y, w, h));

    private PointF DesignToDev(float x, float y)
    {
        var o = UiOffsetF; var s = UiScale;
        return new PointF(o.X + x * s, o.Y + y * s);
    }

    private PointF ToDesign(Point p)
    {
        var o = UiOffsetF; var s = UiScale;
        return new PointF((p.X - o.X) / s, (p.Y - o.Y) / s);
    }

    private int S(int v) => Math.Max(1, (int)Math.Round(v * UiScale));
    private float Sc(float v) => v * UiScale;

    // Kontrolcü yerel koordinatı (merkez = 0,0) → cihaz koordinatı
    private PointF Dp(float lx, float ly) => DesignToDev(Ctr.X + lx, Ctr.Y + ly);
    private RectangleF Dr(float lx, float ly, float w, float h) => RF(Ctr.X + lx, Ctr.Y + ly, w, h);

    private static GraphicsPath RoundRectF(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = Math.Max(2f, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    // ───────────────────────── Controller geometry ─────────────────────────
    // The artwork (Assets/controller.png) is 1536x1024. Hotspots below are measured in the artwork's own pixels,
    // scaled by K into design space and centred on Ctr. Badge positions are local design units (0,0 = Ctr).
    private const float K = 0.55f;
    private const float ImgW = 1536f, ImgH = 1024f;
    private static readonly PointF Ctr = new(544, 560);

    private static float Lx(float px) => (px - ImgW / 2f) * K;
    private static float Ly(float py) => (py - ImgH / 2f) * K;

    private sealed record Slot(XboxAction Action, float CX, float CY, float W, float H, bool Outer,
        float FX = 0, float FY = 0, float TX = 0, float TY = 0, bool Lead = false);

    private sealed record Round(XboxAction Action, float X, float Y, float R);                       // artwork px

    private sealed record PadRect(XboxAction Action, RectangleF R, bool Trigger, string Label);      // artwork px

    // Inner badge placed next to its button (artwork px position)
    private static Slot In(XboxAction a, float px, float py, float w = 70)
        => new(a, Lx(px), Ly(py), w, 26, false);

    // Inner badge with a short leader line (anchor on the button, end at the badge; artwork px)
    private static Slot InLead(XboxAction a, float px, float py, float w, float fx, float fy, float tx, float ty)
        => new(a, Lx(px), Ly(py), w, 26, false, Lx(fx), Ly(fy), Lx(tx), Ly(ty), true);

    // Outer-column badge (local design position) with a leader to an artwork-px anchor
    private static Slot Out(XboxAction a, float lx, float ly, float fx, float fy)
        => new(a, lx, ly, 120, 34, true, Lx(fx), Ly(fy), lx + (lx < 0 ? 60 : -60), ly, true);

    // Every Xbox button's badge showing the keyboard/mouse key bound to it (clickable).
    private static readonly Slot[] Slots =
    {
        // Triggers / bumpers / stick clicks: outer columns with leader lines
        Out(XboxAction.LT, -454, -215,  330,  -34),
        Out(XboxAction.LB, -454, -168,  300,   73),
        Out(XboxAction.LS, -454,  -10,  315,  373),
        Out(XboxAction.RT,  454, -215, 1206,  -34),
        Out(XboxAction.RB,  454, -168, 1250,   78),
        Out(XboxAction.RS,  454,   75, 1041,  580),
        // Back / Guide / Start
        InLead(XboxAction.Back,  610, 195, 70, 654, 254, 632, 219),
        new(XboxAction.Guide, 0, -300, 84, 26, false, 0, Ly(114), 0, -287, true),
        InLead(XboxAction.Start, 926, 195, 70, 886, 254, 904, 219),
        // Face buttons
        In(XboxAction.Y, 1151, 138),
        In(XboxAction.A, 1162, 480),
        In(XboxAction.X, 1030, 378),
        In(XboxAction.B, 1385, 311),
        // Left stick directions
        In(XboxAction.LeftStickUp,     395, 148, 64),
        In(XboxAction.LeftStickDown,   395, 438, 64),
        In(XboxAction.LeftStickLeft,   222, 293, 64),
        In(XboxAction.LeftStickRight,  548, 296, 64),
        // D-Pad
        In(XboxAction.DPadUp,    597, 352, 64),
        In(XboxAction.DPadDown,  597, 652, 64),
        In(XboxAction.DPadLeft,  405, 520, 64),
        In(XboxAction.DPadRight, 778, 503, 64),
    };

    private static readonly Round[] Rounds =
    {
        new(XboxAction.A, 1162, 393, 52),
        new(XboxAction.B, 1255, 311, 52),
        new(XboxAction.X, 1057, 304, 52),
        new(XboxAction.Y, 1151, 221, 52),
        new(XboxAction.Back,  654, 294, 38),
        new(XboxAction.Start, 886, 294, 38),
        new(XboxAction.Guide, 768, 177, 62),
        new(XboxAction.LS, 395, 293, 112),
        new(XboxAction.RS, 958, 497, 117),
    };

    private static readonly PadRect[] Pads =
    {
        new(XboxAction.LT, new RectangleF( 330, -62, 190, 56), true,  "LT"),
        new(XboxAction.RT, new RectangleF(1016, -62, 190, 56), true,  "RT"),
        new(XboxAction.LB, new RectangleF( 300,  40, 260, 66), false, "LB"),
        new(XboxAction.RB, new RectangleF( 990,  42, 260, 72), false, "RB"),
    };

    private static readonly (XboxAction Action, RectangleF R)[] DpadArms =
    {
        (XboxAction.DPadUp,    new RectangleF(560, 394, 72, 76)),
        (XboxAction.DPadDown,  new RectangleF(560, 534, 72, 80)),
        (XboxAction.DPadLeft,  new RectangleF(491, 469, 71, 66)),
        (XboxAction.DPadRight, new RectangleF(630, 469, 73, 66)),
    };

    // Artwork-px rectangle -> device rectangle
    private RectangleF PxRect(RectangleF r) => Dr(Lx(r.X), Ly(r.Y), r.Width * K, r.Height * K);

    private static readonly (Keys Key, string Text)[] Tray =
    {
        (Keys.LButton, "L-Click"), (Keys.RButton, "R-Click"), (Keys.MButton, "M-Click"),
        (Keys.XButton1, "Side 1"), (Keys.XButton2, "Side 2"), (Keys.Escape, "Esc"),
    };

    private static Color ActionColor(XboxAction a) => a switch
    {
        XboxAction.A => Color.FromArgb(120, 230, 40),
        XboxAction.B => Color.FromArgb(255, 70, 60),
        XboxAction.X => Color.FromArgb(40, 150, 255),
        XboxAction.Y => Color.FromArgb(255, 200, 40),
        XboxAction.Guide => Color.FromArgb(235, 215, 255),
        XboxAction.LS or XboxAction.LeftStickUp or XboxAction.LeftStickDown
            or XboxAction.LeftStickLeft or XboxAction.LeftStickRight => Amber,
        XboxAction.RS => Purple,
        _ => VioletSoft
    };

    // ───────────────────────── Bağlama yardımcıları ─────────────────────────
    private List<Keys> KeysOf(XboxAction a) =>
        _bindings.Where(b => b.Action == a).Select(b => b.Key).OrderBy(k => Names.KeyName(k)).ToList();

    private string SlotText(XboxAction a)
    {
        var keys = KeysOf(a);
        if (keys.Count == 0) return "—";
        string t = Names.ShortKey(keys[0]);
        return keys.Count > 1 ? $"{t} +{keys.Count - 1}" : t;
    }

    private void Commit()
    {
        RebuildMap();
        SaveBindings();
        Invalidate();
    }

    private void SetListen(ListenMode m)
    {
        _listen = m;
        _phase = 0;
        if (m != ListenMode.None) _animTimer.Start(); else _animTimer.Stop();
        Invalidate();
    }

    private void ShowToast(string text, Color c)
    {
        _toast = text;
        _toastColor = c;
        _toastUntil = DateTime.UtcNow.AddSeconds(5);
        Invalidate();
    }

    private void AssignKey(Keys raw, bool replace)
    {
        if (_sel is not XboxAction a) return;
        var key = Names.Normalize(raw);
        if (key == Keys.None) return;
        if (Names.IsReserved(key))
        {
            ShowToast("That key is a PadBridge hotkey (change them with the Hotkeys button).", Gold);
            return;
        }
        if (key is Keys.LWin or Keys.RWin or Keys.Apps)
        {
            ShowToast("Windows keys can't be assigned.", Gold);
            return;
        }

        var other = _bindings.FirstOrDefault(b => b.Key == key && b.Action != a);
        if (replace) _bindings.RemoveAll(b => b.Action == a);
        _bindings.RemoveAll(b => b.Key == key);
        _bindings.Add(new KeyBinding { Key = key, Action = a });
        Commit();
        SetListen(ListenMode.None);

        string msg = $"{Names.KeyName(key)} assigned to {Names.ActionName(a)}";
        if (other != null) msg += $"  (moved from {Names.ActionName(other.Action)})";
        ShowToast(msg, Green);
    }

    private void RemoveKey(Keys key)
    {
        if (_sel is not XboxAction a) return;
        _bindings.RemoveAll(b => b.Action == a && b.Key == key);
        Commit();
        ShowToast($"{Names.KeyName(key)} removed", Muted);
    }

    private void ClearSelected()
    {
        if (_sel is not XboxAction a) return;
        _bindings.RemoveAll(b => b.Action == a);
        SetListen(ListenMode.None);
        Commit();
        ShowToast($"All keys cleared for {Names.ActionName(a)}", Muted);
    }

    private void ResetBindings()
    {
        var r = MessageBox.Show(this, _page == 0 ? "Reset the ON FOOT bindings to their defaults?" : "Reset the DRIVING bindings to their defaults?", "PadBridge",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (r != DialogResult.Yes) return;
        _bindings.Clear();
        _bindings.AddRange(_page == 0 ? Names.Defaults() : Names.DrivingDefaults());
        SetListen(ListenMode.None);
        Commit();
        ShowToast("Default bindings restored", Green);
    }

    // ───────────────────────── Arka plan / yazı ─────────────────────────
    private Bitmap? LoadEmbedded(string name)
    {
        try
        {
            using var st = typeof(MainForm).Assembly.GetManifestResourceStream(name);
            if (st == null) return null;
            using var tmp = Image.FromStream(st);
            return new Bitmap(tmp);
        }
        catch { return null; }
    }

    private void LoadLogo()
    {
        _logo = LoadEmbedded("logo.png");
        if (_logo == null) return;
        try
        {
            // Window / taskbar icon: logo letter-boxed into a square
            using var sq = new Bitmap(64, 64, PixelFormat.Format32bppArgb);
            using (var ig = Graphics.FromImage(sq))
            {
                ig.InterpolationMode = InterpolationMode.HighQualityBicubic;
                float sc = Math.Min(64f / _logo.Width, 64f / _logo.Height);
                float w = _logo.Width * sc, h = _logo.Height * sc;
                ig.DrawImage(_logo, (64 - w) / 2, (64 - h) / 2, w, h);
            }
            Icon = Icon.FromHandle(sq.GetHicon());
        }
        catch { }
    }

    private void LoadController() => _ctrlSrc = LoadEmbedded("controller.png");

    private Rectangle CtrlRect()
        => Rectangle.Round(RF(Ctr.X - ImgW * K / 2, Ctr.Y - ImgH * K / 2, ImgW * K, ImgH * K));

    // Controller artwork scaled once to the current device size (a 1536x1024 bicubic resample every frame would be wasteful).
    private Bitmap? ControllerBitmap()
    {
        if (_ctrlSrc == null) return null;
        var r = CtrlRect();
        if (r.Width <= 0 || r.Height <= 0) return null;
        if (_ctrlCache == null || _ctrlCache.Width != r.Width || _ctrlCache.Height != r.Height)
        {
            _ctrlCache?.Dispose();
            _ctrlCache = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppPArgb);
            using var cg = Graphics.FromImage(_ctrlCache);
            cg.InterpolationMode = InterpolationMode.HighQualityBicubic;
            cg.PixelOffsetMode = PixelOffsetMode.HighQuality;
            cg.CompositingMode = CompositingMode.SourceCopy;
            cg.DrawImage(_ctrlSrc, new Rectangle(0, 0, r.Width, r.Height));
        }
        return _ctrlCache;
    }

    private void EnsureBackground()
    {
        int w = Math.Max(1, ClientSize.Width), h = Math.Max(1, ClientSize.Height);
        if (_bg != null && _bg.Width == w && _bg.Height == h) return;
        _bg?.Dispose();
        _bg = new Bitmap(w, h);
        using var g = Graphics.FromImage(_bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        using (var grad = new LinearGradientBrush(new Rectangle(0, 0, w, h), Color.Black, Color.Black, 90f))
        {
            grad.InterpolationColors = new ColorBlend
            {
                Positions = new[] { 0f, 0.5f, 1f },
                Colors = new[] { Color.FromArgb(12, 6, 24), Color.FromArgb(34, 12, 62), Color.FromArgb(12, 6, 24) }
            };
            g.FillRectangle(grad, 0, 0, w, h);
        }

        void Glow(float cx, float cy, float rx, float ry, Color c, int alpha)
        {
            using var gp = new GraphicsPath();
            gp.AddEllipse(cx - rx, cy - ry, rx * 2, ry * 2);
            using var pg = new PathGradientBrush(gp)
            {
                CenterColor = Color.FromArgb(alpha, c),
                SurroundColors = new[] { Color.FromArgb(0, c) }
            };
            g.FillPath(pg, gp);
        }

        Glow(w * 0.20f, h * 0.55f, w * 0.30f, h * 0.45f, Violet, 58);
        Glow(w * 0.62f, h * 0.60f, w * 0.30f, h * 0.45f, Gold, 40);
        Glow(w * 0.05f, h * 0.10f, w * 0.22f, h * 0.25f, Purple, 40);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        EnsureBackground();
        if (_bg != null) e.Graphics.DrawImageUnscaled(_bg, 0, 0);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        foreach (var f in _fonts.Values) f.Dispose();
        _fonts.Clear();
        Invalidate();
    }

    // GTA-style fonts: heavy display face for big text, narrower companion for small text.
    // Both only exist in Regular; they are heavy enough that Bold/Italic requests are simply ignored.
    private Font Fnt(float size, FontStyle style)
    {
        // Pixel units: independent of Windows DPI scaling, only follows the window scale.
        float px = Math.Max(6f, size * 96f / 72f * UiScale);
        bool display = size >= 18f;
        var key = ((int)Math.Round(px * 4), display);
        if (!_fonts.TryGetValue(key, out var f))
            _fonts[key] = f = GtaFonts.Create(px, display);
        return f;
    }

    private void DrawText(Graphics g, string text, Rectangle r, float size, Color color,
        FontStyle style = FontStyle.Regular, ContentAlignment align = ContentAlignment.MiddleLeft)
        => DrawTextF(g, text, r, size, color, style, align);

    private void DrawTextF(Graphics g, string text, RectangleF r, float size, Color color,
        FontStyle style = FontStyle.Regular, ContentAlignment align = ContentAlignment.MiddleLeft)
    {
        using var sf = new StringFormat(StringFormatFlags.NoWrap)
        {
            Alignment = align == ContentAlignment.MiddleCenter ? StringAlignment.Center
                      : align == ContentAlignment.MiddleRight ? StringAlignment.Far : StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            HotkeyPrefix = HotkeyPrefix.None
        };
        using var br = new SolidBrush(color);
        g.DrawString(text, Fnt(size, style), br, r, sf);
    }

    // Text width in design units
    private float MeasureD(Graphics g, string text, float size, FontStyle style)
    {
        using var sf = new StringFormat(StringFormat.GenericTypographic)
        {
            FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces
        };
        var sz = g.MeasureString(text, Fnt(size, style), PointF.Empty, sf);
        return sz.Width / UiScale;
    }

    private void DrawCaption(Graphics g, string text, float x, float y)
        => DrawTextF(g, text, RF(x, y, 380, 20), 10f, VioletSoft, FontStyle.Bold);

    // ───────────────────────── Çizim ─────────────────────────
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;

        _hits.Clear();
        DrawTopBar(g);
        DrawStage(g);
        DrawStartCard(g);
        DrawInspector(g);
        DrawSettingsCard(g);
        DrawFooter(g);
    }

    private void DrawCard(Graphics g, RectangleF r)
    {
        using var path = RoundRectF(r, Sc(22));
        using (var fill = new LinearGradientBrush(r, Color.FromArgb(214, 36, 21, 57), Color.FromArgb(214, 22, 13, 38), 90f))
            g.FillPath(fill, path);
        using (var glow = new Pen(Color.FromArgb(26, Violet), Sc(6)))
            g.DrawPath(glow, path);
        using var pen = new Pen(Color.FromArgb(58, 255, 255, 255), 1f);
        g.DrawPath(pen, path);
    }

    private void DrawPill(Graphics g, RectangleF r, string text, Color accent)
    {
        using var path = RoundRectF(r, r.Height / 2);
        using (var fill = new SolidBrush(Color.FromArgb(150, 48, 25, 66))) g.FillPath(fill, path);
        using var pen = new Pen(Color.FromArgb(150, accent), 1.2f);
        g.DrawPath(pen, path);
        // status dot (the heavy fonts have no "●" glyph, so it is drawn)
        float d = Sc(9);
        using (var db = new SolidBrush(accent)) g.FillEllipse(db, r.X + Sc(14), r.Y + (r.Height - d) / 2, d, d);
        DrawTextF(g, text, new RectangleF(r.X + Sc(22), r.Y, r.Width - Sc(22), r.Height), 12f, White, FontStyle.Bold, ContentAlignment.MiddleCenter);
    }

    private void DrawTopBar(Graphics g)
    {
        var bar = RF(0, -TopExtra, DesignW, 72 + TopExtra);
        using (var b = new LinearGradientBrush(bar, Color.FromArgb(200, 24, 8, 44), Color.FromArgb(120, 24, 8, 44), 0f))
            g.FillRectangle(b, bar);
        using (var pen = new Pen(Color.FromArgb(90, Violet), 1f))
            g.DrawLine(pen, DesignToDev(0, 72), DesignToDev(DesignW, 72));

        float textX = 24;
        if (_logo != null)
        {
            float lh = 84, lw = lh * _logo.Width / _logo.Height;
            g.DrawImage(_logo, RF(24, -16, lw, lh));
            textX = 24 + lw + 22;
        }
        DrawTextF(g, "PADBRIDGE", RF(textX, -10, 640, 44), 22, White);
        DrawTextF(g, "Turns your mouse and keyboard into a virtual Xbox 360 controller", RF(textX, 28, 720, 28), 11, VioletSoft,
            FontStyle.Bold);
        DrawButton(g, new RectangleF(900, 7, 190, 38), "ON FOOT", _page == 0, Hk.Page, 0);
        DrawButton(g, new RectangleF(1100, 7, 190, 38), "DRIVING", _page == 1, Hk.Page, 1);

        foreach (var (k, x) in new[] { (Hk.Min, 1336f), (Hk.Max, 1384f), (Hk.Close, 1432f) })
        {
            _hits.Add((new RectangleF(x, 6, 44, 40), k, 0));
            bool hov = _hoverHit is { } hh && hh.K == k;
            if (hov)
            {
                using var hp = RoundRectF(RF(x, 6, 44, 40), Sc(10));
                using var hb = new SolidBrush(k == Hk.Close ? Color.FromArgb(205, 232, 60, 80) : Color.FromArgb(50, 255, 255, 255));
                g.FillPath(hb, hp);
            }
            using var pen = new Pen(White, Math.Max(1.5f, Sc(1.8f))) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            var c = DesignToDev(x + 22, 26);
            float a = Sc(7);
            if (k == Hk.Min) g.DrawLine(pen, c.X - a, c.Y + Sc(3), c.X + a, c.Y + Sc(3));
            else if (k == Hk.Max) g.DrawRectangle(pen, c.X - a, c.Y - a, a * 2, a * 2);
            else
            {
                g.DrawLine(pen, c.X - a, c.Y - a, c.X + a, c.Y + a);
                g.DrawLine(pen, c.X + a, c.Y - a, c.X - a, c.Y + a);
            }
        }
    }

    // ───────────────────────── Sahne: kontrolcü ─────────────────────────
    private void DrawStage(Graphics g)
    {
        DrawCard(g, RF(24, 92, 1040, 836));
        DrawCaption(g, "XBOX CONTROLLER", 56, 114);
        DrawTextF(g, "Button Mapping", RF(56, 132, 640, 44), 26, White);

        bool lis = _listen != ListenMode.None;
        string hint = lis
            ? "Now press a key on your keyboard or pick a mouse button below   •   Esc: cancel"
            : "Click an Xbox button, then press a key on your keyboard";
        DrawTextF(g, hint, RF(58, 176, 900, 24), 12, lis ? Gold : Muted, FontStyle.Bold);
        DrawPill(g, RF(932, 112, 108, 34), _active ? "ACTIVE" : "READY", _active ? Green : Amber);

        DrawController(g);
        DrawMouseTray(g);
    }

    // Seçili / fare üstünde / dinleniyor durumuna göre kenar çizgisi
    private void StrokeShape(Graphics g, GraphicsPath path, XboxAction a, Color baseColor, float baseW)
    {
        bool sel = _sel == a, hov = _hover == a, lis = sel && _listen != ListenMode.None;
        if (lis)
        {
            int al = 150 + (int)(105 * (0.5 + 0.5 * Math.Sin(_phase)));
            using var gp = new Pen(Color.FromArgb(70, Gold), Math.Max(4f, Sc(10))) { LineJoin = LineJoin.Round };
            g.DrawPath(gp, path);
            using var p = new Pen(Color.FromArgb(Math.Min(255, al), Gold), Math.Max(2f, Sc(3))) { LineJoin = LineJoin.Round };
            g.DrawPath(p, path);
        }
        else if (sel)
        {
            using var gp = new Pen(Color.FromArgb(70, Violet), Math.Max(4f, Sc(9))) { LineJoin = LineJoin.Round };
            g.DrawPath(gp, path);
            using var p = new Pen(Violet, Math.Max(2f, Sc(3))) { LineJoin = LineJoin.Round };
            g.DrawPath(p, path);
        }
        else if (hov)
        {
            using var p = new Pen(Color.FromArgb(220, 255, 255, 255), Math.Max(2f, Sc(2.5f))) { LineJoin = LineJoin.Round };
            g.DrawPath(p, path);
        }
        else
        {
            using var p = new Pen(baseColor, baseW) { LineJoin = LineJoin.Round };
            g.DrawPath(p, path);
        }
    }

    private void TintIfActive(Graphics g, GraphicsPath path, XboxAction a, Color accent)
    {
        if (_sel != a && _hover != a) return;
        using var b = new SolidBrush(Color.FromArgb(_sel == a ? 70 : 40, accent));
        g.FillPath(b, path);
    }

    private void GlowEllipse(Graphics g, RectangleF r, Color c)
    {
        using var gp = new GraphicsPath();
        gp.AddEllipse(r);
        using var pg = new PathGradientBrush(gp)
        {
            CenterColor = c,
            SurroundColors = new[] { Color.FromArgb(0, c) }
        };
        g.FillPath(pg, gp);
    }

    private void DrawController(Graphics g)
    {
        // Soft light behind the artwork: purple on the left, gold on the right (like the controller's own lighting)
        GlowEllipse(g, RF(Ctr.X - 500, Ctr.Y - 300, 600, 620), Color.FromArgb(44, Violet));
        GlowEllipse(g, RF(Ctr.X - 100, Ctr.Y - 300, 600, 620), Color.FromArgb(34, Gold));

        foreach (var p in Pads) if (p.Trigger) DrawPad(g, p);

        var bmp = ControllerBitmap();
        if (bmp != null) g.DrawImageUnscaled(bmp, CtrlRect().Location);

        foreach (var p in Pads) if (!p.Trigger) DrawPad(g, p);
        foreach (var r in Rounds) DrawRound(g, r);
        foreach (var (a, rc) in DpadArms) DrawDpadArm(g, a, rc);

        // Leader lines first, then badges on top
        foreach (var s in Slots) if (s.Lead) DrawLeader(g, s);
        foreach (var s in Slots) DrawSlot(g, s);
    }

    // Triggers are drawn as pads above the artwork; bumpers are just a hotspot on the artwork with a small label.
    private void DrawPad(Graphics g, PadRect p)
    {
        var rc = PxRect(p.R);
        using var path = RoundRectF(rc, Sc(p.Trigger ? 14 : 12));
        bool left = p.Action == XboxAction.LT || p.Action == XboxAction.LB;

        if (p.Trigger)
        {
            Color c1 = left ? Color.FromArgb(124, 62, 214) : Color.FromArgb(236, 160, 34);
            Color c2 = left ? Color.FromArgb(40, 18, 88) : Color.FromArgb(104, 64, 12);
            using var b = new LinearGradientBrush(rc, c1, c2, 90f);
            g.FillPath(b, path);
        }
        TintIfActive(g, path, p.Action, ActionColor(p.Action));
        StrokeShape(g, path, p.Action,
            p.Trigger ? Color.FromArgb(180, left ? VioletSoft : Gold) : Color.Transparent,
            Math.Max(1.2f, Sc(1.5f)));

        float cx = rc.X + rc.Width / 2, cy = rc.Y + rc.Height / 2;
        if (!p.Trigger)
        {
            var pill = new RectangleF(cx - Sc(24), cy - Sc(11), Sc(48), Sc(22));
            using var pp = RoundRectF(pill, Sc(11));
            using var pb = new SolidBrush(Color.FromArgb(150, 18, 8, 36));
            g.FillPath(pb, pp);
        }
        DrawTextF(g, p.Label, p.Trigger ? rc : new RectangleF(cx - Sc(24), cy - Sc(11), Sc(48), Sc(22)), 12,
            White, FontStyle.Bold, ContentAlignment.MiddleCenter);
    }

    private void DrawDpadArm(Graphics g, XboxAction a, RectangleF px)
    {
        using var path = RoundRectF(PxRect(px), Sc(6));
        TintIfActive(g, path, a, ActionColor(a));
        StrokeShape(g, path, a, Color.Transparent, 1f);
    }

    // The artwork already contains the buttons; this only adds hover / selected / listening highlights on top.
    private void DrawRound(Graphics g, Round r)
    {
        var a = r.Action;
        var accent = ActionColor(a);
        float rr = r.R * K;
        var rc = Dr(Lx(r.X) - rr, Ly(r.Y) - rr, rr * 2, rr * 2);
        using var path = new GraphicsPath();
        path.AddEllipse(rc);

        TintIfActive(g, path, a, accent);
        StrokeShape(g, path, a, Color.Transparent, 1f);

        if (a == XboxAction.RS)
        {
            // small mouse icon: the right stick is always driven by the mouse
            float cx = rc.X + rc.Width / 2, cy = rc.Y + rc.Height / 2;
            using var pen = new Pen(Color.FromArgb(210, White), Math.Max(1.3f, Sc(1.6f)));
            var mr = new RectangleF(cx - Sc(7), cy - Sc(11), Sc(14), Sc(22));
            using var mp = RoundRectF(mr, Sc(7));
            using (var mb = new SolidBrush(Color.FromArgb(90, 10, 4, 24))) g.FillPath(mb, mp);
            g.DrawPath(pen, mp);
            g.DrawLine(pen, cx, cy - Sc(11), cx, cy - Sc(3));
        }
    }

    private void DrawLeader(Graphics g, Slot s)
    {
        bool on = _sel == s.Action || _hover == s.Action;
        using var pen = new Pen(Color.FromArgb(on ? 210 : 95, Violet), Math.Max(1f, Sc(1.3f)));
        var a = Dp(s.FX, s.FY);
        g.DrawLine(pen, a, Dp(s.TX, s.TY));
        using var dot = new SolidBrush(Color.FromArgb(on ? 240 : 150, Violet));
        float r = Sc(3);
        g.FillEllipse(dot, a.X - r, a.Y - r, r * 2, r * 2);
    }

    private void DrawSlot(Graphics g, Slot s)
    {
        var a = s.Action;
        bool sel = _sel == a, hov = _hover == a, lis = sel && _listen != ListenMode.None;
        var rc = Dr(s.CX - s.W / 2, s.CY - s.H / 2, s.W, s.H);
        using var path = RoundRectF(rc, rc.Height / 2);

        Color fill = sel ? Color.FromArgb(244, 66, 28, 86)
                   : hov ? Color.FromArgb(240, 50, 32, 80)
                   : Color.FromArgb(232, 30, 20, 50);
        using (var fb = new SolidBrush(fill)) g.FillPath(fb, path);

        if (lis)
        {
            int al = 150 + (int)(105 * (0.5 + 0.5 * Math.Sin(_phase)));
            using var pen = new Pen(Color.FromArgb(Math.Min(255, al), Gold), Math.Max(2f, Sc(2.5f)));
            g.DrawPath(pen, path);
        }
        else if (sel)
        {
            using var pen = new Pen(Violet, Math.Max(2f, Sc(2.2f)));
            g.DrawPath(pen, path);
        }
        else
        {
            using var pen = new Pen(hov ? Color.FromArgb(200, 255, 255, 255) : Color.FromArgb(62, 255, 255, 255), 1.2f);
            g.DrawPath(pen, path);
        }

        string text = SlotText(a);
        bool empty = text == "—";
        var textColor = empty ? Muted : White;

        if (s.Outer)
        {
            // Soldaki renkli etiket (LT, LB, L3 ...)
            float d = rc.Height - Sc(8);
            var tag = new RectangleF(rc.X + Sc(4), rc.Y + Sc(4), d, d);
            var accent = ActionColor(a);
            using (var tb = new SolidBrush(Color.FromArgb(52, accent))) g.FillEllipse(tb, tag);
            DrawTextF(g, Names.Tag(a), tag, 9.5f, accent, FontStyle.Bold, ContentAlignment.MiddleCenter);
            var tr = new RectangleF(tag.Right + Sc(8), rc.Y, rc.Right - tag.Right - Sc(16), rc.Height);
            DrawTextF(g, text, tr, 12, textColor, FontStyle.Bold);
        }
        else
        {
            var tr = new RectangleF(rc.X + Sc(4), rc.Y, rc.Width - Sc(8), rc.Height);
            DrawTextF(g, text, tr, 11.5f, textColor, FontStyle.Bold, ContentAlignment.MiddleCenter);
        }
    }

    // Fare tuşları şeridi: dinleme sırasında fare tuşu atamak için
    private void DrawMouseTray(Graphics g)
    {
        DrawCaption(g, "MOUSE BUTTONS", 56, 867);
        float x = 200;
        bool enabled = _sel != null;
        foreach (var (key, text) in Tray)
        {
            var dr = new RectangleF(x, 858, 124, 38);
            if (enabled) _hits.Add((dr, Hk.MouseChip, (int)key));
            bool hov = enabled && _hoverHit is { } hh && hh.K == Hk.MouseChip && hh.Tag == (int)key;
            bool lis = enabled && _listen != ListenMode.None;

            var rc = RF(dr.X, dr.Y, dr.Width, dr.Height);
            using var path = RoundRectF(rc, rc.Height / 2);
            using (var fb = new SolidBrush(Color.FromArgb(enabled ? (hov ? 240 : 226) : 150, hov ? Color.FromArgb(54, 34, 84) : Color.FromArgb(30, 20, 50))))
                g.FillPath(fb, path);

            Color border = !enabled ? Color.FromArgb(40, 255, 255, 255)
                : lis ? Color.FromArgb(140 + (int)(90 * (0.5 + 0.5 * Math.Sin(_phase))), Gold)
                : hov ? Color.FromArgb(210, 255, 255, 255)
                : Color.FromArgb(70, 255, 255, 255);
            using (var pen = new Pen(border, lis ? Math.Max(1.6f, Sc(2f)) : 1.2f)) g.DrawPath(pen, path);

            DrawTextF(g, text, new RectangleF(rc.X + Sc(14), rc.Y, Sc(70), rc.Height), 12,
                enabled ? White : Muted, FontStyle.Bold);

            var bound = _bindings.FirstOrDefault(b => b.Key == key);
            if (bound != null)
                DrawTextF(g, Names.Tag(bound.Action), new RectangleF(rc.Right - Sc(54), rc.Y, Sc(42), rc.Height), 10,
                    ActionColor(bound.Action), FontStyle.Bold, ContentAlignment.MiddleRight);
            x += 132;
        }
    }

    // ───────────────────────── Sağ sütun ─────────────────────────
    private void DrawStartCard(Graphics g)
    {
        DrawCard(g, RF(1080, 92, 432, 140));

        _hits.Add((new RectangleF(1104, 112, 384, 72), Hk.Start, 0));
        bool hov = _hoverHit is { } hh && hh.K == Hk.Start;
        var br = RF(1104, 112, 384, 72);
        using (var path = RoundRectF(br, br.Height / 2))
        {
            using var fill = new LinearGradientBrush(br,
                hov ? Color.FromArgb(240, 96, 255) : Purple,
                _active ? Color.FromArgb(255, 118, 92) : Gold, LinearGradientMode.Horizontal);
            g.FillPath(fill, path);
            using var edge = new Pen(Color.FromArgb(160, Violet), Math.Max(1.5f, Sc(2f)));
            g.DrawPath(edge, path);
        }

        float isz = Sc(26);
        float ix = br.Left + br.Width / 2 - Sc(84), iy = br.Top + br.Height / 2 - isz / 2;
        using (var wb = new SolidBrush(White))
        {
            if (_active) g.FillRectangle(wb, ix, iy, isz, isz);
            else g.FillPolygon(wb, new[] { new PointF(ix, iy), new PointF(ix + isz, iy + isz / 2), new PointF(ix, iy + isz) });
        }
        DrawTextF(g, _active ? "STOP" : "START", new RectangleF(ix + isz + Sc(16), br.Top, Sc(190), br.Height),
            24, White);

        string st = _active ? (_driving ? $"Active • DRIVING MODE ({Names.KeyName(_settings.DrivingKey)} = on foot)" : "Active — input is captured once you switch to the game") : $"Ready — you can also start by tapping {Names.KeyName(_settings.ToggleKey)}";
        float w = MeasureD(g, st, 11, FontStyle.Bold) + 18;
        float sx = 1104 + (384 - w) / 2;
        var dot = RF(sx, 205, 10, 10);
        using (var db = new SolidBrush(_active ? Green : Amber)) g.FillEllipse(db, dot);
        DrawTextF(g, st, RF(sx + 18, 196, 384, 28), 11, Muted, FontStyle.Bold);
    }

    private void DrawInspector(Graphics g)
    {
        DrawCard(g, RF(1080, 246, 432, 396));
        DrawCaption(g, "SELECTED XBOX BUTTON", 1104, 268);

        if (_sel is not XboxAction a)
        {
            DrawTextF(g, "Click a button on the controller", RF(1104, 400, 384, 40), 14, Muted,
                FontStyle.Bold, ContentAlignment.MiddleCenter);
            return;
        }

        var accent = ActionColor(a);

        // Simge + ad
        var ic = RF(1104, 294, 58, 58);
        using (var ib = new SolidBrush(Color.FromArgb(46, accent))) g.FillEllipse(ib, ic);
        using (var ip = new Pen(Color.FromArgb(220, accent), Math.Max(1.5f, Sc(2f)))) g.DrawEllipse(ip, ic);
        DrawTextF(g, Names.Tag(a), ic, 12, accent, FontStyle.Bold, ContentAlignment.MiddleCenter);
        DrawTextF(g, Names.ActionName(a), RF(1176, 290, 312, 38), 21, White);
        DrawTextF(g, Names.ActionLong(a), RF(1176, 326, 312, 26), 12, Muted, FontStyle.Bold);

        // Atanmış tuşlar
        var keys = KeysOf(a);
        DrawCaption(g, $"ASSIGNED KEYS ({keys.Count})", 1104, 372);
        if (keys.Count == 0)
        {
            DrawTextF(g, "No keys assigned yet", RF(1104, 398, 384, 36), 13, Muted, FontStyle.Italic);
        }
        else
        {
            float cx = 1104, cy = 398;
            foreach (var k in keys)
            {
                string name = Names.KeyName(k);
                float w = MeasureD(g, name, 12.5f, FontStyle.Bold) + 14 + 34;
                if (cx + w > 1488) { cx = 1104; cy += 44; }
                if (cy > 480) break;   // en fazla 3 satır

                var dr = new RectangleF(cx, cy, w, 36);
                _hits.Add((new RectangleF(cx + w - 34, cy, 34, 36), Hk.RemoveKey, (int)k));

                var rc = RF(dr.X, dr.Y, dr.Width, dr.Height);
                using (var path = RoundRectF(rc, rc.Height / 2))
                {
                    using var fb = new SolidBrush(Color.FromArgb(26, 255, 255, 255));
                    g.FillPath(fb, path);
                    using var pen = new Pen(Color.FromArgb(110, Violet), 1.2f);
                    g.DrawPath(pen, path);
                }
                DrawTextF(g, name, new RectangleF(rc.X + Sc(14), rc.Y, rc.Width - Sc(48), rc.Height), 12.5f, White, FontStyle.Bold);

                bool xh = _hoverHit is { } hh && hh.K == Hk.RemoveKey && hh.Tag == (int)k;
                using (var xp = new Pen(xh ? Color.FromArgb(255, 120, 130) : Muted, Math.Max(1.4f, Sc(1.8f))) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    float xc = rc.Right - Sc(18), yc = rc.Y + rc.Height / 2, q = Sc(4.5f);
                    g.DrawLine(xp, xc - q, yc - q, xc + q, yc + q);
                    g.DrawLine(xp, xc + q, yc - q, xc - q, yc + q);
                }
                cx += w + 8;
            }
        }

        // Durum satırı: dinleme / bildirim / ipucu
        var sr = RF(1104, 524, 384, 34);
        if (_listen != ListenMode.None)
        {
            float pulse = (float)(0.5 + 0.5 * Math.Sin(_phase));
            using var path = RoundRectF(sr, sr.Height / 2);
            using (var fb = new SolidBrush(Color.FromArgb(30 + (int)(40 * pulse), Gold))) g.FillPath(fb, path);
            using (var pen = new Pen(Color.FromArgb(200, Gold), 1.4f)) g.DrawPath(pen, path);
            DrawTextF(g, _listen == ListenMode.Replace ? "Press a key…   (Esc: cancel)" : "Press a key to add…   (Esc: cancel)",
                sr, 12, Gold, FontStyle.Bold, ContentAlignment.MiddleCenter);
        }
        else if (_toast.Length > 0)
        {
            DrawTextF(g, _toast, sr, 11.5f, _toastColor, FontStyle.Bold, ContentAlignment.MiddleCenter);
        }
        else
        {
            DrawTextF(g, "Use the strip under the controller for mouse buttons", sr, 10.5f, Muted,
                FontStyle.Italic, ContentAlignment.MiddleCenter);
        }

        // Düğmeler
        if (_listen != ListenMode.None)
        {
            DrawButton(g, new RectangleF(1104, 568, 190, 44), "Cancel  (Esc)", true, Hk.Cancel);
            DrawButton(g, new RectangleF(1302, 568, 100, 44), "+ Add Key", false, Hk.Add, 0, false);
            DrawButton(g, new RectangleF(1410, 568, 78, 44), "Clear", false, Hk.Clear, 0, false);
        }
        else
        {
            DrawButton(g, new RectangleF(1104, 568, 190, 44), "Change Key", true, Hk.Change);
            DrawButton(g, new RectangleF(1302, 568, 100, 44), "+ Add Key", false, Hk.Add);
            DrawButton(g, new RectangleF(1410, 568, 78, 44), "Clear", false, Hk.Clear);
        }
    }

    private void DrawButton(Graphics g, RectangleF dr, string text, bool primary, Hk k, int tag = 0, bool enabled = true)
    {
        if (enabled) _hits.Add((dr, k, tag));
        bool hov = enabled && _hoverHit is { } hh && hh.K == k && hh.Tag == tag;
        var rc = RF(dr.X, dr.Y, dr.Width, dr.Height);
        using var path = RoundRectF(rc, rc.Height / 2);
        if (primary)
        {
            using var fill = new LinearGradientBrush(rc,
                hov ? Color.FromArgb(240, 96, 255) : Purple,
                hov ? Color.FromArgb(255, 182, 96) : Gold, LinearGradientMode.Horizontal);
            g.FillPath(fill, path);
        }
        else
        {
            using var fill = new SolidBrush(Color.FromArgb(hov ? 58 : 26, 255, 255, 255));
            g.FillPath(fill, path);
            using var pen = new Pen(Color.FromArgb(enabled ? 130 : 50, Violet), 1.2f);
            g.DrawPath(pen, path);
        }
        DrawTextF(g, text, rc, 12.5f, enabled ? White : Color.FromArgb(120, Muted), FontStyle.Bold, ContentAlignment.MiddleCenter);
    }

    private void DrawCheckbox(Graphics g, RectangleF dr, bool on, string label, Hk k)
    {
        _hits.Add((dr, k, 0));
        bool hov = _hoverHit is { } hh && hh.K == k;
        var box = RF(dr.X, dr.Y + (dr.Height - 24) / 2, 24, 24);
        using (var path = RoundRectF(box, Sc(6)))
        {
            if (on) { using var f = new SolidBrush(Violet); g.FillPath(f, path); }
            using var pen = new Pen(hov ? White : Violet, 1.6f);
            g.DrawPath(pen, path);
        }
        if (on)
        {
            using var ck = new Pen(White, Math.Max(2f, Sc(3))) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLines(ck, new[]
            {
                new PointF(box.Left + box.Width * 0.22f, box.Top + box.Height * 0.52f),
                new PointF(box.Left + box.Width * 0.43f, box.Top + box.Height * 0.72f),
                new PointF(box.Left + box.Width * 0.78f, box.Top + box.Height * 0.30f)
            });
        }
        DrawTextF(g, label, RF(dr.X + 38, dr.Y, dr.Width - 38, dr.Height), 13, White, FontStyle.Bold);
    }

    private void DrawSettingsCard(Graphics g)
    {
        DrawCard(g, RF(1080, 656, 432, 272));
        DrawCaption(g, "MOUSE SETTINGS", 1104, 678);

        DrawTextF(g, "Sensitivity", RF(1104, 700, 240, 34), 14, White, FontStyle.Bold);
        DrawPill(g, RF(1420, 702, 68, 30), $"{_settings.Sensitivity:0.0}x", Purple);

        // Kaydırıcı
        _hits.Add((RectangleF.Inflate(SliderD, 10, 12), Hk.Slider, 0));
        double t = Math.Clamp((_settings.Sensitivity - 0.1) / 2.9, 0, 1);
        var sr = RF(SliderD.X, SliderD.Y, SliderD.Width, SliderD.Height);
        float y = sr.Y + sr.Height / 2;
        using (var track = new Pen(Color.FromArgb(90, 118, 61, 139), Math.Max(4f, Sc(8))) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawLine(track, sr.Left, y, sr.Right, y);
        float x = sr.Left + (float)(sr.Width * t);
        using (var act = new Pen(Purple, Math.Max(4f, Sc(8))) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawLine(act, sr.Left, y, x, y);
        using (var knob = new SolidBrush(Color.FromArgb(244, 240, 252)))
            g.FillEllipse(knob, x - Sc(12), y - Sc(12), Sc(24), Sc(24));

        DrawCheckbox(g, new RectangleF(1104, 794, 384, 34), _settings.CaptureMouse, "Lock mouse while in game", Hk.Capture);
        DrawCheckbox(g, new RectangleF(1104, 832, 384, 34), _settings.InvertY, "Invert Y axis", Hk.Invert);

        DrawButton(g, new RectangleF(1104, 878, 186, 38), "Reset Page", false, Hk.Reset);
        DrawButton(g, new RectangleF(1302, 878, 186, 38), "Hotkeys...", false, Hk.Hotkeys);
    }

    private void DrawFooter(Graphics g)
    {
        var f = RF(24, 942, 1488, 60);
        using (var path = RoundRectF(f, Sc(20)))
        {
            using var fill = new SolidBrush(Color.FromArgb(205, 24, 9, 39));
            g.FillPath(fill, path);
            using var pen = new Pen(Color.FromArgb(58, 255, 255, 255), 1f);
            g.DrawPath(pen, path);
        }

        DrawTextF(g, "Settings:  %APPDATA%\\PadBridge", RF(52, 952, 560, 40), 11.5f, Muted, FontStyle.Bold);
        DrawTextF(g, FooterText(), RF(620, 952, 760, 40), 11.5f, White, FontStyle.Bold, ContentAlignment.MiddleRight);

        var dot = RF(1400, 971, 14, 14);
        using (var b = new SolidBrush(_active ? Green : Amber)) g.FillEllipse(b, dot);
        DrawTextF(g, _active ? "ACTIVE" : "READY", RF(1428, 952, 80, 40), 11.5f, White, FontStyle.Bold);
    }

    // ───────────────────────── Tıklama testi ─────────────────────────
    private (Hk K, int Tag)? FindHit(PointF d)
    {
        for (int i = _hits.Count - 1; i >= 0; i--)
            if (_hits[i].R.Contains(d)) return (_hits[i].K, _hits[i].Tag);
        return null;
    }

    private XboxAction? HitControl(PointF d)
    {
        float x = d.X - Ctr.X, y = d.Y - Ctr.Y;            // design units, centred on the controller

        // Badges first (they sit on top of the artwork)
        foreach (var s in Slots)
            if (Math.Abs(x - s.CX) <= s.W / 2 + 2 && Math.Abs(y - s.CY) <= s.H / 2 + 2) return s.Action;

        // Artwork hotspots are in artwork pixels
        float ix = x / K + ImgW / 2f, iy = y / K + ImgH / 2f;

        foreach (var r in Rounds)
        {
            float slop = r.R < 50 ? 8 : 4;
            float dx = ix - r.X, dy = iy - r.Y;
            if (dx * dx + dy * dy <= (r.R + slop) * (r.R + slop)) return r.Action;
        }

        foreach (var (a, rc) in DpadArms)
            if (RectangleF.Inflate(rc, 6, 6).Contains(ix, iy)) return a;

        foreach (var p in Pads)
            if (p.R.Contains(ix, iy)) return p.Action;

        return null;
    }

    // ───────────────────────── Fare / klavye olayları ─────────────────────────
    private void SetSliderFromX(float dx)
    {
        double t = Math.Clamp((dx - SliderD.Left) / SliderD.Width, 0, 1);
        _settings.Sensitivity = Math.Round(0.1 + 2.9 * t, 1);
        Invalidate();
    }

    private void MainForm_MouseMove(object? sender, MouseEventArgs e)
    {
        var d = ToDesign(e.Location);
        if (_draggingSlider) { SetSliderFromX(d.X); return; }

        var ctl = HitControl(d);
        var hit = FindHit(d);
        if (ctl != _hover || hit != _hoverHit)
        {
            _hover = ctl;
            _hoverHit = hit;
            Invalidate();
        }
        Cursor = (ctl != null || hit != null) ? Cursors.Hand : Cursors.Default;
    }

    private void MainForm_MouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        var d = ToDesign(e.Location);

        if (FindHit(d) is { } h)
        {
            HandleHit(h.K, h.Tag, d);
            return;
        }

        if (HitControl(d) is XboxAction a)
        {
            if (_sel == a && _listen == ListenMode.Replace) SetListen(ListenMode.None);   // tekrar tıkla = iptal
            else { _sel = a; SetListen(ListenMode.Replace); }
            Invalidate();
            return;
        }

        if (d.Y < 72) { Win.DragMove(Handle); return; }
        if (_listen != ListenMode.None) SetListen(ListenMode.None);
    }

    private void MainForm_MouseUp(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        if (_draggingSlider) SaveSettings();
        _draggingSlider = false;
    }

    private void HandleHit(Hk k, int tag, PointF d)
    {
        switch (k)
        {
            case Hk.Min: WindowState = FormWindowState.Minimized; break;
            case Hk.Max: WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; break;
            case Hk.Close: Close(); break;
            case Hk.Start: Toggle(); break;

            case Hk.Slider: _draggingSlider = true; SetSliderFromX(d.X); break;
            case Hk.Capture:
                _settings.CaptureMouse = !_settings.CaptureMouse;
                _parkedFor = IntPtr.Zero;
                SaveSettings();
                Invalidate();
                break;
            case Hk.Invert:
                _settings.InvertY = !_settings.InvertY;
                SaveSettings();
                Invalidate();
                break;
            case Hk.Reset: ResetBindings(); break;
            case Hk.Hotkeys: ShowHotkeys(); break;
            case Hk.Page: _page = tag; SetListen(ListenMode.None); Invalidate(); break;

            case Hk.Change: if (_sel != null) SetListen(ListenMode.Replace); break;
            case Hk.Add: if (_sel != null) SetListen(ListenMode.Add); break;
            case Hk.Cancel: SetListen(ListenMode.None); break;
            case Hk.Clear: ClearSelected(); break;
            case Hk.RemoveKey: RemoveKey((Keys)tag); break;

            case Hk.MouseChip:
                if (_sel == null) { ShowToast("Select an Xbox button first", Gold); break; }
                AssignKey((Keys)tag, _listen != ListenMode.Add);
                break;
        }
    }

    // Dinleme modunda klavyeden gelen tuşu yakalar (Shift/Ctrl/Tab/F tuşları dahil)
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_listen != ListenMode.None && _sel != null)
        {
            var k = keyData & Keys.KeyCode;
            if (k == Keys.Escape) { SetListen(ListenMode.None); return true; }
            if (k != Keys.None)
            {
                AssignKey(k, _listen == ListenMode.Replace);
                return true;
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // Çerçevesiz pencerenin kenarlarından yeniden boyutlandırma
    protected override void WndProc(ref Message m)
    {
        const int WM_NCHITTEST = 0x84;
        const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;
        const int edge = 8;
        if (m.Msg == WM_NCHITTEST && WindowState != FormWindowState.Maximized)
        {
            long lp = m.LParam.ToInt64();
            // Çok monitörde koordinatlar negatif olabilir → işaretli 16 bit
            var p = PointToClient(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)));
            bool l = p.X <= edge, r = p.X >= ClientSize.Width - edge, t = p.Y <= edge, b = p.Y >= ClientSize.Height - edge;
            if (l && t) { m.Result = (IntPtr)HTTOPLEFT; return; }
            if (r && t) { m.Result = (IntPtr)HTTOPRIGHT; return; }
            if (l && b) { m.Result = (IntPtr)HTBOTTOMLEFT; return; }
            if (r && b) { m.Result = (IntPtr)HTBOTTOMRIGHT; return; }
            if (l) { m.Result = (IntPtr)HTLEFT; return; }
            if (r) { m.Result = (IntPtr)HTRIGHT; return; }
            if (t) { m.Result = (IntPtr)HTTOP; return; }
            if (b) { m.Result = (IntPtr)HTBOTTOM; return; }
        }
        base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _bg?.Dispose();
            _logo?.Dispose();
            _ctrlSrc?.Dispose();
            _ctrlCache?.Dispose();
            foreach (var f in _fonts.Values) f.Dispose();
            _fonts.Clear();
            _animTimer?.Dispose();
            _uiTimer?.Dispose();
        }
        base.Dispose(disposing);
    }
}
