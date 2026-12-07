using System;
using System.IO;
using System.Windows.Forms;

namespace BluetoothHeadphoneTest
{
    internal static class Program
    {
        private const string CRASH_LOG = "crash_BluetoothHeadphoneTest.log";

        [STAThread]
        static void Main()
        {
            // Algunos equipos tienen un depurador JIT que oculta el error; el log deja la causa.
            // ThrowException (no ThreadException) para que el proceso muera y run.bat reintente.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                WriteCrashLog(e.ExceptionObject as Exception);

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            using var selectForm = new DeviceSelectForm();
            if (selectForm.ShowDialog() != DialogResult.OK)
                return;

            DeviceAssets.DeviceName = selectForm.SelectedDevice?.Name ?? string.Empty;

            var mainForm = new MainForm();
            mainForm.Session.SelectedDevice = selectForm.SelectedDevice;
            Application.Run(mainForm);
        }

        private static void WriteCrashLog(Exception ex)
        {
            try
            {
                File.AppendAllText(CRASH_LOG,
                    $"--- {DateTime.Now:yyyy-MM-dd HH:mm:ss} ---\r\n{ex}\r\n\r\n");
            }
            catch { }
        }
    }
}