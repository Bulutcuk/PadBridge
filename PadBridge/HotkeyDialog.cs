using System.Drawing;
using System.Windows.Forms;

namespace PadBridge;

/// <summary>Small dialog to rebind the three global hotkeys.</summary>
internal sealed class HotkeyDialog : Form
{
    public Keys Toggle => _k[0];
    public Keys Driving => _k[1];
    public Keys Exit => _k[2];

    private readonly Keys[] _k = new Keys[3];
    private readonly Button[] _b = new Button[3];
    private int _wait = -1;
    private static readonly string[] Labels = { "Start / stop capture", "Driving mode on / off", "Exit app" };
    private static readonly Keys[] Defaults = { Keys.LMenu, Keys.F8, Keys.F9 };

    public HotkeyDialog(Keys toggle, Keys driving, Keys exit)
    {
        _k[0] = toggle; _k[1] = driving; _k[2] = exit;
        Text = "PadBridge hotkeys";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(400, 190);
        Font = new Font("Segoe UI", 10f);

        for (int i = 0; i < 3; i++)
        {
            int idx = i;
            Controls.Add(new Label { Text = Labels[i], Left = 16, Top = 22 + i * 38, Width = 190, AutoSize = false });
            _b[i] = new Button { Left = 214, Top = 16 + i * 38, Width = 170, Height = 30 };
            _b[i].Click += (_, _) => { _wait = idx; Refresh2(); };
            Controls.Add(_b[i]);
        }
        var reset = new Button { Text = "Defaults", Left = 16, Top = 142, Width = 90, Height = 30 };
        reset.Click += (_, _) => { Array.Copy(Defaults, _k, 3); _wait = -1; Refresh2(); };
        var ok = new Button { Text = "OK", Left = 214, Top = 142, Width = 80, Height = 30, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", Left = 304, Top = 142, Width = 80, Height = 30, DialogResult = DialogResult.Cancel };
        Controls.AddRange(new Control[] { reset, ok, cancel });
        AcceptButton = null; CancelButton = cancel;
        Refresh2();
    }

    private void Refresh2()
    {
        for (int i = 0; i < 3; i++) _b[i].Text = _wait == i ? "Press a key..." : Names.KeyName(_k[i]);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_wait < 0) return base.ProcessCmdKey(ref msg, keyData);
        var k = Names.Normalize(keyData & Keys.KeyCode);
        if (k == Keys.Escape) { _wait = -1; Refresh2(); return true; }
        if (k == Keys.None || k is Keys.LWin or Keys.RWin or Keys.Apps) return true;
        for (int i = 0; i < 3; i++)
            if (i != _wait && _k[i] == k) { MessageBox.Show(this, "That key is already used by another hotkey."); return true; }
        _k[_wait] = k; _wait = -1; Refresh2();
        return true;
    }
}
