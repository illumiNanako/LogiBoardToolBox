using System.Collections.ObjectModel;
using System.ComponentModel;
using LogiBoardToolBox.Core.Automation;
using LogiBoardToolBox.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;

namespace LogiBoardToolBox.Controls;

public sealed class ProfileCard
{
    public ushort Sector { get; set; }
    public string Title { get; set; } = "";
    public string SlotLabel => Sector.ToString();
    public bool IsSoftware => Sector == ForegroundRuleMatcher.SoftwareMode;
    public bool IsOnboard => !IsSoftware;
    public bool Enabled { get; set; } = true;
    public bool IsActive { get; set; }
    public bool IsDefault { get; set; }
    public int MacroCount { get; set; }
    public bool HasMacros => MacroCount > 0;
    public ObservableCollection<AutoSwitchRuleItem> Apps { get; } = [];
}

/// <summary>Home page: every configuration as a card with its bound programs.</summary>
public sealed partial class ProfilesView : UserControl
{
    private static readonly SolidColorBrush Accent = new(Windows.UI.Color.FromArgb(255, 0, 168, 243));
    private static readonly SolidColorBrush Quiet = new(Windows.UI.Color.FromArgb(255, 44, 45, 48));
    private static readonly SolidColorBrush Star = new(Windows.UI.Color.FromArgb(255, 240, 190, 60));
    private static readonly SolidColorBrush Dim = new(Windows.UI.Color.FromArgb(255, 110, 110, 110));
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer refresh;
    private string signature = "";
    private Flyout? openRename;

    public ObservableCollection<ProfileCard> Cards { get; } = [];
    public ForegroundProfileSwitcher AutoSwitch { get; } = ForegroundProfileSwitcher.Instance;
    private static MainPageViewModel Workspace => App.MouseWorkspace;

    public static Brush CardBorder(bool active) => active ? Accent : Quiet;
    public static double CardOpacity(bool enabled) => enabled ? 1 : 0.45;
    public static string StarGlyph(bool on) => on ? "" : "";
    public static Brush StarBrush(bool on) => on ? Star : Dim;

    public ProfilesView()
    {
        InitializeComponent();
        refresh = DispatcherQueue.CreateTimer(); refresh.Interval = TimeSpan.FromMilliseconds(120); refresh.IsRepeating = false;
        refresh.Tick += (_, _) => Rebuild();
        Loaded += (_, _) =>
        {
            Workspace.PropertyChanged += Changed; Workspace.Profiles.CollectionChanged += Changed;
            AutoSwitch.PropertyChanged += Changed; AutoSwitch.Rules.CollectionChanged += Rules_Changed;
            foreach (var rule in AutoSwitch.Rules) rule.PropertyChanged += Changed;
            Rebuild();
        };
        Unloaded += (_, _) =>
        {
            Workspace.PropertyChanged -= Changed; Workspace.Profiles.CollectionChanged -= Changed;
            AutoSwitch.PropertyChanged -= Changed; AutoSwitch.Rules.CollectionChanged -= Rules_Changed;
            foreach (var rule in AutoSwitch.Rules) rule.PropertyChanged -= Changed;
        };
    }

    private void Changed(object? sender, EventArgs e) { refresh.Stop(); refresh.Start(); }
    private void Rules_Changed(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null) foreach (AutoSwitchRuleItem item in e.NewItems) item.PropertyChanged += Changed;
        if (e.OldItems is not null) foreach (AutoSwitchRuleItem item in e.OldItems) item.PropertyChanged -= Changed;
        Changed(sender, e);
    }

    private void Rebuild()
    {
        var vm = Workspace;
        var selected = vm.SelectedConfiguration;
        var usage = vm.HasSnapshot ? vm.GetMacroUsage() : null;
        var defaultSector = (ushort)Math.Clamp(double.IsNaN(AutoSwitch.DefaultSector) ? 0 : AutoSwitch.DefaultSector, 0, 255);
        var cards = new List<ProfileCard> { new() { Sector = 0, Title = "软件模式", IsActive = selected is { Onboard: false }, IsDefault = defaultSector == 0 } };
        foreach (var profile in vm.Profiles)
        {
            var active = selected is { Onboard: true } && selected.Sector == profile.Sector;
            cards.Add(new()
            {
                Sector = profile.Sector, Enabled = profile.Enabled, IsActive = active, IsDefault = defaultSector == profile.Sector,
                Title = active && vm.SelectedProfile?.Sector == profile.Sector && vm.ProfileName.Length > 0 ? vm.ProfileName : profile.Name,
                MacroCount = usage?.MacrosPerProfile.GetValueOrDefault(profile.Sector) ?? 0
            });
        }
        var rules = AutoSwitch.Rules.ToList();
        var next = string.Join("|", cards.Select(c => $"{c.Sector},{c.Title},{c.Enabled},{c.IsActive},{c.IsDefault},{c.MacroCount}")) + "#" +
                   string.Join("|", rules.Select(r => $"{r.Sector}:{r.Match}")) + $"#{usage?.UsedBytes}/{usage?.TotalBytes}";
        if (next == signature) return;
        signature = next;
        foreach (var card in cards)
            foreach (var rule in rules.Where(r => (ushort)Math.Clamp(double.IsNaN(r.Sector) ? 1 : r.Sector, 0, 255) == card.Sector && r.Match.Trim().Length > 0))
                card.Apps.Add(rule);
        Cards.Clear(); foreach (var card in cards) Cards.Add(card);
        MacroSpacePanel.Visibility = usage is { TotalBytes: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        if (usage is { TotalBytes: > 0 } u) { MacroBar.Value = (double)u.UsedBytes / u.TotalBytes; MacroText.Text = $"{u.UsedBytes:N0} / {u.TotalBytes:N0} B"; }
    }

    private static ConfigurationChoice? ChoiceFor(ProfileCard card) => card.IsSoftware
        ? Workspace.Configurations.FirstOrDefault(c => !c.Onboard)
        : Workspace.Configurations.FirstOrDefault(c => c.Onboard && c.Sector == card.Sector);

    private async void Card_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && FindParent<Button>(source) is not null) return;
        if ((sender as FrameworkElement)?.Tag is ProfileCard card && ChoiceFor(card) is { } choice && !card.IsActive)
            await Workspace.SelectConfigurationAsync(choice);
    }

    private static T? FindParent<T>(DependencyObject child) where T : DependencyObject
    {
        for (var node = child; node is not null; node = VisualTreeHelper.GetParent(node)) if (node is T match) return match;
        return null;
    }

    private void Default_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is ProfileCard card) AutoSwitch.DefaultSector = card.Sector;
    }

    private void RenameFlyout_Opening(object sender, object e)
    {
        if (sender is Flyout { Content: TextBox box } flyout && box.Tag is ProfileCard card) { openRename = flyout; box.Text = card.Title; box.SelectAll(); }
    }

    private async void RenameBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter || sender is not TextBox { Tag: ProfileCard card } box) return;
        e.Handled = true;
        var name = box.Text.Trim();
        openRename?.Hide();
        if (name.Length == 0 || name == card.Title || ChoiceFor(card) is not { } choice) return;
        var vm = Workspace;
        if (vm.SelectedConfiguration?.Key != choice.Key) await vm.SelectConfigurationAsync(choice);
        if (vm.SelectedConfiguration?.Key == choice.Key) vm.ProfileName = name;
    }

    private void RemoveApp_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is AutoSwitchRuleItem rule) AutoSwitch.Rules.Remove(rule);
    }

    private async void BrowseExe_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not ProfileCard card) return;
        var picker = new FileOpenPicker(); picker.FileTypeFilter.Add(".exe");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));
        var file = await picker.PickSingleFileAsync();
        if (file is not null) AutoSwitch.Rules.Add(new() { Match = file.Path, Sector = card.Sector });
    }

    private async void AddRunning_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not ProfileCard card) return;
        var processes = ForegroundProfileSwitcher.ListWindowedProcesses();
        var list = new ListView { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 480, Width = 520 };
        foreach (var (name, exe) in processes) list.Items.Add(new ListViewItem { Content = name, Tag = exe });
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ElementTheme.Dark, Title = "运行中的程序",
            PrimaryButtonText = "添加", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Primary, Content = list
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || list.SelectedIndex < 0) return;
        AutoSwitch.Rules.Add(new() { Match = processes[list.SelectedIndex].Name, Sector = card.Sector });
    }
}
