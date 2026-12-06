# A sixel is encoded once for each cut, and handed to the driver ready

ADR-0022 took Kitty terminals off Terminal.Gui's `ImageView`. Everywhere else — Windows Terminal, iTerm2, WezTerm,
anything inside tmux — a picture is still drawn through a box, and almost always as sixel. Sixel cannot move an image
already on screen, so every scroll step sends each visible picture again. That much is the protocol. Measuring what a
step cost showed that most of it was not (#292, slice 3).

**What a step cost, and why.** Headless, Release, a 120×50 terminal, a feed of busy photographs at the size
`PictureDecoder` holds them, one wheel notch at a time:

| Per notch | Median | Worst | Sent |
|---|---|---|---|
| Before | 104 ms | 220 ms | ~590 KB |
| After, notches 16 ms apart over new rows | 27–44 ms | 83–137 ms | ~590 KB |
| After, notches back to back over new rows | 26–34 ms | 52–87 ms | ~590 KB |
| After, back over rows already drawn | 23–28 ms | 82–152 ms | ~590 KB |

Each "after" row is the spread over several runs on one machine, an Apple Silicon laptop, with the palette below in
place; the worst case is noisy. Before the palette was fixed the same runs were ~25–30 ms and ~500 KB. A palette that
actually covers the picture uses more of its colours, which costs bytes, and the right colours are worth them.

A frame with no pictures on it costs ~23 ms, so a step over pictures now costs about what a step over text does, plus
the sending. Back to back is a fast flick, where the cuts encoded ahead are not ready in time and some are encoded on
the frame; the time spent encoding ahead is off the UI thread and is not in these numbers. The photographs are
853×640, the size the decoder holds a 1200×900 one at, so "before" is not the ~235 ms #287 measured with three photos
on another page. What headless cannot see at all is the terminal parsing and drawing the ~500 KB it is still sent each
step, which on Windows Terminal may well be most of what a reader feels. The measurement is `ScrollMeasure`, skipped unless `WOOLY_MEASURE=1`, so it can be run again on any
machine; its remarks give the command. Windows Terminal has not been measured yet. It is the terminal this is for, and a
manual check there is owed.

Two things inside Terminal.Gui made up the difference:

- `ImageView` throws its scaled and encoded picture away whenever its frame changes (`OnFrameChanged`), and a scroll
  changes every box's frame on every step. So every visible picture was scaled and encoded again, whole, on the UI
  thread, every step.
- A box straddling the top or bottom of the page is cut by the driver, which encodes the cut again on every frame.

**A picture is scaled to its box once, and each cut of it encoded once and kept.** `SixelPictures` holds the picture
at its box's size in pixels, and a sixel for each cut drawn — the rows of the box on the page and the columns that fit
— keyed by the picture, the box, the cell, the cut and the colours. Scrolling back over a cut is free. 32 cuts are kept,
the one used longest ago going first. A cut holds its pixels as well as its sixel, a megabyte or so for a photograph
across a wide page, so the bound is memory; every cut on the page is used again each frame, so it is never the one
let go of.

**A box is framed to the part of it on the page.** `PaintedView` frames a straddling box to the rows still on it and
asks for that cut, so the driver is handed exactly what it draws and never cuts anything itself.

**`PictureView` hands the driver its sixel ready, and draws nothing of `ImageView`'s.** It stays an `ImageView`
because the driver keeps a raster image from one frame to the next only where an image view showing something claims
it, and that claim (`CollectActiveRasterImageIds`) is internal to the library. So `PictureView` keeps `Image` set,
which is the claim, and overrides the draw: it paints the cells under it as the picture's (no background at all, which
is how the driver knows to leave them) and adds a `RasterImageCommand` under the image view's own id with the pixels
and the encoded sixel. On a terminal drawing Kitty through a box none of this applies: there the image view draws the
whole box as before, because its Kitty path sends the picture once and places a crop of it as the box moves, which is
already what this does for sixel and cheaper. This leans on two things Terminal.Gui does not promise — the id's shape,
`ImageView_{hash}`, and an encoded sixel being used as is where the cut is the whole destination — so an upgrade of
the library is a reason to run the smoke test and the measurement again.

**A sixel's palette is chosen from the whole picture.** The first look at this in WezTerm drew the shapes right and
the colours wrong: a dark green sign in a pale illustration came out salmon. Terminal.Gui's palette builder
(`PopularityPaletteWithThreshold`) merges colours in the order it meets them — a column at a time from the left edge —
and stops at the first 64. A photograph has 64 colours in its first column or two, so the palette was the left edge's,
and anything only further right was drawn in the nearest of those. `ImageView` used the same builder, so every sixel
terminal had this before this change too. `SixelPalette` replaces it with ImageSharp's Wu quantizer over the whole
picture: on two photographs the mean colour error fell from 14 and 31 to 6 and 7, at about the same cost to encode.
The palette is built per cut (and is 256 colours now, below), so a cut is drawn in its own colours.
`Media/SixelPalette.cs` joins the colour scan's list, since a palette is the photograph's colours.

**A cut a scroll is about to want is encoded ahead, off the UI thread.** A box at the edge of the page is cut a row
differently on every step, and encoding that cut on the frame that wanted it was most of what was left once nothing was
encoded twice. An encode takes longer than the gap between two notches of a trackpad, so a row ahead is not enough:
`PaintedView` prepares the cuts four rows ahead the way the page is moving, and one row the other way. A cut asked for
while it is still being prepared is waited for, not encoded twice.

**Notches are already drawn at most once a frame.** Terminal.Gui drains the whole input queue before it draws, and a
notch only moves the page's offset and asks for a redraw. Notches arriving during a slow frame are therefore added up
and drawn by the next one, and a fast flick never queues behind slow frames. That is pinned by a test, not built.

**A box draws through Kitty before sixel, on any terminal that speaks both.** This reverses story 49 and ADR-0016,
and `RasterProtocol.PreferSixel`, which set Kitty aside on a terminal reporting both, is gone. In WezTerm, which answers
both and so drew sixel, scrolling past pictures was choppy even with everything above: sixel resends every picture on
the page on every step. Through a box, Terminal.Gui's image view sends a Kitty picture once and only places a crop of it
again as it moves. Measured the same way:

| Per notch, through a box | Median | Worst | Sent |
|---|---|---|---|
| Sixel | ~26 ms | 55–105 ms | ~590 KB every notch |
| Kitty | 18–23 ms | 39–61 ms | 114–209 KB on average: placements, and a picture once as it arrives |

#287 measured 11 MB a notch for Kitty through `ImageView`; Terminal.Gui's image view (2.4.17, and still 2.5.0) sends a
picture once and crops it by placement, so that no longer holds. **In practice this rung is never reached, though.**
Terminal.Gui says a terminal speaks Kitty only where its environment names kitty or Ghostty
(`KittyGraphicsSupportDetector` asks the terminal nothing), and those two draw placeholders. WezTerm is never told it
speaks Kitty, so it draws sixel, and dropping `PreferSixel` changed nothing there. Asking the terminal itself needs
Terminal.Gui to read the reply, and this record first said it would arrive as keys. 2.5.0 does read it: fed through its
`AnsiInputProcessor`, an `OK` reply is caught by an expected response ending in `OK`, and the `ESC \` that closes it is
swallowed. An error reply is not caught, and a few of its letters still arrive as keys. The order is a rule about
protocols, not about any one terminal, and it is also the order `ImageView` tries them in, so the picture `PaintedView`
encodes for and the one the driver draws cannot disagree. Kitty is also drawn in full colour, which sixel cannot be.

**A sixel is 256 colours, the most it allows, and is quantized before it is encoded.** At 64, the cap Terminal.Gui's
image view uses, a photograph's smooth gradients broke into patches in WezTerm, with the palette right and too few of
them. `SixelPalette` now quantizes the picture itself with ImageSharp's Wu quantizer, which leaves every pixel a palette
colour exactly, so Terminal.Gui's encoder finds each one in a dictionary rather than searching the palette for the
nearest. That makes the colour count nearly free on this side; what it costs is bytes, which the terminal parses on
every step. Over new rows, a notch every 16 ms:

| Sixel | Sent per notch | Look, on a blurred photograph |
|---|---|---|
| 64 colours | ~600 KB | Patches |
| 64, dithered (Bayer 8×8) | ~730 KB | Smooth, grainy, a little washed out |
| 128 | ~800 KB | Some banding |
| 256 | ~1 MB | Close to the original |

256 was chosen by eye in WezTerm, undithered. Scrolling there is still choppier than through placeholders, and turning
a page quickly is choppier still: a page lands on cuts nothing encoded ahead, and every picture on it is ~1 MB the
terminal must take in. Encoding the whole of every box within a screen of the page ahead was tried for that and did
not help. It competed with the frame for the processor and churned the kept cuts, and the median page stayed at
70–110 ms. **This is as far as sixel goes.** It cannot move an image, so a terminal that draws only sixel will scroll
pictures less smoothly than one drawing placeholders, however its frames are made.

**Findings for the levers left alone:**

- **Windows Terminal still has no Kitty graphics.** It draws sixel only. Kitty support is an open request
  (microsoft/terminal#8389) that its developers have been experimenting with. So this path, not placeholders, is the
  one Windows readers get.
- **Synchronized output (DEC mode 2026)** would not make sixel cheaper, but it could stop text landing a moment ahead of
  its picture. Windows Terminal added it in Preview 1.25 (its release notes), and recent iTerm2 builds report it, though
  iTerm2 3.4 answers that it is permanently off. Terminal.Gui (2.4.17, and still 2.5.0) never emits it, and has no hook
  around the write of a frame: `LayoutAndDrawComplete` fires after it, and nothing fires before it. Wrapping frames
  would mean writing the mode on from inside a view's draw and off from that event. That is fragile enough to want a
  terminal to try it on, and it is left for a follow-up.

## Amendment: a frame is written whole, and a picture covers its cells (#342)

"This is as far as sixel goes" was about the protocol, and it stands: every step sends every picture again. What
remained choppy in WezTerm was less the bytes than how they landed, and two things changed that.

**A frame with pictures in it is synchronized output (DEC mode 2026).** A terminal painting part way through a frame
showed an avatar directly under a rule a moment before the rule — the tear the findings above expected this mode to
cure, and it did. Terminal.Gui 2.5 still writes a frame with nothing either side of it and keeps the ways to replace its
output internal; a spike that reached them by reflection proved the mode in WezTerm, and was thrown away.
`SynchronizedFrames` brackets the frame from public ground instead: `CSI ?2026h` is written as the content region starts
drawing — a frame cannot be written before it is drawn — and `CSI ?2026l` once `LayoutAndDrawComplete` says it is done,
which a probe's byte stream showed is after the frame is written. Were that to change, the frame would go out
unsynchronized, as before; and a block still open when the next pass of the main loop begins is closed there, which is
documented to come first. Terminals without the mode ignore both, and a loop that draws no content writes neither.

**A picture is laid on the page before it is encoded.** A sixel with transparent pixels lets the cells under it show
through, and those cells are left unwritten — that is how the driver knows they are the picture's — so an avatar with a
transparent background showed the text that had been there before the page moved. Transparent pixels are now blended
onto the theme's page where it names one, and otherwise onto the terminal's own background, which Terminal.Gui asks for
at startup (OSC 11) and every built-in theme draws on. Where neither is known they stay transparent, as before.

Kitty is untouched by either, through a box or as placeholders, beyond its frames being synchronized too.

**Rough while moving, sharp when still, was built and taken out.** The idea was that a reader does not study a picture
going past: encode each cut in fewer colours while the page moves, and redraw it sharp 150 ms after it stops. It took
three tries, judged by eye in WezTerm on a large monitor, and each was a worse trade than the last:

- Half the resolution and 64 colours sent 35–70% of a sharp cut's bytes on four 853×853 pictures. The softened
  pictures going past were plain to see.
- Full resolution and 64 colours sent 45–80%, and broke the haze, sky and neon glow of a rendered scene into bands.
- 128 colours sent 73–74% on scenes like that, with little banding left — about a fifth saved. Dithering was measured as
  a way to keep 64 and lose the bands, and breaks up the runs of one colour that sixel's encoding compresses, so a
  dithered 64 was 99–127% of sharp on those scenes.

At 128 a notch over the measurement's photographs sent ~800 KB against ~1,026 KB sharp. Scrolling on Windows Terminal
felt great with rough cuts at 128 and synchronized output together, and a fifth of the bytes was judged too little to
keep for a timer, a redraw on settling, two cuts of every picture and a larger cache; Windows Terminal without them is
the check still owed. Should sending ever be what a reader feels again, fewer colours
while moving is where to look, at no fewer than 128.

## Amendment: a sixel the terminal still shows is not sent again (map #372, review on Windows)

"Every step sends every picture again" was true of scrolling, and was also true of every frame that drew a picture's
box at all, moving or not. `PictureView` handed the driver its sixel marked dirty on every draw, so every frame that
redrew the content panel sent every picture on it again. Typing into the description editor redraws the panel a letter
at a time, for its `n / limit` counter, so each letter sent the picture above the field — up to ten rows of it, about
67 KB in the headless test against 1.6 KB for the letter and the counter. Typing the post sent each row's picture
under Media the same way. Windows Terminal draws sixel slowly enough that the author felt it as lag.

**A box now sends its sixel only where what the terminal shows of it could have changed.** Terminal.Gui keeps a raster
image under its id from frame to frame, writes it only while it is dirty, and never writes the blank cells a picture
claims, so one handed over clean stays on screen as it was. The box sends again where any of these is so:

- the driver no longer holds its image, or holds it not yet written — a resize drops every image, and a box hidden or
  released withdraws its own;
- the sixel, the cells or the parts of them it is let draw in have changed — a scroll, another cut, a view over it
  clipping it;
- the driver's buffer was cleared since, which it does, as a new array, for a resize, a forced redraw or a change of a
  top view's layout, after which nothing in the buffer says what the terminal shows — so a resume from suspend, which
  clears the screen this way, still gets its pictures back;
- a frame written since wrote anything into a cell the picture is let draw in. Asked once each frame is out
  (`LayoutAndDrawComplete`), since by the next draw the rows around the picture have been painted over what was there.

The guarantees above stand: a sixel is encoded once for each cut and handed over ready, and a scroll sends each picture
on the page again, which it must. Kitty through a box was never sent this way and is untouched. This leans further on
how Terminal.Gui 2.5 treats a clean raster image — kept, its cells left unwritten — so an upgrade of the library is one
more reason to run the smoke test.

## Amendment: custom emoji's cuts are kept apart (#527)

The 32 cuts above are every picture's but custom emoji's. A page holds dozens of those, and counted with the rest they
would let go of the cuts a photograph at the page's edge was encoded ahead for on every step, so they are kept apart, in
a cache of their own of 128 cuts (`SixelPictures.MostCustomEmojiHeld`, ADR-0035).

## Amendment: a picture is laid on what is behind its box, the band on a picked post (review of #522)

The amendment for #342 lays a sixel's transparent pixels on the page. But a picked post is drawn on the band from edge to
edge (#269), and Kitty's placeholders show the band through a picture there, so on sixel a custom emoji fitted into its
box (ADR-0035) showed page-coloured strips above and below it on the picked post, and an avatar with a transparent
background a page-coloured square. A picture is now laid on what is behind its box: the band where the row its box
starts on is picked, short of where that row's band stops, and the page anywhere else, each the theme's or the
terminal's as before (`Line.BandedAt`).

Which backdrop a cut was laid on is part of what names it, so picking a post would encode its pictures again on the band,
and the one it left again on the page the first time either is drawn there. A photograph has nothing to show through, and
a sixel cut of one across a wide page is the costly encode this ADR is about, so a cut names a backdrop only where its
picture has a pixel less than opaque or is fitted with room round it (`SixelPictures.KeyOf`): moving the pick encodes no
photograph or blur again, only the avatars and custom emoji that show through, each a few cells. Whether a picture is
opaque is worked out once for each picture, by reading its pixels the first time it is drawn.

## Amendment: a sixel's box picture is Kitty through a box's, and the backdrop is laid on each cut (#554)

Superseded: where the decision above says `SixelPictures` holds the picture at its box's size, and where the amendment
for #522 has the whole picture laid on its backdrop and so scaled once per box per backdrop. The picture at its box's
size is now held in `BoxPictures`, the one Kitty through a box is handed from (ADR-0025's amendment for #533), with
nothing laid under it: one instance, which `Placing` reaches through its `SixelPictures`, so whichever way is drawing,
a picture is scaled once for its box. Each cut is copied out of it and laid on its backdrop as it is copied
(`SixelPictures.Cropped`, sharing its rule for a pixel with `Laid`), which gives the very pixels laying the whole box
and cutting that did, since laying a pixel on a backdrop reads only that pixel. So moving the pick cuts and encodes a
see-through picture's cuts again for the band, as before, without scaling it again. Which cuts name a backdrop is
unchanged: an opaque photograph's never does, and is never laid on.

A frame asks `BoxPictures` for a cut's box picture even where the cut is held, drawn or prepared, since it keeps only
what a frame asked for: a box whose cuts were all held would otherwise lose its box picture, and the next step's new cut
scale it again. The cut's own work, elsewhere, fetches the box picture without asking for it — held, or waited on while
it is being prepared, or scaled there and then. The cuts are held as before, 32 and 128 for custom emoji's, the one
used longest ago going first; the hold, prepare, wait and settle steps of both caches are one `PreparedAhead`, which
takes a cut being prepared off its list only where it is still the one there. Measured with `ScrollMeasure` at 120×50,
medians over five runs before and after: sixel photographs 26.9 and 27.5 ms down a notch every 16 ms, 24.0 and 23.5 ms
down back to back, 17.5 and 16.1 ms up; sixel custom emoji 34.1 and 32.2, 23.3 and 23.1, 18.7 and 18.8 ms; Kitty
photographs in a box 17.5 and 17.6 ms down, 15.0 and 14.0 ms up — the same, within run-to-run noise.

## Amendment: a sixel wholly on the page is handed over under a clip of its own cells (scroll hitches over custom emoji)

"Handed to the driver ready" did not hold beside a custom emoji. Terminal.Gui takes the clip as it stands when a raster
image is added, and draws the image in one piece for each of the clip's rectangles it overlaps, encoding each piece on
the spot rather than sending the sixel it was handed. A custom emoji's 2×1 box, drawn before the avatar or photograph
beside it, takes its two cells out of the clip, and a clip is held as rectangles: the picture's rows then lie over two
of them though none of it is covered. So every avatar and photograph in a row with a custom emoji was cut in two and
encoded twice on the UI thread on every frame that sent it — measured over a scrolled feed of custom emoji, 808 pictures
encoded again by the driver, none without the emoji, and Terminal.Gui's encoder a fifth of the UI thread's time.

A picture whose cells the clip lets it draw in every one of is now handed over under a clip of just those cells
(`PictureView.ClipHandedUnder`), and goes out as the one sixel it was encoded as. One the clip does not wholly let draw
— a list hung over it, or anything else taking some of its cells — keeps the clip as it stands and is cut by the driver
as before, which is rare and lasts only while that is so.

## Amendment: the Kitty rung is reached by asking the terminal (#370)

The rung above was never reached because nothing asked. Now a terminal that `KnownTerminal` does not name for
placeholders is sent the protocol's own query at start-up (`KittyQuery`): a well-formed 1×1 picture with `a=q`. When
the `OK` arrives the driver is told the terminal takes Kitty graphics (`IDriver.SetKittyGraphicsSupport`), and a box
is drawn through Kitty from the next frame. No terminal is named: whatever answers gets the box path. WezTerm is the
first it helps; a terminal with Kitty graphics and no sixel, which drew no pictures at all, is another.

- **Nothing waits on the answer.** A box is sixel until the `OK` arrives, and stays sixel where none does.
- **The reply is expected of the parser directly, not queued as a request.** #370 planned `IDriver.QueueAnsiRequest`.
  Terminal.Gui's scheduler gives up on a queued request after a second and then swallows a late reply without calling
  anybody, which over a slow connection would lose the answer. A persistent expectation ending in `OK` is not given
  up on, and is taken down by the first answer.
- **The cell is the kernel's.** Terminal.Gui's image view sizes a box's picture by the resolution the driver holds, so
  the `OK` is taken at the cell `WindowSize` measured, then at the one the terminal answered for sixel, then 10×20. It
  is taken again when the screen changes size, which a change of font size does, and when sixel's answer arrives.
- **Terminal.Gui's own answer does not undo it.** Its detector reads the environment alone. On an unnamed terminal it
  says "not supported" during start-up, before the query is sent. Where the environment names kitty (inside tmux,
  say) it answers later, with a cell it worked out itself. Anything it sets after the terminal's `OK` is set back to
  the terminal's answer at the measured cell.
- **Only the query's own reply counts.** The parser matches on the ending alone, so the reply must also start with
  the picture number the query was sent under (`i=31`).
- **A terminal named for placeholders is not asked**, and the names that never get placeholders (Windows Terminal,
  WezTerm, Warp, a multiplexer) are unchanged: they are asked like any other, and draw a box either way.

`KittyQueryTests` feeds replies through Terminal.Gui 2.5.0's real input processor. An `OK` is caught whole and none
of it arrives as keys. The `ESC \` that closes it is held as the start of another sequence until the 50 ms escape
wait runs out, so a key read inside that wait is swallowed with it. An error reply turns nothing on; the spike found
that some of its letters arrive as keys, which is why the query is a well-formed one that a Kitty terminal has no
reason to refuse.
