using System.Text.Json;
using LogiBoardToolBox.Core.Onboard;

namespace LogiBoardToolBox.ViewModels;

/// <summary>
/// One configuration (onboard slot or software preset) saved as a file: profile bytes, DPI stages, macro
/// assignments with the macros they use, and lighting. Importing loads it into whichever configuration is selected.
/// </summary>
public partial class MainPageViewModel
{
    public const string ConfigurationFileExtension = ".lbconfig";
    private sealed record ConfigurationFile(int Version, string Model, string Name, string Profile, SoftwarePresetDpi[] Dpis,
        SoftwarePresetBinding[] Macros, SavedMacro[] MacroDefinitions, Core.Lighting.LightingSettings? Lighting);

    /// <summary>Name for the selected configuration, used as the suggested file name.</summary>
    public string SelectedConfigurationName => SelectedConfiguration is { Onboard: false } c ? SoftwarePresetName(c.Preset)
        : ProfileName.Trim().Length > 0 ? ProfileName.Trim() : $"板载配置 {SelectedProfile?.Sector}";

    public async Task ExportConfigurationAsync(string path) => await RunAsync(async () =>
    {
        if (snapshot is null || SelectedProfile is null) throw new InvalidOperationException("请先读取设备。");
        var profile = SelectedProfile.Copy();
        if (snapshot.Capabilities.CanEditPerformance) ApplyPerformanceToProfile(profile);
        foreach (var row in AllBindings.Where(r => r.SelectedAction.Id != "macro")) profile.SetBinding(row.Index, row.GShift, row.BuildBinding());
        var macros = AllBindings.Where(b => b.SelectedAction.Id == "macro" && b.Value.Length > 0).Select(b => new SoftwarePresetBinding(b.Index, b.GShift, b.Value)).ToArray();
        var used = macros.Select(m => m.Macro).ToHashSet();
        var definitions = Macros.Where(m => used.Contains(m.Name)).Select(m => new SavedMacro(m.Name, m.Script, m.Repeat, m.HoldScript,
            m.ReleaseScript, m.UseStandardDelay, m.StandardDelay, m.ShowUpDown, m.Color)).ToArray();
        var file = new ConfigurationFile(1, DeviceModel.Id, SelectedConfigurationName, Convert.ToHexString(profile.ToBytes()),
            DpiStages.Select(d => new SoftwarePresetDpi(d.Value, d.ValueY, d.Enabled, d.LinkAxes)).ToArray(), macros, definitions,
            HasRgbLighting ? BuildLightsyncSettings() : null);
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(file, SettingsJsonContext.Default.ConfigurationFile));
        StatusTitle = "配置已导出"; Status = path; Log($"配置已导出：{path}");
    });

    public async Task ImportConfigurationAsync(string path)
    {
        try { await FlushImmediateSaveAsync(); } catch (Exception e) { ShowError(e); return; }
        await RunAsync(async () =>
        {
            if (snapshot is null || SelectedProfile is null) throw new InvalidOperationException("请先读取设备。");
            if (new FileInfo(path).Length > 4 * 1024 * 1024) throw new InvalidDataException("配置文件过大。");
            var file = JsonSerializer.Deserialize(await File.ReadAllTextAsync(path), SettingsJsonContext.Default.ConfigurationFile)
                ?? throw new InvalidDataException("配置文件无效。");
            if (file.Version != 1) throw new InvalidDataException("配置文件版本不受支持。");
            if (file.Model != DeviceModel.Id) throw new InvalidDataException($"这个配置文件属于其他型号（{file.Model}），不能导入到当前鼠标。");
            var bytes = Convert.FromHexString(file.Profile);
            if (bytes.Length != SelectedProfile.ToBytes().Length) throw new InvalidDataException("配置文件的数据格式与当前鼠标不一致。");
            file.Lighting?.Validate();

            // Macros the file brings along join the library unless one with the same name already exists.
            var added = false;
            foreach (var m in file.MacroDefinitions.Where(d => Macros.All(x => x.Name != d.Name)))
            {
                Macros.Add(new()
                {
                    Name = m.Name, Script = m.Script, HoldScript = m.HoldScript, ReleaseScript = m.ReleaseScript, UseStandardDelay = m.UseStandardDelay,
                    StandardDelay = m.StandardDelay, ShowUpDown = m.ShowUpDown, Color = m.Color,
                    SelectedRepeat = MacroEditor.RepeatChoices.FirstOrDefault(c => c.Id == ((int)m.Repeat).ToString()) ?? MacroEditor.RepeatChoices[0]
                });
                added = true;
            }
            if (added) await WriteMacroLibraryAsync();

            var current = SelectedProfile;
            var imported = new MouseProfile(current.Sector, current.Enabled, bytes, current.FromFactory, current.ProfileFormat);
            if (IsEditingSoftware) imported.Name = current.Name;
            using (PauseImmediateSave())
            {
                drafts.Clear(); refreshingProfiles = true;
                try { SelectedProfile = imported; }
                finally { refreshingProfiles = false; }
                ApplyConfigurationExtras(file.Dpis, file.Macros, file.Lighting);
            }
            RefreshAssignmentPalette();
            if (IsEditingSoftware) StashCurrentSoftwarePreset();
            else RequestImmediateSave();
            StatusTitle = "配置已导入"; Status = file.Name; Log($"已导入配置「{file.Name}」");
        });
    }

    /// <summary>Restores the parts the profile bytes cannot carry: disabled DPI values, macro buttons and lighting.</summary>
    private void ApplyConfigurationExtras(SoftwarePresetDpi[]? dpis, SoftwarePresetBinding[] macros, Core.Lighting.LightingSettings? lighting)
    {
        if (dpis is not null && dpis.Length == DpiStages.Count)
            for (var i = 0; i < dpis.Length; i++)
            {
                var stage = DpiStages[i];
                stage.Value = dpis[i].Value; stage.LinkAxes = dpis[i].Linked; stage.ValueY = dpis[i].ValueY; stage.Enabled = dpis[i].Enabled;
            }
        foreach (var binding in macros)
        {
            var row = AllBindings.FirstOrDefault(b => b.Index == binding.Button && b.GShift == binding.GShift);
            if (row is null || !Macros.Any(m => m.Name == binding.Macro)) continue;
            row.SelectedAction = ButtonBindingEditor.ActionChoices.Single(c => c.Id == "macro"); row.Value = binding.Macro; row.FriendlyName = binding.Macro;
        }
        if (lighting is not null) { try { lighting.Validate(); LoadLightsyncSettings(lighting); } catch (Exception) { } }
        UpdateCurrentDpiStage();
    }

    /// <summary>Onboard slots a software preset can be written into.</summary>
    public IReadOnlyList<(ushort Sector, string Name)> OnboardWriteTargets =>
        Profiles.Select(p => (p.Sector, string.IsNullOrWhiteSpace(p.Name) ? $"板载配置 {p.Sector}" : $"{p.Sector} · {p.Name}")).ToList();
}
