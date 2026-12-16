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

            int total = stepManager.TotalTests;
            int current = _session.CurrentTestIndex;

            if (current > total)
            {
                labelProgress.Text = "Completado";
                progressBarMain.Value = 100;
            }
            else
            {
                // Pasos 1..N; antes de empezar (0) la barra queda en cero.
                int step = Math.Max(current, 1);
                labelProgress.Text = $"Prueba {step} de {total}";
                progressBarMain.Value = Math.Min((step - 1) * 100 / Math.Max(total, 1), 100);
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

        private void WriteFallbackReportIfMissing()
        {
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                if (Directory.GetFiles(baseDir, "Prueba_*.txt").Length > 0)
                    return;

                if (!_session.HasActivity)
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