using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Forms;

namespace PadBridge;

public enum XboxAction
{
    A, B, X, Y, LB, RB, LT, RT, LS, RS,
    DPadUp, DPadDown, DPadLeft, DPadRight, Start, Back, Guide,
    LeftStickUp, LeftStickDown, LeftStickLeft, LeftStickRight
}

public sealed class KeyBinding
{
    [JsonConverter(typeof(KeyJsonConverter))] public Keys Key { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))] public XboxAction Action { get; set; }
}

public sealed class AppSettings
{
    /// <summary>Fare hassasiyeti çarpanı (0.1 – 3.0).</summary>
    public double Sensitivity { get; set; } = 1.0;
    /// <summary>Fareyi oyun penceresinde sabitle ve oyuna iletme.</summary>
    public bool CaptureMouse { get; set; } = true;
    public bool InvertY { get; set; } = false;
    /// <summary>Bu değerin altındaki küçük hareketler yok sayılır (0 – 0.3).</summary>
    public double Deadzone { get; set; } = 0.02;
    /// <summary>
    /// Oyunun kendi iç ölü bölgesini aşmak için çıkışa eklenen minimum sapma (0 – 0.5).
    /// Yavaş fare hareketinin oyunda "hiçbir şey yapmaması" sorununu çözer.
    /// </summary>
    public double InnerDeadzone { get; set; } = 0.15;
    /// <summary>Sensitivity=1.0 iken analoğun tam açılması için gereken fare hızı (piksel/sn).</summary>
    public double FullScalePxPerSec { get; set; } = 1200;

    [JsonConverter(typeof(KeyJsonConverter))] public Keys ToggleKey { get; set; } = Keys.LMenu;
    [JsonConverter(typeof(KeyJsonConverter))] public Keys DrivingKey { get; set; } = Keys.F8;
    [JsonConverter(typeof(KeyJsonConverter))] public Keys ExitKey { get; set; } = Keys.F9;

    public void Clamp()
    {
        if (ToggleKey == Keys.None || DrivingKey == Keys.None || ExitKey == Keys.None ||
            ToggleKey == DrivingKey || ToggleKey == ExitKey || DrivingKey == ExitKey)
        { ToggleKey = Keys.LMenu; DrivingKey = Keys.F8; ExitKey = Keys.F9; }
        Sensitivity = Math.Clamp(Sensitivity, 0.1, 3.0);
        Deadzone = Math.Clamp(Deadzone, 0, 0.3);
        InnerDeadzone = Math.Clamp(InnerDeadzone, 0, 0.5);
        FullScalePxPerSec = Math.Clamp(FullScalePxPerSec, 200, 10000);
    }
}

/// <summary>Eski bindings.json dosyalarındaki isimleri (Shift, Control, LAlt...) da okuyabilen dönüştürücü.</summary>
public sealed class KeyJsonConverter : JsonConverter<Keys>
{
    public override Keys Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number) return Names.Normalize((Keys)reader.GetInt32());
        string s = reader.GetString() ?? "";
        return Names.ParseKey(s);
    }

    public override void Write(Utf8JsonWriter writer, Keys value, JsonSerializerOptions options)
        => writer.WriteStringValue(value.ToString());
}

internal static class Names
{
    public static Keys HotToggle = Keys.LMenu, HotDriving = Keys.F8, HotExit = Keys.F9;
    public static bool IsReserved(Keys k) => k == HotToggle || k == HotDriving || k == HotExit;

    public static bool IsMouseButton(Keys k) =>
        k == Keys.LButton || k == Keys.RButton || k == Keys.MButton || k == Keys.XButton1 || k == Keys.XButton2;

    /// <summary>
    /// Düşük seviyeli kanca sağ/sol Shift ve Ctrl için hep ayrı kodlar (0xA0-0xA3) verir, genel 0x10/0x11 vermez.
    /// Hepsini tek koda indiriyoruz.
    /// </summary>
    public static Keys Normalize(Keys k) => k switch
    {
        Keys.LShiftKey or Keys.RShiftKey => Keys.ShiftKey,
        Keys.LControlKey or Keys.RControlKey => Keys.ControlKey,
        Keys.Menu => Keys.LMenu,
        _ => k
    };

    public static Keys ParseKey(string s)
    {
        switch (s)
        {
            case "Shift": case "LShift": case "RShift": return Keys.ShiftKey;
            case "Control": case "LControl": case "RControl": return Keys.ControlKey;
            case "Alt": case "LAlt": return Keys.LMenu;
        }
        return Enum.TryParse<Keys>(s, true, out var k) ? Normalize(k & Keys.KeyCode) : Keys.None;
    }

    public static string KeyName(Keys k)
    {
        switch (k)
        {
            case Keys.LButton: return "Left Click";
            case Keys.RButton: return "Right Click";
            case Keys.MButton: return "Middle Click";
            case Keys.XButton1: return "Side Button 1";
            case Keys.XButton2: return "Side Button 2";
            case Keys.Space: return "Space";
            case Keys.ShiftKey: return "Shift";
            case Keys.ControlKey: return "Ctrl";
            case Keys.LMenu: return "Left Alt";
            case Keys.RMenu: return "Right Alt";
            case Keys.Return: return "Enter";
            case Keys.Escape: return "Esc";
            case Keys.Back: return "Backspace";
            case Keys.CapsLock: return "Caps Lock";
            // The GTA-style fonts have no arrow glyphs, so arrow keys are spelled out.
            case Keys.Left: return "Left Arrow";
            case Keys.Right: return "Right Arrow";
            case Keys.Up: return "Up Arrow";
            case Keys.Down: return "Down Arrow";
            case Keys.PageUp: return "Page Up";
            case Keys.PageDown: return "Page Down";
            case Keys.Oemtilde: return "` (~)";
            case Keys.Oemcomma: return ",";
            case Keys.OemPeriod: return ".";
            case Keys.OemMinus: return "-";
            case Keys.Oemplus: return "+";
        }
        if (k >= Keys.D0 && k <= Keys.D9) return ((int)k - (int)Keys.D0).ToString();
        if (k >= Keys.NumPad0 && k <= Keys.NumPad9) return "Num " + ((int)k - (int)Keys.NumPad0);
        return k.ToString();
    }

    public static string ActionName(XboxAction a) => a switch
    {
        XboxAction.DPadUp => "D-Pad Up",
        XboxAction.DPadDown => "D-Pad Down",
        XboxAction.DPadLeft => "D-Pad Left",
        XboxAction.DPadRight => "D-Pad Right",
        XboxAction.Start => "START",
        XboxAction.Back => "BACK",
        XboxAction.Guide => "GUIDE",
        XboxAction.LeftStickUp => "Left Stick Up",
        XboxAction.LeftStickDown => "Left Stick Down",
        XboxAction.LeftStickLeft => "Left Stick Left",
        XboxAction.LeftStickRight => "Left Stick Right",
        _ => a.ToString()
    };

    public static string ActionDesc(XboxAction a) => a switch
    {
        XboxAction.LeftStickUp or XboxAction.LeftStickDown or XboxAction.LeftStickLeft or XboxAction.LeftStickRight => "Left stick direction",
        XboxAction.LT or XboxAction.RT => "Trigger",
        XboxAction.LB or XboxAction.RB => "Bumper",
        XboxAction.LS or XboxAction.RS => "Stick click",
        XboxAction.DPadUp or XboxAction.DPadDown or XboxAction.DPadLeft or XboxAction.DPadRight => "D-Pad",
        XboxAction.Start or XboxAction.Back or XboxAction.Guide => "Menu button",
        _ => "Xbox button"
    };

    /// <summary>Short label shown on the controller badges.</summary>
    public static string Tag(XboxAction a) => a switch
    {
        XboxAction.LS => "L3",
        XboxAction.RS => "R3",
        XboxAction.DPadUp => "D-UP",
        XboxAction.DPadDown => "D-DN",
        XboxAction.DPadLeft => "D-LT",
        XboxAction.DPadRight => "D-RT",
        XboxAction.LeftStickUp => "L-UP",
        XboxAction.LeftStickDown => "L-DN",
        XboxAction.LeftStickLeft => "L-LT",
        XboxAction.LeftStickRight => "L-RT",
        XboxAction.Start => "MENU",
        XboxAction.Back => "VIEW",
        XboxAction.Guide => "XBOX",
        _ => a.ToString()
    };

    /// <summary>Descriptive name shown in the selected-button panel.</summary>
    public static string ActionLong(XboxAction a) => a switch
    {
        XboxAction.A => "A button",
        XboxAction.B => "B button",
        XboxAction.X => "X button",
        XboxAction.Y => "Y button",
        XboxAction.LB => "Left bumper",
        XboxAction.RB => "Right bumper",
        XboxAction.LT => "Left trigger",
        XboxAction.RT => "Right trigger",
        XboxAction.LS => "Left stick click (L3)",
        XboxAction.RS => "Right stick click (R3)",
        XboxAction.DPadUp => "D-Pad up",
        XboxAction.DPadDown => "D-Pad down",
        XboxAction.DPadLeft => "D-Pad left",
        XboxAction.DPadRight => "D-Pad right",
        XboxAction.Start => "Start (Menu) button",
        XboxAction.Back => "Back (View) button",
        XboxAction.Guide => "Guide (Xbox) button",
        XboxAction.LeftStickUp => "Left stick up",
        XboxAction.LeftStickDown => "Left stick down",
        XboxAction.LeftStickLeft => "Left stick left",
        XboxAction.LeftStickRight => "Left stick right",
        _ => a.ToString()
    };

    /// <summary>Shortened key name that fits on narrow badges.</summary>
    public static string ShortKey(Keys k) => k switch
    {
        Keys.LButton => "L-Click",
        Keys.RButton => "R-Click",
        Keys.MButton => "M-Click",
        Keys.XButton1 => "Side 1",
        Keys.XButton2 => "Side 2",
        Keys.Back => "Bksp",
        Keys.CapsLock => "Caps",
        Keys.PageUp => "PgUp",
        Keys.PageDown => "PgDn",
        Keys.Oemtilde => "`/~",
        Keys.Up => "Up",
        Keys.Down => "Down",
        Keys.Left => "Left",
        Keys.Right => "Right",
        _ => KeyName(k)
    };

    /// <summary>Atama ekranında seçilebilecek tuşlar (sabit sistem tuşları hariç).</summary>
    public static List<Keys> Catalog()
    {
        var l = new List<Keys>
        {
            Keys.LButton, Keys.RButton, Keys.MButton, Keys.XButton1, Keys.XButton2,
            Keys.Space, Keys.Tab, Keys.Return, Keys.Escape, Keys.Back, Keys.CapsLock,
            Keys.ShiftKey, Keys.ControlKey, Keys.RMenu,
            Keys.Left, Keys.Right, Keys.Up, Keys.Down,
            Keys.Insert, Keys.Delete, Keys.Home, Keys.End, Keys.PageUp, Keys.PageDown,
            Keys.Oemtilde, Keys.Oemcomma, Keys.OemPeriod, Keys.OemMinus, Keys.Oemplus
        };
        for (Keys k = Keys.A; k <= Keys.Z; k++) l.Add(k);
        for (Keys k = Keys.D0; k <= Keys.D9; k++) l.Add(k);
        for (Keys k = Keys.F1; k <= Keys.F7; k++) l.Add(k);
        for (Keys k = Keys.F10; k <= Keys.F12; k++) l.Add(k);   // F9 = çıkış (sabit)
        for (Keys k = Keys.NumPad0; k <= Keys.NumPad9; k++) l.Add(k);
        return l;
    }

    // Defaults follow the GTA V PC keyboard layout. Mouse: left = fire (RT), right = aim (LT).
    public static List<KeyBinding> Defaults() => new()
    {
        new() { Key = Keys.W, Action = XboxAction.LeftStickUp },
        new() { Key = Keys.A, Action = XboxAction.LeftStickLeft },
        new() { Key = Keys.S, Action = XboxAction.LeftStickDown },
        new() { Key = Keys.D, Action = XboxAction.LeftStickRight },
        new() { Key = Keys.ShiftKey, Action = XboxAction.A },     // sprint
        new() { Key = Keys.Space, Action = XboxAction.X },        // jump
        new() { Key = Keys.R, Action = XboxAction.B },            // reload
        new() { Key = Keys.F, Action = XboxAction.Y },            // enter vehicle
        new() { Key = Keys.Q, Action = XboxAction.RB },           // take cover
        new() { Key = Keys.Tab, Action = XboxAction.LB },         // weapon wheel
        new() { Key = Keys.ControlKey, Action = XboxAction.LS },  // stealth / crouch
        new() { Key = Keys.C, Action = XboxAction.RS },           // look behind
        new() { Key = Keys.V, Action = XboxAction.Back },         // change camera
        new() { Key = Keys.Escape, Action = XboxAction.Start },   // pause
        new() { Key = Keys.Up, Action = XboxAction.DPadUp },
        new() { Key = Keys.Down, Action = XboxAction.DPadDown },
        new() { Key = Keys.Left, Action = XboxAction.DPadLeft },
        new() { Key = Keys.Right, Action = XboxAction.DPadRight },
        new() { Key = Keys.CapsLock, Action = XboxAction.Guide },
        new() { Key = Keys.LButton, Action = XboxAction.RT },     // fire
        new() { Key = Keys.RButton, Action = XboxAction.LT },     // aim
        new() { Key = Keys.MButton, Action = XboxAction.RS },
    };

    // Full vehicle page. W/S = throttle/brake, A/D = steer; mouse still aims and fires (drive-by).
    public static List<KeyBinding> DrivingDefaults() => new()
    {
        new() { Key = Keys.W, Action = XboxAction.RT },               // accelerate
        new() { Key = Keys.S, Action = XboxAction.LT },               // brake / reverse
        new() { Key = Keys.A, Action = XboxAction.LeftStickLeft },    // steer left
        new() { Key = Keys.D, Action = XboxAction.LeftStickRight },   // steer right
        new() { Key = Keys.Space, Action = XboxAction.A },            // handbrake
        new() { Key = Keys.F, Action = XboxAction.Y },                // exit vehicle
        new() { Key = Keys.E, Action = XboxAction.LS },               // horn
        new() { Key = Keys.ShiftKey, Action = XboxAction.X },         // boost / special
        new() { Key = Keys.ControlKey, Action = XboxAction.B },
        new() { Key = Keys.C, Action = XboxAction.RS },               // look behind
        new() { Key = Keys.V, Action = XboxAction.Back },             // change camera
        new() { Key = Keys.Escape, Action = XboxAction.Start },
        new() { Key = Keys.Up, Action = XboxAction.DPadUp },
        new() { Key = Keys.Down, Action = XboxAction.DPadDown },
        new() { Key = Keys.Left, Action = XboxAction.DPadLeft },
        new() { Key = Keys.Right, Action = XboxAction.DPadRight },
        new() { Key = Keys.CapsLock, Action = XboxAction.Guide },
        new() { Key = Keys.LButton, Action = XboxAction.RB },         // drive-by fire
        new() { Key = Keys.RButton, Action = XboxAction.LB },         // drive-by aim
        new() { Key = Keys.MButton, Action = XboxAction.RS },
    };

    /// <summary>Kaydedilmiş listeyi temizler: geçersiz/yinelenen/rezerve tuşları atar.</summary>
    public static List<KeyBinding> Sanitize(IEnumerable<KeyBinding> src)
    {
        var map = new Dictionary<Keys, KeyBinding>();
        foreach (var b in src)
        {
            var k = Normalize(b.Key);
            if (k == Keys.None || IsReserved(k)) continue;
            map[k] = new KeyBinding { Key = k, Action = b.Action };
        }
        return map.Values.ToList();
    }
}
