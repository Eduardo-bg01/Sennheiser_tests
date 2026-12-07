using AudioSwitcher.AudioApi;
using AudioSwitcher.AudioApi.CoreAudio;

// VolumeHelper <volumePercent> [deviceName]
// Without deviceName: the Windows default playback device.
// With deviceName: every active playback device whose name starts with it. The test
// apps pass the WaveOut name they play to; WinMM cuts those at 31 characters, hence
// the prefix match. Exit 1 when no device matched, so the caller can warn the operator.
if (args.Length == 0 || !double.TryParse(args[0], out double volumePercent))
{
    Console.Error.WriteLine("Usage: VolumeHelper <volumePercent> [deviceName]");
    return 2;
}

volumePercent = Math.Max(0, Math.Min(100, volumePercent));
string? deviceName = args.Length > 1 ? args[1].Trim() : null;

try
{
    var controller = new CoreAudioController();
    List<CoreAudioDevice> devices;

    if (string.IsNullOrEmpty(deviceName))
    {
        devices = controller.DefaultPlaybackDevice is { } d ? new() { d } : new();
    }
    else
    {
        devices = controller.GetPlaybackDevices(DeviceState.Active)
            .Where(d => (d.FullName ?? "").StartsWith(deviceName, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    if (devices.Count == 0)
    {
        Console.Error.WriteLine(string.IsNullOrEmpty(deviceName)
            ? "No default playback device found."
            : $"No active playback device named \"{deviceName}\".");
        return 1;
    }

    foreach (var device in devices)
    {
        device.Volume = volumePercent;
        device.Mute(false);
        Console.WriteLine($"Set \"{device.FullName}\" to {volumePercent}%.");
    }
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
