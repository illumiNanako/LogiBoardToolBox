using LogiBoardToolBox.Core.Onboard;

namespace LogiBoardToolBox.ViewModels;

public partial class MainPageViewModel
{
    public MacroUsage? GetMacroUsage()
    {
        if (snapshot is null) return null;
        try { return MacroAllocator.MeasureUsage(snapshot); }
        catch (Exception error) { Core.Diagnostics.DiagnosticLog.Record("profiles", "macro usage failed", error: error); return null; }
    }
}
