using System.Windows;
using System.Windows.Input;

namespace DesktopClock.Tests;

public class WindowUtilTests
{
    [Theory]
    [InlineData(Key.Left, ModifierKeys.None, -1, 0)]
    [InlineData(Key.Right, ModifierKeys.None, 1, 0)]
    [InlineData(Key.Up, ModifierKeys.None, 0, -1)]
    [InlineData(Key.Down, ModifierKeys.None, 0, 1)]
    [InlineData(Key.Left, ModifierKeys.Shift, -10, 0)]
    [InlineData(Key.Right, ModifierKeys.Shift, 10, 0)]
    [InlineData(Key.Up, ModifierKeys.Shift, 0, -10)]
    [InlineData(Key.Down, ModifierKeys.Shift, 0, 10)]
    public void GetKeyboardNudge_ArrowKeys_MoveByStep(Key key, ModifierKeys modifiers, double expectedX, double expectedY)
    {
        var nudge = WindowUtil.GetKeyboardNudge(key, modifiers);

        Assert.Equal(expectedX, nudge.X);
        Assert.Equal(expectedY, nudge.Y);
    }

    [Theory]
    [InlineData(Key.Enter)]
    [InlineData(Key.A)]
    [InlineData(Key.Space)]
    public void GetKeyboardNudge_OtherKeys_DoNotMove(Key key)
    {
        var nudge = WindowUtil.GetKeyboardNudge(key, ModifierKeys.None);

        Assert.Equal(default, nudge);
    }

    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExAppWindow = 0x00040000;

    [Fact]
    public void GetWindowVisibilityExtendedStyle_HideFromAltTab_SetsToolWindowAndClearsAppWindow()
    {
        var style = WsExTransparent | WsExAppWindow;

        var updatedStyle = WindowUtil.GetWindowVisibilityExtendedStyle(
            style,
            showInTaskbar: true,
            hideFromAltTab: true);

        Assert.Equal(WsExTransparent | WsExToolWindow, updatedStyle);
    }

    [Fact]
    public void GetWindowVisibilityExtendedStyle_ShowInTaskbar_SetsAppWindowAndClearsToolWindow()
    {
        var style = WsExTransparent | WsExToolWindow;

        var updatedStyle = WindowUtil.GetWindowVisibilityExtendedStyle(
            style,
            showInTaskbar: true,
            hideFromAltTab: false);

        Assert.Equal(WsExTransparent | WsExAppWindow, updatedStyle);
    }

    [Fact]
    public void GetWindowVisibilityExtendedStyle_HideTaskbarWithoutHidingFromAltTab_ClearsBothFlags()
    {
        var style = WsExTransparent | WsExToolWindow | WsExAppWindow;

        var updatedStyle = WindowUtil.GetWindowVisibilityExtendedStyle(
            style,
            showInTaskbar: false,
            hideFromAltTab: false);

        Assert.Equal(WsExTransparent, updatedStyle);
    }

    // A laptop at 1920x1080 whose lid is closed while mirroring to a projector, which then runs alone at 1280x720.
    private static readonly Rect Laptop = new(0, 0, 1920, 1080);
    private static readonly Rect Projector = new(0, 0, 1280, 720);

    [Fact]
    public void GetAnchoredPosition_TopRightCorner_StaysInTopRightCorner()
    {
        var anchor = new WindowUtil.ScreenAnchor(new Rect(1600, 20, 300, 100), Laptop);

        var position = WindowUtil.GetAnchoredPosition(anchor, Projector, new Size(300, 100));

        Assert.Equal(new Point(960, 20), position);
    }

    [Fact]
    public void GetAnchoredPosition_BottomLeftCorner_StaysInBottomLeftCorner()
    {
        var anchor = new WindowUtil.ScreenAnchor(new Rect(10, 950, 300, 100), Laptop);

        var position = WindowUtil.GetAnchoredPosition(anchor, Projector, new Size(300, 100));

        Assert.Equal(new Point(10, 590), position);
    }

    [Fact]
    public void GetAnchoredPosition_SameMonitor_KeepsPosition()
    {
        var anchor = new WindowUtil.ScreenAnchor(new Rect(1600, 20, 300, 100), Laptop);

        var position = WindowUtil.GetAnchoredPosition(anchor, Laptop, new Size(300, 100));

        Assert.Equal(new Point(1600, 20), position);
    }

    [Fact]
    public void GetAnchoredPosition_LargerThanMonitor_StaysInsideFromTopLeft()
    {
        var anchor = new WindowUtil.ScreenAnchor(new Rect(100, 100, 1500, 800), Laptop);

        var position = WindowUtil.GetAnchoredPosition(anchor, Projector, new Size(1500, 800));

        Assert.Equal(new Point(0, 0), position);
    }

    [Fact]
    public void GetAnchoredPosition_MonitorWithOffset_UsesItsEdges()
    {
        // A second monitor to the right of the first, which becomes the only one.
        var anchor = new WindowUtil.ScreenAnchor(new Rect(1600, 20, 300, 100), Laptop);

        var position = WindowUtil.GetAnchoredPosition(anchor, new Rect(1920, 0, 1280, 720), new Size(300, 100));

        Assert.Equal(new Point(2880, 20), position);
    }
}
