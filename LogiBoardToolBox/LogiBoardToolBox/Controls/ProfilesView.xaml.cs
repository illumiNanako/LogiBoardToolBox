using System.Collections.ObjectModel;
using LogiBoardToolBox.Core.Automation;
using LogiBoardToolBox.Services;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;

namespace LogiBoardToolBox.Controls;

public sealed class ProfileCard
{
    /// <summary>Auto-switch target: onboard slot number, 0 for the default software preset, 256 + id for other software presets.</summary>
    public ushort Sector { get; set; }
    public int Preset => IsSoftware ? ForegroundRuleMatcher.SoftwarePreset(Sector) : 0;
    public string Title { get; set; } = "";
    public bool IsPlaceholder { get; set; }
    public bool IsAddCard { get; set; }
    public bool IsNormal => !IsPlaceholder && !IsAddCard;
    public bool IsSoftware => IsNormal && ForegroundRuleMatcher.IsSoftwareTarget(Sector);
    public bool IsOnboard => IsNormal && !IsSoftware;
    public bool CanRename => IsNormal;
    public bool CanDelete => IsSoftware && Preset > 1;
    public bool Enabled { get; set; } = true;
    public bool IsActive { get; set; }
    public bool IsDefault { get; set; }
    public int MacroCount { get; set; }
    public bool HasMacros => MacroCount > 0;
    public ObservableCollection<CardChip> Chips { get; } = [];
}

/// <summary>An item in a card's program row: a bound program, or the trailing "+ 添加程序" button.</summary>
public sealed class CardChip
{
    public AutoSwitchRuleItem? Rule { get; set; }
    public ProfileCard Card { get; set; } = null!;
    /// <summary>Direct-switch button shown on an onboard card (null for program chips).</summary>
    public string? KeyLabel { get; set; }
    public bool KeyPending { get; set; }
    public bool AddKey { get; set; }
    public bool IsApp => Rule is not null;
    public bool IsKey => KeyLabel is not null;
    public bool IsAddKey => AddKey;
    public bool IsAdd => Rule is null && KeyLabel is null && !AddKey;
    public double KeyOpacity => KeyPending ? 0.5 : 1;
    public string KeyTip => KeyPending ? "等待另一个板载配置的按键" : "按下切换到此配置";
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

    public ObservableCollection<ProfileCard> SoftwareCards { get; } = [];
    public ObservableCollection<ProfileCard> OnboardCards { get; } = [];
    public ForegroundProfileSwitcher AutoSwitch { get; } = ForegroundProfileSwitcher.Instance;
    private static MainPageViewModel Workspace => App.MouseWorkspace;

    public static Brush CardBorder(bool active) => active ? Accent : Quiet;
    public static double CardOpacity(bool enabled) => enabled ? 1 : 0.45;
    public static string StarGlyph(bool on) => on ? "" : "";
    public static Brush StarBrush(bool on) => on ? Star : Dim;
    private static ushort Target(double value, double fallback) => (ushort)Math.Clamp(double.IsNaN(value) ? fallback : value, 0, ForegroundRuleMatcher.MaxTarget);

    public ProfilesView()
    {
        InitializeComponent();
        refresh = DispatcherQueue.CreateTimer(); refresh.Interval = TimeSpan.FromMilliseconds(120); refresh.IsRepeating = false;
        refresh.Tick += (_, _) => Rebuild();
        Loaded += (_, _) =>
        {
            Workspace.PropertyChanged += Changed; Workspace.Profiles.CollectionChanged += Changed; Workspace.SoftwarePresets.CollectionChanged += Changed;
            AutoSwitch.PropertyChanged += Changed; AutoSwitch.Rules.CollectionChanged += Rules_Changed;
            foreach (var rule in AutoSwitch.Rules) rule.PropertyChanged += Changed;
            Rebuild();
        };
        Unloaded += (_, _) =>
        {
            Workspace.PropertyChanged -= Changed; Workspace.Profiles.CollectionChanged -= Changed; Workspace.SoftwarePresets.CollectionChanged -= Changed;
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
        var defaultTarget = Target(AutoSwitch.DefaultSector, 0);
        var cards = new List<ProfileCard>();
        var presets = vm.SoftwarePresets.Count > 0 ? vm.SoftwarePresets.Select(p => (p.Id, p.Name)).ToList() : [(1, ViewModels.MainPageViewModel.DefaultSoftwarePresetName)];
        foreach (var (id, name) in presets)
        {
            var target = ForegroundRuleMatcher.SoftwareTarget(id);
            cards.Add(new() { Sector = target, Title = name, IsActive = selected is { Onboard: false } && selected.Preset == id, IsDefault = defaultTarget == target });
        }
        if (vm.HasSnapshot) cards.Add(new() { IsAddCard = true });
        var softwareCount = cards.Count;
        if (!vm.HasSnapshot) cards.Add(new() { IsPlaceholder = true });
        foreach (var profile in vm.Profiles)
        {
            var active = selected is { Onboard: true } && selected.Sector == profile.Sector;
            cards.Add(new()
            {
                Sector = profile.Sector, Enabled = profile.Enabled, IsActive = active, IsDefault = defaultTarget == profile.Sector,
                Title = (active && vm.SelectedProfile?.Sector == profile.Sector ? vm.ProfileName : profile.Name).Trim() is { Length: > 0 } title ? title : $"板载配置 {profile.Sector}",
                MacroCount = usage?.MacrosPerProfile.GetValueOrDefault(profile.Sector) ?? 0
            });
        }
        var rules = AutoSwitch.Rules.ToList();
        var next = string.Join("|", cards.Select(c => $"{c.Sector},{c.Title},{c.Enabled},{c.IsActive},{c.IsDefault},{c.MacroCount},{c.IsPlaceholder},{c.IsAddCard}")) + "#" +
                   string.Join("|", rules.Select(r => $"{r.Sector}:{r.Match}")) + $"#{usage?.UsedBytes}/{usage?.TotalBytes}#" +
                   string.Join("|", cards.Where(c => c.IsOnboard).Select(c => $"{vm.DirectButtonFor(c.Sector)}{vm.CanAddDirectButton(c.Sector)}")) + vm.PendingDirectButton;
        if (next == signature) return;
        signature = next;
        foreach (var card in cards.Where(c => c.IsNormal))
        {
            foreach (var rule in rules.Where(r => Target(r.Sector, 1) == card.Sector && r.Match.Trim().Length > 0))
                card.Chips.Add(new() { Rule = rule, Card = card });
            card.Chips.Add(new() { Card = card });
            if (!card.IsOnboard) continue;
            if (vm.DirectButtonFor(card.Sector) is { } key) card.Chips.Add(new() { Card = card, KeyLabel = vm.DirectButtonLabel(key.Button, key.Shift), KeyPending = key.Pending });
            else if (vm.CanAddDirectButton(card.Sector)) card.Chips.Add(new() { Card = card, AddKey = true });
        }
        SoftwareCards.Clear(); foreach (var card in cards.Take(softwareCount)) SoftwareCards.Add(card);
        OnboardCards.Clear(); foreach (var card in cards.Skip(softwareCount)) OnboardCards.Add(card);
        MacroSpacePanel.Visibility = usage is { TotalBytes: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        if (usage is { TotalBytes: > 0 } u) { MacroBar.Value = (double)u.UsedBytes / u.TotalBytes; MacroText.Text = $"{u.UsedBytes:N0} / {u.TotalBytes:N0} B"; }
    }

    public static Visibility Hoverable(bool placeholder) => placeholder ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Lights the card's outline on hover; the selected card keeps its blue outline.</summary>
    private void Card_PointerEntered(object sender, PointerRoutedEventArgs e) => SetHover(sender, true);
    private void Card_PointerExited(object sender, PointerRoutedEventArgs e) => SetHover(sender, false);
    private static void SetHover(object sender, bool on)
    {
        if (sender is not Grid { Tag: ProfileCard card } root || root.Children.LastOrDefault() is not Border ring) return;
        ring.Opacity = on && !card.IsActive ? 1 : 0;
    }

    private static ConfigurationChoice? ChoiceFor(ProfileCard card) => card.IsSoftware
        ? Workspace.Configurations.FirstOrDefault(c => !c.Onboard && c.Preset == card.Preset)
        : Workspace.Configurations.FirstOrDefault(c => c.Onboard && c.Sector == card.Sector);

    private async void Card_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && FindParent<Button>(source) is not null) return;
        if ((sender as FrameworkElement)?.Tag is not ProfileCard card || card.IsPlaceholder) return;
        if (card.IsAddCard) { await Workspace.AddSoftwarePresetAsync(); return; }
        if (ChoiceFor(card) is { } choice && !card.IsActive) await Workspace.SelectConfigurationAsync(choice);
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

    private async void DeletePreset_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not ProfileCard { CanDelete: true } card) return;
        await Workspace.DeleteSoftwarePresetAsync(card.Preset);
        if (Workspace.SoftwarePresets.Any(p => p.Id == card.Preset)) return;
        foreach (var rule in AutoSwitch.Rules.Where(r => Target(r.Sector, 1) == card.Sector).ToList()) AutoSwitch.Rules.Remove(rule);
        if (Target(AutoSwitch.DefaultSector, 0) == card.Sector) AutoSwitch.DefaultSector = ForegroundRuleMatcher.SoftwareMode;
        signature = ""; Rebuild();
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
        if (name == card.Title) return;
        var vm = Workspace;
        if (card.IsSoftware) { vm.RenameSoftwarePreset(card.Preset, name); signature = ""; Rebuild(); return; }
        if (ChoiceFor(card) is not { } choice) return;
        if (vm.SelectedConfiguration?.Key != choice.Key) await vm.SelectConfigurationAsync(choice);
        if (vm.SelectedConfiguration?.Key == choice.Key) vm.ProfileName = name;
    }

    /// <summary>Picker with the default layer on the left and the G-SHIFT layer on the right.</summary>
    private void AddKey_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: ProfileCard card } anchor) return;
        var vm = Workspace;
        var taken = vm.PendingDirectButton is { } p && p.Slot != card.Sector ? (p.Button, p.Shift) : (-1, false);
        var shiftColumn = vm.HasGShiftLayer;
        var grid = new Grid { ColumnSpacing = 4, RowSpacing = 2 };
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        if (shiftColumn) grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var flyout = new Flyout { Content = grid, Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft };
        void Header(string text, int column)
        {
            var header = new TextBlock { Text = text, FontSize = 12, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 136, 136, 136)), Margin = new(12, 0, 12, 6) };
            Grid.SetColumn(header, column); grid.Children.Add(header);
        }
        grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Header("默认模式", 0); if (shiftColumn) Header("G-SHIFT 模式", 1);
        void Cell(int row, int column, int button, bool shift, string text)
        {
            var cell = new Button
            {
                Content = text, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new(0), Padding = new(12, 6, 16, 6),
                IsEnabled = (button, shift) != taken
            };
            cell.Click += async (_, _) => { flyout.Hide(); await vm.AddDirectButtonAsync(card.Sector, button, shift); signature = ""; Rebuild(); };
            Grid.SetRow(cell, row); Grid.SetColumn(cell, column); grid.Children.Add(cell);
        }
        var r = 1;
        foreach (var (button, label) in vm.DirectButtonChoices)
        {
            grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            Cell(r, 0, button, false, label);
            if (shiftColumn) Cell(r, 1, button, true, MainPageViewModel.ShortButtonName(label));
            r++;
        }
        flyout.ShowAt(anchor);
    }

    private async void RemoveKey_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not ProfileCard card) return;
        await Workspace.RemoveDirectButtonAsync(card.Sector);
        signature = ""; Rebuild();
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
