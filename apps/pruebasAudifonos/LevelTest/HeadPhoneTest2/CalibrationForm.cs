using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HeadPhoneTest2
{
    // Liberacion de la estacion al inicio del turno (CALIBRATION=1).
    // Este formulario solo graba; scripts/calibracion_turno.py aplica los limites,
    // escribe registro_calibracion.csv y, si pasa, calibracion.txt.
    public class CalibrationForm : Form
    {
        internal const int SampleRate = 48000;
        private const int NoiseSeconds = 10;
        private const int ToneSeconds = 6;
        private const string DevicesFile = "calibracion_dispositivos.txt";
        private const string Script = "calibracion_turno.py";

        private static readonly Color Accent = ColorTranslator.FromHtml("#0099BB");
        private static readonly Color Success = ColorTranslator.FromHtml("#00A85A");
        private static readonly Color Danger = ColorTranslator.FromHtml("#CC2222");
        private static readonly Color TextPrimary = ColorTranslator.FromHtml("#1A2640");

        private readonly Label lblInfo = new() { AutoSize = true, Font = new Font("Segoe UI", 11F) };
        private readonly ComboBox comboIn = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420 };
        private readonly ComboBox comboOut = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420 };
        private readonly TextBox txtEmployee = new() { Width = 200 };
        private readonly TextBox txtComments = new() { Width = 420 };
        private readonly Label lblStatus = new() { AutoSize = true, Font = new Font("Segoe UI", 14F, FontStyle.Bold), ForeColor = TextPrimary };
        private readonly TextBox txtResult = new() { Multiline = true, ReadOnly = true, Height = 150, Width = 620, Font = new Font("Consolas", 10F), ScrollBars = ScrollBars.Vertical };
        private readonly Button btnStart = new() { Text = "Iniciar calibración", AutoSize = true, BackColor = Accent, ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
        private readonly Button btnClose = new() { Text = "Cerrar", AutoSize = true, FlatStyle = FlatStyle.Flat };

        private int goldenVolume;      // golden_volume_pct de config.json
        private float toneGain;        // golden_tono_dbfs de config.json, como amplitud pico
        private int attempt;
        private int failures;
        private bool busy;

        public CalibrationForm()
        {
            Text = "Calibración de turno";
            Font = new Font("Segoe UI", 10F);
            BackColor = ColorTranslator.FromHtml("#F4F7FC");
            StartPosition = FormStartPosition.CenterScreen;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Padding = new Padding(20), WrapContents = false };
            layout.Controls.Add(new Label { Text = "CALIBRACIÓN DE TURNO", AutoSize = true, Font = new Font("Segoe UI", 16F, FontStyle.Bold), ForeColor = Accent });
            layout.Controls.Add(lblInfo);
            layout.Controls.Add(new Label { Text = "Entrada (E.A.R.S.):", AutoSize = true, Margin = new Padding(0, 12, 0, 0) });
            layout.Controls.Add(comboIn);
            layout.Controls.Add(new Label { Text = "Salida (Golden Unit: HDB 630 por Bluetooth o HD 660S2 por cable):", AutoSize = true });
            layout.Controls.Add(comboOut);
            layout.Controls.Add(new Label { Text = "Número de empleado:", AutoSize = true });
            layout.Controls.Add(txtEmployee);
            layout.Controls.Add(new Label { Text = "Comentarios (opcional):", AutoSize = true });
            layout.Controls.Add(txtComments);
            layout.Controls.Add(lblStatus);
            layout.Controls.Add(txtResult);
            var buttons = new FlowLayoutPanel { AutoSize = true };
            buttons.Controls.Add(btnStart);
            buttons.Controls.Add(btnClose);
            layout.Controls.Add(buttons);
            Controls.Add(layout);

            btnStart.Click += async (_, _) => await RunAttempt();
            btnClose.Click += (_, _) => Close();
            FormClosing += (_, e) => e.Cancel = busy;
            Load += async (_, _) => await LoadStation();
        }

        private async Task LoadStation()
        {
            string[] remembered;
            try { remembered = File.ReadAllLines(DevicesFile); } catch { remembered = Array.Empty<string>(); }

            // Solo el E.A.R.S.: los archivos de calibracion no valen para otro microfono, y abrir
            // el microfono de unos audifonos Bluetooth los pasa a manos libres (mono, 16 kHz).
            // Solo en estereo: Windows tambien lo ofrece en mono, y entonces L y R son la misma senal.
            int monoEars = 0;
            for (int i = 0; i < WaveIn.DeviceCount; i++)
            {
                string name = WaveIn.GetCapabilities(i).ProductName;
                if (!IsEars(name))
                    continue;
                if (CaptureFormat(name)?.Channels < 2)
                    monoEars++;
                else
                    comboIn.Items.Add(new InputDevice(i, name));
            }
            for (int i = 0; i < WaveOut.DeviceCount; i++)
                comboOut.Items.Add(WaveOut.GetCapabilities(i).ProductName);
            comboIn.SelectedIndex = comboIn.Items.Count > 0 ? 0 : -1;
            comboOut.SelectedIndex = Pick(comboOut, remembered.ElementAtOrDefault(1), "HDB 630");

            btnStart.Enabled = false;
            if (comboIn.Items.Count == 0)
            {
                ShowState(monoEars > 0
                    ? "El E.A.R.S. está en mono en Windows. Sonido > Grabación > E.A.R.S. > Propiedades > " +
                      "Opciones avanzadas: elija 2 canales, 48000 Hz, y vuelva a abrir."
                    : "No se encontró el E.A.R.S. Conéctelo por USB y vuelva a abrir.", Danger);
                return;
            }
            var (code, output) = await RunScript("--info");
            if (code != 0)
            {
                ShowState("Calibración no configurada. Avise al responsable técnico.", Danger);
                txtResult.Text = output;
                return;
            }
            using var info = JsonDocument.Parse(output);
            var root = info.RootElement;
            goldenVolume = root.GetProperty("golden_volume_pct").GetInt32();
            toneGain = (float)Math.Pow(10, root.GetProperty("golden_tono_dbfs").GetDouble() / 20);
            string ears = root.GetProperty("ears_serial").GetString() ?? "";
            string golden = root.GetProperty("golden_unit_id").GetString() ?? "";
            string earsText = ears == "promedio" ? "no identificado (calibración común)"
                            : root.GetProperty("ears_detected").GetBoolean() ? $"serie {ears} (detectado)"
                            : $"serie {ears}";
            lblInfo.Text = $"Estación: {root.GetProperty("estacion").GetString()}    Turno: {root.GetProperty("turno").GetString()}\r\n" +
                           $"E.A.R.S.: {earsText}    Golden Unit: {golden}";
            ShowState("Complete los datos y presione Iniciar calibración.", TextPrimary);
            btnStart.Enabled = true;
        }

        private static int Pick(ComboBox combo, string? remembered, string hint)
        {
            int i = combo.Items.IndexOf(remembered ?? "");
            if (i >= 0) return i;
            for (int j = 0; j < combo.Items.Count; j++)
                if (((string)combo.Items[j]!).Contains(hint, StringComparison.OrdinalIgnoreCase))
                    return j;
            return -1;
        }

        private async Task RunAttempt()
        {
            if (comboIn.SelectedIndex < 0 || comboOut.SelectedIndex < 0)
            {
                Warn("Seleccione la entrada (E.A.R.S.) y la salida (Golden Unit).");
                return;
            }
            if (string.IsNullOrWhiteSpace(txtEmployee.Text))
            {
                Warn("Escriba su número de empleado.");
                return;
            }

            string input = comboIn.SelectedItem!.ToString()!;
            string output = (string)comboOut.SelectedItem!;
            if (RenderDevice(output) is { } dev)
            {
                using (dev)
                {
                    if (dev.AudioClient.MixFormat.Channels < 2)
                    {
                        Warn($"\"{output}\" está en modo manos libres (mono): así no se puede medir izquierdo y derecho.\r\n\r\n" +
                             "Elija la salida \"Headphones\"/\"Auriculares\" de la Golden Unit, no \"Headset\"/\"Manos libres\", " +
                             "y cierre Teams, Zoom o cualquier programa que use su micrófono.");
                        return;
                    }
                }
            }
            try { File.WriteAllLines(DevicesFile, new[] { input, output }); } catch { }

            busy = true;
            btnStart.Enabled = btnClose.Enabled = false;
            txtResult.Text = "";
            attempt++;
            try
            {
                int? inputLevel = SetCaptureFull(input);
                Info("CHECK 1 - Ruido de fondo\r\n\r\nRetire todo lo que esté sobre el E.A.R.S. y mantenga silencio en la estación.\r\nPresione Aceptar para medir " + NoiseSeconds + " s.");
                await Record("calib_ruido.wav", NoiseSeconds, null, "CHECK 1: midiendo ruido, no toque la estación");

                Info($"CHECK 2 y 3 - Golden Unit\r\n\r\nColoque la Golden Unit sobre el E.A.R.S. (copa izquierda en el lado izquierdo), " +
                     $"encendida y conectada a \"{output}\" (Bluetooth o cable).\r\n" +
                     "Debe escuchar un tono de 1 kHz primero en el lado izquierdo y luego en el derecho.\r\nPresione Aceptar para empezar.");
                if (!SetVolumeBalanced(goldenVolume, output) && !Form1.SetDeviceVolume(goldenVolume, output))
                    Info($"No se pudo ajustar el volumen de \"{output}\".\r\n\r\nPóngalo manualmente en {goldenVolume}% (sin silencio, balance al centro) y presione Aceptar.");
                await Record("calib_golden_l.wav", ToneSeconds, true, "CHECK 2: tono 1 kHz por el lado IZQUIERDO");
                await Record("calib_golden_r.wav", ToneSeconds, false, "CHECK 3: tono 1 kHz por el lado DERECHO");

                ShowState("Analizando...", TextPrimary);
                var args = new List<string>
                {
                    "--ruido", "calib_ruido.wav", "--golden-l", "calib_golden_l.wav", "--golden-r", "calib_golden_r.wav",
                    "--empleado", txtEmployee.Text.Trim(), "--comentarios", txtComments.Text.Trim(),
                    "--intento", attempt.ToString(), "--entrada", input,
                };
                if (inputLevel is int level)
                {
                    args.Add("--nivel-entrada");
                    args.Add(level.ToString());
                }
                if (CaptureFormat(input)?.SampleRate is int hz)
                {
                    args.Add("--frecuencia-os");
                    args.Add(hz.ToString());
                }
                var (code, result) = await RunScript(args.ToArray());
                txtResult.Text = result;
                if (code == 0)
                {
                    ShowState("PASS - ESTACIÓN LIBERADA para este turno.", Success);
                    btnStart.Visible = false;
                }
                else if (code == 1)
                {
                    failures++;
                    ShowState(failures >= 2
                        ? "FAIL - Estación NO liberada. Notifique al responsable técnico.\r\nNo cambie límites ni volumen para forzar el PASS."
                        : "FAIL - Estación NO liberada. Revise la colocación y repita desde CHECK 1.", Danger);
                    btnStart.Text = "Repetir desde CHECK 1";
                }
                else
                {
                    ShowState("No se pudo registrar la calibración. Estación NO liberada.", Danger);
                    btnStart.Text = "Repetir desde CHECK 1";
                }
            }
            catch (Exception ex)
            {
                ShowState("Error de medición. Estación NO liberada.", Danger);
                txtResult.Text = ex.Message;
                btnStart.Text = "Repetir desde CHECK 1";
            }
            finally
            {
                busy = false;
                btnStart.Enabled = btnClose.Enabled = true;
            }
        }

        // Graba L y R del E.A.R.S.; con toneLeft reproduce 1 kHz solo por ese lado al mismo tiempo.
        private async Task Record(string file, int seconds, bool? toneLeft, string what)
        {
            var format = new WaveFormat(SampleRate, 16, 2);
            using var waveIn = new WaveInEvent { DeviceNumber = ((InputDevice)comboIn.SelectedItem!).Number, WaveFormat = format };
            using var writer = new WaveFileWriter(file, format);
            using var player = new WaveOutEvent { DeviceNumber = comboOut.SelectedIndex };
            var stopped = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
            waveIn.DataAvailable += (_, a) => writer.Write(a.Buffer, 0, a.BytesRecorded);
            waveIn.RecordingStopped += (_, a) => stopped.TrySetResult(a.Exception);

            waveIn.StartRecording();
            if (toneLeft is bool left)
            {
                var tone = new SignalGenerator(SampleRate, 1) { Frequency = 1000, Gain = toneGain, Type = SignalGeneratorType.Sin }
                    .Take(TimeSpan.FromSeconds(seconds));
                // 16 bits como AudioTest, que ya reproduce bien por Bluetooth.
                player.Init(new MonoToStereoSampleProvider(tone) { LeftVolume = left ? 1 : 0, RightVolume = left ? 0 : 1 }, convertTo16Bit: true);
                player.Play();
            }
            for (int s = seconds; s > 0; s--)
            {
                ShowState($"{what} ({s})", TextPrimary);
                await Task.Delay(1000);
            }
            waveIn.StopRecording();
            Exception? error = await stopped.Task;
            player.Stop();
            if (error != null)
                throw new InvalidOperationException("La grabación se interrumpió: " + error.Message);
        }

        private sealed record InputDevice(int Number, string Name)
        {
            public override string ToString() => Name;
        }

        // Salida de Windows con ese nombre de WinMM (cortado a 31 caracteres); null si no se encuentra.
        private static MMDevice? RenderDevice(string winMmName)
        {
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                {
                    if (device.FriendlyName.StartsWith(winMmName, StringComparison.OrdinalIgnoreCase))
                        return device;
                    device.Dispose();
                }
            }
            catch { }
            return null;
        }

        // Volumen, sin silencio, y el mismo nivel en cada canal: un balance L/R olvidado en
        // Windows sale como diferencia L-R en CHECK 4. VolumeHelper solo fija el volumen general.
        private static bool SetVolumeBalanced(int percent, string winMmName)
        {
            using var device = RenderDevice(winMmName);
            if (device == null) return false;
            try
            {
                var volume = device.AudioEndpointVolume;
                volume.Mute = false;
                float scalar = percent / 100f;
                for (int i = 0; i < volume.Channels.Count; i++)
                    volume.Channels[i].VolumeLevelScalar = scalar;
                return true;
            }
            catch
            {
                return false;
            }
        }

        // Nivel de grabacion de Windows al 100% y sin silencio. Un E.A.R.S. recien conectado
        // recibe el nivel que Windows elija, y uno bajo hace que todo se lea decenas de dB abajo.
        // Devuelve el nivel que quedo (porcentaje, -1 si sigue silenciado) o null si no se encontro.
        internal static int? SetCaptureFull(string winMmName)
        {
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
                {
                    using (device)
                    {
                        if (!device.FriendlyName.StartsWith(winMmName, StringComparison.OrdinalIgnoreCase))
                            continue;
                        var volume = device.AudioEndpointVolume;
                        try
                        {
                            volume.Mute = false;
                            volume.MasterVolumeLevelScalar = 1f;
                            for (int i = 0; i < volume.Channels.Count; i++)
                                volume.Channels[i].VolumeLevelScalar = 1f;
                        }
                        catch { }   // se reporta abajo con el nivel que haya quedado
                        return volume.Mute ? -1 : (int)Math.Round(volume.MasterVolumeLevelScalar * 100);
                    }
                }
            }
            catch { }
            return null;
        }

        // Frecuencia que Windows tiene configurada para el E.A.R.S.; null si no se puede leer.
        internal static WaveFormat? CaptureFormat(string winMmName)
        {
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
                    using (device)
                        if (device.FriendlyName.StartsWith(winMmName, StringComparison.OrdinalIgnoreCase))
                            return device.AudioClient.MixFormat;
            }
            catch { }
            return null;
        }

        // "E.A.R.S Gain: 18dB" o solo "EARS", segun la version de Windows y del firmware.
        internal static bool IsEars(string name) =>
            Regex.IsMatch(name, @"\bE\.?A\.?R\.?S\b", RegexOptions.IgnoreCase);

        private static async Task<(int code, string output)> RunScript(params string[] args)
        {
            var psi = new ProcessStartInfo("python")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            psi.Environment["PYTHONIOENCODING"] = "utf-8";
            psi.ArgumentList.Add(Form1.ResolvePythonScriptPath(Script));
            foreach (string a in args)
                psi.ArgumentList.Add(a);
            try
            {
                using var process = Process.Start(psi)!;
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                await process.WaitForExitAsync();
                return (process.ExitCode, ((await stdout) + (await stderr)).Trim());
            }
            catch (Exception ex)
            {
                return (2, "No se pudo ejecutar Python: " + ex.Message);
            }
        }

        private void ShowState(string text, Color color)
        {
            lblStatus.Text = text;
            lblStatus.ForeColor = color;
        }

        private void Info(string text) =>
            MessageBox.Show(this, text, "Calibración de turno", MessageBoxButtons.OK, MessageBoxIcon.Information);

        private void Warn(string text) =>
            MessageBox.Show(this, text, "Calibración de turno", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}
