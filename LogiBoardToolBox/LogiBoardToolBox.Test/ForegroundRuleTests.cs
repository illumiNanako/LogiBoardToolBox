using LogiBoardToolBox.Core.Automation;
using XFEExtension.NetCore.XUnit.Assertions;
using XFEExtension.NetCore.XUnit.Attributes;

namespace LogiBoardToolBox.Test;

[TestFixture]
public class ForegroundRuleTests
{
    private static ForegroundRule R(string match, ushort sector, bool enabled = true) => new() { Match = match, Sector = sector, Enabled = enabled };

    [Test]
    public void ProcessNameMatchIgnoresCaseAndExeSuffix()
    {
        var rules = new[] { R("Photoshop.exe", 2) };
        Assert.Equal((ushort)2, ForegroundRuleMatcher.Resolve(rules, "photoshop", @"C:\Adobe\Photoshop.exe", 0));
        Assert.Equal((ushort)2, ForegroundRuleMatcher.Resolve([R("PHOTOSHOP", 2)], "Photoshop", null, 0));
        Assert.Equal((ushort)2, ForegroundRuleMatcher.Resolve([R("photoshop", 2)], null, @"C:\Adobe\Photoshop.exe", 0));
    }

    [Test]
    public void NoMatchFallsBackToDefaultOrNull()
    {
        var rules = new[] { R("blender", 3) };
        Assert.Equal((ushort)1, ForegroundRuleMatcher.Resolve(rules, "notepad", @"C:\Windows\notepad.exe", 1));
        Assert.Equal(ForegroundRuleMatcher.SoftwareMode, ForegroundRuleMatcher.Resolve(rules, "notepad", @"C:\Windows\notepad.exe", 0));
        Assert.Equal(ForegroundRuleMatcher.SoftwareMode, ForegroundRuleMatcher.Resolve(rules, null, null, 0));
    }

    [Test]
    public void PathRulesBeatNameRulesAndFolderPrefixWorks()
    {
        var rules = new[] { R("code", 2), R(@"C:\Tools\Code.exe", 4), R(@"D:/Games/", 5) };
        Assert.Equal((ushort)4, ForegroundRuleMatcher.Resolve(rules, "Code", @"c:\tools\code.exe", 0));
        Assert.Equal((ushort)2, ForegroundRuleMatcher.Resolve(rules, "Code", @"C:\Other\Code.exe", 0));
        Assert.Equal((ushort)5, ForegroundRuleMatcher.Resolve(rules, "game", @"D:\Games\X\game.exe", 0));
        Assert.Equal(ForegroundRuleMatcher.SoftwareMode, ForegroundRuleMatcher.Resolve(rules, "game", @"D:\GamesOld\game.exe", 0));
        Assert.Equal(ForegroundRuleMatcher.SoftwareMode, ForegroundRuleMatcher.Resolve([R(@"C:\a\b.exe", 3)], "b", null, 0));
    }

    [Test]
    public void DisabledAndEmptyRulesAreIgnoredAndFirstWins()
    {
        var rules = new[] { R("", 4), R("blender", 2, false), R("blender", 3), R("blender", 5) };
        Assert.Equal((ushort)3, ForegroundRuleMatcher.Resolve(rules, "blender", null, 1));
        Assert.Equal(ForegroundRuleMatcher.SoftwareMode, ForegroundRuleMatcher.Resolve([R("vrchat", 0)], "VRChat", null, 4));
    }

    [Test]
    public void NeedsSwitchSkipsWhenSlotAlreadyActive()
    {
        Assert.Equal(false, ForegroundRuleMatcher.NeedsSwitch(2, true, 2));
        Assert.Equal(true, ForegroundRuleMatcher.NeedsSwitch(2, true, 1));
        Assert.Equal(true, ForegroundRuleMatcher.NeedsSwitch(2, false, 2));
        Assert.Equal(true, ForegroundRuleMatcher.NeedsSwitch(0, true, 1));
        Assert.Equal(false, ForegroundRuleMatcher.NeedsSwitch(0, false, 1));
    }
}

[TestFixture]
public class KeyDisplayTests
{
    [Test]
    public void SymbolKeysDisplayAsSymbols()
    {
        Assert.Equal(",", LogiBoardToolBox.Core.Macros.HidKeys.ToDisplay("Comma"));
        Assert.Equal("Ctrl+/", LogiBoardToolBox.Core.Macros.HidKeys.ToDisplay("Ctrl+Slash"));
        Assert.Equal("Num 5", LogiBoardToolBox.Core.Macros.HidKeys.ToDisplay("Numpad5"));
        Assert.Equal("Ctrl+C", LogiBoardToolBox.Core.Macros.HidKeys.ToDisplay("Ctrl+C"));
        Assert.Equal(";", LogiBoardToolBox.Core.Onboard.ButtonBinding.DescribeForDisplay(Convert.FromHexString("80020033")));
    }
}

[TestFixture]
public class BatteryVoltageTests
{
    [Test]
    public void EstimatesPercentFromVoltageCurve()
    {
        Assert.Equal(100, LogiBoardToolBox.Core.HidPlusPlus.DeviceStatusReader.EstimatePercent(4200));
        Assert.Equal(80, LogiBoardToolBox.Core.HidPlusPlus.DeviceStatusReader.EstimatePercent(3989));
        Assert.Equal(55, LogiBoardToolBox.Core.HidPlusPlus.DeviceStatusReader.EstimatePercent(3835));
        Assert.Equal(0, LogiBoardToolBox.Core.HidPlusPlus.DeviceStatusReader.EstimatePercent(3400));
    }

    [Test]
    public void DecodesVoltageReplyAndChargeFlags()
    {
        var (mv, percent, charging) = LogiBoardToolBox.Core.HidPlusPlus.DeviceStatusReader.DecodeVoltage([0x0F, 0x95, 0x00, 0, 0, 0]);
        Assert.Equal(3989, mv); Assert.Equal(80, percent); Assert.Equal((byte)0, charging);
        Assert.Equal((byte)1, LogiBoardToolBox.Core.HidPlusPlus.DeviceStatusReader.DecodeVoltage([0x10, 0x00, 0x80]).Charging);
        Assert.Equal((byte)3, LogiBoardToolBox.Core.HidPlusPlus.DeviceStatusReader.DecodeVoltage([0x10, 0x00, 0x81]).Charging);
    }
}

[TestFixture]
public class SoftwarePresetTargetTests
{
    [Test]
    public void SoftwarePresetTargetsRoundTripAndStayApartFromOnboardSlots()
    {
        Assert.Equal(ForegroundRuleMatcher.SoftwareMode, ForegroundRuleMatcher.SoftwareTarget(1));
        Assert.Equal((ushort)258, ForegroundRuleMatcher.SoftwareTarget(2));
        Assert.Equal(2, ForegroundRuleMatcher.SoftwarePreset(258));
        Assert.Equal(1, ForegroundRuleMatcher.SoftwarePreset(0));
        Assert.True(ForegroundRuleMatcher.IsSoftwareTarget(0));
        Assert.True(ForegroundRuleMatcher.IsSoftwareTarget(258));
        Assert.False(ForegroundRuleMatcher.IsSoftwareTarget(5));
        Assert.Equal((ushort)258, ForegroundRuleMatcher.Resolve([new ForegroundRule { Match = "game", Sector = 258 }], "game", null, 0));
    }
}
