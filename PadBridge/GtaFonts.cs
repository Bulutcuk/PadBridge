using System;
using System.Drawing;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;

namespace PadBridge;

/// <summary>
/// Loads the embedded fonts (SIL Open Font License) that stand in for the Pricedown typeface used by Grand Theft Auto:
///   • Titan One  – very heavy, rounded display face (titles, big labels)
///   • Lilita One – slightly narrower companion for small text (badges, buttons, captions)
/// Pricedown itself is a commercial font, so it is not bundled; swap the two .ttf files in Assets\Fonts
/// (keeping the file names) if you own a licence and want the real thing.
/// </summary>
internal static class GtaFonts
{
    private static readonly PrivateFontCollection Pfc = new();
    private static readonly System.Collections.Generic.List<IntPtr> Pinned = new();   // must outlive the collection

    public static FontFamily? Display { get; private set; }
    public static FontFamily? Body { get; private set; }

    public static void Load()
    {
        if (Display != null || Body != null) return;
        try
        {
            Add("TitanOne-Regular.ttf");
            Add("LilitaOne-Regular.ttf");
            foreach (var f in Pfc.Families)
            {
                if (f.Name.StartsWith("Titan", StringComparison.OrdinalIgnoreCase)) Display = f;
                else if (f.Name.StartsWith("Lilita", StringComparison.OrdinalIgnoreCase)) Body = f;
            }
            Display ??= Body;
            Body ??= Display;
        }
        catch { /* fall back to system fonts */ }
    }

    private static void Add(string resource)
    {
        using var s = typeof(GtaFonts).Assembly.GetManifestResourceStream(resource);
        if (s == null) return;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        byte[] data = ms.ToArray();
        IntPtr p = Marshal.AllocCoTaskMem(data.Length);
        Marshal.Copy(data, 0, p, data.Length);
        Pinned.Add(p);
        Pfc.AddMemoryFont(p, data.Length);
    }

    /// <summary>Creates a pixel-sized font; falls back to a heavy system font if the embedded ones are missing.</summary>
    public static Font Create(float px, bool display)
    {
        var fam = display ? Display : Body;
        if (fam != null)
        {
            try { return new Font(fam, px, FontStyle.Regular, GraphicsUnit.Pixel); }
            catch { }
        }
        try { return new Font("Impact", px, FontStyle.Regular, GraphicsUnit.Pixel); }
        catch { return new Font("Segoe UI", px, FontStyle.Bold, GraphicsUnit.Pixel); }
    }
}
