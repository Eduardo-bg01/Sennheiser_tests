using NAudio.CoreAudioApi;
using NAudio.Wave;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace HeadPhoneTest2
{
    public partial class Form1 : Form
    {
        private static readonly Color BgApp = ColorTranslator.FromHtml("#F4F7FC");
        private static readonly Color BgCard = ColorTranslator.FromHtml("#FFFFFF");
        private static readonly Color Border = ColorTranslator.FromHtml("#D7E1F0");
        private static readonly Color Accent = ColorTranslator.FromHtml("#0099BB");
        private static readonly Color AccentMuted = ColorTranslator.FromHtml("#EAF1FA");
        private static readonly Color Success = ColorTranslator.FromHtml("#00A85A");
        private static readonly Color Danger = ColorTranslator.FromHtml("#CC2222");
        private static readonly Color TextPrimary = ColorTranslator.FromHtml("#1A2640");
        private static readonly Color TextMuted = ColorTranslator.FromHtml("#5A6F90");

        public int inputIndex;
        public int outputIndex;
        public int step = 0;

        public bool hearing_pass = false;

        // Modo calibracion diaria: graba el ruido ambiente sin reproducir audio
        // y guarda calibracion.txt como linea base del dia (CALIBRATION=1).
        public bool calibrationMode;
        private const int CalibrationSeconds = 30;

        // Mismos umbrales que scripts/getFinalResults.py (test_pipeline.py lo verifica).
        private const double ClipPeakDbfs = -0.1;
        private const double DeadChannelDbfs = -100;
        private const double BalanceDbHdIe = 2;
        private const double BalanceDbOther = 3;
        // = SIGNAL_MIN_DBFS de db_chart.py: un ambiente mas fuerte tapa la senal.
        private const double AmbientMaxDbfs = -30;
        private const int MinLevelVolume = 40;
        private const string DevicesFile = "leveltest_dispositivos.txt";
        private int levelVolume = VolumeFromEnv("LEVEL_VOLUME", 85);
        private int noSignalStrikes;
        private int seconds3;

        private System.Windows.Forms.Timer timer;
        private int seconds = 5;
        private int seconds2 = 40;
        private int currentTimer = 1;

        WaveOutEvent outputDevice = new WaveOutEvent();
        WaveInEvent waveIn = new WaveInEvent();
        WaveStream? audioFile;
        WaveFileWriter writer;

        public double peak_right;
        public double peak_left;
        public double level_right;
        public double level_left;
        public double level_diff;
        public double level_avg;
        public double peak;

        // Veredicto de presencia de senal calculado por db_chart.py
        public bool? signal_present;
        public string signal_reason;

        private Label signalWarnLabel;

        // Volume no aplica a ningun HD ni IE (solo balance y clipping). Mismo
        // criterio que getFinalResults.py: un prefijo no puede desincronizarse
        // de una lista de nombres.
        private bool hideVolume;

        public Form1()
        {
            InitializeComponent();
            ApplyCohesiveTheme();
            // Despues del theming: ApplyThemeToControlTree repinta los labels.
            CreateSignalWarningLabel();
            Resize += (_, _) => ApplyProfessionalLayout();
        }

        private void CreateSignalWarningLabel()
        {
            signalWarnLabel = new Label
            {
                Dock = DockStyle.Top,
                Height = 90,
                ForeColor = Danger,
                BackColor = Color.FromArgb(255, 235, 235),
                Font = new Font("Segoe UI", 11F, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleCenter,
                Visible = false,
                AutoSize = false,
            };
            signalWarnLabel.Text = "Parece que no se está detectando suficiente audio.\r\n" +
                "Asegúrese de que los audífonos estén reproduciendo sonido.";
            content6.Controls.Add(signalWarnLabel);
            // Queda entre el titulo y los paneles de resultado.
            content6.Controls.SetChildIndex(signalWarnLabel, 2);
        }

        private void btnCancel_Click(object sender, EventArgs e)
        {
            Application.Exit();
        }

        // Entrada y salida usadas la ultima vez en esta estacion (linea 1 y 2).
        private static string[] RememberedDevices()
        {
            try { return File.ReadAllLines(DevicesFile); } catch { return Array.Empty<string>(); }
        }

        private void LoadInputDevices()
        {
            comboBoxIn.Items.Clear();

            int earsIndex = -1;
            for (int i = 0; i < WaveIn.DeviceCount; i++)
            {
                var deviceInfo = WaveIn.GetCapabilities(i);
                comboBoxIn.Items.Add(deviceInfo.ProductName);
                if (earsIndex == -1 && deviceInfo.ProductName.IndexOf("E.A.R.S", StringComparison.OrdinalIgnoreCase) >= 0)
                    earsIndex = i;
            }

            int remembered = comboBoxIn.Items.IndexOf(RememberedDevices().ElementAtOrDefault(0) ?? "");
            comboBoxIn.SelectedIndex = remembered >= 0 ? remembered : earsIndex;
        }

        private void LoadOutputDevices()
        {
            comboBoxOut.Items.Clear();

            for (int i = 0; i < WaveOut.DeviceCount; i++)
                comboBoxOut.Items.Add(WaveOut.GetCapabilities(i).ProductName);

            // Sin adivinar: la salida del jack cambia por estacion. Si no hay una
            // recordada el operador la elige una vez (btnNext no deja seguir sin ella).
            comboBoxOut.SelectedIndex = comboBoxOut.Items.IndexOf(RememberedDevices().ElementAtOrDefault(1) ?? "");
        }

        private static int VolumeFromEnv(string name, int fallback) =>
            int.TryParse(Environment.GetEnvironmentVariable(name), out int v) && v is > 0 and <= 100 ? v : fallback;

        // VolumeHelper ajusta el volumen del dispositivo por nombre; false si no pudo.
        private static bool SetDeviceVolume(int percent, string deviceName)
        {
            string helperPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "VolumeHelper.exe");
            if (!File.Exists(helperPath))
                return false;
            try
            {
                var psi = new ProcessStartInfo { FileName = helperPath, UseShellExecute = false, CreateNoWindow = true };
                psi.ArgumentList.Add(percent.ToString());
                psi.ArgumentList.Add(deviceName);
                using var process = Process.Start(psi);
                return process != null && process.WaitForExit(15000) && process.ExitCode == 0;
            }
            catch
            {
                return false;
            }
        }

        private void Form1_Load(object sender, EventArgs e)
        {
            LoadInputDevices();
            LoadOutputDevices();
            pictureBox1.Image = null;
            pictureBox1.Visible = false;
            ApplyProfessionalLayout();
            hideVolume = IsHdIeModel();
            ApplyVolumeVisibility();

            calibrationMode = Environment.GetEnvironmentVariable("CALIBRATION") == "1";
            if (calibrationMode)
            {
                label1.Text = "CALIBRACIÓN DIARIA\r\nSeleccione el dispositivo E.A.R.S. (no se reproduce audio)";
                btnNext.Text = "Iniciar calibración";
                Text = "Calibración";
            }
        }

        // Misma regla que run.bat y getFinalResults.py: (HD|IE) seguido de un digito.
        // Sin nombre se aplica la regla estricta de HD/IE.
        private static bool IsHdIeModel()
        {
            string device = Environment.GetEnvironmentVariable("DEVICE_NAME") ?? "";
            string norm = new string(device.ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());
            return norm.Length == 0 || System.Text.RegularExpressions.Regex.IsMatch(norm, "(HD|IE)[0-9]");
        }

        private double BalanceLimitDb => hideVolume ? BalanceDbHdIe : BalanceDbOther;

        private void ApplyVolumeVisibility()
        {
            // ponytail: show volume values for all models (HD/IE neutral, no ✔/✖)
            panel10.Visible = true;
            levelImg.Visible = !hideVolume;
            tableLayoutPanel4.ColumnStyles[0].Width = hideVolume ? 50f : 33f;
            tableLayoutPanel4.ColumnStyles[1].Width = hideVolume ? 0f : 33f;
            tableLayoutPanel4.ColumnStyles[2].Width = hideVolume ? 50f : 34f;
        }

        private void btnNext_Click(object sender, EventArgs e)
        {
            if (step == 0)
            {
                // Seleccion de dispositivos.
                if (comboBoxIn.SelectedIndex < 0 || (!calibrationMode && comboBoxOut.SelectedIndex < 0))
                {
                    MessageBox.Show(this,
                        "Seleccione la entrada (E.A.R.S.) y la salida donde está conectado el audífono.",
                        "Dispositivos", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                inputIndex = comboBoxIn.SelectedIndex;
                outputIndex = comboBoxOut.SelectedIndex;
                try
                {
                    string output = comboBoxOut.SelectedItem as string ?? RememberedDevices().ElementAtOrDefault(1) ?? "";
                    File.WriteAllLines(DevicesFile, new[] { (string)comboBoxIn.SelectedItem, output });
                }
                catch { }
                content1.Visible = false;

                btnNext.BackColor = Color.FromArgb(80, SystemColors.InactiveCaption);
                btnNext.Enabled = false;
                btnCancel.BackColor = Color.FromArgb(80, SystemColors.InactiveCaption);
                btnCancel.Enabled = false;

                EnsureTimer();
                timer.Start();

                if (calibrationMode)
                {
                    // Calibracion: solo se escucha el ambiente, nada se reproduce.
                    currentTimer = 3;
                    seconds3 = CalibrationSeconds;
                    startRecording();
                    content2.Visible = false;
                    content3.Visible = false;
                    content4.Visible = false;
                    content6.Visible = false;
                    lblPlay.Text = "CALIBRACIÓN: NO coloque nada en las copas\r\nEscuchando el ambiente (" + seconds3 + ")";
                    content5.Visible = true;
                    step = 2;
                    return;
                }

                string outputName = (string)comboBoxOut.SelectedItem;
                if (!SetDeviceVolume(levelVolume, outputName))
                {
                    MessageBox.Show(this,
                        $"No se pudo ajustar el volumen de \"{outputName}\".\r\n\r\n" +
                        $"Póngalo manualmente en {levelVolume}% (sin silencio) y presione Aceptar.",
                        "Volumen", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }

                currentTimer = 2;
                seconds2 = 40;

                outputDevice.PlaybackStopped -= stopActions;
                outputDevice.PlaybackStopped += stopActions;
                playAudio("audioSweep");
                startRecording();
                content2.Visible = false;
                content3.Visible = false;
                content4.Visible = false;
                content5.Visible = true;
                step = 2;
                return;
            }
            if (step == 2)
            {
                Application.Exit();
                return;
            }
        }

        private void EnsureTimer()
        {
            if (timer != null)
            {
                return;
            }

            timer = new System.Windows.Forms.Timer();
            timer.Interval = 1000;
            timer.Tick += Timer_Tick;
        }

        private void Timer_Tick(object sender, EventArgs e)
        {
            if (currentTimer == 1)
            {
                seconds--;

                lblCountdown.Text = "Ponga atencion al audio (" + seconds + ")";

                if (seconds <= 0)
                {
                    timer.Stop();
                    btnFail.Enabled = true;
                    btnPass.Enabled = true;
                    btnFail.BackColor = Danger;
                    btnPass.BackColor = Success;
                    lblCountdown.Text = "Escucha el audio de forma clara y sin distorsion?";
                }
            }
            if (currentTimer == 2)
            {
                seconds2--;
                lblPlay.Text = "Realizando prueba de audio\r\nNO RETIRE NI DESCONECTE LOS AUDIFONOS (" + seconds2 + ")";
                if (seconds2 <= 0)
                {
                    timer.Stop();
                    activateButtons();
                }
            }
            if (currentTimer == 3)
            {
                seconds3--;
                lblPlay.Text = "CALIBRACIÓN: NO coloque nada en las copas\r\nEscuchando el ambiente (" + seconds3 + ")";
                if (seconds3 <= 0)
                {
                    timer.Stop();
                    FinishCalibration();
                }
            }
        }

        private void FinishCalibration()
        {
            stopRecording();
            try
            {
                RunPythonScript("recorded.wav");

                string jsonText = File.ReadAllText("results.json");
                MeasurementsResult result = JsonSerializer.Deserialize<MeasurementsResult>(jsonText);
                var left = result.measurements.FirstOrDefault(m => m.channel == "Left");
                var right = result.measurements.FirstOrDefault(m => m.channel == "Right");
                if (left == null || right == null)
                    throw new Exception("results.json no contiene mediciones L/R");
                string dead = DeadChannels(left.dbfs, right.dbfs);
                if (dead != null)
                    throw new Exception(NoSignalMessage(dead));
                double loudest = Math.Max(left.dbfs, right.dbfs);
                if (loudest > AmbientMaxDbfs)
                    throw new Exception(
                        $"El ambiente es demasiado ruidoso ({Math.Round(loudest, 2)} dBFS, máximo {AmbientMaxDbfs} dBFS).\r\n" +
                        "Apague música o ruido cercano, revise la ganancia del E.A.R.S. y repita la calibración.");

                var payload = new
                {
                    date = DateTime.Now.ToString("yyyy-MM-dd"),
                    time = DateTime.Now.ToString("HH:mm:ss"),
                    left_dbfs = Math.Round(left.dbfs, 2),
                    left_peak = Math.Round(left.peak_dbfs, 2),
                    right_dbfs = Math.Round(right.dbfs, 2),
                    right_peak = Math.Round(right.peak_dbfs, 2),
                };
                File.WriteAllText("calibracion.txt", JsonSerializer.Serialize(payload));

                this.Invoke(() =>
                {
                    lblPlay.Text = "Calibración guardada:\r\nI: " + payload.left_dbfs + " db | D: " + payload.right_dbfs + " db";
                    activateButtons();
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show("Error en la calibración: " + ex.Message, "Calibración", MessageBoxButtons.OK, MessageBoxIcon.Error);
                BeginInvoke(() => Application.Exit());
            }
        }

        private void tableLayoutPanel1_Paint(object sender, PaintEventArgs e)
        {

        }

        private void btnPass_Click(object sender, EventArgs e)
        {
            hearing_pass = true;
            lblStatus.Text = "PASS";
            lblStatus.ForeColor = Success;
            activateButtons();
        }

        private void activateButtons()
        {
            btnNext.BackColor = Accent;
            btnNext.Enabled = true;
            btnCancel.BackColor = Color.FromArgb(232, 238, 248);
            btnCancel.Enabled = true;
        }

        private void btnFail_Click(object sender, EventArgs e)
        {
            hearing_pass = false;
            lblStatus.Text = "FAIL";
            lblStatus.ForeColor = Danger;
            activateButtons();
        }

        void startRecording()
        {
            waveIn.DeviceNumber = inputIndex;
            waveIn.WaveFormat = new WaveFormat(44100, 16, 2);
            writer = new WaveFileWriter("recorded.wav", waveIn.WaveFormat);

            waveIn.DataAvailable -= WaveIn_DataAvailable;
            waveIn.DataAvailable += WaveIn_DataAvailable;

            waveIn.StartRecording();
        }

        void WaveIn_DataAvailable(object sender, WaveInEventArgs a)
        {
            writer?.Write(a.Buffer, 0, a.BytesRecorded);
        }

        void stopRecording()
        {
            waveIn.StopRecording();

            writer?.Dispose();
            writer = null;
        }

        void playAudio(string audioTitle)
        {
            try
            {
                outputDevice.Stop();
                outputDevice.Dispose();

                outputDevice = new WaveOutEvent { DeviceNumber = outputIndex };
                if (audioTitle.StartsWith("audioSweep", StringComparison.OrdinalIgnoreCase))
                    outputDevice.PlaybackStopped += stopActions;

                string audioPath = ResolveAudioPath(audioTitle);

                audioFile?.Dispose();
                audioFile = Path.GetExtension(audioPath).Equals(".mp3", StringComparison.OrdinalIgnoreCase)
                    ? new Mp3FileReader(audioPath)
                    : new AudioFileReader(audioPath);

                if (Environment.GetEnvironmentVariable("QUICK_AUDIO") == "1")
                {
                    seconds2 = (int)Math.Ceiling(audioFile.TotalTime.TotalSeconds) + 1;
                }

                outputDevice.Volume = 1.0f;
                outputDevice.Init(audioFile);
                outputDevice.Play();
            }
            catch (System.DllNotFoundException)
            {
                MessageBox.Show(
                    "Error: Windows Media Foundation not found.\n\n" +
                    "This system is missing required audio libraries.\n" +
                    "Please install Windows Media Feature Pack:\n" +
                    "https://support.microsoft.com/en-us/help/14019/windows-media-feature-pack\n\n" +
                    "Or install the desktop Media Feature Pack for your Windows version.",
                    "Audio Library Missing",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Error playing audio:\n{ex.Message}",
                    "Playback Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }

        private string ResolveAudioPath(string audioTitle)
        {
            var candidates = new List<string>();

            if (Path.HasExtension(audioTitle))
            {
                candidates.Add(audioTitle);

                string alternate = Path.ChangeExtension(audioTitle,
                    Path.GetExtension(audioTitle).Equals(".wav", StringComparison.OrdinalIgnoreCase) ? ".mp3" : ".wav");
                if (!string.Equals(alternate, audioTitle, StringComparison.OrdinalIgnoreCase))
                {
                    candidates.Add(alternate);
                }
            }
            else
            {
                candidates.Add(audioTitle + ".wav");
                candidates.Add(audioTitle + ".mp3");
            }

            foreach (string fileName in candidates)
            {
                string localPath = Path.Combine("audio", fileName);
                if (File.Exists(localPath))
                    return localPath;

                string baseDirPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "audio", fileName);
                if (File.Exists(baseDirPath))
                    return baseDirPath;

                string currentDirPath = Path.Combine(Directory.GetCurrentDirectory(), "audio", fileName);
                if (File.Exists(currentDirPath))
                    return currentDirPath;
            }

            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "audio", candidates.Count > 0 ? candidates[0] : audioTitle);
        }

        void stopAudio()
        {
            if (outputDevice != null)
            {
                outputDevice.Stop();
                audioFile?.Dispose();
                audioFile = null;
            }
        }

        void stopActions(object sender, StoppedEventArgs e)
        {
            stopRecording();

            try
            {
                string scriptOutput = RunPythonScript("recorded.wav");

                EvaluateResults("results.json");

                // Sin señal en un canal es falla del banco, no del audífono: se descarta
                // la medición y el operador debe corregir y repetir.
                string dead = DeadChannels(level_left, level_right);
                if (dead != null)
                {
                    DiscardAndRepeat(NoSignalMessage(dead), "Sin señal del E.A.R.S.", MessageBoxIcon.Error);
                    return;
                }

                // Saturar el E.A.R.S. es un ajuste del banco (volumen/ganancia), no un
                // defecto de la unidad: se baja el volumen y se repite.
                if (peak >= ClipPeakDbfs)
                {
                    bool lowered = levelVolume > MinLevelVolume;
                    if (lowered)
                        levelVolume = Math.Max(MinLevelVolume, levelVolume - 10);
                    DiscardAndRepeat(lowered
                        ? $"La señal saturó el E.A.R.S. (pico {Math.Round(peak, 2)} dBFS).\r\nSe bajó el volumen a {levelVolume}%."
                        : $"La señal sigue saturando el E.A.R.S. con el volumen al {levelVolume}%.\r\nRevise la ganancia del E.A.R.S. y avise al supervisor.",
                        "Señal saturada", MessageBoxIcon.Warning);
                    return;
                }

                // Solo ruido ambiente: audífono mal colocado, desconectado o en otra salida.
                // A la segunda vez el operador decide si es falla de la unidad.
                if (signal_present != true)
                {
                    noSignalStrikes++;
                    string why = string.IsNullOrWhiteSpace(signal_reason) ? "" : "\r\nMotivo: " + signal_reason;
                    bool recordFail = false;
                    if (noSignalStrikes >= 2)
                    {
                        recordFail = (DialogResult)this.Invoke(() => MessageBox.Show(this,
                            "Segunda medición sin audio del audífono." + why + "\r\n\r\n" +
                            "¿Está bien colocado en el E.A.R.S. y conectado a la salida seleccionada?\r\n\r\n" +
                            "Sí = registrar la unidad como FALLA.\r\nNo = corregir y repetir.",
                            "Sin audio", MessageBoxButtons.YesNo, MessageBoxIcon.Question)) == DialogResult.Yes;
                    }
                    if (!recordFail)
                    {
                        DiscardAndRepeat("No se detectó el audio del audífono en el E.A.R.S." + why + "\r\n" +
                            "Revise que esté bien colocado y conectado a la salida seleccionada.",
                            "Sin audio", MessageBoxIcon.Warning);
                        return;
                    }
                }
                else
                {
                    noSignalStrikes = 0;
                }

                this.Invoke(() =>
                {
                    ApplyVolumeVisibility();
                    levelDetails.Text = "I: " + Math.Round(level_left, 2) + " db | D: " + Math.Round(level_right, 2) + " db";
                    balanceDetails.Text = "Diferencia: " + Math.Round(level_diff, 2) + " db";
                    clippingDetails.Text = "Peak: " + Math.Round(peak, 2) + " db";
                    content5.Visible = false;
                    content6.Visible = true;

                    btnRepeat.Left = (panel12.Width - btnRepeat.Width) / 2;
                    btnRepeat.Top = (panel12.Height - btnRepeat.Height) / 2;

                    bool balancePass = level_diff <= BalanceLimitDb;
                    balanceImg.Image = balancePass ? Properties.Resources.check : Properties.Resources.x;
                    balanceDetails.ForeColor = balancePass ? TextPrimary : Danger;
                    if (!balancePass)
                    {
                        balanceDetails.Text += "\n" + (level_left > level_right ? "IZQUIERDO" : "DERECHO") + " más fuerte";
                    }

                    bool leftOk = level_left >= -30 && level_left <= -10;
                    bool rightOk = level_right >= -30 && level_right <= -10;
                    if (!hideVolume)
                    {
                        bool volumePass = leftOk && rightOk;
                        levelImg.Image = volumePass ? Properties.Resources.check : Properties.Resources.x;
                        levelDetails.ForeColor = volumePass ? TextPrimary : Danger;
                        if (!volumePass)
                        {
                            var issues = new List<string>();
                            if (!leftOk)
                                issues.Add("IZQUIERDO " + (level_left < -30 ? "muy bajo (no se escucha)" : "demasiado alto"));
                            if (!rightOk)
                                issues.Add("DERECHO " + (level_right < -30 ? "muy bajo (no se escucha)" : "demasiado alto"));
                            levelDetails.Text += "\nVolumen: " + string.Join(", ", issues);
                        }
                    }
                    else
                    {
                        // HD/IE: show L/R values neutrally, no ✔/✖ — visible & understandable
                        levelImg.Image = null;
                        levelDetails.ForeColor = TextPrimary;
                    }

                    bool clippingPass = peak < ClipPeakDbfs;
                    clippingImg.Image = clippingPass ? Properties.Resources.check : Properties.Resources.x;
                    clippingDetails.ForeColor = clippingPass ? TextPrimary : Danger;
                    if (!clippingPass)
                    {
                        clippingDetails.Text += "\nVolumen excesivo (clipping)";
                    }

                    // Solo queda visible si el operador registró la falla por falta de audio.
                    signalWarnLabel.Visible = signal_present != true;
                    if (signalWarnLabel.Visible)
                    {
                        string baseMsg = "No se detectó audio del audífono: registrado como FALLA.";
                        signalWarnLabel.Text = string.IsNullOrWhiteSpace(signal_reason) ? baseMsg : baseMsg + "\r\nMotivo: " + signal_reason;
                    }
                });
            }
            catch (Exception ex)
            {
                DiscardAndRepeat("Error al analizar la grabación: " + ex.Message, "Error de prueba", MessageBoxIcon.Error);
            }
        }

        // Medición que no sirve para juzgar la unidad: no queda results.json y se repite.
        private void DiscardAndRepeat(string message, string title, MessageBoxIcon icon)
        {
            try { File.Delete("results.json"); } catch { }
            this.Invoke(() =>
            {
                MessageBox.Show(this, message + "\r\n\r\nLa unidad NO fue evaluada. Corrija y repita la medición.",
                    title, MessageBoxButtons.OK, icon);
                Reset();
            });
        }

        private static string DeadChannels(double left, double right)
        {
            bool l = left <= DeadChannelDbfs, r = right <= DeadChannelDbfs;
            return l && r ? "IZQUIERDO y DERECHO" : l ? "IZQUIERDO" : r ? "DERECHO" : null;
        }

        private static string NoSignalMessage(string channels) =>
            $"No llega señal del E.A.R.S. (canal {channels}).\r\n" +
            "Revise que el E.A.R.S. esté conectado, encendido y seleccionado como entrada.";

        private string RunPythonScript(string wavPath)
        {
            string script = "db_chart.py";
            string scriptPath = ResolvePythonScriptPath(script);
            string jsonFile = "results.json";
            string pngFile = "resultado.png";
            string args = $"--input \"{wavPath}\" --json-out \"{jsonFile}\" --png-out \"{pngFile}\"";

            // Linea base del dia para detectar "solo ruido ambiente".
            string baselinePath = Path.Combine(Directory.GetCurrentDirectory(), "calibracion.txt");
            if (!calibrationMode && File.Exists(baselinePath))
                args += $" --baseline \"{baselinePath}\"";

            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = "python";
            psi.Arguments = $"\"{scriptPath}\" {args}";
            psi.RedirectStandardOutput = true;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;

            StringBuilder output = new StringBuilder();

            using (Process process = Process.Start(psi))
            {
                while (!process.StandardOutput.EndOfStream)
                {
                    string line = process.StandardOutput.ReadLine();
                    output.AppendLine(line);
                }
                process.WaitForExit();
            }

            return output.ToString();
        }

        private string ResolvePythonScriptPath(string scriptName)
        {
            var candidates = new List<string>
            {
                scriptName,
                Path.Combine(Directory.GetCurrentDirectory(), scriptName),
                Path.Combine(Directory.GetCurrentDirectory(), "scripts", scriptName),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, scriptName),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "scripts", scriptName),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", scriptName),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "scripts", scriptName),
                Path.Combine(Directory.GetCurrentDirectory(), "apps", "pruebasAudifonos", scriptName),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "apps", "pruebasAudifonos", scriptName),
            };

            foreach (string path in candidates)
            {
                if (File.Exists(path))
                    return Path.GetFullPath(path);
            }

            return Path.GetFullPath(scriptName);
        }

        private void EvaluateResults(string jsonFile)
        {
            if (!File.Exists(jsonFile))
                throw new InvalidOperationException("db_chart.py no generó " + jsonFile);

            string jsonText = File.ReadAllText(jsonFile);
            MeasurementsResult result = JsonSerializer.Deserialize<MeasurementsResult>(jsonText);

            var left = result.measurements.FirstOrDefault(m => m.channel == "Left");
            var right = result.measurements.FirstOrDefault(m => m.channel == "Right");

            if (left == null || right == null)
                throw new InvalidOperationException(jsonFile + " no contiene mediciones de ambos canales");

            level_left = left.dbfs;
            level_right = right.dbfs;
            level_diff = Math.Abs(level_left - level_right);
            peak_left = left.peak_dbfs;
            peak_right = right.peak_dbfs;
            level_avg = (level_left + level_right) / 2;
            peak = Math.Max(peak_left, peak_right);
            signal_present = result.signal_present;
            signal_reason = result.signal_reason;
        }

        private void btnRepeat_Click(object sender, EventArgs e)
        {
            Reset();
        }

            void Reset()
            {
                // estado del flujo
                step = 0;
                hearing_pass = false;
                currentTimer = 1;

                // timers
                seconds = 5;
                seconds2 = 40;

                if (timer != null)
                {
                    timer.Stop();
                }

                // detener audio y grabaci�n por seguridad
                stopAudio();
                try { stopRecording(); } catch { }

                // visibilidad de contenidos
                content1.Visible = true;
                content2.Visible = false;
                content3.Visible = false;
                content4.Visible = false;
                content5.Visible = false;
                content6.Visible = false;

                // botones
                btnNext.Enabled = true;
                btnCancel.Enabled = true;
                btnFail.Enabled = false;
                btnPass.Enabled = false;

                btnNext.BackColor = Accent;
                btnCancel.BackColor = Color.FromArgb(232, 238, 248);
                btnFail.BackColor = Color.FromArgb(130, Danger);
                btnPass.BackColor = Color.FromArgb(130, Success);

                // labels
                lblStatus.Text = "";
                lblCountdown.Text = "";
                lblPlay.Text = "";

                // im�genes de resultados
                balanceImg.Image = null;
                levelImg.Image = null;
                clippingImg.Image = null;

                // aviso de presencia de senal
                signalWarnLabel.Visible = false;

                // notas de fallo
                balanceDetails.ForeColor = TextPrimary;
                levelDetails.ForeColor = TextPrimary;
                clippingDetails.ForeColor = TextPrimary;
                ApplyVolumeVisibility();

        }

        private void ApplyCohesiveTheme()
        {
            BackColor = BgApp;
            MinimumSize = new Size(1120, 740);
            Font = new Font("Segoe UI", 10F, FontStyle.Regular);
            tableLayoutPanel1.BackColor = BgApp;
            tableLayoutPanel1.Padding = new Padding(24, 18, 24, 18);
            tableLayoutPanel1.RowStyles[0] = new RowStyle(SizeType.Absolute, 36F);
            tableLayoutPanel1.RowStyles[1] = new RowStyle(SizeType.Percent, 100F);
            tableLayoutPanel1.RowStyles[2] = new RowStyle(SizeType.Absolute, 96F);

            panelContainer.BackColor = BgApp;
            buttonContainer.BackColor = BgApp;
            buttonContainer.Margin = new Padding(0);
            buttonContainer.Padding = new Padding(0);

            ApplyThemeToControlTree(this);
            StylePrimaryButton(btnNext, "Siguiente", Accent, Color.White);
            StyleSecondaryButton(btnCancel, "Cancelar");
            StylePrimaryButton(btnPass, "Si", Success, Color.White);
            StylePrimaryButton(btnFail, "No", Danger, Color.White);
            StylePrimaryButton(btnRepeat, "Repetir pruebas", Accent, Color.White);

            comboBoxIn.BackColor = Color.White;
            comboBoxOut.BackColor = Color.White;
            comboBoxIn.ForeColor = TextPrimary;
            comboBoxOut.ForeColor = TextPrimary;
            comboBoxIn.FlatStyle = FlatStyle.Flat;
            comboBoxOut.FlatStyle = FlatStyle.Flat;
            comboBoxIn.DropDownStyle = ComboBoxStyle.DropDownList;
            comboBoxOut.DropDownStyle = ComboBoxStyle.DropDownList;
            comboBoxIn.Font = new Font("Segoe UI", 15F, FontStyle.Regular);
            comboBoxOut.Font = new Font("Segoe UI", 15F, FontStyle.Regular);
            comboBoxIn.Height = 48;
            comboBoxOut.Height = 48;

            lblStatus.ForeColor = TextMuted;
            lblCountdown.ForeColor = TextPrimary;
            lblPlay.ForeColor = TextPrimary;
            StyleHeadline(label1);
            StyleHeadline(label4);
            StyleHeadline(label5);
            StyleHeadline(label6);
            lblCountdown.Font = new Font("Segoe UI", 20F, FontStyle.Bold);
            lblPlay.Font = new Font("Segoe UI", 17F, FontStyle.Bold);
            label7.Font = new Font("Segoe UI", 18F, FontStyle.Bold);
            label8.Font = new Font("Segoe UI", 18F, FontStyle.Bold);
            label9.Font = new Font("Segoe UI", 18F, FontStyle.Bold);
            balanceDetails.Font = new Font("Segoe UI", 16F, FontStyle.Regular);
            levelDetails.Font = new Font("Segoe UI", 16F, FontStyle.Regular);
            clippingDetails.Font = new Font("Segoe UI", 16F, FontStyle.Regular);
            ApplyProfessionalLayout();
        }

        private void ApplyThemeToControlTree(Control root)
        {
            foreach (Control child in root.Controls)
            {
                switch (child)
                {
                    case Label label:
                        if (label != lblStatus)
                        {
                            label.ForeColor = TextPrimary;
                        }
                        break;
                    case Panel panel:
                        if (panel == panelContainer || panel == panel2 || panel == panel3)
                        {
                            panel.BackColor = BgApp;
                        }
                        else
                        {
                            panel.BackColor = BgCard;
                        }
                        break;
                }

                if (child.HasChildren)
                {
                    ApplyThemeToControlTree(child);
                }
            }
        }

        private static void StyleButton(Button button, Color bgColor, Color foreColor)
        {
            button.BackColor = bgColor;
            button.ForeColor = foreColor;
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 0;
            button.Font = new Font("Segoe UI", 16F, FontStyle.Bold);
            button.Height = 56;
            button.Margin = new Padding(8);
        }

        private static void StylePrimaryButton(Button button, string text, Color bgColor, Color foreColor)
        {
            button.Text = text;
            StyleButton(button, bgColor, foreColor);
        }

        private static void StyleSecondaryButton(Button button, string text)
        {
            button.Text = text;
            button.BackColor = AccentMuted;
            button.ForeColor = TextPrimary;
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 1;
            button.FlatAppearance.BorderColor = Border;
            button.Font = new Font("Segoe UI", 16F, FontStyle.Bold);
            button.Height = 56;
            button.Margin = new Padding(8);
        }

        private static void StyleHeadline(Label label)
        {
            label.ForeColor = TextPrimary;
            label.Font = new Font("Segoe UI", 20F, FontStyle.Bold);
        }



        private void ApplyProfessionalLayout()
        {
            foreach (var panel in new[] { content1, content2, content3, content4, content5, content6 })
            {
                panel.Padding = new Padding(34, 26, 34, 24);
            }

            tableLayoutPanel3.Height = 260;
            comboBoxIn.Dock = DockStyle.Top;
            comboBoxOut.Dock = DockStyle.Top;

            buttonContainer.Height = 92;
            panel2.Padding = new Padding(20, 16, 20, 16);
            panel3.Padding = new Padding(20, 16, 20, 16);
            btnCancel.Dock = DockStyle.Fill;
            btnNext.Dock = DockStyle.Fill;
        }
    }
}

public class Measurement
{
    public string channel { get; set; }
    public double rms { get; set; }
    public double dbfs { get; set; }
    public double? dbspl { get; set; }
    public double peak_dbfs { get; set; }
    public double duration_sec { get; set; }
}

public class MeasurementsResult
{
    public List<Measurement> measurements { get; set; }
    public bool? signal_present { get; set; }
    public string signal_reason { get; set; }
}
