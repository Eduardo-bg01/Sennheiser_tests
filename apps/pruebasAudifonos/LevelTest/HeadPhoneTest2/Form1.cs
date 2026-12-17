using NAudio.CoreAudioApi;
using NAudio.Wave;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace HeadPhoneTest2
{
    public partial class Form1 : Form
    {
        private static readonly Color BgApp = StationTheme.Bg;
        private static readonly Color BgCard = StationTheme.Card;
        private static readonly Color Success = StationTheme.Success;
        private static readonly Color Danger = StationTheme.Danger;
        private static readonly Color TextPrimary = StationTheme.TextPrimary;
        private static readonly Color TextMuted = StationTheme.TextMuted;

        public int inputIndex;
        public int outputIndex;
        public int step = 0;

        public bool hearing_pass = false;

        // Mismos umbrales que scripts/getFinalResults.py (test_pipeline.py lo verifica).
        private const double ClipPeakDbfs = -0.1;
        private const double DeadChannelDbfs = -100;
        // Diferencia L/R a la que el balance FALLA (2.09 pasa, 2.1 falla).
        private const double BalanceDbHdIe = 2.1;
        private const double BalanceDbOther = 3.6;
        private const int MinLevelVolume = 40;
        private const string DevicesFile = "leveltest_dispositivos.txt";
        private int levelVolume = VolumeFromEnv("LEVEL_VOLUME", 85);
        private int noSignalStrikes;
        // Estacion OBA (run.bat pone ESTACION_OBA=1): un pico a 0 dBFS no detiene la
        // medicion ni reprueba la unidad. getFinalResults.py registra clipping N/A.
        private static readonly bool IgnoreClipping = Environment.GetEnvironmentVariable("ESTACION_OBA") == "1";

        private System.Windows.Forms.Timer timer;
        private int seconds = 5;
        private int seconds2;
        private static readonly TimeSpan SweepLeadIn = TimeSpan.FromSeconds(5);

        // Depuracion: cada medicion deja su rastro en este archivo (junto a results.json).
        private const string DebugLogFile = "leveltest_debug.log";
        // Si el fin de la reproduccion no llega, se analiza igual tras estos segundos extra.
        private const int WatchdogSeconds = 8;
        private const int PythonTimeoutMs = 120_000;
        private bool analysisStarted;
        private bool measured;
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

        private readonly ResultsView resultsView = new() { Dock = DockStyle.Fill };

        // Volume no aplica a ningun HD ni IE (solo balance y clipping). Mismo
        // criterio que getFinalResults.py: un prefijo no puede desincronizarse
        // de una lista de nombres.
        private bool hideVolume;

        public Form1()
        {
            InitializeComponent();
            ApplyCohesiveTheme();
            // Despues del theming: ApplyThemeToControlTree no debe repintar la vista de resultados.
            content6.Controls.Add(resultsView);
            resultsView.RepeatRequested += (_, _) => Reset();
            StationTheme.AddHeader(this, "Prueba de nivel (E.A.R.S.)");
            Resize += (_, _) => ApplyProfessionalLayout();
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
                // El primer E.A.R.S. en estereo: en mono L y R serian la misma senal.
                if (earsIndex == -1 && CalibrationForm.IsEars(deviceInfo.ProductName)
                    && !(CalibrationForm.CaptureFormat(deviceInfo.ProductName)?.Channels < 2))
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

            // Primero la salida del audifono en prueba: Windows la nombra con el modelo del
            // reporte de botones ("Headphones (<modelo>)"; run.bat pasa DEVICE_NAME). El
            // "Headset (... Hands-Free)" no coincide. Si no, la ultima usada; si tampoco, el
            // operador la elige (btnNext no deja seguir sin ella).
            int byModel = IndexOfModelOutput(Environment.GetEnvironmentVariable("DEVICE_NAME"));
            comboBoxOut.SelectedIndex = byModel >= 0
                ? byModel
                : comboBoxOut.Items.IndexOf(RememberedDevices().ElementAtOrDefault(1) ?? "");
        }

        private int IndexOfModelOutput(string? model)
        {
            if (string.IsNullOrWhiteSpace(model))
                return -1;
            string tag = "(" + model.Trim() + ")";
            for (int i = 0; i < comboBoxOut.Items.Count; i++)
                if (((string)comboBoxOut.Items[i]).Contains(tag, StringComparison.OrdinalIgnoreCase))
                    return i;
            return -1;
        }

        private static int VolumeFromEnv(string name, int fallback) =>
            int.TryParse(Environment.GetEnvironmentVariable(name), out int v) && v is > 0 and <= 100 ? v : fallback;

        // VolumeHelper ajusta el volumen del dispositivo por nombre; false si no pudo.
        internal static bool SetDeviceVolume(int percent, string deviceName)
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

        private void btnNext_Click(object sender, EventArgs e)
        {
            if (step == 0)
            {
                // Seleccion de dispositivos.
                if (comboBoxIn.SelectedIndex < 0 || comboBoxOut.SelectedIndex < 0)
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
                    File.WriteAllLines(DevicesFile, new[] { (string)comboBoxIn.SelectedItem, (string)comboBoxOut.SelectedItem });
                }
                catch { }
                content1.Visible = false;

                btnNext.Enabled = false;
                btnCancel.Enabled = false;
                analysisStarted = false;
                measured = false;

                string outputName = (string)comboBoxOut.SelectedItem;
                Log("──── Nueva medición ────");
                Log($"Modelo: {Environment.GetEnvironmentVariable("DEVICE_NAME")} · HD/IE: {hideVolume} · OBA: {IgnoreClipping}");
                Log($"Entrada [{inputIndex}]: {comboBoxIn.SelectedItem} · Salida [{outputIndex}]: {outputName}");
                bool volumeSet = SetDeviceVolume(levelVolume, outputName);
                Log($"Volumen {levelVolume}%: {(volumeSet ? "ajustado" : "NO se pudo ajustar")}");
                if (!volumeSet)
                {
                    MessageBox.Show(this,
                        $"No se pudo ajustar el volumen de \"{outputName}\".\r\n\r\n" +
                        $"Póngalo manualmente en {levelVolume}% (sin silencio) y presione Aceptar.",
                        "Volumen", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }

                string? playError = playAudio("audioSweep");
                if (playError != null)
                {
                    DiscardAndRepeat("No se pudo reproducir el barrido en la salida seleccionada.\r\n" + playError, "Error de audio");
                    return;
                }
                startRecording();
                Log("Grabando recorded.wav");

                // El conteo arranca cuando ya suena el barrido y seconds2 tiene su duracion.
                currentTimer = 2;
                EnsureTimer();
                timer.Start();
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
                    lblCountdown.Text = "Escucha el audio de forma clara y sin distorsion?";
                }
            }
            if (currentTimer == 2)
            {
                seconds2--;
                lblPlay.Text = "Realizando prueba de audio\r\nNO RETIRE NI DESCONECTE LOS AUDIFONOS (" + seconds2 + ")";
                if (seconds2 <= 0)
                {
                    // Fin del audio: stopActions analiza y muestra los resultados.
                    lblPlay.Text = "Analizando la grabación…";
                    btnCancel.Enabled = true;
                }
                if (seconds2 <= -WatchdogSeconds && !analysisStarted)
                {
                    // El fin de la reproduccion nunca llego: se analiza lo grabado de todos modos.
                    Log($"El fin de la reproducción no llegó {WatchdogSeconds} s después del conteo: se analiza igual");
                    timer.Stop();
                    try { outputDevice.Stop(); } catch { }
                    stopActions(this, new StoppedEventArgs());
                }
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
            btnNext.Enabled = true;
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
            // El mismo nivel de grabacion con el que se libero la estacion en la calibracion.
            CalibrationForm.SetCaptureFull(WaveIn.GetCapabilities(inputIndex).ProductName);
            // 48 kHz: la unica frecuencia para la que valen los archivos de calibracion del E.A.R.S.
            waveIn.WaveFormat = new WaveFormat(CalibrationForm.SampleRate, 16, 2);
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

        // null = suena; si no, el error (queda en el log).
        string? playAudio(string audioTitle)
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

                // audioSweep.mp3 empieza con 5 s de silencio digital: se salta y la prueba
                // dura ~31 s con el barrido completo.
                if (audioTitle.StartsWith("audioSweep", StringComparison.OrdinalIgnoreCase) && audioFile.TotalTime > SweepLeadIn)
                    audioFile.CurrentTime = SweepLeadIn;
                seconds2 = (int)Math.Ceiling((audioFile.TotalTime - audioFile.CurrentTime).TotalSeconds) + 1;
                Log($"Audio {audioPath}: dura {audioFile.TotalTime.TotalSeconds:0.0} s, inicia en {audioFile.CurrentTime.TotalSeconds:0.0} s, conteo {seconds2} s");

                outputDevice.Volume = 1.0f;
                outputDevice.Init(audioFile);
                outputDevice.Play();
                return null;
            }
            catch (System.DllNotFoundException ex)
            {
                Log("ERROR reproducción: " + ex);
                return "Falta Windows Media Foundation (instale el Media Feature Pack).";
            }
            catch (Exception ex)
            {
                Log("ERROR reproducción: " + ex);
                return ex.Message;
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
            // Una sola vez por medicion: el vigilante del temporizador y PlaybackStopped
            // pueden llegar los dos.
            if (analysisStarted)
                return;
            analysisStarted = true;
            this.Invoke(() => timer?.Stop());
            Log(e?.Exception == null ? "Fin de la reproducción" : "Reproducción detenida con ERROR: " + e.Exception);
            stopRecording();

            try
            {
                // Un results.json de una medicion anterior ("Repetir pruebas") no debe
                // leerse como esta si db_chart.py falla.
                File.Delete("results.json");
                var wav = new FileInfo("recorded.wav");
                Log($"recorded.wav: {(wav.Exists ? wav.Length + " bytes" : "NO existe")}");
                RunPythonScript("recorded.wav");

                EvaluateResults("results.json");
                measured = true;
                Log("Medición: " + MeasurementText());

                // Sin señal en un canal es falla del banco, no del audífono: se descarta
                // la medición y el operador debe corregir y repetir.
                string dead = DeadChannels(level_left, level_right);
                if (dead != null)
                {
                    DiscardAndRepeat(NoSignalMessage(dead), "Sin señal del E.A.R.S.");
                    return;
                }

                // Saturar el E.A.R.S. es un ajuste del banco (volumen/ganancia), no un
                // defecto de la unidad: se baja el volumen y se repite.
                if (!IgnoreClipping && peak >= ClipPeakDbfs)
                {
                    bool lowered = levelVolume > MinLevelVolume;
                    if (lowered)
                        levelVolume = Math.Max(MinLevelVolume, levelVolume - 10);
                    DiscardAndRepeat(lowered
                        ? $"La señal saturó el E.A.R.S. (pico {Math.Round(peak, 2)} dBFS).\r\nSe bajó el volumen a {levelVolume}%."
                        : $"La señal sigue saturando el E.A.R.S. con el volumen al {levelVolume}%.\r\nRevise la ganancia del E.A.R.S. y avise al supervisor.",
                        "Señal saturada");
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
                            "Sin audio");
                        return;
                    }
                }
                else
                {
                    noSignalStrikes = 0;
                }

                Log($"Resultado: balance {(level_diff < BalanceLimitDb ? "PASS" : "FAIL")} (límite {BalanceLimitDb} dB), " +
                    $"clipping {(IgnoreClipping ? "N/A (OBA)" : peak < ClipPeakDbfs ? "PASS" : "FAIL")}");
                this.Invoke(() =>
                {
                    ShowResultsScreen(NoSignalWarning());
                    // Siguiente se habilita con los resultados en pantalla, no con el temporizador.
                    activateButtons();
                });
            }
            catch (Exception ex)
            {
                Log("ERROR al analizar: " + ex);
                DiscardAndRepeat("Error al analizar la grabación: " + ex.Message, "Error de prueba");
            }
        }

        // Medición que no sirve para juzgar la unidad: no queda results.json. La pantalla
        // muestra lo medido (si hubo) y el motivo; Siguiente sigue bloqueado hasta repetir.
        private void DiscardAndRepeat(string message, string title)
        {
            try { File.Delete("results.json"); } catch { }
            Log($"Medición NO evaluada ({title}): {message.Replace("\r\n", " | ")}");
            this.Invoke(() =>
            {
                timer?.Stop();
                ShowResultsScreen($"{title}: la unidad NO fue evaluada.\r\n{message}\r\nCorrija y presione \"Repetir prueba\".", evaluated: false);
                btnNext.Enabled = false;
                btnCancel.Enabled = true;
            });
        }

        // evaluated=false: medicion descartada; se ven los valores pero sin verde/rojo ni veredicto.
        private void ShowResultsScreen(string? warning, bool evaluated = true)
        {
            CardData? Shown(CardData card) => evaluated ? card : card with { Verdict = Verdict.Info };
            // Mismo criterio que getFinalResults.py: balance, clipping (salvo OBA) y senal presente.
            bool? overall = evaluated && measured
                ? level_diff < BalanceLimitDb && (IgnoreClipping || peak < ClipPeakDbfs) && signal_present == true
                : null;
            resultsView.ShowResults(
                measured ? Shown(BalanceCard()) : null,
                measured && !hideVolume ? Shown(VolumeCard()) : null,
                measured ? Shown(ClippingCard()) : null,
                warning,
                (measured ? MeasurementText() : "Sin medición.") +
                $"\r\nModelo: {Environment.GetEnvironmentVariable("DEVICE_NAME")} · límite balance {BalanceLimitDb} dB · " +
                $"volumen {levelVolume}% · OBA: {(IgnoreClipping ? "sí" : "no")} · Log: {Path.GetFullPath(DebugLogFile)}",
                overall);
            content5.Visible = false;
            content6.Visible = true;
        }

        private string MeasurementText() =>
            $"I {level_left:0.00} dBFS (pico {peak_left:0.00}) · D {level_right:0.00} dBFS (pico {peak_right:0.00}) · " +
            $"diferencia {level_diff:0.00} dB · señal: {(signal_present == true ? "sí" : "no")}" +
            (string.IsNullOrWhiteSpace(signal_reason) ? "" : $" ({signal_reason})");

        private static void Log(string message)
        {
            try
            {
                var file = new FileInfo(DebugLogFile);
                if (file.Exists && file.Length > 2_000_000)
                    File.Move(DebugLogFile, DebugLogFile + ".old", true);
                File.AppendAllText(DebugLogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {message}{Environment.NewLine}");
            }
            catch { }
        }

        // Tarjetas de resultados. Las reglas son las de getFinalResults.py; ResultsView solo las muestra.
        private CardData BalanceCard()
        {
            string limit = $"Límite: menor a {BalanceLimitDb:0.0} dB";
            return level_diff < BalanceLimitDb
                ? new CardData($"{level_diff:0.00} dB", Verdict.Pass, limit)
                : new CardData($"{level_diff:0.00} dB", Verdict.Fail,
                    (level_left > level_right ? "IZQUIERDO" : "DERECHO") + " más fuerte\n" + limit);
        }

        // Volumen solo muestra los niveles I/D, sin ✔/✖: la diferencia entre ellos la juzga
        // Balance (getFinalResults.py guarda volume N/A).
        private CardData VolumeCard() =>
            new($"I {level_left:0.00} · D {level_right:0.00} dB", Verdict.Info, "La diferencia I/D la evalúa Balance");

        private CardData ClippingCard()
        {
            string value = $"Pico {peak:0.00} dB";
            if (IgnoreClipping)
                return new CardData(value, Verdict.Info, "Estación OBA: no se evalúa");
            return peak < ClipPeakDbfs
                ? new CardData(value, Verdict.Pass, null)
                : new CardData(value, Verdict.Fail, "Volumen excesivo (clipping)");
        }

        // Solo hay aviso si el operador registró la falla por falta de audio.
        private string? NoSignalWarning()
        {
            if (signal_present == true)
                return null;
            string baseMsg = "No se detectó audio del audífono: registrado como FALLA.";
            return string.IsNullOrWhiteSpace(signal_reason) ? baseMsg : baseMsg + "\r\nMotivo: " + signal_reason;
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

            // Ruido de fondo de la calibracion del turno: detecta "solo ruido ambiente".
            string baselinePath = Path.Combine(Directory.GetCurrentDirectory(), "calibracion.txt");
            if (File.Exists(baselinePath))
                args += $" --baseline \"{baselinePath}\"";

            ProcessStartInfo psi = new ProcessStartInfo
            {
                FileName = "python",
                Arguments = $"\"{scriptPath}\" {args}",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            Log("python " + psi.Arguments);

            using Process process = Process.Start(psi) ?? throw new InvalidOperationException("No se pudo iniciar python.");
            // Los dos flujos a la vez: leer solo uno puede trabar el proceso si el otro se llena.
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(PythonTimeoutMs))
            {
                try { process.Kill(true); } catch { }
                throw new TimeoutException($"db_chart.py no terminó en {PythonTimeoutMs / 1000} s.");
            }
            process.WaitForExit();
            string output = stdout.Result, error = stderr.Result;
            Log($"db_chart.py terminó con código {process.ExitCode}");
            if (output.Length > 0) Log("stdout:\r\n" + output.TrimEnd());
            if (error.Length > 0) Log("stderr:\r\n" + error.TrimEnd());
            if (process.ExitCode != 0)
            {
                string last = error.TrimEnd().Split('\n').LastOrDefault()?.Trim() ?? "";
                throw new InvalidOperationException($"db_chart.py falló (código {process.ExitCode}). {last}");
            }
            return output;
        }

        internal static string ResolvePythonScriptPath(string scriptName)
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

        void Reset()
        {
            // estado del flujo
            step = 0;
            hearing_pass = false;
            currentTimer = 1;
            seconds = 5;
            timer?.Stop();
            analysisStarted = false;
            measured = false;

            // detener audio y grabación por seguridad
            stopAudio();
            try { stopRecording(); } catch { }

            content1.Visible = true;
            content2.Visible = false;
            content3.Visible = false;
            content4.Visible = false;
            content5.Visible = false;
            content6.Visible = false;

            // StationTheme.StyleButton pinta cada boton segun Enabled.
            btnNext.Enabled = true;
            btnCancel.Enabled = true;
            btnFail.Enabled = false;
            btnPass.Enabled = false;

            lblStatus.Text = "";
            lblCountdown.Text = "";
            lblPlay.Text = "";
        }

        private void ApplyCohesiveTheme()
        {
            BackColor = BgApp;
            MinimumSize = new Size(1120, 740);
            Font = StationTheme.Body;
            tableLayoutPanel1.BackColor = BgApp;
            tableLayoutPanel1.Padding = new Padding(24, 18, 24, 18);
            // La fila 0 quedaba vacia: el titulo ahora va en el encabezado comun.
            tableLayoutPanel1.RowStyles[0] = new RowStyle(SizeType.Absolute, 0F);
            tableLayoutPanel1.RowStyles[1] = new RowStyle(SizeType.Percent, 100F);
            tableLayoutPanel1.RowStyles[2] = new RowStyle(SizeType.Absolute, 96F);

            panelContainer.BackColor = BgApp;
            buttonContainer.BackColor = BgApp;
            buttonContainer.Margin = new Padding(0);
            buttonContainer.Padding = new Padding(0);

            ApplyThemeToControlTree(this);
            btnNext.Text = "Siguiente";
            btnCancel.Text = "Cancelar";
            btnPass.Text = "Sí";
            btnFail.Text = "No";
            StationTheme.StyleButton(btnNext, StationTheme.ButtonKind.Primary);
            StationTheme.StyleButton(btnCancel, StationTheme.ButtonKind.Secondary);
            StationTheme.StyleButton(btnPass, StationTheme.ButtonKind.Success);
            StationTheme.StyleButton(btnFail, StationTheme.ButtonKind.Danger);

            foreach (var combo in new[] { comboBoxIn, comboBoxOut })
            {
                combo.BackColor = StationTheme.Card;
                combo.ForeColor = TextPrimary;
                combo.FlatStyle = FlatStyle.Flat;
                combo.DropDownStyle = ComboBoxStyle.DropDownList;
                combo.Font = StationTheme.Input;
            }

            lblStatus.ForeColor = TextMuted;
            lblCountdown.ForeColor = TextPrimary;
            lblPlay.ForeColor = TextPrimary;
            foreach (var headline in new[] { label1, label4, label5 })
            {
                headline.ForeColor = TextPrimary;
                headline.Font = StationTheme.Title;
            }
            lblCountdown.Font = StationTheme.Title;
            lblPlay.Font = StationTheme.Heading;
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
