
using NAudio.Wave;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace AudioTest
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

        public int step = 1;

        public int headphonesOutputIndex;
        public int speakerOutputIndex;
        public int microphoneInputIndex;

        WaveOutEvent? output;
        AudioFileReader? reader;

        LoopStream? loopStream;

        WaveInEvent? waveIn;
        WaveFileWriter? writer;

        string recordedAudioPath = "ear_microphone_capture.wav";

        System.Windows.Forms.Timer? timer;
        public int seconds = 15;

        public bool passed;

        // Falla del banco (sin dispositivos, audio no arranca): no hay veredicto que
        // registrar. run.bat reintenta y, si sigue, se detiene sin culpar a la unidad.
        private bool benchError;

        private readonly bool quickVariant =
            Environment.GetEnvironmentVariable("QUICK_AUDIO") == "1";

        // Ciclo de la prueba auditiva: una repeticion por cada tipo de conexion fisica.
        // - RS 255 / RS 275: base de 3 conexiones (USB, Optico, Analogico) y ademas puerto HDMI.
        // - RS 195: base de 2 conexiones (Optico, Analogico), sin USB ni HDMI.
        // - El resto de los modelos: flujo de una sola prueba, sin cambios.
        // El ultimo slot del ciclo es la PRUEBA DE MODOS DE AUDIO: 60 s, divididos en 30 s de
        // escucha normal + 30 s cambiando de modo. En 255/275 se pregunta por el HDMI; en el
        // 195 corre sobre la conexion que ya tiene puesta el operador.
        // ponytail: fallback = RS no listado (p. ej. RS 120-W) -> 2 base + pregunta por HDMI.
        private static readonly Dictionary<string, (string[] Base, bool HasHdmi)> RsPlans = new()
        {
            ["rs195"] = (new[] { "Óptico", "Analógico 3.5" }, false),
            ["rs255"] = (new[] { "USB", "Óptico", "Analógico 3.5" }, true),
            ["rs275"] = (new[] { "USB", "Óptico", "Analógico 3.5" }, true),
        };

        private static readonly (string[] Base, bool HasHdmi) DefaultRsPlan =
            (new[] { "Óptico", "Analógico 3.5" }, true);

        // Duracion de la prueba de modos de audio.
        private const int ModesTestSeconds = 60;
        private const int ModesPhaseSeconds = 30;

        // Tiempo adicional para las conexiones Optica y Analogica.
        private const int ExtraConnectionSeconds = 5;

        private int connectionIndex = 0;
        private int modesTestIndex = -1;
        private bool hdmiAsked;
        private readonly bool isRSModel;
        private readonly bool hasHdmiPort;
        private string[] ConnectionTypes = Array.Empty<string>();
        private string[] ConnectionFileSuffixes = Array.Empty<string>();
        private Label? connectionInfoLabel;
        private readonly List<HearingRunSummary> connectionResults = new List<HearingRunSummary>();

        // Nombre de archivo separado por conexion (solo modelos con ciclo); el resto de los
        // modelos usa el nombre de siempre.
        private string RecordedAudioPath() => isRSModel
            ? $"ear_microphone_capture_{ConnectionFileSuffixes[connectionIndex].Replace(" ", "")}.wav"
            : recordedAudioPath;

        public Form1()
        {
            string device = Environment.GetEnvironmentVariable("DEVICE_NAME") ?? "";
            string norm = new string(device.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

            isRSModel = norm.StartsWith("rs", StringComparison.Ordinal);
            var plan = RsPlans.TryGetValue(norm, out var found) ? found : DefaultRsPlan;
            hasHdmiPort = isRSModel && plan.HasHdmi;

            if (isRSModel)
            {
                SetConnections(plan.Base);
            }

            seconds = ListenSeconds();

            InitializeComponent();
            ApplyCohesiveTheme();
            CreateConnectionInfoLabel();
            Resize += (_, _) => ApplyProfessionalLayout();
            FormClosing += (s, e) => { try { if (!benchError && !File.Exists("hearingPassResults.txt")) File.WriteAllText("hearingPassResults.txt", "False"); } catch { } };
        }

        private void CreateConnectionInfoLabel()
        {
            // Se agrega a la fila 0 de tableLayoutPanel1 (siempre visible, sin importar
            // que "content" este activo) para recordar en todo momento la conexion actual.
            // Solo se muestra para modelos RS, que son los unicos con base multi-entrada.
            connectionInfoLabel = new Label
            {
                Dock = DockStyle.Fill,
                ForeColor = Accent,
                Font = new Font("Segoe UI", 12F, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleCenter,
                AutoSize = false,
                Visible = isRSModel,
            };
            tableLayoutPanel1.Controls.Add(connectionInfoLabel, 0, 0);
            UpdateConnectionInfoLabel();
        }

        private void UpdateConnectionInfoLabel()
        {
            // ponytail: los modelos sin ciclo (ConnectionTypes vacio) no tienen etiqueta;
            // sin este guardia el ctor lanzaba IndexOutOfRangeException y el app no abria.
            if (connectionInfoLabel == null || !isRSModel)
                return;

            connectionInfoLabel.Text = "Tipo de conexión: " + ConnectionTypes[connectionIndex] +
                "   (prueba " + (connectionIndex + 1) + " de " + ConnectionTypes.Length + ")";
        }

        // Ultimo slot del ciclo (solo RS): 60 s en vez de la ventana normal de escucha.
        private bool IsModesTest => connectionIndex == modesTestIndex;

        // Una sola lista por modelo: el texto con numero se arma aqui, no a mano.
        private void SetConnections(params string[] names)
        {
            ConnectionFileSuffixes = names;
            ConnectionTypes = names.Select((n, i) => (i + 1) + ". " + n).ToArray();
        }

        private void AddModesTest(string name)
        {
            SetConnections(ConnectionFileSuffixes.Append(name).ToArray());
            modesTestIndex = ConnectionFileSuffixes.Length - 1;
        }

        // Duracion de grabacion segun el tipo de conexion.
        // Optico y Analogico reciben 5 segundos adicionales.
        // USB y los demas modelos conservan su duracion original.
        private int ListenSeconds()
        {
            if (IsModesTest)
                return ModesTestSeconds;

            int baseSeconds = quickVariant ? 7 : 15;

            if (isRSModel &&
                connectionIndex < ConnectionFileSuffixes.Length)
            {
                string connection = ConnectionFileSuffixes[connectionIndex];

                bool needsExtraTime =
                    string.Equals(connection, "Óptico", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(connection, "Analógico 3.5", StringComparison.OrdinalIgnoreCase);

                if (needsExtraTime)
                    return baseSeconds + ExtraConnectionSeconds;
            }

            return baseSeconds;
        }

        private void btnCancel_Click(object sender, EventArgs e)
        {
            // ponytail: write FAIL so batch/run.bat can continue with operator FAIL instead of 5 retries -> exit 2
            try { if (!File.Exists("hearingPassResults.txt")) File.WriteAllText("hearingPassResults.txt", "False"); } catch { }
            Application.Exit();
        }

        private void btnNext_Click(object sender, EventArgs e)
        {
            if (step == 1)
            {
                headphonesOutputIndex = comboHeadphones.SelectedIndex;
                speakerOutputIndex = comboSpeakers.SelectedIndex;
                microphoneInputIndex = comboMicrophones.SelectedIndex;

                if (isRSModel && connectionIndex == 0)
                {
                    MessageBox.Show(
                        "Se probará la siguiente entrada:\r\n\r\n" +
                        ConnectionTypes[0] +
                        "\r\n\r\nAsegúrese de que los audífonos estén conectados de esta forma antes de continuar.",
                        "Iniciar prueba de conexión",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                }

                content1.Visible = false;
                content3.Visible = true;

                btnNext.Enabled = false;
                btnCancel.Enabled = false;

                // ponytail: clamp indices, guard no-device crash that leaves hearingPassResults missing -> batch retries auto-fail
                if (headphonesOutputIndex < 0) headphonesOutputIndex = 0;
                if (speakerOutputIndex < 0) speakerOutputIndex = 0;
                if (microphoneInputIndex < 0) microphoneInputIndex = 0;
                if (WaveOut.DeviceCount == 0 || WaveIn.DeviceCount == 0 || comboHeadphones.Items.Count == 0 || comboMicrophones.Items.Count == 0)
                {
                    MessageBox.Show("No se detectaron dispositivos de audio. Verifique que los audifonos/microfono esten conectados.\r\n\r\nLa unidad NO fue evaluada; la prueba se abrira de nuevo.", "AudioTest", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    benchError = true;
                    Application.Exit();
                    return;
                }

                // run.bat decide el volumen por modelo (AUDIO_VOLUME); se aplica a la
                // salida elegida, no al dispositivo predeterminado de Windows.
                int volume = int.TryParse(Environment.GetEnvironmentVariable("AUDIO_VOLUME"), out int v) && v is > 0 and <= 100 ? v : 100;
                string headphonesName = comboHeadphones.SelectedItem as string ?? "";
                if (!SetPlaybackVolume(volume, headphonesName))
                {
                    MessageBox.Show(
                        $"No se pudo ajustar el volumen de \"{headphonesName}\".\r\n\r\n" +
                        $"Póngalo manualmente en {volume}% (sin silencio) y presione Aceptar.",
                        "Volumen", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                try
                {
                    StartRecording();
                    // ponytail: clamp 30s offset if file shorter
                    TimeSpan? offset = quickVariant ? TimeSpan.FromSeconds(30) : null;
                    PlayAudio("karmaPolice.wav", headphonesOutputIndex, startOffset: offset);
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Error al iniciar audio/grabacion:\n" + ex.Message + "\r\n\r\nLa unidad NO fue evaluada; la prueba se abrira de nuevo.", "AudioTest", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    benchError = true;
                    try { StopRecording(); } catch { }
                    try { StopAudio(); } catch { }
                    Application.Exit();
                    return;
                }

                timer = new System.Windows.Forms.Timer();
                timer.Interval = 1000;
                timer.Tick += Timer_Tick;
                timer.Start();
                step = 3;
                return;
            }

            if (step == 3)
            {
                if (!isRSModel)
                {
                    File.WriteAllText("hearingPassResults.txt", passed.ToString());
                    Application.Exit();
                    return;
                }

                // Guarda el resultado de esta conexion para el resumen final del ciclo.
                connectionResults.Add(new HearingRunSummary
                {
                    connection = ConnectionTypes[connectionIndex],
                    passed = passed,
                });

                if (connectionIndex < ConnectionFileSuffixes.Length - 1)
                {
                    connectionIndex++;
                    ShowNextConnectionPrompt();
                    UpdateConnectionInfoLabel();
                    ResetForNextConnection();
                    return;
                }

                // Ultima conexion de la lista: queda la prueba de modos de audio, si este
                // modelo la tiene pendiente (pregunta HDMI en 255/275, automatica en el 195).
                if (TryAddModesTest())
                {
                    ShowNextConnectionPrompt();
                    UpdateConnectionInfoLabel();
                    ResetForNextConnection();
                    return;
                }

                SaveConnectionSummary();
                bool allPassed = connectionResults.All(r => r.passed);
                var connNames = string.Join(", ", ConnectionTypes);
                MessageBox.Show(
                    "Se completaron las pruebas para las " + ConnectionTypes.Length +
                    " conexiones (" + connNames + ").\r\n\r\n" +
                    "Resumen guardado en tests_conexiones.json",
                    "Ciclo de pruebas completo",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);

                File.WriteAllText("hearingPassResults.txt", allPassed.ToString());
                Application.Exit();
                return;
            }
        }

        // Agrega la prueba de modos de audio al final del ciclo si este modelo la tiene
        // pendiente. En 255/275 se pregunta por el HDMI; en el 195 (sin puerto) corre sobre
        // la conexion que ya tiene puesta el operador. Devuelve si se agrego.
        private bool TryAddModesTest()
        {
            if (hdmiAsked)
                return false;
            hdmiAsked = true;

            if (hasHdmiPort)
            {
                var answ = MessageBox.Show(
                    "Se completaron las pruebas base (" + string.Join(", ", ConnectionTypes) + ").\r\n\r\n" +
                    "¿Este modelo dispone de entrada HDMI?" +
                    "\r\n\r\nLa prueba dura 1 minuto: 30 s de escucha normal y 30 s de modos de audio.",
                    "Conexión adicional",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);
                if (answ != DialogResult.Yes)
                    return false;
                AddModesTest("HDMI + modos de audio");
            }
            else
            {
                AddModesTest("Modos de audio");
            }

            connectionIndex++;
            return true;
        }

        private void ShowNextConnectionPrompt()
        {
            if (IsModesTest)
            {
                MessageBox.Show(
                    (hasHdmiPort
                        ? "Conecte los audífonos por HDMI.\r\n\r\n"
                        : "Deje los audífonos conectados como están.\r\n\r\n") +
                    "La prueba dura 1 minuto:\r\n" +
                    "- Primeros 30 s: escuche normalmente.\r\n" +
                    "- Últimos 30 s: pruebe los modos de audio del dispositivo.\r\n\r\n" +
                    "Presione OK para comenzar.",
                    "Prueba de modos de audio",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            MessageBox.Show(
                "Cambie el tipo de conexión de los audífonos a:\r\n\r\n" +
                ConnectionTypes[connectionIndex] +
                "\r\n\r\nUna vez conectado, presione OK para continuar con la siguiente prueba.",
                "Cambiar tipo de conexión",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }

        private void ResetForNextConnection()
        {
            step = 1;
            passed = false;
            seconds = ListenSeconds();

            if (timer != null)
            {
                timer.Stop();
            }

            StopAudio();
            try { StopRecording(); } catch { }

            content3.Visible = false;
            content1.Visible = true;

            btnNext.Enabled = true;
            btnCancel.Enabled = true;
            btnPass.Enabled = false;
            btnFail.Enabled = false;
            btnPass.Visible = false;
            btnFail.Visible = false;

            label2.Text = "";
            label4.Text = "";
        }

        private void SaveConnectionSummary()
        {
            try
            {
                var payload = new
                {
                    date = DateTime.Now.ToString("yyyy-MM-dd"),
                    time = DateTime.Now.ToString("HH:mm:ss"),
                    results = connectionResults
                };
                File.WriteAllText("tests_conexiones.json",
                    JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));

                var sb = new StringBuilder();
                sb.AppendLine("Resumen de prueba auditiva (AudioTest) - " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.AppendLine();
                foreach (var r in connectionResults)
                {
                    sb.AppendLine("Conexión: " + r.connection);
                    sb.AppendLine("  Resultado: " + (r.passed ? "PASS" : "FAIL"));
                    sb.AppendLine();
                }
                File.WriteAllText("tests_conexiones.txt", sb.ToString());
            }
            catch (Exception ex)
            {
                MessageBox.Show("Error guardando el resumen: " + ex.Message, "Resumen", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void Timer_Tick(object? sender, EventArgs e)
        {
            seconds--;
            // La prueba de modos de audio parte en dos: 30 s de escucha normal + 30 s cambiando de modo.
            label2.Text = IsModesTest && seconds == ModesPhaseSeconds
                ? "Pruebe los modos de audio del dispositivo (" + ModesPhaseSeconds + ")"
                : "Preste atención al audio (" + seconds + ")";

            if (seconds <= 0)
            {
                label2.Text = IsModesTest
                    ? "El audio fue claro y los modos de audio funcionan correctamente?"
                    : "Escucha el audio de forma clara y sin distorsión?";
                btnPass.Enabled = true;
                btnFail.Enabled = true;
                btnFail.Visible = true;
                btnPass.Visible = true;
                try { timer.Stop(); } catch { }
                try { StopRecording(); } catch { }
                try { StopAudio(); } catch { }
                try { PlayAudio(RecordedAudioPath(), speakerOutputIndex, true); }
                catch (Exception ex)
                {
                    // ponytail: don't leave hearingPass missing -> batch auto-retry loop
                    label2.Text = "Error al reproducir grabación: " + ex.Message;
                    // still allow Si/No so operator can decide
                }
            }
        }

        private void Form1_Shown(object sender, EventArgs e)
        {
            LoadDevices();
            ApplyProfessionalLayout();
            pictureBox1.Image = null;
            pictureBox1.Visible = false;
        }

        //START-MOD FONG
        private void LoadDevices()
        {
            comboHeadphones.Items.Clear();
            comboSpeakers.Items.Clear();
            comboMicrophones.Items.Clear();

            // OUTPUTS
            for (int i = 0; i < WaveOut.DeviceCount; i++)
            {
                var info = WaveOut.GetCapabilities(i);

                comboHeadphones.Items.Add(info.ProductName);
                comboSpeakers.Items.Add(info.ProductName);
            }

            // INPUTS
            for (int i = 0; i < WaveIn.DeviceCount; i++)
            {
                var info = WaveIn.GetCapabilities(i);

                comboMicrophones.Items.Add(info.ProductName);
            }

            if (comboHeadphones.Items.Count > 0)
                comboHeadphones.SelectedIndex = 0;

            if (comboSpeakers.Items.Count > 0)
                comboSpeakers.SelectedIndex = 0;

            if (comboMicrophones.Items.Count > 0)
                comboMicrophones.SelectedIndex = 0;
        }
        //END-MOD FONG

        private void StopAudio()
        {
            if (output != null)
            {
                output.Stop();
                output.Dispose();
                output = null;
            }
            if (loopStream != null)
            {
                loopStream.Dispose();
                loopStream = null;
            }
            if (reader != null)
            {
                reader.Dispose();
                reader = null;
            }
        }

        private void PlayAudio(
            string path,
            int outputDeviceIndex,
            bool loop = false,
            TimeSpan? startOffset = null
        )
        {
            StopAudio();

            string fullPath = path;

            if (!File.Exists(fullPath))
            {
                fullPath = Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory,
                    path
                );
            }

            if (!File.Exists(fullPath))
            {
                throw new FileNotFoundException(
                    $"Audio file not found: {path}"
                );
            }

            reader = new AudioFileReader(fullPath);
            if (startOffset.HasValue)
            {
                // ponytail: clamp offset inside file duration (e.g. short test file)
                var dur = reader.TotalTime;
                var off = startOffset.Value;
                if (off < TimeSpan.Zero) off = TimeSpan.Zero;
                if (off >= dur) off = TimeSpan.Zero; // fallback to start if beyond
                else if (dur - off < TimeSpan.FromSeconds(2)) off = dur - TimeSpan.FromSeconds(2);
                if (off < TimeSpan.Zero) off = TimeSpan.Zero;
                reader.CurrentTime = off;
            }

            output = new WaveOutEvent();
            output.DeviceNumber = outputDeviceIndex;
            output.Volume = 1.0f;

            if (loop)
            {
                loopStream = new LoopStream(reader);
                output.Init(loopStream);
            }
            else
            {
                output.Init(reader);
            }

            output.Play();
        }

        private void StartRecording()
        {
            string audioPath = RecordedAudioPath();
            if (File.Exists(audioPath))
            {
                File.Delete(audioPath);
            }

            waveIn = new WaveInEvent();
            waveIn.DeviceNumber = microphoneInputIndex;

            waveIn.WaveFormat = new WaveFormat(44100, 1);

            writer = new WaveFileWriter(
                audioPath,
                waveIn.WaveFormat
            );

            waveIn.DataAvailable += (s, a) =>
            {
                writer.Write(a.Buffer, 0, a.BytesRecorded);
                writer.Flush();
            };

            waveIn.StartRecording();
        }

        private void StopRecording()
        {
            if (waveIn != null)
            {
                waveIn.StopRecording();
                waveIn.Dispose();
                waveIn = null;
            }

            if (writer != null)
            {
                writer.Dispose();
                writer = null;
            }
        }

        private void btnFail_Click(object sender, EventArgs e)
        {
            passed = false;
            label4.Text = "FAIL";
            label4.ForeColor = Danger;
            btnCancel.Enabled = true;
            btnNext.Enabled = true;
        }

        private void btnPass_Click(object sender, EventArgs e)
        {
            passed = true;
            label4.Text = "PASS";
            label4.ForeColor = Success;
            btnCancel.Enabled = true;
            btnNext.Enabled = true;
        }

        private void ApplyCohesiveTheme()
        {
            BackColor = BgApp;
            MinimumSize = new Size(1080, 700);
            Font = new Font("Segoe UI", 10F, FontStyle.Regular);
            tableLayoutPanel1.BackColor = BgApp;
            tableLayoutPanel1.Padding = new Padding(24, 18, 24, 18);
            tableLayoutPanel1.RowStyles[0] = new RowStyle(SizeType.Absolute, 36F);
            tableLayoutPanel1.RowStyles[1] = new RowStyle(SizeType.Percent, 100F);
            tableLayoutPanel1.RowStyles[2] = new RowStyle(SizeType.Absolute, 96F);

            panelContainer.BackColor = BgApp;
            tableLayoutPanel2.BackColor = BgApp;
            tableLayoutPanel2.Margin = new Padding(0);
            tableLayoutPanel2.Padding = new Padding(0);

            ApplyThemeToControlTree(this);
            StylePrimaryButton(btnNext, "Siguiente", Accent, Color.White);
            StyleSecondaryButton(btnCancel, "Cancelar");
            StylePrimaryButton(btnPass, "Si", Success, Color.White);
            StylePrimaryButton(btnFail, "No", Danger, Color.White);
            StyleHeadline(label1);
            StyleHeadline(label2);
            StyleHeadline(label3);
            label4.Font = new Font("Segoe UI", 22F, FontStyle.Bold);

            foreach (var combo in new[]
            {
                comboHeadphones,
                comboSpeakers,
                comboMicrophones
            })
            {
                combo.BackColor = Color.White;
                combo.ForeColor = TextPrimary;
                combo.Font = new Font("Segoe UI", 13F);
                combo.FlatStyle = FlatStyle.Flat;
            }

            ApplyProfessionalLayout();
        }

        private void ApplyThemeToControlTree(Control root)
        {
            foreach (Control child in root.Controls)
            {
                switch (child)
                {
                    case Panel panel:
                        if (panel == panel2 || panel == panel3)
                        {
                            panel.BackColor = BgApp;
                        }
                        else if (panel == panelContainer)
                        {
                            panel.BackColor = BgApp;
                        }
                        else
                        {
                            panel.BackColor = BgCard;
                        }
                        break;
                    case Label label:
                        label.ForeColor = TextPrimary;
                        if (label == label4)
                        {
                            label.ForeColor = TextMuted;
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
            int pad = 40;
            int maxW = Math.Min(960, panelContainer.Width - (pad * 2));

            foreach (var panel in new[] { content1, content2, content3 })
            {
                panel.Padding = new Padding(pad, 28, pad, 24);
            }

            label1.Height = 66;
            label2.Height = 66;
            label3.Height = 66;
            label1.TextAlign = ContentAlignment.MiddleCenter;
            label2.TextAlign = ContentAlignment.MiddleCenter;
            label3.TextAlign = ContentAlignment.MiddleCenter;

            //START-MOD FONG
            int startX = (content1.Width - maxW) / 2;

            labelHeadphones.Location = new Point(startX, 100);
            comboHeadphones.Location = new Point(startX, 145);
            comboHeadphones.Width = maxW;

            labelSpeakers.Location = new Point(startX, 225);
            comboSpeakers.Location = new Point(startX, 270);
            comboSpeakers.Width = maxW;

            labelMicrophones.Location = new Point(startX, 350);
            comboMicrophones.Location = new Point(startX, 395);
            comboMicrophones.Width = maxW;
            //END-MOD FONG

            tableLayoutPanel3.Height = 130;
            btnFail.Dock = DockStyle.Fill;
            btnPass.Dock = DockStyle.Fill;
            panel1.Padding = new Padding(24, 10, 24, 10);
            panel4.Padding = new Padding(24, 10, 24, 10);
        }

        // VolumeHelper ajusta el volumen del dispositivo por nombre; false si no pudo.
        private static bool SetPlaybackVolume(int percent, string deviceName)
        {
            string helperPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "VolumeHelper.exe");
            if (!File.Exists(helperPath) || string.IsNullOrWhiteSpace(deviceName))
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
    }

    public class LoopStream : WaveStream
    {
        private readonly WaveStream sourceStream;

        public LoopStream(WaveStream sourceStream)
        {
            this.sourceStream = sourceStream;
        }

        public override WaveFormat WaveFormat => sourceStream.WaveFormat;

        public override long Length => sourceStream.Length;

        public override long Position
        {
            get => sourceStream.Position;
            set => sourceStream.Position = value;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int totalBytesRead = 0;

            while (totalBytesRead < count)
            {
                int bytesRead = sourceStream.Read(
                    buffer,
                    offset + totalBytesRead,
                    count - totalBytesRead
                );

                if (bytesRead == 0)
                {
                    sourceStream.Position = 0;
                }
                else
                {
                    totalBytesRead += bytesRead;
                }
            }

            return totalBytesRead;
        }
    }

    public class HearingRunSummary
    {
        public string connection { get; set; }
        public bool passed { get; set; }
    }
}
