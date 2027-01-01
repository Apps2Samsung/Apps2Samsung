using Apps2Samsung.Design;

namespace Apps2Samsung.Tests.Design;

/// <summary>The widths of the desktop window's panes and their draggable dividers (#1334).</summary>
public class PaneWidthsTests
{
    private static double Sidebar(double? wanted, double window) => PaneWidths.Fit(
        wanted, PaneWidths.SidebarDefault, PaneWidths.SidebarMin, PaneWidths.SidebarMax, window, PaneWidths.ContentMin);

    private static double SettingsList(double? wanted, double content) => PaneWidths.Fit(
        wanted, PaneWidths.SettingsListDefault, PaneWidths.SettingsListMin, PaneWidths.SettingsListMax, content, PaneWidths.SettingsPageMin);

    [Fact]
    public void WithoutAChoiceAPaneHasItsDefault()
    {
        Assert.Equal(232, Sidebar(null, 960));
        Assert.Equal(264, SettingsList(null, 960 - 232 - PaneWidths.Divider));
    }

    [Fact]
    public void AChosenWidthIsKeptWithinTheLimits()
    {
        Assert.Equal(300, Sidebar(300, 1400));
        Assert.Equal(PaneWidths.SidebarMin, Sidebar(40, 1400));
        Assert.Equal(PaneWidths.SidebarMax, Sidebar(900, 1400));
        Assert.Equal(PaneWidths.SettingsListMax, SettingsList(900, 1400));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(0d)]
    [InlineData(-12d)]
    public void AWidthThatCannotBeOneFallsBackToTheDefault(double stored)
    {
        Assert.Equal(PaneWidths.SidebarDefault, Sidebar(stored, 1400));
    }

    [Fact]
    public void ANarrowWindowTakesFromThePaneAndLeavesTheRestItsMinimum()
    {
        // 780 wide: a sidebar dragged to its widest gives way until the content has its minimum.
        var sidebar = Sidebar(PaneWidths.SidebarMax, 780);
        Assert.Equal(780 - PaneWidths.Divider - PaneWidths.ContentMin, sidebar);

        var content = 780 - sidebar - PaneWidths.Divider;
        var list = SettingsList(PaneWidths.SettingsListMax, content);
        Assert.Equal(PaneWidths.SettingsListMin, list);
        Assert.True(content - list - PaneWidths.Divider >= PaneWidths.SettingsPageMin);
    }

    [Fact]
    public void TheMinimumWinsInAWindowTooSmallForBoth()
    {
        Assert.Equal(PaneWidths.SidebarMin, Sidebar(300, 400));
    }

    [Fact]
    public void BeforeTheFirstLayoutOnlyThePanesOwnLimitsCount()
    {
        Assert.Equal(340, Sidebar(340, 0));
    }

    [Fact]
    public void TheSmallestMainWindowFitsEveryPaneAtItsMinimumAndTheDefaultsToo()
    {
        const double mainWindowMinWidth = 780;   // MainWindow.axaml
        Assert.True(PaneWidths.SmallestWindow <= mainWindowMinWidth);

        // Nobody who leaves the dividers alone sees a pane change at the smallest window.
        var sidebar = Sidebar(null, mainWindowMinWidth);
        Assert.Equal(PaneWidths.SidebarDefault, sidebar);
        Assert.Equal(PaneWidths.SettingsListDefault, SettingsList(null, mainWindowMinWidth - sidebar - PaneWidths.Divider));
    }
}
