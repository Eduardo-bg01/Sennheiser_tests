using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;

namespace BluetoothHeadphoneTest
{
    public static class DeviceAssets
    {
        public static string DeviceName { get; set; } = string.Empty;

        public static Image LoadDeviceImage()
        {
            if (string.IsNullOrWhiteSpace(DeviceName))
                return FindResource(null, new[] { "miniDSP-headphones.jpg" });

            var image = FindResource(DeviceName, new[] { "device.jpg", "device.png", "device.jpeg" });
            if (image != null)
                return image;

            return FindResource(null, new[] { "miniDSP-headphones.jpg" });
        }

        public static Image LoadGif(string gifName)
        {
            if (!string.IsNullOrWhiteSpace(DeviceName))
            {
                var img = FindResource(DeviceName, new[] { gifName });
                if (img != null) return img;
            }

            var genericImg = FindResource(null, new[] { gifName });
            if (genericImg != null) return genericImg;

            if (DeviceName != "Momentum 4")
            {
                var defaultImg = FindResource("Momentum 4", new[] { gifName });
                if (defaultImg != null) return defaultImg;
            }

            return null;
        }

        // Recurso embebido: BluetoothHeadphoneTest.assets.<Carpeta>.<archivo>
        private static Image FindResource(string subfolder, string[] fileNames)
        {
            var assembly = Assembly.GetExecutingAssembly();
            var allResources = assembly.GetManifestResourceNames();

            string folderKey = subfolder != null
                ? Normalize(subfolder)
                : null;

            foreach (string fileName in fileNames)
            {
                foreach (string res in allResources)
                {
                    if (!res.Contains(".assets.")) continue;

                    int assetsIdx = res.IndexOf(".assets.") + ".assets.".Length;
                    string afterAssets = res.Substring(assetsIdx);

                    if (folderKey != null)
                    {
                        string expected = $"{folderKey}.{fileName}";
                        if (string.Equals(afterAssets, expected, StringComparison.OrdinalIgnoreCase))
                            return LoadStream(assembly, res);
                    }
                    else
                    {
                        if (string.Equals(afterAssets, fileName, StringComparison.OrdinalIgnoreCase))
                            return LoadStream(assembly, res);
                    }
                }
            }

            return null;
        }

        // El SDK convierte espacios y guiones de carpetas a '_' al embeber.
        private static string Normalize(string name)
            => name.Replace(' ', '_').Replace('-', '_');

        private static Image LoadStream(Assembly assembly, string resName)
        {
            try
            {
                using var stream = assembly.GetManifestResourceStream(resName);
                if (stream == null) return null;
                var ms = new MemoryStream();
                stream.CopyTo(ms);
                ms.Position = 0;
                return Image.FromStream(ms);
            }
            catch { return null; }
        }
    }
}