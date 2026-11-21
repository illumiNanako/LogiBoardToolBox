using LogiBoardToolBox.Services;
using Windows.Storage.Pickers;

namespace LogiBoardToolBox.Controls;

public sealed partial class AutoSwitchPanel : UserControl
{
    public ForegroundProfileSwitcher AutoSwitch { get; } = ForegroundProfileSwitcher.Instance;
    public AutoSwitchPanel() => InitializeComponent();

    private static ushort SuggestedSector() => App.MouseWorkspace.SelectedConfiguration is { Onboard: true } current ? current.Sector : (ushort)1;

    private void AddEmpty_Click(object sender, RoutedEventArgs e) => AutoSwitch.Rules.Add(new() { Sector = SuggestedSector() });

    private void DeleteRule_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is AutoSwitchRuleItem item) AutoSwitch.Rules.Remove(item);
    }

    private async void BrowseExe_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker(); picker.FileTypeFilter.Add(".exe");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));
        var file = await picker.PickSingleFileAsync();
        if (file is not null) AutoSwitch.Rules.Add(new() { Match = file.Path, Sector = SuggestedSector() });
    }

    private async void AddRunning_Click(object sender, RoutedEventArgs e)
    {
        var processes = ForegroundProfileSwitcher.ListWindowedProcesses();
        var list = new ListView { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 420 };
        foreach (var (name, exe) in processes) list.Items.Add(new ListViewItem { Content = exe is null ? name : $"{name}    {exe}" });
        var byPath = new CheckBox { Content = "按完整 exe 路径匹配（否则按进程名）" };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ElementTheme.Dark, Title = "选择运行中的程序", PrimaryButtonText = "添加", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Primary,
            Content = new StackPanel { Spacing = 8, Children = { list, byPath } }
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || list.SelectedIndex < 0) return;
        var (picked, path) = processes[list.SelectedIndex];
        AutoSwitch.Rules.Add(new() { Match = byPath.IsChecked == true && path is not null ? path : picked, Sector = SuggestedSector() });
    }
}
