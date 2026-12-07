using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace BluetoothHeadphoneTest
{
    public partial class MainForm : Form
    {
        private TestSession _session;
        public TestStepManager stepManager;

        public MainForm()
        {
            InitializeComponent();
            _session = new TestSession();
            stepManager = new TestStepManager(this);
            StartPosition = FormStartPosition.CenterScreen;
        }

        private void MainForm_Load(object sender, EventArgs e)
        {
            if (stepManager.Initialize())
                UpdateOperatorPanel();
        }

        protected override void WndProc(ref Message m)
        {
            AppCommandRouter.ProcessMessage(ref m);
            base.WndProc(ref m);
        }

        public void UpdateOperatorPanel()
        {
            labelDateTime.Text = DateTime.Now.ToString("dd/MMM/yyyy  HH:mm");

            int totalSteps = stepManager.TotalTests;
            int totalReal = totalSteps - 1;
            int currentIndex = _session.CurrentTestIndex;

            if (currentIndex == 0)
            {
                labelProgress.Text = "Preparación";
                progressBarMain.Value = 0;
            }
            else if (currentIndex >= totalSteps)
            {
                labelProgress.Text = "Completado";
                progressBarMain.Value = 100;
            }
            else
            {
                int displayIndex = currentIndex;
                labelProgress.Text = $"Prueba {displayIndex} de {totalReal}";
                progressBarMain.Value = Math.Min((displayIndex - 1) * 100 / totalReal, 100);
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            AppCommandRouter.Register(this.Handle);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            WriteFallbackReportIfMissing();
            AppCommandRouter.Unregister();
            base.OnFormClosed(e);
        }

        // Si no hubo actividad no se escribe reporte, para que run.bat reintente.
        private void WriteFallbackReportIfMissing()
        {
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                if (Directory.GetFiles(baseDir, "Prueba_*.txt").Length > 0)
                    return;

                bool hasActivity = _session.CurrentTestIndex > 1;
                if (!hasActivity)
                {
                    foreach (var rec in _session.Records)
                    {
                        if (rec.IsApplicable && (rec.Result != TestResult.Pending || rec.Timestamp.HasValue))
                        {
                            hasActivity = true;
                            break;
                        }
                    }
                }

                if (!hasActivity)
                    return;

                _session.SaveReport();
            }
            catch { }
        }

        public void RefreshDateTime() =>
            labelDateTime.Text = DateTime.Now.ToString("dd/MMM/yyyy  HH:mm");

        public TestSession Session => _session;
    }
}