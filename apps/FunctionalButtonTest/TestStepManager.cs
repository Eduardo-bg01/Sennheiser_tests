using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace BluetoothHeadphoneTest
{
    public class TestStepManager
    {
        public int TotalTests { get; private set; } = 7;
        public static int ActiveTotalTests { get; private set; } = 7;

        private readonly MainForm form;
        private TestPanel currentPanel;
        private List<Func<TestPanel>> _steps = new();

        public TestStepManager(MainForm form)
        {
            this.form = form;
        }

        // Devuelve false si ya cerró la ventana (modelo sin pruebas aplicables).
        public bool Initialize()
        {
            form.Session.Reset();

            DeviceAssets.DeviceName = form.Session.SelectedDevice?.Name ?? string.Empty;

            DeviceProfile profile;
            var device = form.Session.SelectedDevice;

            if (device != null && device.IsWired)
            {
                profile = DeviceProfileRegistry.GetJackProfile(device.SelectedJackModel);
                DeviceAssets.DeviceName = device.SelectedJackModel ?? DeviceAssets.DeviceName;
            }
            else
            {
                profile = DeviceProfileRegistry.GetProfile(DeviceAssets.DeviceName);
            }

            form.Session.ApplyProfile(profile);

            // Jack sin botones: guardar reporte y cerrar para que run.bat siga.
            // Aquí no se llega al SummaryPanel, que es quien normalmente lo guarda.
            if (!form.Session.Records.Any(r => r.IsApplicable))
            {
                form.Session.SaveReport();
                form.Close();
                return false;
            }

            _steps = BuildSteps(profile);
            TotalTests = _steps.Count;
            ActiveTotalTests = TotalTests;

            AppCommandRouter.Unregister();
            AppCommandRouter.Register(form.Handle);
            ShowTest(0);
            return true;
        }

        private static List<Func<TestPanel>> BuildSteps(DeviceProfile profile)
        {
            var steps = new List<Func<TestPanel>>();

            steps.Add(() => new HeadphonesOnPanel());

            if (profile.HasBluetooth)
                steps.Add(() => new BluetoothConnectionPanel());

            if (profile.HasPlayPause)
                steps.Add(() => new PlayPausePanel());

            if (profile.HasPreviousTrack)
                steps.Add(() => new TrackPanel(4, "Canción Anterior ◀◀", "⏮", "previous.gif",
                    System.Windows.Forms.Keys.MediaPreviousTrack, "Pista Anterior"));

            if (profile.HasNextTrack)
                steps.Add(() => new TrackPanel(5, "Canción Siguiente ▶▶", "⏭", "next.gif",
                    System.Windows.Forms.Keys.MediaNextTrack, "Pista Siguiente"));

            if (profile.HasVolumeUp)
                steps.Add(() => new VolumePanel(6, "Subir Volumen (+)", "🔊", "volumeup.gif", isUp: true));

            if (profile.HasVolumeDown)
                steps.Add(() => new VolumePanel(7, "Bajar Volumen (−)", "🔉", "volumedown.gif", isUp: false));

            return steps;
        }

        public void ShowTest(int index)
        {
            form.Session.CurrentTestIndex = index;
            form.UpdateOperatorPanel();

            currentPanel?.Dispose();
            form.panelTestArea.Controls.Clear();

            if (index >= _steps.Count)
            {
                ShowSummary();
                return;
            }

            var panel = _steps[index]();

            panel.TestCompleted += (passed) => OnTestAutoCompleted(index, passed);

            currentPanel = panel;
            currentPanel.Dock = DockStyle.Fill;
            form.panelTestArea.Controls.Add(currentPanel);

            form.BtnPass.Visible = false;
            form.BtnFail.Visible = false;

            if (index == 0)
                form.LabelStatus.Text = "Preparación — coloque los audífonos";
            else
                form.LabelStatus.Text = $"Prueba activa: {form.Session.Records[RecordIndex(index)].Name}";
        }

        private void OnTestAutoCompleted(int idx, bool passed)
        {
            if (idx != form.Session.CurrentTestIndex) return;

            if (idx != 0)
            {
                var rec = form.Session.Records[RecordIndex(idx)];
                rec.Result = passed ? TestResult.Pass : TestResult.Fail;
                rec.Timestamp = DateTime.Now;
            }

            form.LabelStatus.Text = passed ? "✔ Aprobado — continuando..." : "✘ Fallido — continuando...";

            var timer = new System.Windows.Forms.Timer { Interval = 800 };
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                ShowTest(idx + 1);
            };
            timer.Start();
        }

        // Paso N (N >= 1) corresponde al N-ésimo Record aplicable; el paso 0 es preparación.
        private int RecordIndex(int stepIndex)
        {
            int found = 0;
            var records = form.Session.Records;
            for (int i = 0; i < records.Count; i++)
            {
                if (records[i].IsApplicable)
                {
                    found++;
                    if (found == stepIndex)
                        return i;
                }
            }
            return stepIndex - 1;
        }

        private void ShowSummary()
        {
            form.BtnPass.Visible = false;
            form.BtnFail.Visible = false;
            form.LabelStatus.Text = "Secuencia completa.";

            var summaryPanel = new SummaryPanel(form.Session);
            summaryPanel.OnRestart += (device) =>
            {
                form.Session.SelectedDevice = device;
                Initialize();
            };
            summaryPanel.Dock = DockStyle.Fill;
            form.panelTestArea.Controls.Add(summaryPanel);
        }
    }
}