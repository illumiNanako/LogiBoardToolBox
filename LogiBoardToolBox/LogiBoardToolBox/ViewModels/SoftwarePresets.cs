using System.Collections.ObjectModel;
using System.Text.Json;
using LogiBoardToolBox.Core.Diagnostics;
using LogiBoardToolBox.Core.Onboard;

namespace LogiBoardToolBox.ViewModels;

/// <summary>A named software-mode configuration (host mode). Preset 1 is the default "软件预设".</summary>
public sealed class SoftwarePresetInfo(int id, string name)
{
    public int Id { get; } = id;
    public string Name { get; set; } = name;
}

/// <summary>
/// Software-mode presets. Each keeps its own buttons, DPI and lighting, saved per mouse as profile bytes
/// (same layout as an onboard slot, never written to the mouse) plus macro assignments and lighting.
/// </summary>
public partial class MainPageViewModel
{
    public const string DefaultSoftwarePresetName = "软件预设";
    public ObservableCollection<SoftwarePresetInfo> SoftwarePresets { get; } = [];
    private readonly Dictionary<int, (ProfileDraft Draft, Core.Lighting.LightingSettings Lighting)> softwareDrafts = [];
    private List<SoftwarePresetEntry> softwarePresetEntries = [];
    public int ActiveSoftwarePreset => SelectedConfiguration is { Onboard: false } c ? c.Preset : 0;

    private sealed record SoftwarePresetBinding(int Button, bool GShift, string Macro);
    private sealed record SoftwarePresetDpi(string Value, string ValueY, bool Enabled, bool Linked);
    /// <summary>Dpis keeps every stage's numbers: the profile bytes store disabled stages as 0.</summary>
    private sealed record SoftwarePresetEntry(int Id, string Name, string? Profile, SoftwarePresetBinding[] Macros, Core.Lighting.LightingSettings? Lighting, SoftwarePresetDpi[]? Dpis = null);
    private sealed record SoftwarePresetFile(List<SoftwarePresetEntry> Presets);

    public string SoftwarePresetName(int id) => SoftwarePresets.FirstOrDefault(p => p.Id == id)?.Name ?? (id == 1 ? DefaultSoftwarePresetName : $"软件预设 {id}");

    private string SoftwarePresetsPath() => Path.Combine(dataDirectory, "software-presets-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(SelectedDevice!.Identity)))[..12] + ".json");

    private void LoadSoftwarePresets()
    {
        softwareDrafts.Clear(); softwarePresetEntries = [];
        try
        {
            if (SelectedDevice is not null && File.Exists(SoftwarePresetsPath()) && new FileInfo(SoftwarePresetsPath()).Length < 4 * 1024 * 1024)
                softwarePresetEntries = JsonSerializer.Deserialize(File.ReadAllText(SoftwarePresetsPath()), SettingsJsonContext.Default.SoftwarePresetFile)?.Presets ?? [];
        }
        catch (Exception error) { DiagnosticLog.Record("software-presets", "read failed", error: error); softwarePresetEntries = []; }
        softwarePresetEntries = softwarePresetEntries.Where(e => e.Id >= 1).DistinctBy(e => e.Id).OrderBy(e => e.Id).ToList();
        if (!softwarePresetEntries.Any(e => e.Id == 1)) softwarePresetEntries.Insert(0, new(1, DefaultSoftwarePresetName, null, [], null));
        SoftwarePresets.Clear();
        foreach (var entry in softwarePresetEntries) SoftwarePresets.Add(new(entry.Id, string.IsNullOrWhiteSpace(entry.Name) || entry.Name == "软件模式" ? (entry.Id == 1 ? DefaultSoftwarePresetName : $"软件预设 {entry.Id}") : entry.Name));
    }

    private void WriteSoftwarePresets()
    {
        if (SelectedDevice is null || Utilities.UiVerification.IsRequested) return;
        try
        {
            Directory.CreateDirectory(dataDirectory);
            var path = SoftwarePresetsPath();
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(new SoftwarePresetFile(softwarePresetEntries), SettingsJsonContext.Default.SoftwarePresetFile));
            File.Move(path + ".tmp", path, true);
        }
        catch (Exception error) { DiagnosticLog.Record("software-presets", "save failed", error: error); }
    }

    /// <summary>Builds the editors' buttons and DPI into a copy of the base profile. Macro buttons are kept as assignments instead.</summary>
    private string? CaptureSoftwareProfileBytes()
    {
        if (snapshot is null || SelectedProfile is null) return null;
        try
        {
            var profile = snapshot.GetProfiles().Single(p => p.Sector == SelectedProfile.Sector).Copy();
            if (snapshot.Capabilities.CanEditPerformance) ApplyPerformanceToProfile(profile);
            foreach (var row in AllBindings.Where(r => r.SelectedAction.Id != "macro"))
                try { profile.SetBinding(row.Index, row.GShift, row.BuildBinding()); } catch (Exception) { }
            return Convert.ToHexString(profile.ToBytes());
        }
        catch (Exception error) { DiagnosticLog.Record("software-presets", "capture failed", error: error); return null; }
    }

    /// <summary>Remembers the software preset being edited (in memory and on disk). Call while it is still selected.</summary>
    private void StashCurrentSoftwarePreset()
    {
        if (SelectedConfiguration is not { Onboard: false } current || snapshot is null) return;
        var lighting = BuildLightsyncSettings();
        softwareDrafts[current.Preset] = (CaptureCurrentDraft(), lighting);
        var index = softwarePresetEntries.FindIndex(e => e.Id == current.Preset);
        var name = SoftwarePresetName(current.Preset);
        var macros = AllBindings.Where(b => b.SelectedAction.Id == "macro" && b.Value.Length > 0).Select(b => new SoftwarePresetBinding(b.Index, b.GShift, b.Value)).ToArray();
        var dpis = DpiStages.Select(d => new SoftwarePresetDpi(d.Value, d.ValueY, d.Enabled, d.LinkAxes)).ToArray();
        var entry = new SoftwarePresetEntry(current.Preset, name, CaptureSoftwareProfileBytes(), macros, lighting, dpis);
        if (index >= 0) softwarePresetEntries[index] = entry; else softwarePresetEntries.Add(entry);
        WriteSoftwarePresets();
    }

    /// <summary>The profile the editors should load for a software preset that has no in-memory draft yet.</summary>
    private MouseProfile SoftwareBaseProfile(int preset, MouseProfile target)
    {
        var entry = softwarePresetEntries.FirstOrDefault(e => e.Id == preset);
        if (entry?.Profile is { Length: > 0 } hex)
        {
            try
            {
                var bytes = Convert.FromHexString(hex);
                if (bytes.Length == target.ToBytes().Length) return new MouseProfile(target.Sector, target.Enabled, bytes, target.FromFactory, target.ProfileFormat);
            }
            catch (Exception error) { DiagnosticLog.Record("software-presets", "stored profile rejected", new { preset }, error); }
        }
        return target.Copy();
    }

    private void ApplyStoredSoftwareExtras(int preset)
    {
        var entry = softwarePresetEntries.FirstOrDefault(e => e.Id == preset);
        if (entry is null) return;
        if (entry.Dpis is { } dpis && dpis.Length == DpiStages.Count)
            for (var i = 0; i < dpis.Length; i++)
            {
                var stage = DpiStages[i];
                stage.Value = dpis[i].Value; stage.LinkAxes = dpis[i].Linked; stage.ValueY = dpis[i].ValueY; stage.Enabled = dpis[i].Enabled;
            }
        foreach (var binding in entry.Macros)
        {
            var row = AllBindings.FirstOrDefault(b => b.Index == binding.Button && b.GShift == binding.GShift);
            if (row is null || !Macros.Any(m => m.Name == binding.Macro)) continue;
            row.SelectedAction = ButtonBindingEditor.ActionChoices.Single(c => c.Id == "macro"); row.Value = binding.Macro; row.FriendlyName = binding.Macro;
        }
        if (entry.Lighting is { } lighting) { try { lighting.Validate(); LoadLightsyncSettings(lighting); } catch (Exception) { } }
    }

    private void RebuildSoftwareConfigurations()
    {
        foreach (var preset in SoftwarePresets)
            Configurations.Add(new(false, 1, preset.Name, preset.Id));
    }

    public async Task<int?> AddSoftwarePresetAsync()
    {
        if (!HasSnapshot || IsBusy) return null;
        var id = SoftwarePresets.Count == 0 ? 2 : Math.Max(2, SoftwarePresets.Max(p => p.Id) + 1);
        var name = $"软件预设 {id}";
        softwarePresetEntries.Add(new(id, name, null, [], null));
        WriteSoftwarePresets();
        SoftwarePresets.Add(new(id, name));
        var selected = SelectedConfiguration?.Key;
        Configurations.Add(new(false, 1, name, id));
        if (selected is not null) SelectedConfiguration = Configurations.FirstOrDefault(c => c.Key == selected);
        await Task.CompletedTask;
        return id;
    }

    public void RenameSoftwarePreset(int id, string name)
    {
        name = name.Trim();
        if (name.Length == 0 || SoftwarePresets.FirstOrDefault(p => p.Id == id) is not { } preset) return;
        preset.Name = name;
        var index = softwarePresetEntries.FindIndex(e => e.Id == id);
        if (index >= 0) softwarePresetEntries[index] = softwarePresetEntries[index] with { Name = name };
        if (Configurations.FirstOrDefault(c => !c.Onboard && c.Preset == id) is { } choice) choice.Label = name;
        WriteSoftwarePresets();
        OnPropertyChanged(nameof(SoftwarePresets));
    }

    public async Task DeleteSoftwarePresetAsync(int id)
    {
        if (id <= 1 || IsBusy) return;
        if (ActiveSoftwarePreset == id && Configurations.FirstOrDefault(c => !c.Onboard && c.Preset == 1) is { } fallback)
        {
            await SelectConfigurationAsync(fallback);
            if (ActiveSoftwarePreset == id) return;
        }
        softwarePresetEntries.RemoveAll(e => e.Id == id); softwareDrafts.Remove(id);
        WriteSoftwarePresets();
        if (SoftwarePresets.FirstOrDefault(p => p.Id == id) is { } preset) SoftwarePresets.Remove(preset);
        if (Configurations.FirstOrDefault(c => !c.Onboard && c.Preset == id) is { } choice) Configurations.Remove(choice);
    }
}
