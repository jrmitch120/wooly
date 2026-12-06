using System.Drawing;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Drivers;

namespace Wooly.Tui.Media;

/// <summary>
///     Asks the terminal itself whether it takes Kitty graphics, where its name does not already say how it draws, and
///     has a box drawn through Kitty once it says it does (#370, ADR-0023).
/// </summary>
/// <remarks>
///     Terminal.Gui decides this from the environment alone — a <c>KITTY_WINDOW_ID</c>, or a <c>TERM_PROGRAM</c> of
///     kitty or ghostty — and asks the terminal nothing, so a terminal that takes Kitty graphics under any other name
///     drew sixel, or nothing where it has no sixel. The protocol has a query of its own, answered <c>OK</c> by any
///     terminal that takes it and not at all by one that does not, so no terminal is named here.
///     <para>
///         Nothing waits on the answer. A box is drawn as the terminal's other answers have it — sixel, usually — until
///         an <c>OK</c> arrives, and for good where none does: the reply is expected for as long as it takes, since a
///         late one is still an answer and one that never comes costs nothing.
///     </para>
/// </remarks>
internal static class KittyQuery
{
    /// <summary>
    ///     The protocol's own query: a 1×1 picture of three bytes, which the terminal is asked whether it could load
    ///     and does not keep. Well-formed, because a terminal that takes Kitty graphics answers a malformed one with an
    ///     error, and Terminal.Gui lets some of an error's letters through as keys.
    /// </summary>
    private const string Question = "\u001b_Gi=31,s=1,v=1,a=q,t=d,f=24;AAAA\u001b\\";

    /// <summary>
    ///     What the reply ends in, before the <c>ESC \</c> that closes it — which Terminal.Gui's parser reads as the
    ///     start of something else and swallows.
    /// </summary>
    private const string AnswerEnding = "OK";

    /// <summary>Asks <paramref name="application" />'s terminal, unless it is named for placeholders.</summary>
    /// <remarks>
    ///     A terminal named for placeholders draws them from the first frame whatever it answers, so it is not asked.
    ///     Nor is a legacy console, which reads no escape sequences at all.
    ///     <para>
    ///         The reply is expected of Terminal.Gui's parser for as long as it takes, rather than queued as a request
    ///         (<c>IDriver.QueueAnsiRequest</c>): a request a second old is given up on, and a reply that comes after
    ///         that is swallowed without a word — over a slow connection, the very place Kitty saves most.
    ///     </para>
    /// </remarks>
    /// <param name="application">The running application, initialised.</param>
    /// <param name="placeholders">
    ///     Whether the terminal is known by name to draw Kitty's placeholders (<see cref="KnownTerminal" />).
    /// </param>
    /// <param name="measured">The cell as the kernel measured it, where it could (<see cref="WindowSize" />).</param>
    public static void Ask(IApplication application, bool placeholders, Func<CellSize?> measured)
    {
        if (placeholders || application.Driver is not { IsLegacyConsole: false } driver)
        {
            return;
        }

        var parser = driver.GetInputProcessor().GetParser();
        var answered = false;

        // Terminal.Gui's own detector sets what the environment told it, and may do so after the terminal has
        // answered: a no from it is not one from the terminal.
        driver.KittyGraphicsSupportChanged += (_, changed) =>
        {
            if (answered && changed.NewValue is not { IsSupported: true })
            {
                DrawThroughKitty();
            }
        };

        // A change of font size changes the cell, and the screen's size in cells with it. Terminal.Gui's image view
        // sizes a box's picture by the cell the driver holds, so it is told the new one.
        driver.SizeChanged += (_, _) =>
        {
            if (answered && driver.KittyGraphicsSupport?.Resolution != Cell(driver, measured))
            {
                DrawThroughKitty();
            }
        };

        parser.ExpectResponse(
            AnswerEnding,
            null,
            _ =>
            {
                // Asked once and answered once: nothing else ending this way is taken for an answer afterwards.
                parser.StopExpecting(AnswerEnding, null, persistent: true);

                answered = true;
                DrawThroughKitty();

                // Whatever is on screen was drawn the other way, and nothing else says to draw it again.
                application.TopRunnableView?.SetNeedsDraw();
            },
            null,
            persistent: true);

        driver.WriteRaw(Question);

        void DrawThroughKitty() => driver.SetKittyGraphicsSupport(
            new KittyGraphicsSupportResult { IsSupported = true, Resolution = Cell(driver, measured) });
    }

    /// <summary>
    ///     The cell a box's picture is sized by: the one the kernel measured, which is the real one, then the one the
    ///     terminal answered for sixel, then the 10×20 Terminal.Gui falls back to itself.
    /// </summary>
    private static Size Cell(IDriver driver, Func<CellSize?> measured) =>
        measured() is { } cell ? new Size(cell.Width, cell.Height)
        : driver.SixelSupport is { IsSupported: true, Resolution: { Width: > 0, Height: > 0 } resolution } ? resolution
        : new KittyGraphicsSupportResult().Resolution;
}
