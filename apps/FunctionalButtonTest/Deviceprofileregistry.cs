using System.Collections.Generic;
using System.Linq;

namespace BluetoothHeadphoneTest
{
    public static class DeviceProfileRegistry
    {
        // BT / USB: el nombre debe coincidir con el que muestra Windows.
        private static readonly List<DeviceProfile> _btProfiles = new()
        {
            new DeviceProfile("Momentum 4")
            {
                HasBluetooth     = true,
                HasPlayPause     = true,
                HasPreviousTrack = true,
                HasNextTrack     = true,
                HasVolumeUp      = true,
                HasVolumeDown    = true,
            },

            new DeviceProfile("Momentum TW 4")
            {
                HasBluetooth     = true,
                HasPlayPause     = true,
                HasPreviousTrack = true,
                HasNextTrack     = true,
                HasVolumeUp      = true,
                HasVolumeDown    = true,
            },

            new DeviceProfile("Headphones (HD 400U)")
            {
                HasBluetooth     = false,
                HasPlayPause     = true,
                HasPreviousTrack = false,
                HasNextTrack     = false,
                HasVolumeUp      = false,
                HasVolumeDown    = false,
            },
             new DeviceProfile("ACCENTUM")
            {
                HasBluetooth     = true,
                HasPlayPause     = true,
                HasPreviousTrack = false,
                HasNextTrack     = false,
                HasVolumeUp      = true,
                HasVolumeDown    = true,
            },
             new DeviceProfile("ACCENTUM PLUS")
            {
                HasBluetooth     = true,
                HasPlayPause     = true,
                HasPreviousTrack = true,
                HasNextTrack     = true,
                HasVolumeUp      = true,
                HasVolumeDown    = true,
            },
              new DeviceProfile("HDB 630")
            {
                HasBluetooth     = true,
                HasPlayPause     = true,
                HasPreviousTrack = true,
                HasNextTrack     = true,
                HasVolumeUp      = true,
                HasVolumeDown    = true,
            },

                new DeviceProfile("HD 400U")
              {
                  HasBluetooth     = false,
                  HasPlayPause     = true,
                  HasPreviousTrack = false,
                  HasNextTrack     = false,
                  HasVolumeUp      = false,
                  HasVolumeDown    = false,
              },
        };

        // Jack: etiquetas que elige el operador. run.bat y AudioTest las leen
        // por prefijo (HD/IE/RS), así que renombrar una puede cambiar su flujo.
        private static readonly string[] JackModelNames = new[]
        {
            "HD 550 / 560S / 569 / 599 / 600 / 650 / 660S2",
            "HD 400U",
            "HDR 175",
            "RS 120-W",
            "RS 195",
            "RS 255 / RS 275",
            "IE 200 / 600 / 900",
        };

        // Único jack con botón en el cable; por eso va fuera del grupo HD.
        private static readonly HashSet<string> JackWithPlayPause =
            new() { "HD 400U" };

        private static readonly List<DeviceProfile> _jackProfiles =
            JackModelNames.Select(name => new DeviceProfile(name)
            {
                HasBluetooth     = false,
                HasPlayPause     = JackWithPlayPause.Contains(name),
                HasPreviousTrack = false,
                HasNextTrack     = false,
                HasVolumeUp      = false,
                HasVolumeDown    = false,
            }).ToList();

        private static readonly string[] GenericAudioNames = new[]
        {
            "Speakers/Headphones",
            "Speakers / Headphones",
            "Headphones",
        };

        public static DeviceProfile GetProfileIfRegistered(string modelName)
        {
            if (string.IsNullOrWhiteSpace(modelName)) return null;
            foreach (var p in _btProfiles)
                if (p.ModelName.Equals(modelName, System.StringComparison.OrdinalIgnoreCase))
                    return p;
            return null;
        }

        // Nombre exacto, o el modelo registrado más largo contenido en el nombre
        // (Windows permite renombrar el dispositivo). exact=false avisa que es una
        // suposición que el operador debe confirmar. null si nada coincide.
        public static DeviceProfile FindProfile(string modelName, out bool exact)
        {
            exact = false;
            if (string.IsNullOrWhiteSpace(modelName)) return null;

            var hit = GetProfileIfRegistered(modelName);
            if (hit != null)
            {
                exact = true;
                return hit;
            }

            // Gana la subcadena más larga: "ACCENTUM" y "ACCENTUM PLUS" tienen botones distintos.
            DeviceProfile best = null;
            foreach (var p in _btProfiles)
            {
                if (modelName.IndexOf(p.ModelName, System.StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                if (best == null || p.ModelName.Length > best.ModelName.Length)
                    best = p;
            }
            return best;
        }

        public static DeviceProfile GetProfile(string modelName)
        {
            // Desconocido: todas las pruebas habilitadas, para no saltarse ninguna.
            // DeviceSelectForm ya no deja iniciar un modelo desconocido.
            return FindProfile(modelName, out _)
                ?? new DeviceProfile(string.IsNullOrWhiteSpace(modelName) ? "(genérico)" : modelName);
        }

        public static DeviceProfile GetJackProfile(string jackModelName)
        {
            string name = string.IsNullOrWhiteSpace(jackModelName)
                ? "(jack genérico)"
                : jackModelName;

            foreach (var p in _jackProfiles)
                if (p.ModelName.Equals(name, System.StringComparison.OrdinalIgnoreCase))
                    return p;

            // Jack desconocido: sin pruebas de botones (no hereda los true por defecto).
            return new DeviceProfile(name)
            {
                HasBluetooth     = false,
                HasPlayPause     = false,
                HasPreviousTrack = false,
                HasNextTrack     = false,
                HasVolumeUp      = false,
                HasVolumeDown    = false,
            };
        }

        public static List<DeviceProfile> GetWiredProfiles() => _jackProfiles;

        public static bool IsGenericAudioName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            foreach (var g in GenericAudioNames)
                if (name.Equals(g, System.StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }
    }
}