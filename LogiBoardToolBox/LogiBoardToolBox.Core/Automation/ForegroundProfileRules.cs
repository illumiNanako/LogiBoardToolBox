namespace LogiBoardToolBox.Core.Automation;

/// <summary>One "foreground app → onboard slot" rule.</summary>
/// <remarks>
/// <see cref="Match"/> is either a process name (<c>photoshop</c> / <c>Photoshop.exe</c>) or an exe path.
/// A path ending in a directory separator matches every exe below that folder.
/// </remarks>
public sealed class ForegroundRule
{
    public string Match { get; set; } = "";
    public ushort Sector { get; set; } = 1;
    public bool Enabled { get; set; } = true;
}

public sealed class AutoSwitchSettings
{
    public bool Enabled { get; set; }
    /// <summary>Slot used when no rule matches. 0 = software (host) mode, i.e. the app's "桌面: 默认" configuration.</summary>
    public ushort DefaultSector { get; set; }
    public bool CloseToTray { get; set; }
    public int DebounceMilliseconds { get; set; } = 400;
    public List<ForegroundRule> Rules { get; set; } = [];
}

public static class ForegroundRuleMatcher
{
    public static bool IsPathPattern(string match) => match.Contains('\\') || match.Contains('/');

    /// <summary>Lower-case file name without directory, quotes or ".exe".</summary>
    public static string NormalizeName(string? value)
    {
        var text = (value ?? "").Trim().Trim('"');
        var slash = text.LastIndexOfAny(['\\', '/']);
        if (slash >= 0) text = text[(slash + 1)..];
        if (text.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) text = text[..^4];
        return text.ToLowerInvariant();
    }

    private static string NormalizePath(string value) => value.Trim().Trim('"').Replace('/', '\\');

    public static bool Matches(ForegroundRule rule, string? processName, string? exePath)
    {
        if (!rule.Enabled || string.IsNullOrWhiteSpace(rule.Match)) return false;
        if (IsPathPattern(rule.Match))
        {
            if (string.IsNullOrEmpty(exePath)) return false;
            var pattern = NormalizePath(rule.Match); var path = NormalizePath(exePath);
            return pattern.EndsWith('\\')
                ? path.StartsWith(pattern, StringComparison.OrdinalIgnoreCase)
                : string.Equals(pattern, path, StringComparison.OrdinalIgnoreCase);
        }
        var name = NormalizeName(processName);
        if (name.Length == 0) name = NormalizeName(exePath);
        return name.Length > 0 && name == NormalizeName(rule.Match);
    }

    public const ushort SoftwareMode = 0;
    /// <summary>Targets above this are extra software presets: 256 + preset id (preset 1 is <see cref="SoftwareMode"/>).</summary>
    public const ushort SoftwarePresetBase = 256;
    public const ushort MaxTarget = 1023;
    public static bool IsSoftwareTarget(ushort target) => target == SoftwareMode || target > SoftwarePresetBase;
    public static int SoftwarePreset(ushort target) => target == SoftwareMode ? 1 : target - SoftwarePresetBase;
    public static ushort SoftwareTarget(int preset) => preset <= 1 ? SoftwareMode : (ushort)Math.Min(MaxTarget, SoftwarePresetBase + preset);

    /// <summary>
    /// Returns the onboard slot for the foreground app, or <see cref="SoftwareMode"/> (0) for host/software mode.
    /// Path rules beat name rules; within each kind the first rule in list order wins.
    /// </summary>
    public static ushort Resolve(IEnumerable<ForegroundRule> rules, string? processName, string? exePath, ushort defaultSector)
    {
        var list = rules as IReadOnlyList<ForegroundRule> ?? rules.ToList();
        var hit = list.FirstOrDefault(r => IsPathPattern(r.Match) && Matches(r, processName, exePath))
               ?? list.FirstOrDefault(r => !IsPathPattern(r.Match) && Matches(r, processName, exePath));
        return hit?.Sector ?? defaultSector;
    }

    /// <summary>Skip the device call when the mouse is already in the target state.</summary>
    public static bool NeedsSwitch(ushort target, bool onboardMode, ushort activeSector) =>
        target == SoftwareMode ? onboardMode : !onboardMode || activeSector != target;
}
