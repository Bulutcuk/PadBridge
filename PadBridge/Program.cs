using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace PadBridge;

internal static class Program
{
    [STAThread]
    static void Main()
    {
        // Tek örnek: iki kopya aynı anda çalışırsa iki ayrı klavye/fare kancası ve çift sanal kontrolcü oluşur.
        using var mutex = new Mutex(true, @"Local\PadBridge_SingleInstance", out bool isFirst);
        if (!isFirst)
        {
            MessageBox.Show("The app is already running.", "PadBridge",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        ApplicationConfiguration.Initialize();
        Application.ThreadException += (_, e) => ShowFatal(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) ShowFatal(ex);
        };

        try
        {
            Application.Run(new MainForm());
        }
        catch (Exception ex)
        {
            ShowFatal(ex);
        }
    }

    private static void ShowFatal(Exception ex)
    {
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PadBridge");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "error.log");
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\r\n{ex}\r\n\r\n");
            MessageBox.Show(
                $"An unexpected error occurred.\n\nError log:\n{path}\n\n{ex.Message}",
                "PadBridge",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch { }
    }
}
