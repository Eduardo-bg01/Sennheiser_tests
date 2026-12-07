using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace BluetoothHeadphoneTest
{
    public enum TestResult { Pending, Pass, Fail, NotApplicable }

    public class TestRecord
    {
        public string Name { get; set; } = string.Empty;
        public TestResult Result { get; set; } = TestResult.Pending;
        public DateTime? Timestamp { get; set; }

        public bool IsApplicable => Result != TestResult.NotApplicable;
    }

    public class TestSession
    {
        public int CurrentTestIndex { get; set; } = 0;

        // Siempre 6 records en orden fijo; los que no aplican quedan NotApplicable.
        public List<TestRecord> Records { get; private set; }

        public DateTime StartTime { get; private set; }

        public DeviceProfile Profile { get; private set; }

        public TestSession()
        {
            Profile = new DeviceProfile("(pendiente)");
            StartTime = DateTime.Now;
            Records = BuildRecords(Profile);
        }

        public void ApplyProfile(DeviceProfile profile)
        {
            Profile = profile ?? new DeviceProfile("(genérico)");
            Records = BuildRecords(Profile);
        }

        internal static List<TestRecord> BuildRecords(DeviceProfile p)
        {
            return new List<TestRecord>
            {
                new TestRecord
                {
                    Name   = "Conexión Bluetooth",
                    Result = p.HasBluetooth ? TestResult.Pending : TestResult.NotApplicable
                },
                new TestRecord
                {
                    Name   = "Play / Pausa",
                    Result = p.HasPlayPause ? TestResult.Pending : TestResult.NotApplicable
                },
                new TestRecord
                {
                    Name   = "Anterior",
                    Result = p.HasPreviousTrack ? TestResult.Pending : TestResult.NotApplicable
                },
                new TestRecord
                {
                    Name   = "Siguiente",
                    Result = p.HasNextTrack ? TestResult.Pending : TestResult.NotApplicable
                },
                new TestRecord
                {
                    Name   = "Subir Volumen",
                    Result = p.HasVolumeUp ? TestResult.Pending : TestResult.NotApplicable
                },
                new TestRecord
                {
                    Name   = "Bajar Volumen",
                    Result = p.HasVolumeDown ? TestResult.Pending : TestResult.NotApplicable
                },
            };
        }

        public void Reset()
        {
            StartTime = DateTime.Now;
            CurrentTestIndex = 0;
            Records = BuildRecords(Profile);
        }

        public BluetoothDeviceInfo SelectedDevice { get; set; }

        // Paso N (N >= 1) corresponde al N-ésimo Record aplicable; el paso 0 es preparación.
        public TestRecord RecordForStep(int step)
        {
            int found = 0;
            foreach (var r in Records)
                if (r.IsApplicable && ++found == step)
                    return r;
            throw new ArgumentOutOfRangeException(nameof(step), step, "No hay prueba aplicable para este paso.");
        }

        // Sin actividad no se escribe reporte al cerrar, para que run.bat reintente.
        public bool HasActivity =>
            CurrentTestIndex > 1 ||
            Records.Any(r => r.IsApplicable && (r.Result != TestResult.Pending || r.Timestamp.HasValue));

        public bool AllPassed
        {
            get
            {
                foreach (var r in Records)
                    if (r.IsApplicable && r.Result != TestResult.Pass)
                        return false;
                return true;
            }
        }

        public string GetDisplayName()
        {
            var selected = SelectedDevice;
            return selected != null && selected.IsWired && !string.IsNullOrWhiteSpace(selected.SelectedJackModel)
                ? selected.SelectedJackModel
                : selected?.Name ?? "—";
        }

        public string BuildReportText()
        {
            var sb = new StringBuilder();
            string sep = new string('─', 54);

            int passCount = 0;
            foreach (var r in Records) if (r.Result == TestResult.Pass) passCount++;

            sb.AppendLine($"Dispositivo : {GetDisplayName()}");
            sb.AppendLine($"MAC         : {SelectedDevice?.Address ?? "—"}");
            sb.AppendLine($"Fecha       : {StartTime:dd/MM/yyyy  HH:mm}");
            sb.AppendLine();
            sb.AppendLine(sep);
            sb.AppendLine($"  {"PRUEBA",-32} {"RESULTADO",-10} {"HORA"}");
            sb.AppendLine(sep);

            foreach (var rec in Records)
            {
                string res = rec.Result == TestResult.Pass ? "PASS" :
                             rec.Result == TestResult.Fail ? "FAIL" :
                             rec.Result == TestResult.NotApplicable ? "N/A" : "PEND";
                string time = rec.Result == TestResult.NotApplicable ? "—"
                    : (rec.Timestamp.HasValue
                        ? rec.Timestamp.Value.ToString("HH:mm:ss") : "--:--:--");
                sb.AppendLine($"  {rec.Name,-32} {res,-10} {time}");
            }

            sb.AppendLine(sep);
            int totalApplicable = 0, naCount = 0;
            foreach (var r in Records)
            {
                if (r.Result == TestResult.NotApplicable) naCount++;
                else totalApplicable++;
            }

            sb.AppendLine(sep);
            sb.AppendLine($"  Resultado final: {(AllPassed ? "APROBADO" : "FALLIDO")}  ({passCount}/{totalApplicable})  •  N/A: {naCount}");

            return sb.ToString();
        }

        // Nunca lanza: un fallo al guardar no debe frenar a run.bat.
        public void SaveReport()
        {
            try
            {
                string name = GetDisplayName();
                foreach (char c in Path.GetInvalidFileNameChars())
                    name = name.Replace(c, '_');

                string fileName = $"Prueba_{name}_{StartTime:yyyyMMdd_HHmm}.txt";
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string currentDir = Directory.GetCurrentDirectory();
                string basePath = Path.Combine(baseDir, fileName);

                // Un solo reporte por unidad: una nueva prueba reemplaza a la anterior.
                foreach (string dir in new[] { baseDir, currentDir })
                    foreach (string old in Directory.GetFiles(dir, "Prueba_*.txt"))
                        File.Delete(old);

                File.WriteAllText(basePath, BuildReportText(), Encoding.UTF8);

                if (!string.Equals(baseDir, currentDir, StringComparison.OrdinalIgnoreCase))
                    File.Copy(basePath, Path.Combine(currentDir, fileName), true);
            }
            catch { }
        }
    }
}