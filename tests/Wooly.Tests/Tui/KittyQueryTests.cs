using System.Drawing;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Wooly.Tui.Media;

namespace Wooly.Tests.Tui;

/// <summary>
///     A terminal not known by name is asked whether it takes Kitty graphics, and draws through a Kitty box once it
///     says it does (#370) — its answer read in as the running TUI reads one, by Terminal.Gui's own input parser.
/// </summary>
public class KittyQueryTests
{
    private const string Ok = "\u001b_Gi=31;OK\u001b\\";

    private static readonly CellSize Measured = new(17, 39);

    [Fact]
    public void ATerminalAnsweringOkDrawsThroughAKittyBox()
    {
        using var application = Asked();

        Read(application, Ok);

        Assert.True(application.Driver!.KittyGraphicsSupport?.IsSupported);
        Assert.Equal(PictureWay.Kitty, Raster.Of(application.Driver, placeholders: false, () => Measured).Way);
    }

    /// <summary>The query is a whole one: a 1×1 picture the terminal is asked about and told not to keep.</summary>
    [Fact]
    public void TheQuestionIsTheProtocolsOwnQuery()
    {
        using var application = Asked();

        Assert.Contains(
            "\u001b_Gi=31,s=1,v=1,a=q,t=d,f=24;AAAA\u001b\\",
            application.Driver!.GetOutput().GetLastOutput(),
            StringComparison.Ordinal);
    }

    /// <summary>
    ///     At the cell the kernel measured, which is the real one: Terminal.Gui's image view sizes a box's picture by
    ///     the resolution the driver holds.
    /// </summary>
    [Fact]
    public void AnOkIsTakenAtTheMeasuredCell()
    {
        using var application = Asked();

        Read(application, Ok);

        Assert.Equal(new Size(17, 39), application.Driver!.KittyGraphicsSupport!.Resolution);
    }

    /// <summary>Sixel's answer takes the terminal more round trips, so it usually comes after the <c>OK</c>.</summary>
    [Fact]
    public void AnOkIsTakenAgainAtSixelsCellOnceThatIsAnswered()
    {
        using var application = Asked(measured: () => null);

        Read(application, Ok);
        application.Driver!.SetSixelSupport(
            new SixelSupportResult { IsSupported = true, Resolution = new Size(9, 18) });

        Assert.Equal(new Size(9, 18), application.Driver.KittyGraphicsSupport!.Resolution);
    }

    /// <summary>
    ///     A change of font size changes the cell and the screen's size with it, and a box's picture is sized by the
    ///     cell the driver holds — so it is told the new one.
    /// </summary>
    [Fact]
    public void AnOkIsTakenAgainAtTheCellMeasuredAfterTheScreenChangesSize()
    {
        var cell = Measured;
        using var application = Asked(measured: () => cell);

        Read(application, Ok);
        cell = new CellSize(20, 45);
        application.Driver!.SetScreenSize(68, 20);

        Assert.Equal(new Size(20, 45), application.Driver.KittyGraphicsSupport!.Resolution);
    }

    /// <summary>A screen that changes size before any answer changes nothing: there is nothing to take again.</summary>
    [Fact]
    public void AScreenChangingSizeBeforeAnAnswerDrawsAsItDid()
    {
        using var application = Asked();

        application.Driver!.SetScreenSize(68, 20);

        Assert.NotEqual(true, application.Driver.KittyGraphicsSupport?.IsSupported);
    }

    /// <summary>Where the kernel measures nothing — Windows — at the cell the terminal answered for sixel.</summary>
    [Fact]
    public void AnOkIsTakenAtSixelsCellWhereNoneWasMeasured()
    {
        using var application = Asked(measured: () => null);
        application.Driver!.SetSixelSupport(
            new SixelSupportResult { IsSupported = true, Resolution = new Size(9, 18) });

        Read(application, Ok);

        Assert.Equal(new Size(9, 18), application.Driver.KittyGraphicsSupport!.Resolution);
    }

    /// <summary>
    ///     None of an <c>OK</c> arrives as keys. Terminal.Gui holds the <c>ESC \</c> that closes it as the start of
    ///     something else, until its wait for the rest of an escape sequence runs out (50 ms); a key read after that is
    ///     the reader's own.
    /// </summary>
    [Fact]
    public async Task AnOkReachesNobodyAsKeys()
    {
        using var application = Asked();
        var keys = Keys(application);

        Read(application, Ok);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Read(application, string.Empty);
        Read(application, "x");

        Assert.Equal([Key.X], keys);
    }

    /// <summary>
    ///     Terminal.Gui gives up on a queued request a second old, and swallows a reply that comes after that without
    ///     telling anybody — so the answer is not waited for as one, and there is nothing of it to give up on.
    /// </summary>
    [Fact]
    public void TheAnswerIsNotAQueuedRequestTerminalGuiCouldGiveUpOn()
    {
        using var application = Asked();

        Assert.False(application.Driver!.GetInputProcessor().GetParser().IsExpecting("OK", null));

        Read(application, Ok);

        Assert.True(application.Driver.KittyGraphicsSupport?.IsSupported);
    }

    /// <summary>Asked once, answered once: a later reply ending the same way is not an answer to anything.</summary>
    [Fact]
    public void ASecondOkChangesNothing()
    {
        using var application = Asked();
        var changes = 0;

        Read(application, Ok);
        application.Driver!.KittyGraphicsSupportChanged += (_, _) => changes++;
        Read(application, Ok);

        Assert.Equal(0, changes);
    }

    /// <summary>
    ///     The reply is expected by its ending, which other things share — alt-O then K typed fast, or another
    ///     protocol's reply. Only the query's own answer turns Kitty on.
    /// </summary>
    [Theory]
    [InlineData("\u001bOK")]
    [InlineData("\u001b_Gi=7;OK\u001b\\")]
    public void SomethingElseEndingInOkIsNotAnAnswer(string read)
    {
        using var application = Asked();

        Read(application, read);

        Assert.NotEqual(true, application.Driver!.KittyGraphicsSupport?.IsSupported);

        Read(application, Ok);

        Assert.True(application.Driver.KittyGraphicsSupport?.IsSupported);
    }

    /// <summary>
    ///     Where the environment names kitty, Terminal.Gui's detector answers late and with a cell it worked out
    ///     itself. The measured one is kept.
    /// </summary>
    [Fact]
    public void ALaterYesFromTerminalGuiDoesNotChangeTheCell()
    {
        using var application = Asked();

        Read(application, Ok);
        application.Driver!.SetKittyGraphicsSupport(
            new KittyGraphicsSupportResult { IsSupported = true, Resolution = new Size(10, 20) });

        Assert.Equal(new Size(17, 39), application.Driver.KittyGraphicsSupport!.Resolution);
    }

    /// <summary>
    ///     Terminal.Gui decides for itself, from the environment alone. A no from it is not one from the terminal.
    /// </summary>
    [Fact]
    public void ALaterNoFromTerminalGuiDoesNotUndoAnOk()
    {
        using var application = Asked();

        Read(application, Ok);
        application.Driver!.SetKittyGraphicsSupport(new KittyGraphicsSupportResult { IsSupported = false });

        Assert.True(application.Driver.KittyGraphicsSupport?.IsSupported);
        Assert.True(application.Driver.GetOutput().UseKittyGraphics);
        Assert.Equal(new Size(17, 39), application.Driver.KittyGraphicsSupport!.Resolution);
    }

    /// <summary>Sixel is drawn until an answer arrives, and for good where none does.</summary>
    [Fact]
    public void ATerminalThatHasNotAnsweredDrawsAsItDid()
    {
        using var application = Asked();
        application.Driver!.SetSixelSupport(new SixelSupportResult { IsSupported = true });

        application.Driver.SetKittyGraphicsSupport(new KittyGraphicsSupportResult { IsSupported = false });

        Assert.Equal(PictureWay.Sixel, Raster.Of(application.Driver, placeholders: false, () => Measured).Way);
    }

    /// <summary>
    ///     A well-formed query is not refused by a terminal that takes Kitty graphics, so an error is not an answer to
    ///     draw on. Terminal.Gui does not catch one whole either: some of its letters arrive as keys.
    /// </summary>
    [Fact]
    public void ATerminalAnsweringAnErrorDrawsAsItDid()
    {
        using var application = Asked();

        Read(application, "\u001b_Gi=31;ENOENT:No such image\u001b\\");

        Assert.NotEqual(true, application.Driver!.KittyGraphicsSupport?.IsSupported);
    }

    /// <summary>
    ///     A terminal known by name to draw placeholders is never asked: it draws them from the first frame, and an
    ///     answer would change nothing.
    /// </summary>
    [Fact]
    public void ATerminalNamedForPlaceholdersIsNotAsked()
    {
        using var application = Asked(placeholders: true);

        Assert.DoesNotContain("\u001b_G", application.Driver!.GetOutput().GetLastOutput(), StringComparison.Ordinal);

        Read(application, Ok);

        Assert.NotEqual(true, application.Driver.KittyGraphicsSupport?.IsSupported);
    }

    private static IApplication Asked(bool placeholders = false, Func<CellSize?>? measured = null)
    {
        var application = Application.Create();
        application.Init("ansi");

        KittyQuery.Ask(application, placeholders, measured ?? (() => Measured));

        return application;
    }

    private static List<Key> Keys(IApplication application)
    {
        var keys = new List<Key>();
        application.Keyboard.KeyDown += (_, key) => keys.Add(key);

        return keys;
    }

    /// <summary>What the terminal wrote, read in one pass of the loop.</summary>
    private static void Read(IApplication application, string written)
    {
        var input = (InputProcessorImpl<char>)application.Driver!.GetInputProcessor();

        foreach (var character in written)
        {
            input.InputQueue.Enqueue(character);
        }

        input.ProcessQueue();
    }
}
