using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using LogiBoardToolBox.Core.Automation;
using LogiBoardToolBox.Core.Diagnostics;
using Microsoft.UI.Dispatching;

namespace LogiBoardToolBox.Services;

public sealed partial class AutoSwitchRuleItem : ObservableObject
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DisplayName))] public partial string Match { get; set; } = "";
    public string DisplayName => ForegroundRuleMatcher.IsPathPattern(Match) && !Match.TrimEnd().EndsWith('\\')
        ? Path.GetFileNameWithoutExtension(Match.Trim().Trim('"')) : Match.Trim();
    [ObservableProperty] public partial double Sector { get; set; } = 1;
    [ObservableProperty] public partial bool Enabled { get; set; } = true;
    public ForegroundRule ToRule() => new() { Match = Match.Trim(), Sector = (ushort)Math.Clamp(double.IsNaN(Sector) ? 1 : Sector, 0, ForegroundRuleMatcher.MaxTarget), Enabled = Enabled };
}

/// <summary>
/// Watches the foreground window (SetWinEventHook, no polling) and switches the mouse's active onboard slot.
/// Switching uses HID++ 0x8100 setCurrentProfile, which only changes the active slot in RAM: nothing is
/// written to onboard flash, so focus changes cause no wear.
/// </summary>
public sealed partial class ForegroundProfileSwitcher : ObservableObject
{
    public static ForegroundProfileSwitcher Instance { get; } = new();

    private const uint EventSystemForeground = 3, WinEventOutOfContext = 0, WinEventSkipOwnProcess = 2;
    private readonly string path = Path.Combine(Core.Storage.RuntimeDataPaths.GetProductDirectory(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)), "auto-switch.json");
    private readonly WinEventProc callback;
    private IntPtr hook;
    private DispatcherQueue? dispatcher;
    private DispatcherQueueTimer? debounce;
    private bool loading;
    private bool applying;
    private string lastApp = "";

    public ObservableCollection<AutoSwitchRuleItem> Rules { get; } = [];
    [ObservableProperty] public partial bool Enabled { get; set; }
    [ObservableProperty] public partial bool CloseToTray { get; set; }
    [ObservableProperty] public partial double DefaultSector { get; set; }
    [ObservableProperty] public partial string Status { get; set; } = "未启用";
    [ObservableProperty] public partial string LastSwitch { get; set; } = "";
    public int DebounceMilliseconds { get; private set; } = 400;

    private ForegroundProfileSwitcher()
    {
        callback = OnWinEvent;
        Rules.CollectionChanged += (_, e) =>
        {
            if (e.NewItems is not null) foreach (AutoSwitchRuleItem item in e.NewItems) item.PropertyChanged += Item_PropertyChanged;
            if (e.OldItems is not null) foreach (AutoSwitchRuleItem item in e.OldItems) item.PropertyChanged -= Item_PropertyChanged;
            Save();
        };
        Load();
    }

    private void Item_PropertyChanged(object? sender, PropertyChangedEventArgs e) => Save();
    partial void OnCloseToTrayChanged(bool value) { Save(); App.Tray?.SetVisible(value); }
    partial void OnDefaultSectorChanged(double value) => Save();
    partial void OnEnabledChanged(bool value)
    {
        Save();
        if (dispatcher is null) return;
        if (value) { InstallHook(); Status = "已启用 · 等待前台窗口切换"; Schedule(); }
        else { RemoveHook(); Status = "未启用"; }
        App.Tray?.Refresh();
    }

    public AutoSwitchSettings Snapshot() => new()
    {
        Enabled = Enabled, CloseToTray = CloseToTray, DebounceMilliseconds = DebounceMilliseconds,
        DefaultSector = (ushort)Math.Clamp(double.IsNaN(DefaultSector) ? 0 : DefaultSector, 0, ForegroundRuleMatcher.MaxTarget),
        Rules = Rules.Select(r => r.ToRule()).Where(r => r.Match.Length > 0).ToList()
    };

    private void Load()
    {
        loading = true;
        try
        {
            if (!File.Exists(path)) return;
            var settings = JsonSerializer.Deserialize(File.ReadAllText(path), Profiles.ProfileJsonContext.Default.AutoSwitchSettings) ?? new();
            Enabled = settings.Enabled; CloseToTray = settings.CloseToTray; DefaultSector = settings.DefaultSector;
            DebounceMilliseconds = Math.Clamp(settings.DebounceMilliseconds, 50, 5000);
            foreach (var rule in settings.Rules) Rules.Add(new() { Match = rule.Match, Sector = rule.Sector, Enabled = rule.Enabled });
        }
        catch (Exception error) { DiagnosticLog.Record("auto-switch", "settings read failed", error: error); }
        finally { loading = false; }
    }

    public void Save()
    {
        if (loading) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(Snapshot(), Profiles.ProfileJsonContext.Default.AutoSwitchSettings));
        }
        catch (Exception error) { DiagnosticLog.Record("auto-switch", "settings save failed", error: error); }
    }

    /// <summary>Call once on the UI thread: WinEvent out-of-context callbacks arrive on the hooking thread's message loop.</summary>
    public void Start(DispatcherQueue queue)
    {
        dispatcher = queue;
        debounce = queue.CreateTimer(); debounce.IsRepeating = false;
        debounce.Tick += async (_, _) => await EvaluateAsync();
        if (Enabled) { InstallHook(); Status = "已启用 · 等待前台窗口切换"; Schedule(); }
    }

    public void Stop() => RemoveHook();

    private void InstallHook()
    {
        if (hook != IntPtr.Zero) return;
        hook = SetWinEventHook(EventSystemForeground, EventSystemForeground, IntPtr.Zero, callback, 0, 0, WinEventOutOfContext | WinEventSkipOwnProcess);
        if (hook == IntPtr.Zero) Status = "无法安装前台窗口监听：" + Marshal.GetLastWin32Error();
    }

    private void RemoveHook()
    {
        if (hook == IntPtr.Zero) return;
        UnhookWinEvent(hook); hook = IntPtr.Zero;
    }

    private void OnWinEvent(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time) => Schedule();

    private void Schedule(int? delay = null)
    {
        if (debounce is null || !Enabled) return;
        debounce.Stop(); debounce.Interval = TimeSpan.FromMilliseconds(delay ?? DebounceMilliseconds); debounce.Start();
    }

    private async Task EvaluateAsync()
    {
        if (!Enabled || applying) return;
        var (name, exe) = GetForegroundProcess();
        if (name is null) return;
        if (Environment.ProcessId == foregroundPid) return; // our own window: never switch while the user edits here
        var settings = Snapshot();
        var target = ForegroundRuleMatcher.Resolve(settings.Rules, name, exe, settings.DefaultSector);
        lastApp = name;
        DiagnosticLog.Record("auto-switch", "foreground", new { App = name, Exe = exe, Target = target });
        var vm = App.MouseWorkspace;
        var software = ForegroundRuleMatcher.IsSoftwareTarget(target);
        var preset = software ? ForegroundRuleMatcher.SoftwarePreset(target) : 0;
        var label = software ? vm.SoftwarePresetName(preset) : $"板载配置 {target}";
        if (!vm.HasSnapshot) { Status = $"{name} → {label} · 鼠标尚未读取"; return; }
        if (vm.IsBusy) { Status = $"{name} → {label} · 软件忙，稍后重试"; Schedule(1500); return; }
        var current = vm.SelectedConfiguration;
        var onboardNow = current?.Onboard == true && vm.OnboardMode;
        var already = software ? !onboardNow && current is { Onboard: false } && current.Preset == preset
            : !ForegroundRuleMatcher.NeedsSwitch(target, onboardNow, current?.Sector ?? 0);
        if (already) { Status = $"{name} → {label} · 已是当前配置"; return; }
        var choice = software ? vm.Configurations.FirstOrDefault(c => !c.Onboard && c.Preset == preset) : vm.Configurations.FirstOrDefault(c => c.Onboard && c.Sector == target);
        // A disabled slot would need a flash write to enable it; auto-switch never does that.
        if (choice is null || !software && vm.Profiles.FirstOrDefault(p => p.Sector == target) is not { Enabled: true })
        { Status = $"{name} → {label} · 该配置不存在或未启用，已跳过"; return; }
        applying = true;
        try
        {
            var started = Stopwatch.StartNew();
            await vm.SelectConfigurationAsync(choice, fast: true);
            var ok = vm.SelectedConfiguration?.Key == choice.Key;
            Status = ok ? $"{DateTime.Now:HH:mm:ss} {name} → {label}（{started.ElapsedMilliseconds} ms）" : $"{name} → {label} · 切换未完成：{vm.Status}";
            if (ok) LastSwitch = $"{name} → {(software ? label : target.ToString())}";
            DiagnosticLog.Record("auto-switch", ok ? "switched" : "switch failed", new { App = name, Exe = exe, Sector = target, Ms = started.ElapsedMilliseconds });
        }
        catch (Exception error) { Status = $"{name} → {label} · 失败：{error.Message}"; }
        finally { applying = false; }
    }

    private uint foregroundPid;
    private (string? Name, string? Exe) GetForegroundProcess()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return (null, null);
        GetWindowThreadProcessId(hwnd, out foregroundPid);
        if (foregroundPid == 0) return (null, null);
        string? exe = null;
        var handle = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, foregroundPid);
        if (handle != IntPtr.Zero)
        {
            try
            {
                var buffer = new StringBuilder(1024); var size = buffer.Capacity;
                if (QueryFullProcessImageName(handle, 0, buffer, ref size)) exe = buffer.ToString();
            }
            finally { CloseHandle(handle); }
        }
        string? name = null;
        try { using var process = Process.GetProcessById((int)foregroundPid); name = process.ProcessName; } catch { }
        name ??= exe is null ? null : Path.GetFileNameWithoutExtension(exe);
        return (name, exe);
    }

    /// <summary>Processes that currently own a visible top-level window, for the rule picker.</summary>
    public static List<(string Name, string? Exe)> ListWindowedProcesses()
    {
        var result = new List<(string, string?)>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id == Environment.ProcessId || process.MainWindowHandle == IntPtr.Zero) continue;
                    string? exe = null; try { exe = process.MainModule?.FileName; } catch { }
                    result.Add((process.ProcessName, exe));
                }
                catch { }
            }
        }
        return result.DistinctBy(p => p.Item1.ToLowerInvariant()).OrderBy(p => p.Item1, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private delegate void WinEventProc(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")] private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref int size);
}
