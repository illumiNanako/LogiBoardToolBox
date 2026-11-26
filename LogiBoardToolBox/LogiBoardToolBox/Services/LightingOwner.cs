using System.Diagnostics;
using Windows.Devices.Enumeration;
using Windows.Devices.Lights;

namespace LogiBoardToolBox.Services;

/// <summary>Finds another lighting controller that should keep the mouse LEDs instead of this app.</summary>
public static class LightingOwner
{
    private static readonly (string Process, string Name)[] Apps =
        [("lghub", "G HUB"), ("lghub_agent", "G HUB"), ("lghub_system_tray", "G HUB"), ("OpenRGB", "OpenRGB"), ("SignalRgb", "SignalRGB")];

    /// <summary>"Windows" when Dynamic Lighting has a Logitech lamp array, the app name when one is running, otherwise null.</summary>
    public static async Task<string?> FindAsync()
    {
        try
        {
            var lamps = await DeviceInformation.FindAllAsync(LampArray.GetDeviceSelector());
            if (lamps.Any(d => d.Id.Contains("VID_046D", StringComparison.OrdinalIgnoreCase) || d.Name.Contains("Logitech", StringComparison.OrdinalIgnoreCase)
                || d.Name.Contains("G502", StringComparison.OrdinalIgnoreCase))) return "Windows";
        }
        catch (Exception) { }
        foreach (var (process, name) in Apps)
        {
            var running = Process.GetProcessesByName(process);
            var found = running.Length > 0;
            foreach (var p in running) p.Dispose();
            if (found) return name;
        }
        return null;
    }
}
