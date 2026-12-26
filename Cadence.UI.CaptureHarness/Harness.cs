using System.Runtime.InteropServices.WindowsRuntime;
using Cadence.Capture;
using Cadence.Contracts;
using TaskStatus = Cadence.Contracts.TaskStatus;
using Cadence.DesignSystem.Colour;
using Cadence.DesignSystem.FirstRun;
using Cadence.DesignSystem.Geometry;
using Cadence.DesignSystem.Mark;
using Cadence.DesignSystem.Recap;
using Cadence.DesignSystem.Settings;
using Cadence.DesignSystem.Today;
using Cadence.DesignSystem.Type;
using Cadence.UI.Components;
using Cadence.UI.DesignSystem;
using Cadence.UI.Screens;
using Cadence.UI.Screens.Inbox;
using Cadence.UI.Screens.Insights;
using Cadence.UI.Screens.Log;
using Cadence.UI.Screens.Proof;
using Cadence.UI.Screens.Recap;
using Cadence.UI.Screens.FirstRun;
using Cadence.UI.Screens.Sheets;
using Cadence.UI.Screens.Settings;
using Cadence.UI.Screens.Today;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;

namespace Cadence.UI.CaptureHarness;

/// <summary>Draws every sheet, writes it to PNG, and refuses to call a blank or empty render a success.</summary>
internal static class Harness
{
    /// <summary>
    /// Exceptions that reached the dispatcher rather than a sheet's own try. Written from the application's unhandled handler,
    /// which runs on the UI thread, and read by the run loop, so it is locked.
    /// </summary>
    private static readonly List<string> Escaped = [];

    /// <summary>
    /// Records an exception the framework could not deliver to a sheet, and lets the run go on. Called from the application's
    /// unhandled handler, which sets Handled: a harness that stops at the first throw proves nothing about the sheets after it,
    /// and run 51546203692 stopped at sheet 94 of 224 with 130 never drawn.
    /// </summary>
    internal static void EscapedFromTheDispatcher(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var line = "harness: FAILED - an exception reached the dispatcher while a sheet was drawing: " +
                   $"{error.GetType().Name}: {error.Message}";
        lock (Escaped) Escaped.Add(line);
        Console.Error.WriteLine(line);
    }

    public static async Task<int> RunAsync(string output, IEnumerable<Sheet>? sheets = null)
    {
        Directory.CreateDirectory(output);
        var window = new Window { Title = "Cadence captures" };
        var host = new Grid();
        window.Content = host;
        window.Activate();

        var verdict = new List<string>();
        var exceptions = new List<string>();
        var proven = new List<string>();
        var failures = 0;

        // What each sheet actually drew, so a pair that is supposed to differ can be held to it. Mean brightness and a hash of the
        // pixels: a theme that was accepted and then ignored shows up as two names with one picture, which is what happened to the
        // first dark sheets - byte-identical to their light twins.
        var drawn = new Dictionary<string, Reading>(StringComparer.Ordinal);
        // The pixels themselves, so the near-duplicate pass at the end can count how far apart two sheets are. This is the
        // run's largest allocation by far - about 1.4 GB for 212 sheets - and it is the price of an exact count rather than
        // an estimate from a hash.
        var sheetPixels = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var sheetSizes = new Dictionary<string, (int Width, int Height)>(StringComparer.Ordinal);
        var notes = new List<string>();
        var sheetCount = 0;
        var names = new HashSet<string>(StringComparer.Ordinal);

        // One sheet, at one pixel scale. Its own try/catch: one bad sheet must not cost the others, and a failure here is
        // recorded with the whole exception so a run can be diagnosed from the artifact alone.
        async Task<int> Draw(Sheet sheet, string name, double scale)
        {
            // A sheet that recorded a failure anywhere - a pixel, a word, a name, an exception - must fail the run. Before this
            // existed, the tree checks added "FAILED" lines to verdict.txt and the run exited 0: 370 of them on one run, over a
            // green tick. A verdict that cannot fail the thing it describes is worse than no verdict.
            var failuresBefore = failures;
            sheetCount++;
            if (!names.Add(name))
            {
                // Two sheets with one name means one picture overwrites the other, so a sheet silently proves nothing.
                verdict.Add($"{name}: FAILED - a second sheet has this name, so one of the two pictures is lost");
                failures++;
            }

            try
            {
                var path = Path.Combine(output, name + ".png");
                var (root, width, height, pixels) = await Render(sheet, path, scale);
                var check = PixelCheck.Check(width, height, pixels);

                // The ink of an area: the mean brightness of its darkest tenth, in logical coordinates scaled like every other
                // box. Null when the area is not on the sheet, which the dimming check fails on rather than skips.
                double? Ink(int bx, int by, int bw, int bh)
                {
                    var left = Math.Max(0, (int)Math.Round(bx * scale));
                    var top = Math.Max(0, (int)Math.Round(by * scale));
                    var right = Math.Min(width - 1, (int)Math.Round((bx + bw) * scale));
                    var bottom = Math.Min(height - 1, (int)Math.Round((by + bh) * scale));
                    if (right <= left || bottom <= top) return null;
                    var values = new List<int>((right - left + 1) * (bottom - top + 1));
                    for (var y = top; y <= bottom; y++)
                    {
                        for (var x = left; x <= right; x++)
                        {
                            var at = (y * width + x) * 4;
                            values.Add((pixels[at + 2] * 299 + pixels[at + 1] * 587 + pixels[at] * 114) / 1000);
                        }
                    }
                    if (values.Count == 0) return null;
                    values.Sort();
                    var take = Math.Max(1, values.Count / 10);
                    var sum = 0;
                    for (var i = 0; i < take; i++) sum += values[i];
                    return (double)sum / take;
                }

                drawn[name] = new Reading(MeanBrightness(pixels), BodyBrightness(width, height, pixels), Hash(pixels));
                sheetPixels[name] = pixels;
                sheetSizes[name] = (width, height);

                // The sheet's own ground, at a corner: a capture taken without it is a black sheet whatever the theme says, which
                // is how the light empty states came out at a mean brightness of 1.0. Reported rather than failed, because a sheet
                // whose content reaches the corner legitimately differs there.
                // Rgba's channels are bytes. They were multiplied by 255 here, so the comparison was against 60,000-odd and the
                // check fired on 170 of 171 sheets including ones whose corner the ground check itself proved correct.
                var corner = (1 * width + 1) * 4;
                var ground = sheet.Background;
                var groundOff = Math.Max(
                    Math.Abs(pixels[corner + 2] - ground.R),
                    Math.Max(Math.Abs(pixels[corner + 1] - ground.G), Math.Abs(pixels[corner] - ground.B)));
                if (groundOff > 6)
                {
                    notes.Add($"{name}: the corner is not the sheet's ground (off by {groundOff}); the content may cover it, or the ground may be missing");
                }

                // The marks this sheet says are still marks: dark pixels inside a small circle. A dot covered by a filled shape passes
                // every check of the tree and of the words, so this is the only instrument for "the drawing is still there".
                foreach (var (mx, my, radius, atLeast) in sheet.Marks)
                {
                    var cx = (int)Math.Round(mx * scale);
                    var cy = (int)Math.Round(my * scale);
                    var r = (int)Math.Round(radius * scale);
                    var dark = 0;
                    for (var y = Math.Max(0, cy - r); y <= Math.Min(height - 1, cy + r); y++)
                    {
                        for (var x = Math.Max(0, cx - r); x <= Math.Min(width - 1, cx + r); x++)
                        {
                            var at = (y * width + x) * 4;
                            // Dark enough to be ink rather than a ground or a ribbon tone: the design's ink values are all below 90.
                            if (pixels[at + 2] < 90 && pixels[at + 1] < 90 && pixels[at] < 90) dark++;
                        }
                    }

                    if (dark < atLeast)
                    {
                        verdict.Add($"{name}: FAILED - the mark at {mx},{my} is not drawn: {dark} dark pixel(s) within {radius}, expected at least {atLeast}");
                        failures++;
                    }
                }

                // The colours this sheet says it draws, at the points it says they are at.
                foreach (var (px, py, hex) in sheet.Pixels)
                {
                    var x = (int)Math.Round(px * scale);
                    var y = (int)Math.Round(py * scale);
                    if (x < 0 || y < 0 || x >= width || y >= height)
                    {
                        verdict.Add($"{name}: FAILED - the point {px},{py} it should draw {hex} at is outside the {width}x{height} sheet");
                        failures++;
                        continue;
                    }

                    var at = (y * width + x) * 4;
                    var want = Convert.ToInt32(hex.TrimStart('#'), 16);
                    var got = (pixels[at + 2], pixels[at + 1], pixels[at]);
                    var (wr, wg, wb) = ((want >> 16) & 0xFF, (want >> 8) & 0xFF, want & 0xFF);
                    var off = Math.Max(Math.Abs(got.Item1 - wr), Math.Max(Math.Abs(got.Item2 - wg), Math.Abs(got.Item3 - wb)));
                    if (off > 6)
                    {
                        verdict.Add($"{name}: FAILED - {px},{py} is #{got.Item1:X2}{got.Item2:X2}{got.Item3:X2}, not {hex}");
                        Console.Error.WriteLine($"{name}: {px},{py} is #{got.Item1:X2}{got.Item2:X2}{got.Item3:X2}, not {hex}");
                        failures++;
                    }
                }
                // A white box where a drawing should be, and how to tell one from a figure that draws its own highlights white.
                //
                // The first version of this check counted pure white against a maximum and failed a picture that was right: the
                // figure draws its body in cream and its highlights in white, and 2,922 white pixels on a butter ground is a face.
                // The second version asked the area for its dominant colour and was too weak to fail a real box, because the area
                // was bigger than the figure and the ground still won. Both were measured against a box built in the same geometry:
                // the face has 22,205 pixels that are neither the ground nor white, and a box has 0.
                //
                // So the check counts what the drawing puts there. The area's own dominant colour is its ground, and everything that
                // is neither that nor white is drawn. A box cannot pass it, and a figure cannot fail it for having white eyes.
                foreach (var (bx, by, bw, bh, minDrawn, maxWhitePermille) in sheet.Figures)
                {
                    var left = Math.Max(0, (int)Math.Round(bx * scale));
                    var top = Math.Max(0, (int)Math.Round(by * scale));
                    var right = Math.Min(width - 1, (int)Math.Round((bx + bw) * scale));
                    var bottom = Math.Min(height - 1, (int)Math.Round((by + bh) * scale));
                    var counts = new Dictionary<int, int>();
                    var total = 0;
                    for (var y = top; y <= bottom; y++)
                    {
                        for (var x = left; x <= right; x++)
                        {
                            var at = (y * width + x) * 4;
                            var key = (pixels[at + 2] << 16) | (pixels[at + 1] << 8) | pixels[at];
                            counts[key] = counts.GetValueOrDefault(key) + 1;
                            total++;
                        }
                    }

                    if (total == 0) continue;
                    var areaGround = counts.OrderByDescending(pair => pair.Value).First().Key;
                    var drawn = 0;
                    var white = 0;
                    foreach (var (colour, count) in counts)
                    {
                        var isWhite = ((colour >> 16) & 0xFF) >= 250 && ((colour >> 8) & 0xFF) >= 250 && (colour & 0xFF) >= 250;
                        if (isWhite) white += count;
                        // Everything that is not the area's own ground is ink, white included. The recap story's tiles are drawn in
                        // the frame's ink, which is #FFFFFF on four of the five deep worlds, so counting white out of the floor made
                        // a band full of white tiles measure zero drawn pixels: the check could not see the thing it was added for.
                        // A box that covers the area still fails, because then the area's dominant colour is white itself and
                        // nothing is left that is not the ground.
                        if (colour != areaGround) drawn += count;
                        // When white is the dominant colour the "ground" this derived is white itself, so the count of what is drawn
                        // can read as a negative in a failure message. The verdict is right either way; the number reads oddly, and a
                        // failure message nobody can read is a failure message nobody acts on.
                    }

                    var whitePermille = white * 1000 / total;
                    if (drawn < 0) drawn = 0;
                    if (drawn < minDrawn)
                    {
                        verdict.Add($"{name}: FAILED - nothing is drawn in the figure's area {bx},{by} {bw}x{bh}: {drawn} pixel(s) " +
                            $"of its own colour, at least {minDrawn} expected, and {whitePermille} per mille of it is pure white. " +
                            "A drawing rasterised onto the wrong ground looks exactly like this");
                        Console.Error.WriteLine($"{name}: nothing drawn at {bx},{by}: {drawn} drawn, {whitePermille} per mille white");
                        failures++;
                    }
                    else if (whitePermille > maxWhitePermille)
                    {
                        verdict.Add($"{name}: FAILED - the figure's area {bx},{by} {bw}x{bh} is {whitePermille} per mille pure white, " +
                            $"at most {maxWhitePermille} allowed, so the ground is not the one the drawing was made on");
                        Console.Error.WriteLine($"{name}: too white at {bx},{by}: {whitePermille} per mille");
                        failures++;
                    }
                }

                // Whether a page reaches an area at all, asked against the page's own ground. The figure check above counts
                // pixels that are neither the area's dominant colour nor white, which is right for a drawing on a known ground
                // and wrong for a page: the plan card at the bottom of Today is white on a white page, so a band there measured
                // 957 per mille white and failed a picture that was right. This counts pixels that differ from the ground the
                // sheet declares, which is the question actually being asked - is anything drawn here - and no percentage
                // enters into it.
                foreach (var (gx, gy, gw, gh, minDifferent) in sheet.Differs)
                {
                    var left = Math.Max(0, (int)Math.Round(gx * scale));
                    var top = Math.Max(0, (int)Math.Round(gy * scale));
                    var right = Math.Min(width - 1, (int)Math.Round((gx + gw) * scale));
                    var bottom = Math.Min(height - 1, (int)Math.Round((gy + gh) * scale));
                    var different = 0;
                    for (var y = top; y <= bottom; y++)
                    {
                        for (var x = left; x <= right; x++)
                        {
                            var at = (y * width + x) * 4;
                            // Three counts of tolerance: a ground is a ground, and a card's edge is antialiased against it.
                            if (Math.Abs(pixels[at + 2] - sheet.Background.R) > 3 ||
                                Math.Abs(pixels[at + 1] - sheet.Background.G) > 3 ||
                                Math.Abs(pixels[at] - sheet.Background.B) > 3)
                            {
                                different++;
                            }
                        }
                    }
                    if (different < minDifferent)
                    {
                        verdict.Add($"{name}: FAILED - the area {gx},{gy} {gw}x{gh} holds {different} pixel(s) that are not the " +
                            $"page's ground {sheet.Background.ToHexRgb()}, and at least {minDifferent} expected: the page stops " +
                            "short of where its content runs");
                        Console.Error.WriteLine($"{name}: nothing but ground at {gx},{gy}: {different} different");
                        failures++;
                    }
                }

                // A dimmed thing, measured against the thing it is dimmer than. The measure is the mean of the darkest tenth
                // of each area - the ink - because a done row and an open row share their ground and differ only in the ink.
                foreach (var (dx1, dy1, dw1, dh1, dx2, dy2, dw2, dh2, minDelta) in sheet.Dimmer)
                {
                    var dim = Ink(dx1, dy1, dw1, dh1);
                    var bright = Ink(dx2, dy2, dw2, dh2);
                    if (dim is null || bright is null)
                    {
                        verdict.Add($"{name}: FAILED - the dimming check needs both areas inside the sheet, and " +
                            $"{dx1},{dy1} {dw1}x{dh1} or {dx2},{dy2} {dw2}x{dh2} is not");
                        Console.Error.WriteLine($"{name}: dimming area outside the sheet");
                        failures++;
                        continue;
                    }
                    if (dim.Value < bright.Value + minDelta)
                    {
                        verdict.Add($"{name}: FAILED - the area at {dx1},{dy1} is not dimmer than {dx2},{dy2}: its ink measures " +
                            $"{dim.Value:0.0} against {bright.Value:0.0}, and at least {minDelta} lighter was expected");
                        Console.Error.WriteLine($"{name}: not dimmer: {dim.Value:0.0} vs {bright.Value:0.0}");
                        failures++;
                    }
                }

                // The sheet's own width, against the width it declares. A designed width is a fact about the sheet's size, and
                // a builder that used the wrong one would otherwise pass every word and every pixel on it.
                if (sheet.DeclaredWidth is { } declared)
                {
                    var want = (int)Math.Round(declared * scale);
                    if (Math.Abs(width - want) > 1)
                    {
                        verdict.Add($"{name}: FAILED - the sheet is {width} pixels wide at {scale:0.##}x, so its content is " +
                            $"{width / scale:0.#} logical, and the row claims {declared}");
                        Console.Error.WriteLine($"{name}: width {width} at {scale:0.##}x, wanted {want}");
                        failures++;
                    }
                }

                CadenceTheme.Current.ForcedDark = null;
                CadenceTheme.Current.ForcedContrast = null;
                CadenceTheme.Current.Refresh();

                // What a person was being asked to check by eye, checked by the run instead.
                if (sheet.ChecksLayers)
                {
                    foreach (var failure in TreeCheck.LayerOrder(root))
                    {
                        Console.Error.WriteLine($"{name}: {failure}");
                        verdict.Add($"{name}: FAILED - {failure}");
                        failures++;
                    }
                }

                // UI-SET-13: the switch's size, measured on the sheet that draws it rather than read out of the control's own source.
                // A template or a row that stretches it draws something the Mac does not, and every other check on the sheet would pass.
                foreach (var failure in SwitchSizes(root))
                {
                    Console.Error.WriteLine($"{name}: {failure}");
                    verdict.Add($"{name}: FAILED - {failure}");
                    failures++;
                }

                var tree = TreeCheck.Check(root, sheet.Expected, sheet.Words, sheet.Forbidden, sheet.Absences, sheet.Usable, sheet.Ordered, sheet.Placements);
                foreach (var failure in tree.Failures)
                {
                    Console.Error.WriteLine($"{name}: {failure}");
                    verdict.Add($"{name}: FAILED - {failure}");
                    failures++;
                }

                foreach (var warning in tree.Warnings) notes.Add($"{name}: {warning}");

                // A sheet that drew and passed every check proves the rows it names, and says so in a file the ledger can read.
                if (tree.Failures.Count == 0 && check.Passed)
                {
                    foreach (var row in sheet.Rows) proven.Add($"{row}\t{name}\t{width}x{height} at {scale:0.##}x");
                }

                var passed = failures == failuresBefore && check.Passed;
                var line = $"{name}: {width}x{height} at {scale:0.##}x, {check.DistinctColours} colours, " +
                           $"{check.InkFraction:P1} drawn, {(passed ? "passed" : "FAILED")}" +
                           (check.Reason is null ? "" : $" - {check.Reason}");
                verdict.Add(line);
                Console.WriteLine(line);
                return passed ? 0 : 1;
            }
            catch (Exception error)
            {
                // The whole exception, not only its type and message: a COMException from WinUI carries no stack in its
                // message, so a failure read that way names nothing and costs a run to chase.
                // The whole exception goes to a file of its own as well as the console: the capture step keeps only the
                // tail of stdout, so a block that scrolled past is a failure nobody can read.
                Console.Error.WriteLine($"{name}: --- exception ---");
                Console.Error.WriteLine(error.ToString());
                exceptions.Add($"=== {name} ===");
                exceptions.Add(error.ToString());
                // Every flag the sheet forced, not two of the three, and the window cleared: a half-built tree left in the window is
                // what makes the sheet after a failure fail for a reason that belongs to the one before it.
                CadenceTheme.Current.ForcedDark = null;
                CadenceTheme.Current.ForcedContrast = null;
                CadenceTheme.Current.ForcedReduceTransparency = null;
                CadenceTheme.Current.Refresh();
                try
                {
                    host.Children.Clear();
                }
                catch (Exception clearFailure)
                {
                    Console.Error.WriteLine($"{name}: the window could not be cleared after the failure: {clearFailure.Message}");
                }
                var line = $"{name}: FAILED - {error.GetType().Name}: {error.Message}";
                verdict.Add(line);
                Console.Error.WriteLine(line);
                return 1;
            }
        }

        // What each draw was actually given, so a difference between two draws of one sheet can be told apart from a difference
        // in what they were asked for: the size the window was set to, the size it reports, the rasterization scale, and the
        // element's own laid-out size. Written to render-state.txt at the end of the run.
        var renderState = new List<string>();

        // One sheet drawn: the theme it is drawn in, its tree, its frame, its layout, the window sized to it, the settle, and
        // the capture. Extracted so the warm-up probe below draws through the same pipeline the sheets use, rather than
        // through a second copy of it that would drift.
        async Task<(FrameworkElement Root, int Width, int Height, byte[] Pixels)> Render(Sheet sheet, string path, double scale)
        {
                host.Children.Clear();

                // The palette the sheet is drawn in. A dark sheet is the same code with the other set of token values, which is the
                // only way dark can be looked at on a machine that is not set to it.
                CadenceTheme.Current.ForcedDark = sheet.Dark ? true : null;
                // Increase Contrast, forced the same way: a view resolves its brushes when it is constructed, so this is set before
                // the tree is built and a contrast sheet is the same code with the stronger values.
                CadenceTheme.Current.ForcedContrast = sheet.Contrast ? true : null;
                // The same seam for the effects setting: a view resolves the reduced panel colour when it is constructed, so this
                // has to be set before the tree is built, not after.
                CadenceTheme.Current.ForcedReduceTransparency = sheet.Reduced ? true : null;
                CadenceTheme.Current.Refresh();
                host.Background = new SolidColorBrush(CadenceTheme.ToColour(sheet.Background));

                // Built here, after the theme is forced: a view resolves every token into a brush when it is constructed, so a tree
                // built while the machine was light stays light whatever the flag says afterwards.
                var root = sheet.Async is { } pending ? await pending() : sheet.Build();

                // The sheet is captured with its ground, not through the host. A view is transparent where it draws nothing, and a
                // transparent capture on a black bitmap is a black sheet: the light empty states came out at a mean brightness of
                // 1.0 for that reason. The frame carries the ground and the view sits in it.
                var frame = new Border
                {
                    Background = new SolidColorBrush(CadenceTheme.ToColour(sheet.Background)),
                    Child = root,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                };
                host.Children.Add(frame);

                // Size the window to the sheet before rendering, so nothing is cut off at the window's edge, and give the
                // root an explicit size so the layout does not depend on the window's own default.
                // The sheet is measured on its own, not through the host: a Grid stretches its child to the window, so a host
                // measured while the window was still large reported the window's height rather than the ink's, and the sheet
                // came out several times taller than what was drawn on it.
                root.HorizontalAlignment = HorizontalAlignment.Left;
                root.VerticalAlignment = VerticalAlignment.Top;
                host.Width = double.NaN;
                host.Height = double.NaN;
                frame.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
                var desired = frame.DesiredSize;

                // Whole points, before the pixels are read. A text run ends where it ends, so the frame's measured width is
                // fractional - 899.5 points - and the capture renders ceil(width) * scale pixels into that fractional box:
                // an effective scale a hair off the one asked for, which resamples every glyph and frame edge. Two draws of
                // one sheet then disagree by a level on a handful of edge pixels, which is what 52 of the 207 sheets common
                // to runs 51248237036 and 51254485597 did, and what let two different sheets differ by a single pixel and
                // pass the duplicate rule. Rounding up here makes the render exactly `scale`.
                var whole = new Windows.Foundation.Size(Math.Ceiling(desired.Width), Math.Ceiling(desired.Height));
                frame.Width = whole.Width;
                frame.Height = whole.Height;
                if (double.IsNaN(root.Width)) root.Width = whole.Width;
                if (double.IsNaN(root.Height)) root.Height = whole.Height;
                host.Width = whole.Width;
                host.Height = whole.Height;
                var raster = host.XamlRoot?.RasterizationScale ?? 1.0;
                var windowPixels = new SizeInt32(
                    Math.Max(1, (int)Math.Ceiling(whole.Width * raster)),
                    Math.Max(1, (int)Math.Ceiling(whole.Height * raster)));
                window.AppWindow.Resize(windowPixels);
                await Settle(frame, window, windowPixels.Width, windowPixels.Height);
                renderState.Add(
                    $"{Path.GetFileNameWithoutExtension(path)}\trequested {windowPixels.Width}x{windowPixels.Height}" +
                    $"\tclient {window.AppWindow.ClientSize.Width}x{window.AppWindow.ClientSize.Height}" +
                    $"\traster {raster:0.###}\tframe {frame.ActualWidth:0.##}x{frame.ActualHeight:0.##}");

                var (width, height, pixels) = await Capture(frame, path, scale);
            return (root, width, height, pixels);
        }

        // Two sheets drawn twice each, back to back, at the head of the run. A measurement, not a gate: what it measures is
        // normal and expected, so failing a run on it would be failing a run on the truth.
        //
        // What it has established, and what the next person should read before rebuilding anything around it: the same
        // content has at least three phases inside one run. On 51291570664, first-run-welcome drawn in the All() pass and
        // again at @2x in the sweep came out byte-identical, while a third draw at the end of the run differed from both by
        // 27 pixels at delta up to 9; on the run before, the same two files differed by 18. The phase depends on where in the
        // run a draw happens, not on how many times it has happened - which is why one discarded draw (CAD0408W, reverted in
        // CAD0433) could not make the process deterministic, and why the pairs that agree are not the early ones. What is
        // reproducible is a draw at the same position: the same file is byte-identical from one run to the next.
        {
            var warmup = Path.Combine(output, "warmup");
            Directory.CreateDirectory(warmup);
            var measured = new List<string>();
            foreach (var pick in Sheets.All().Where(s => s.Name is "glyphs-24" or "components-textbox-plain"))
            {
                var draws = new List<byte[]>();
                var size = (Width: 0, Height: 0);
                for (var pass = 1; pass <= 2; pass++)
                {
                    var (_, w, h, px) = await Render(pick, Path.Combine(warmup, $"{pick.Name}-{pass}.png"), pick.Scale);
                    draws.Add(px);
                    size = (w, h);
                }
                var differing = 0;
                if (draws[0].Length == draws[1].Length)
                {
                    for (var i = 0; i < draws[0].Length; i += 4)
                    {
                        if (draws[0][i] != draws[1][i] || draws[0][i + 1] != draws[1][i + 1] ||
                            draws[0][i + 2] != draws[1][i + 2] || draws[0][i + 3] != draws[1][i + 3]) differing++;
                    }
                }
                var line = $"{pick.Name} at {pick.Scale:0.##}x, drawn twice at the start of the run: " +
                           (differing == 0
                               ? "byte-identical"
                               : $"{differing} pixel(s) differ of {size.Width * size.Height}");
                measured.Add(line);
                Console.WriteLine("warmup: " + line);
            }
            await File.WriteAllLinesAsync(Path.Combine(output, "warmup-probe.txt"), measured);
        }

        // The verdict is written after every sheet as well as at the end. A run that died mid-render used to leave no verdict
        // file at all: run 51541026948 threw during the render pass and the whole run became unreadable, with the sheets before
        // it never recorded and the gate's own annotation step reduced to labelling the log. The head says "so far" until the
        // end, so a partial file cannot be mistaken for a finished one.
        // An exception raised on the dispatcher does not come back through the await in Draw, so it is collected here and the run
        // carries on to the sheets after it.
        List<string> TakeEscaped()
        {
            lock (Escaped)
            {
                if (Escaped.Count == 0) return [];
                var taken = new List<string>(Escaped);
                Escaped.Clear();
                return taken;
            }
        }

        // Counted from the lines rather than from the sheet bookkeeping, which is declared further down: this file has to be
        // written from the first sheet onwards.
        string SoFar() =>
            $"{sheetCount} sheets drawn so far, {sheetCount - verdict.Count(line => line.Contains("FAILED", StringComparison.Ordinal))} passed, " +
            $"{verdict.Count(line => line.Contains("FAILED", StringComparison.Ordinal))} failed";

        async Task FlushVerdict(string head)
        {
            try
            {
                await File.WriteAllLinesAsync(Path.Combine(output, "verdict.txt"), verdict.Prepend(head));
            }
            catch (IOException)
            {
                // The next sheet writes it again; a verdict that could not be flushed is not worth failing a run over.
            }
        }

        foreach (var sheet in sheets ?? Sheets.All())
        {
            failures += await Draw(sheet, sheet.Name, sheet.Scale);
            foreach (var escaped in TakeEscaped())
            {
                verdict.Add(escaped);
                failures++;
            }
            await FlushVerdict(SoFar());
        }

        // The Mac captures its screens at five display scales, because a layout that holds at 100% can still break at 175%.
        // Each of these is drawn at every factor and must pass the same pixel check: a sheet that goes blank or loses its
        // ink at a fractional scale is a layout that breaks on a real display, and this is the only place it can be seen.
        foreach (var scale in Sheets.ScaleFactors)
        {
            foreach (var sheet in Sheets.Sweep())
            {
                failures += await Draw(sheet, $"{sheet.Name}@{scale:0.##}x", scale);
                foreach (var escaped in TakeEscaped())
                {
                    verdict.Add(escaped);
                    failures++;
                }
                await FlushVerdict(SoFar());
            }
        }

        await File.WriteAllLinesAsync(Path.Combine(output, "render-state.txt"), renderState);

        if (exceptions.Count > 0)
        {
            await File.WriteAllLinesAsync(Path.Combine(output, "exceptions.txt"), exceptions);
        }
        // A pair that must differ, held to it: every "-dark-" sheet against its "-light-" twin.
        //
        // Measured over the body, not the whole sheet. The whole-sheet mean passed a dark sheet that was a light sheet with a
        // dark edge: 202.5 against 213.4, ten points apart and both of them white in the middle, because the edge is a large
        // share of a small picture and none of the part a person reads. The body is the middle 70 per cent of the sheet, where
        // the cards and the words are, and it has to be at least thirty points darker.
        foreach (var (name, dark) in drawn)
        {
            var marker = "-dark-";
            var at = name.IndexOf(marker, StringComparison.Ordinal);
            if (at < 0) continue;
            var twinName = name[..at] + "-light-" + name[(at + marker.Length)..];
            if (!drawn.TryGetValue(twinName, out var light)) continue;

            if (dark.Hash == light.Hash)
            {
                verdict.Add($"{name}: FAILED - identical to {twinName}; the sheet claims a theme it does not have");
                Console.Error.WriteLine($"{name}: identical to {twinName}");
                failures++;
            }
            else if (dark.Body > light.Body - 30)
            {
                verdict.Add($"{name}: FAILED - the body measures {dark.Body:0.0} against {twinName}'s {light.Body:0.0}; " +
                    "a dark sheet whose middle is light is a light sheet with a dark edge");
                Console.Error.WriteLine($"{name}: body {dark.Body:0.0} vs {light.Body:0.0}");
                failures++;
            }
            else
            {
                verdict.Add($"{name}: body {dark.Body:0.0} against {twinName}'s {light.Body:0.0} - the pair differs as a theme");
            }
        }

        // A discreet sheet must differ from its non-discreet twin, and for the right reason: the words the flag hides are gone
        // and the placeholders are there, both asserted above from the tree. This is the other half - a flag that reached
        // nothing draws the same picture twice, which is the same defect as a dark sheet that is not dark.
        foreach (var (name, discreet) in drawn)
        {
            if (!name.Contains("-discreet", StringComparison.Ordinal)) continue;
            var twinName = name.Replace("-discreet", string.Empty, StringComparison.Ordinal);
            if (!drawn.TryGetValue(twinName, out var plain)) continue;
            if (discreet.Hash == plain.Hash)
            {
                verdict.Add($"{name}: FAILED - identical to {twinName}; the flag reached nothing");
                Console.Error.WriteLine($"{name}: identical to {twinName}");
                failures++;
            }
            else
            {
                verdict.Add($"{name}: differs from {twinName} as the rule says");
            }
        }

        // The same rule for the effects setting: a reduced sheet that is the plain sheet with a flag nobody read is a picture that
        // claims a setting it does not have.
        foreach (var (name, reduced) in drawn)
        {
            if (!name.Contains("-reduced", StringComparison.Ordinal)) continue;
            var twinName = name.Replace("-reduced", string.Empty, StringComparison.Ordinal);
            if (!drawn.TryGetValue(twinName, out var plain)) continue;
            if (reduced.Hash == plain.Hash)
            {
                verdict.Add($"{name}: FAILED - identical to {twinName}; the effects setting reached nothing");
                Console.Error.WriteLine($"{name}: identical to {twinName}");
                failures++;
            }
            else
            {
                verdict.Add($"{name}: differs from {twinName} as the setting says");
            }
        }

        // The capture bar's two variants - the quick note's kind and the duplicate offer - must differ from the plain bar. They
        // were three names for one picture until the sheet waited for the parse, and this is what would have said so.
        foreach (var (name, variant) in drawn)
        {
            var suffix = name.Contains("-note", StringComparison.Ordinal) ? "-note"
                : name.Contains("-duplicate", StringComparison.Ordinal) ? "-duplicate"
                : null;
            if (suffix is null) continue;
            var twinName = name.Replace(suffix, string.Empty, StringComparison.Ordinal);
            if (!drawn.TryGetValue(twinName, out var plain)) continue;
            if (variant.Hash == plain.Hash)
            {
                verdict.Add($"{name}: FAILED - identical to {twinName}; the variant drew nothing of its own");
                Console.Error.WriteLine($"{name}: identical to {twinName}");
                failures++;
            }
        }

        // The last guard, and the only one that does not know the families: no two sheets anywhere may draw the same pixels.
        // A hash audit of every picture on the captures branch found three such pairs once - the capture bar's three variants,
        // a publishing alias, and this empty inbox drawn twice - and each family guard in this file was written after meeting
        // its own case. This one is the general form, so the next one is caught by the run rather than by somebody opening two
        // pictures side by side.
        // No exemption for a sheet the sweep draws again at another scale, because no such sheet is left: settings-general's
        // second construction was removed first, and first-run-welcome's sweep copy is gone with it (see Sweep). Both were one
        // picture under two names, which is what this rule exists to catch. An exemption that looks like coverage while hiding
        // the case being chased is worse than no exemption, so there is none.
        foreach (var group in drawn.GroupBy(pair => pair.Value.Hash).Where(group => group.Count() > 1))
        {
            var samePixels = group.Select(pair => pair.Key).ToList();
            for (var i = 1; i < samePixels.Count; i++)
            {
                verdict.Add($"{samePixels[i]}: FAILED - identical to {samePixels[0]}: 100% of pixels the same, so one of the two pictures is lost");
                Console.Error.WriteLine($"{samePixels[i]}: identical to {samePixels[0]}");
                failures++;
            }
        }

        // A numbered series must actually differ. The frame sheets exist to show one thing's several frames, and a specimen
        // that carried one frame made recap-story-frame2 to frame5 five names for one picture: they passed their requirements,
        // because the one frame they all showed was the right one, and proved nothing. A series that draws the same pixels
        // twice is a series that is not showing several anything.
        foreach (var group in drawn.Keys
                     .Select(name => (Name: name, Base: name.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9')))
                     .Where(pair => pair.Base != pair.Name)
                     .GroupBy(pair => pair.Base, pair => pair.Name))
        {
            var members = group.ToList();
            if (members.Count < 2) continue;
            var first = drawn[members[0]].Hash;
            var twin = members.Skip(1).FirstOrDefault(other => drawn[other].Hash == first);
            if (twin is not null)
            {
                // The words name both sheets and the share, so nobody has to open the pictures to learn that frame2 and frame3
                // are the same image: the hashes are equal, so every pixel is.
                verdict.Add($"{twin}: FAILED - identical to {members[0]}: 100% of pixels the same, " +
                    "so a numbered series is not showing several anything");
                Console.Error.WriteLine($"{twin}: identical to {members[0]}: 100% of pixels the same");
                failures++;
            }
        }

        // Every number in the first line is read off the lines under it, rather than counted while the run was happening.
        // A count kept in parallel with the document it describes will disagree with it eventually: the duplicate and theme
        // rules run over the finished pictures, after every sheet has already been counted, so run 51254485597 announced
        // "212 passed, 0 failed, 5 failures recorded" - three sheets the verdict failed and a count that said none - and a
        // run whose only failure was a blank picture announced "0 failed" because nothing had been recorded at all. A
        // summary that contradicts its own body is the thing this file exists to stop, so it is now derived: a sheet is
        // failed when a line names it and says FAILED, in either the record's form or the sheet's own.
        var records = verdict.Where(line => line.Contains(": FAILED", StringComparison.Ordinal)).ToList();
        var failedSheets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in records)
        {
            failedSheets.Add(line[..line.IndexOf(": FAILED", StringComparison.Ordinal)]);
        }
        foreach (var line in verdict.Where(line => line.Contains(", FAILED", StringComparison.Ordinal)))
        {
            var colon = line.IndexOf(':');
            if (colon > 0) failedSheets.Add(line[..colon]);
        }
        // A sheet the rules failed wrote "passed" on its own line when it was drawn, so the verdict would hold that line
        // and a record failing the same picture: two lines about one sheet that disagree. The line is rewritten to agree
        // with the record, and the record is left where it is, so the body reads as one verdict rather than two.
        for (var index = 0; index < verdict.Count; index++)
        {
            var line = verdict[index];
            var colon = line.IndexOf(':');
            if (colon <= 0 || !line.Contains(", passed", StringComparison.Ordinal)) continue;
            if (failedSheets.Contains(line[..colon]))
            {
                verdict[index] = line.Replace(", passed", ", FAILED - a rule failed it after it drew", StringComparison.Ordinal);
            }
        }

        // The rows this run proves, one per line: row id, the sheet that proves it, and the sheet's size. tools/apply-proven.py
        // reads this and moves the rows, so a run that passes moves the ledger without anybody's eyes.
        // A sheet the rules failed after it drew must not appear here. The rows are written while the sheets are drawn, so
        // a sheet that later lost the duplicate rule would still have claimed them: the ledger would move a row to DONE on
        // the strength of a picture the same run recorded a failure against.
        await File.WriteAllLinesAsync(
            Path.Combine(output, "proven-rows.txt"),
            proven.Where(line => !failedSheets.Contains(line.Split('\t')[1])));

        // Two files, because a note and a failure are not the same thing and one file let them read as one. verdict.txt holds the
        // verdict: a first line that counts sheets rather than lines, then one line per failure. notes.txt holds what is worth
        // knowing and is not a failure. The count was verdict.Count before, so a run of 169 sheets announced 1441 of them.
        // The exact rule above catches a pair that is byte-identical and nothing else. A pair that differs by a pixel is the
        // same picture to a person and invisible to it, so those pairs are listed too - in a file, with the count, and never
        // as a failure. A tolerance that failed the run would be calibrated against today's jitter, and a real regression of
        // the same size would disappear into it; this way the judgement stays with a person until the jitter is zero.
        const int NearLimit = 500;
        var near = new List<(string A, string B, int Differing, int Total)>();
        foreach (var group in sheetSizes.GroupBy(pair => pair.Value).Where(group => group.Count() > 1))
        {
            var inGroup = group.Select(pair => pair.Key).ToList();
            for (var i = 0; i < inGroup.Count; i++)
            {
                for (var j = i + 1; j < inGroup.Count; j++)
                {
                    var differing = DifferingPixels(sheetPixels[inGroup[i]], sheetPixels[inGroup[j]], NearLimit);
                    if (differing > 0 && differing <= NearLimit)
                    {
                        near.Add((inGroup[i], inGroup[j], differing, group.Key.Width * group.Key.Height));
                    }
                }
            }
        }
        near.Sort((left, right) => left.Differing.CompareTo(right.Differing));
        await File.WriteAllLinesAsync(
            Path.Combine(output, "near-duplicates.txt"),
            near.Select(pair => $"{pair.A} vs {pair.B}: {pair.Differing} pixel(s) differ of {pair.Total} " +
                                $"({(double)pair.Differing / pair.Total:P3})"));
        Console.WriteLine($"near-duplicates: {near.Count} pair(s) within {NearLimit} pixels of each other; see near-duplicates.txt");

        var summary = Path.Combine(output, "verdict.txt");

        var failed = failedSheets.Count;
        var passed = sheetCount - failed;
        var head = records.Count == 0 && failed == 0
            ? $"{sheetCount} sheets drawn, {passed} passed, 0 failed"
            : $"{sheetCount} sheets drawn, {passed} passed, {failed} failed, {records.Count} failures recorded";
        await File.WriteAllLinesAsync(summary, verdict.Prepend(head));
        await File.WriteAllLinesAsync(Path.Combine(output, "notes.txt"), notes);
        Console.WriteLine(head);
        return failed == 0 && records.Count == 0 ? 0 : 1;
    }

    /// <summary>
    /// The mean brightness of the middle of the sheet: 15 per cent in from each edge, which is where the cards, the rows and the
    /// words are. The whole-sheet mean cannot tell a dark sheet from a light one with a dark frame, and it did not.
    /// </summary>
    private static double BodyBrightness(int width, int height, byte[] bgra)
    {
        var x0 = (int)(width * 0.15);
        var x1 = (int)(width * 0.85);
        var y0 = (int)(height * 0.15);
        var y1 = (int)(height * 0.85);
        long total = 0;
        long count = 0;
        for (var y = y0; y < y1; y++)
        {
            for (var x = x0; x < x1; x++)
            {
                var at = (y * width + x) * 4;
                total += bgra[at] + bgra[at + 1] + bgra[at + 2];
                count += 3;
            }
        }

        return count == 0 ? MeanBrightness(bgra) : total / (double)count;
    }

    /// <summary>What one sheet measured: how light it is, how light its middle is, and its pixels.</summary>
    private sealed record Reading(double Mean, double Body, string Hash);

    /// <summary>The mean of every channel of every pixel, 0 to 255: one number that says how light a sheet is.</summary>
    private static double MeanBrightness(byte[] bgra)
    {
        if (bgra.Length == 0) return 0;
        long total = 0;
        for (var i = 0; i < bgra.Length; i += 4) total += bgra[i] + bgra[i + 1] + bgra[i + 2];
        return total / (double)(bgra.Length / 4 * 3);
    }

    /// <summary>A hash of the pixels, so "the same picture under two names" is a comparison rather than a guess.</summary>
    private static string Hash(byte[] pixels)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(pixels));
    }

    /// <summary>
    /// How many pixels two captures of the same size disagree on, counting no further than <paramref name="limit"/>.
    /// Eight bytes at a time and it gives up once the limit is passed: most pairs of sheets are different everywhere and
    /// there is no reason to count to two million pixels to learn that.
    /// </summary>
    private static int DifferingPixels(byte[] a, byte[] b, int limit)
    {
        if (a.Length != b.Length) return int.MaxValue;
        var differing = 0;
        for (var i = 0; i + 8 <= a.Length; i += 8)
        {
            if (a[i] == b[i] && a[i + 1] == b[i + 1] && a[i + 2] == b[i + 2] && a[i + 3] == b[i + 3] &&
                a[i + 4] == b[i + 4] && a[i + 5] == b[i + 5] && a[i + 6] == b[i + 6] && a[i + 7] == b[i + 7])
            {
                continue;
            }
            for (var k = 0; k < 8; k += 4)
            {
                if (a[i + k] != b[i + k] || a[i + k + 1] != b[i + k + 1] ||
                    a[i + k + 2] != b[i + k + 2] || a[i + k + 3] != b[i + k + 3])
                {
                    differing++;
                }
            }
            if (differing > limit) return differing;
        }
        return differing;
    }

    private static async Task Settle(FrameworkElement element, Window window, int pixelWidth, int pixelHeight)
    {
        if (!element.IsLoaded)
        {
            var loaded = new TaskCompletionSource();
            void OnLoaded(object sender, RoutedEventArgs e)
            {
                element.Loaded -= OnLoaded;
                loaded.TrySetResult();
            }
            element.Loaded += OnLoaded;
            await loaded.Task;
        }
        // The window has to be the size the capture will ask for before anything is read, and the resize is asynchronous:
        // a capture taken while the window is still the previous size lays the frame out against that size, and text is
        // then rasterised at a different subpixel phase. That is what run bcba24a showed once the fractional-size fix was
        // in - not the edge blends of before but one-level differences inside the headline, 24 pixels between two draws
        // of one sheet. So the wait is on the condition rather than the clock, with a bound: three seconds, or 200 ms at a
        // size that is not the one asked for and is not moving, whichever comes first.
        var deadline = DateTime.UtcNow.AddSeconds(3);
        var unchanged = 0;
        var lastWidth = -1;
        var lastHeight = -1;
        while (DateTime.UtcNow < deadline)
        {
            var client = window.AppWindow.ClientSize;
            if (client.Width == pixelWidth && client.Height == pixelHeight) break;
            unchanged = client.Width == lastWidth && client.Height == lastHeight ? unchanged + 1 : 0;
            if (unchanged > 20) break;
            lastWidth = client.Width;
            lastHeight = client.Height;
            await Task.Delay(10);
        }
        // A frame or three, so text has been measured and the composition has caught up before the pixels are read.
        for (var i = 0; i < 3; i++) await Task.Delay(120);
    }

    /// <summary>
    /// Renders one element to a PNG at <paramref name="scale"/>.
    ///
    /// If text antialiasing ever has to be forced to make a capture deterministic, it is forced on this window and nowhere
    /// else: the app on a real screen keeps the rendering a person sees, and the artifact is the thing that is made
    /// repeatable. That difference is then written down, on the artifact and in this comment, because a harness that
    /// quietly renders differently from the product is a harness that can pass while the product looks wrong. It is not
    /// forced today: the size is waited for instead, which is the honest version of the same goal.
    /// </summary>
    /// <summary>
    /// Every switch on the sheet, measured: the Mac's is 38 by 22 (SettingsStyle.swift:57-62) and this build draws its own control to those
    /// numbers, so a switch that draws any other size is a visible difference. The numbers come from SettingsMetrics rather than from the
    /// control, so a control that changed its own mind would fail here rather than redefine the claim.
    /// </summary>
    private static IReadOnlyList<string> SwitchSizes(DependencyObject root)
    {
        var failures = new List<string>();
        var wanted = Cadence.DesignSystem.Settings.SettingsMetrics.SwitchWidth;
        var wantedHeight = Cadence.DesignSystem.Settings.SettingsMetrics.SwitchHeight;

        void Visit(DependencyObject node)
        {
            if (node is Cadence.UI.Components.CadenceSwitch drawn)
            {
                if (Math.Abs(drawn.ActualWidth - wanted) > 0.5 || Math.Abs(drawn.ActualHeight - wantedHeight) > 0.5)
                {
                    failures.Add($"a switch drew {drawn.ActualWidth:0.#} by {drawn.ActualHeight:0.#} logical, and the Mac's is " +
                                 $"{wanted:0.#} by {wantedHeight:0.#} (SettingsStyle.swift:57-62)");
                }
            }
            var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(node);
            for (var index = 0; index < count; index++) Visit(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(node, index));
        }

        Visit(root);
        return failures;
    }

    private static async Task<(int Width, int Height, byte[] Pixels)> Capture(FrameworkElement element, string path, double scale)
    {
        var width = Math.Max(1, (int)Math.Ceiling(element.ActualWidth));
        var height = Math.Max(1, (int)Math.Ceiling(element.ActualHeight));
        var target = new RenderTargetBitmap();
        await target.RenderAsync(element, Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
        var pixels = (await target.GetPixelsAsync()).ToArray();
        using (var file = File.Create(path))
        {
            PngWriter.WriteBgra(file, target.PixelWidth, target.PixelHeight, pixels);
        }
        return (target.PixelWidth, target.PixelHeight, pixels);
    }
}

/// <summary>One picture to draw: its name, what to draw, the ground it is drawn on, and how many pixels per point.</summary>
internal sealed record Sheet(
    string Name,
    Func<FrameworkElement> Root,
    Rgba Background,
    double Scale,
    bool Dark = false,
    bool Contrast = false,
    IReadOnlyList<string>? Proves = null,
    IReadOnlyList<string>? Expects = null,
    IReadOnlyList<(int X, int Y, string Hex)>? ExpectsPixels = null,
    IReadOnlyList<(int X, int Y, int Radius, int AtLeast)>? ExpectsMarks = null,
    IReadOnlyList<string>? Requires = null,
    IReadOnlyList<string>? Forbids = null,
    IReadOnlyList<string>? Absent = null,
    bool BandLayers = false,
    IReadOnlyList<(int X, int Y, int W, int H, int MinDrawn, int MaxWhitePermille)>? FigureIn = null,
    // An area that must hold at least MinDifferent pixels that are not the sheet's own declared ground. This is the check a
    // page needs: whether the page reaches an edge, asked against the ground it is drawn on rather than against white. A page
    // that legitimately ends on a white card is not a short page, and a check that cannot tell those apart gets turned off.
    IReadOnlyList<(int X, int Y, int W, int H, int MinDifferent)>? DiffersFromGround = null,
    // Two areas of the same sheet, the first of which must be drawn dimmer than the second: the ink brightness of the first
    // has to be at least MinDelta lighter. Dimming is a comparison, and no single area can carry it.
    IReadOnlyList<(int X, int Y, int W, int H, int X2, int Y2, int W2, int H2, int MinDelta)>? DimmerThan = null,
    // The logical width this sheet's content must be drawn at. The three designed widths are a claim about the sheet's own
    // size, which nothing else on the sheet can measure.
    int? WidthIs = null,
    // Two words the sheet must carry in this order. A picture cannot show order: two headings look the same either way
    // round, and every other check here would pass a list that had been reversed.
    IReadOnlyList<(string First, string Second)>? OrderedWords = null,
    // Two named areas and where one must sit relative to the other. Reflow is a claim about two areas at once, and nothing
    // else here can carry it: the wide page draws the metrics beside the plan and the narrow one under it, while both draw
    // every word, so a page that stopped reflowing passes every other check on this record.
    IReadOnlyList<(string First, string Second, Relative Where)>? Placed = null,
    Func<Task<FrameworkElement>>? AsyncRoot = null,
    bool Reduced = false,
    IReadOnlyList<string>? Enabled = null)
{
    /// <summary>
    /// The ledger rows this sheet is evidence for, when the run's own checks are enough to prove them. A row named here moves to
    /// DONE from the run's output rather than from somebody remembering to look, which is the only way the ledger keeps up.
    /// </summary>
    public IReadOnlyList<string> Rows => Proves ?? [];

    /// <summary>The automation names this sheet must contain for the rows it proves to be proven.</summary>
    public IReadOnlyList<string> Expected => Expects ?? [];

    /// <summary>
    /// Builds the sheet under whatever theme is current at this moment. A sheet that has to be drawn dark must be built after the
    /// theme is forced, not before: every colour in a view is resolved into a brush when the view is constructed, so a tree built
    /// while the machine was light stays light however the flag is set afterwards. That is exactly how eight "dark" sheets came out
    /// byte-identical to their light twins.
    ///
    /// Every sheet is a factory for that reason, with no exception: when four sheets were built late and the other hundred and
    /// sixty were built early, the four were the only ones that could be dark, and a "dark" sheet that is a light sheet with a
    /// dark edge passed the mean-brightness check. There is no second path here to forget.
    /// </summary>
    public FrameworkElement Build() => Root();

    /// <summary>
    /// The sheet's tree when building it has to wait. Only a sheet that has to catch something in flight needs this - the
    /// skeleton while a read is slow is the case it exists for - because a section draws its placeholder on a timer, and a
    /// sheet built after the read lands shows the finished page and proves the wrong thing.
    /// </summary>
    public Func<Task<FrameworkElement>>? Async => AsyncRoot;

    /// <summary>
    /// Pixels this sheet must contain, as a point and a colour. A hero that is supposed to be the day's colour world and is not is
    /// the defect that made a page look the same at nine in the morning and nine at night, and no amount of "the sheet drew" catches
    /// it. The point is in the sheet's own coordinates before the pixel scale is applied.
    /// </summary>
    public IReadOnlyList<(int X, int Y, string Hex)> Pixels => ExpectsPixels ?? [];

    /// <summary>
    /// A mark the sheet must show: a point, a radius, and how many dark pixels must be inside it. This is the check a picture makes
    /// and a tree cannot - a dot drawn under a filled ribbon is in the tree, visible, and completely covered. Two sheets passed on this
    /// control on 23 Dec, one with a ribbon nobody could see and one with a ribbon that hid every dot, because nothing asserted that a
    /// mark was still a mark.
    /// </summary>
    public IReadOnlyList<(int X, int Y, int Radius, int AtLeast)> Marks => ExpectsMarks ?? [];

    /// <summary>Whether this sheet's band has to have its three layers in the order the drawing needs.</summary>
    public bool ChecksLayers => BandLayers;

    /// <summary>
    /// Areas a figure has to be drawn in: how many pixels there must be that are neither the area's ground nor white, and how
    /// much of it may be pure white. A figure rasterised onto the wrong ground is a white box - nothing drawn, all of it white -
    /// and a figure drawn correctly has thousands of pixels of its own colours in it.
    /// </summary>
    public IReadOnlyList<(int X, int Y, int W, int H, int MinDrawn, int MaxWhitePermille)> Figures => FigureIn ?? [];

    /// <summary>Areas that must hold something that is not this sheet's own ground.</summary>
    public IReadOnlyList<(int X, int Y, int W, int H, int MinDifferent)> Differs => DiffersFromGround ?? [];

    /// <summary>The pairs this sheet says are drawn dimmer than each other, the first against the second.</summary>
    public IReadOnlyList<(int X, int Y, int W, int H, int X2, int Y2, int W2, int H2, int MinDelta)> Dimmer => DimmerThan ?? [];

    /// <summary>The logical width this sheet's content is drawn at, when the sheet declares one.</summary>
    public int? DeclaredWidth => WidthIs;

    /// <summary>The pairs of words this sheet must carry in this order, first before second.</summary>
    public IReadOnlyList<(string First, string Second)> Ordered => OrderedWords ?? [];

    /// <summary>The areas this sheet says are placed relative to each other, first against second.</summary>
    public IReadOnlyList<(string First, string Second, Relative Where)> Placements => Placed ?? [];

    /// <summary>Words the sheet must carry.</summary>
    public IReadOnlyList<string> Words => Requires ?? [];

    /// <summary>Words the sheet must not carry anywhere: a real title, an address, a name.</summary>
    public IReadOnlyList<string> Forbidden => Forbids ?? [];

    /// <summary>Automation names the sheet must not contain: a drawing with no words on it, such as Tempo.</summary>
    public IReadOnlyList<string> Absences => Absent ?? [];

    /// <summary>
    /// Controls the sheet says a person can use. A button drawn greyed out exists and cannot be pressed, which is the same
    /// class of defect as one that is missing - and neither a picture nor a check for the word on it can tell the two apart.
    /// </summary>
    public IReadOnlyList<string> Usable => Enabled ?? [];
}

internal static class Sheets
{
    /// <summary>
    /// The sheets, one picture each, and one rule about what a picture can prove.
    ///
    /// The harness cannot exercise the core: the core is Swift behind a pipe, and this process has no pipe to one. So any
    /// claim about what the core does with an input - what a line parses into, which chips come back, what a day state
    /// resolves to - is not sheet-provable, however the picture is drawn. Those claims are proven by a test against the
    /// core directly, and a sheet that needs one either draws the state the app is in before the answer arrives, or does
    /// not exist.
    ///
    /// This is written here because the capture bar taught it the hard way: the sheet supplied its own parse, so it drew
    /// a kind chip the running app never produces for that line, and a picture that fabricates its input proves the
    /// drawing rather than the claim. Before adding a requirement that depends on a core answer, ask what proves the
    /// answer - a picture cannot.
    /// </summary>

    /// <summary>
    /// The five display scales the Mac captures at: 100, 125, 150, 175 and 200 per cent. Text is laid out in points, so a
    /// layout that holds at one scale can still wrap badly at another; drawing each at all five is how that is seen.
    /// </summary>
    public static readonly IReadOnlyList<double> ScaleFactors = [1.0, 1.25, 1.5, 1.75, 2.0];

    /// <summary>
    /// The sheets drawn at every scale factor. A small set, because the sweep multiplies the capture count: the densest
    /// settings pane and the first-run card carry most of the layout the other sheets repeat.
    /// </summary>
    public static IEnumerable<Sheet> Sweep()
    {
        // The General pane is swept at every scale and required to say its own words at each one. It used to be swept and
        // also drawn a second time at 2x, which put the same picture on the branch under two names: run 51254485597 failed
        // the pair as identical. One sheet, so the words are required at five scales rather than once.
        yield return new Sheet(
            "settings-general",
            () => SettingsPane("General", GeneralRows()),
            CadenceColor.Canvas.Value(false),
            1,
            Proves: ["UI-SET-01", "CORE-UI-123"],
            Requires:
            [
                "General",
                "Open Cadence at login",
                "Cadence keeps your day running in the background.",
                "Show my streak",
                "Appears only in Insights. Reminders never mention it.",
                "Show Tempo",
                "The little metronome beside the day. Everything still works without it.",
                "Check for updates",
                "One request a day to this app's own release page. Off unless you turn it on, and it only tells you - nothing is downloaded or installed.",
                "Sound when an agent logs work",
                "Discreet mode",
                "Press Ctrl+Alt+D to turn it on or off.",
                "Sound level",
                "Off",
                "Subtle",
                "Full",
                "The tray shows the day's mark and nothing else: the Mac's option to show the count beside its menu-bar icon is not ported, so no row offers it.",
            ]);
        // first-run-welcome is deliberately not here. All() already draws it at 2x, so a sweep copy at 2x is one picture under
        // two names - the same fault settings-general had before its second construction was removed - and it was the only
        // pair in the run where two names shared a scale. With the copy gone the question "which of the two is right" stops
        // being askable, which is the honest outcome: both were right, at their own position in the run.
    }

    /// <summary>The menu bar's own grounds, taken from the reviewed previews rather than invented.</summary>
    private static readonly Rgba LightBarGround = Rgba.FromHex("#E4E4EA");
    private static readonly Rgba DarkBarGround = Rgba.FromHex("#27272D");

    /// <summary>
    /// The specimens the bridged views read, handed to the bridge once: the bridge cannot build them, because the gate compiles
    /// that file on its own, so the harness gives it the same DTOs the bare-view sheets draw.
    ///
    /// Both runs call this, and the screens run did not at first: it drew the real sections with a bridge that had never been
    /// given a day, so Today came out short and half the window was empty. A screens run is a picture of the app, and the app
    /// always has a day to show.
    /// </summary>
    private static void PrepareBridges()
    {
        FakeBridge.Insights = InsightsSpecimen();
        FakeBridge.Day = Specimen(DayState.InRhythm, [], 0, withPlan: true);
        FakeBridge.Entries = LogEntries();
    }

    public static IEnumerable<Sheet> All()
    {
        PrepareBridges();

        // A sheet that must fail, so a run can be shown going red on purpose instead of on trust. The colour it declares is not
        // the colour it draws, so the check that catches it is the sheet disagreeing with itself rather than an assertion about
        // the app. It is drawn only when the workflow is asked for it, so a green run afterwards is the same code without it.
        if (Environment.GetEnvironmentVariable("CADENCE_PLANT_FAILURE") == "1")
        {
            yield return new Sheet(
                "planted-failure",
                () => new Border
                {
                    Width = 40,
                    Height = 40,
                    Background = new SolidColorBrush(Microsoft.UI.Colors.White),
                },
                CadenceColor.Canvas.Value(false),
                2,
                ExpectsPixels: [(4, 4, "#FF00FF")]);
        }

        yield return new Sheet(
            "marks-light",
            () => Marks(MarkDrawing.LightBar),
            LightBarGround,
            4,
            // The twenty-four states are what this grid draws, so the sheet claims all twenty-four rows: a passing marks sheet is
            // the drawing those rows are about, and the form each state takes is asserted by MarkFormTests.
            Proves: ["CORE-UI-001", "CORE-UI-002", "CORE-UI-003", "CORE-UI-004", "CORE-UI-005", "CORE-UI-006", "CORE-UI-007", "CORE-UI-008", "CORE-UI-009", "CORE-UI-010", "CORE-UI-011", "CORE-UI-012", "CORE-UI-013", "CORE-UI-014", "CORE-UI-015", "CORE-UI-016", "CORE-UI-017", "CORE-UI-018", "CORE-UI-019", "CORE-UI-020", "CORE-UI-021", "CORE-UI-022", "CORE-UI-023", "CORE-UI-024"]);
        yield return new Sheet(
            "marks-dark",
            () => Marks(MarkDrawing.DarkBar),
            DarkBarGround,
            4,
            // The twenty-four states are what this grid draws, so the sheet claims all twenty-four rows: a passing marks sheet is
            // the drawing those rows are about, and the form each state takes is asserted by MarkFormTests.
            Proves: ["CORE-UI-001", "CORE-UI-002", "CORE-UI-003", "CORE-UI-004", "CORE-UI-005", "CORE-UI-006", "CORE-UI-007", "CORE-UI-008", "CORE-UI-009", "CORE-UI-010", "CORE-UI-011", "CORE-UI-012", "CORE-UI-013", "CORE-UI-014", "CORE-UI-015", "CORE-UI-016", "CORE-UI-017", "CORE-UI-018", "CORE-UI-019", "CORE-UI-020", "CORE-UI-021", "CORE-UI-022", "CORE-UI-023", "CORE-UI-024"]);
        yield return new Sheet(
            "marks-contrast-light",
            () => Marks(new MarkDrawing.BarStyle(Bar.LightMore, MarkDrawing.LightBar.Ink)),
            LightBarGround,
            4,
            // The twenty-four states are what this grid draws, so the sheet claims all twenty-four rows: a passing marks sheet is
            // the drawing those rows are about, and the form each state takes is asserted by MarkFormTests.
            Proves: ["CORE-UI-001", "CORE-UI-002", "CORE-UI-003", "CORE-UI-004", "CORE-UI-005", "CORE-UI-006", "CORE-UI-007", "CORE-UI-008", "CORE-UI-009", "CORE-UI-010", "CORE-UI-011", "CORE-UI-012", "CORE-UI-013", "CORE-UI-014", "CORE-UI-015", "CORE-UI-016", "CORE-UI-017", "CORE-UI-018", "CORE-UI-019", "CORE-UI-020", "CORE-UI-021", "CORE-UI-022", "CORE-UI-023", "CORE-UI-024"]);
        yield return new Sheet(
            "marks-contrast-dark",
            () => Marks(new MarkDrawing.BarStyle(Bar.DarkMore, MarkDrawing.DarkBar.Ink)),
            DarkBarGround,
            4,
            // The twenty-four states are what this grid draws, so the sheet claims all twenty-four rows: a passing marks sheet is
            // the drawing those rows are about, and the form each state takes is asserted by MarkFormTests.
            Proves: ["CORE-UI-001", "CORE-UI-002", "CORE-UI-003", "CORE-UI-004", "CORE-UI-005", "CORE-UI-006", "CORE-UI-007", "CORE-UI-008", "CORE-UI-009", "CORE-UI-010", "CORE-UI-011", "CORE-UI-012", "CORE-UI-013", "CORE-UI-014", "CORE-UI-015", "CORE-UI-016", "CORE-UI-017", "CORE-UI-018", "CORE-UI-019", "CORE-UI-020", "CORE-UI-021", "CORE-UI-022", "CORE-UI-023", "CORE-UI-024"]);
        // The tray mark is 18 points and the tray draws it at that size, so the question a reader of this sheet has is not
        // "does it look right" but "is it 18 points". A ruler beside the mark answers that on the picture itself: the ticks are
        // one point apart, the three long ticks are 0, 9 and 18, and the mark's box must end on the long tick at 18.
        yield return new Sheet(
            "tray-mark-ruler",
            () => TrayMarkAndRuler(),
            LightBarGround,
            2,
            Requires: ["18 pt", "0", "9", "18"]);
        yield return new Sheet("glyphs-24", () => Glyphs(24, MarkDrawing.LightBar.Ink), LightBarGround, 3);
        yield return new Sheet("glyphs-16", () => Glyphs(16, MarkDrawing.LightBar.Ink), LightBarGround, 3);
        // The unplanned card, which no sheet drew: today-nothing-yet is the nothing-logged state and says a different thing.
        // Two sheets, because the Mac's card has two shapes: nothing carried, and tasks carried from an earlier day. Each has
        // its own headline, and the second is the one that proves the carried row and its word.
        yield return new Sheet(
            "today-unplanned",
            () => TodayFor(Specimen(DayState.Morning, [], 0, withPlan: false)),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-TODAY-20", "UI-TODAY-23"],
            Requires: ["You have not planned today yet", "Merges, reviews and sessions appear here as they happen."]);
        yield return new Sheet(
            "today-unplanned-carried",
            () => TodayFor(Specimen(
                DayState.Morning, [], 0, withPlan: false,
                carried: PanelTasks(SpecimenDay, [TaskStatus.Open, TaskStatus.Open]))),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-TODAY-20"],
            Requires: ["Pick up where you left off", "Carried", "2 tasks carried from yesterday."],
            Absent: ["You have not planned today yet"]);
        // UI-CAP-04 asks for eight chip roles and every capture sheet before this one drew four, so four roles had no picture
        // at all. The line here is the adapter's own for the first four; the last four are the stub's, drawn so the bar's
        // handling of each role is on a picture. Which roles the parser can find on a real line is the core's test.
        yield return new Sheet(
            "capture-bar-all-chips",
            () => CaptureBar("shipped the parser ACME-482913 PR #88 for 45m yesterday 3 times #release", allChips: true),
            CadenceColor.Canvas.Value(false),
            2,
            // UI-CAP-07 joins them: the sheet now requires the family dot by its automation name, which the tree check counts only
            // when the dot is Visible, so this sheet is where the dot is proved or not proved.
            Proves: ["UI-CAP-04", "UI-CAP-06", "UI-CAP-07"],
            Requires: ["Shipped", "ACME-482913", "PR #88", "now", "yesterday", "45m", "3 times", "#release"],
            // UI-CAP-07: the family dot. The tree check only counts an element that is Visible, so this name is present only when
            // the dot is actually shown - which is the failure this exists for: the dot was in the tree and Collapsed because the
            // chip was given its family after its one paint, and the sheet passed because it asserted words. Every chip on this
            // sheet that carries a family carries the Delivery one, so one name covers the row of eight.
            Expects: ["family Delivery"],
            // UI-CAP-06: the chips wrap. Eight chips do not fit one row at the bar's inner width, so the second row is a band
            // that must be drawn in - a box, not a named colour, so a font change cannot fail it. Measured off the capture at
            // 2x: the band holds 19,166 pixels that are not its ground and 190 per mille pure white. A bar that stopped
            // wrapping would leave the band empty, which is the failure this exists for.
            FigureIn: [(0, 60, 620, 16, 8000, 600)]);
        yield return new Sheet("type-specimen", () => TypeSpecimen(), Rgba.FromHex("#F7F6FA"), 2);
        // UI-SET-13 rides on these two: the gallery's toggle row draws the design's switch, and every switch on a sheet is measured
        // against the Mac's 38 by 22 by the harness itself, so the size is checked wherever a switch is drawn and not only here.
        yield return new Sheet("components-light", () => Components(), CadenceColor.Canvas.Value(false), 2, Proves: ["UI-SET-13"]);
        yield return new Sheet("components-dark", () => Components(), CadenceColor.Canvas.Value(true), 2, Proves: ["UI-SET-13"]);
        // The filter chip alone, in its three states: a sheet that fails here names the chip and nothing else.
        yield return new Sheet("components-filter-chip", () => FilterChips(), CadenceColor.Canvas.Value(false), 2);
        // The Log's filter bar split into its three parts. All five failing sheets carry the whole bar and the chip sheet
        // does not, so one of these three is the control that throws inside MeasureOverride.
        yield return new Sheet("components-log-search", () => LogBar(search: true, chips: false, clear: false), CadenceColor.Canvas.Value(false), 2);
        yield return new Sheet("components-log-chips", () => LogBar(search: false, chips: true, clear: false), CadenceColor.Canvas.Value(false), 2);
        yield return new Sheet("components-log-clear", () => LogBar(search: false, chips: false, clear: true), CadenceColor.Canvas.Value(false), 2);
        // The search field is the first TextBox this project has ever tried to render, so it is drawn twice more: bare in a
        // plain StackPanel with no ScrollViewer anywhere, then the same with an explicit size. Which of the two draws says
        // whether the control can render at all under the capture window, or whether the arrangement is what throws.
        yield return new Sheet("components-textbox-plain", () => TextBoxSheet(sized: false), CadenceColor.Canvas.Value(false), 2);
        yield return new Sheet("components-textbox-sized", () => TextBoxSheet(sized: true), CadenceColor.Canvas.Value(false), 2);
        // Today, populated, from a specimen day: the screen the app opens on. A blank render fails the harness, so this is
        // evidence that the screen draws rather than a claim that it does.
        // The tick button on the first open plan row proves the row can be ticked from the page when the control is in the tree
        // under the name it is announced by, which is a thing the run can check and a picture cannot. The pixel eight points in from
        // the corner must be the in-rhythm world's coral: a hero that is not the day's colour is a page that looks the same all day.
        yield return new Sheet(
            "today-populated", () => Today(),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-TODAY-12", "CORE-UI-080", "CORE-UI-081", "CORE-UI-082", "CORE-UI-084", "CORE-UI-085", "UI-TODAY-02", "CORE-UI-083"],
            // The third task is the open one, so it is the row that carries the tick: the expectation named the first task,
            // which is done and has no button, and the check has been failing on it. The intent - a tick in the tree under the
            // name it is announced by - is unchanged; the name now points at the row that has one.
            Expects: ["Done: Write the migration note"],
            ExpectsPixels: [(8, 8, "#FF9A6B")]);
        // The found card (UI-TODAY-17): what the collectors found, five rows and the way to the rest of them. No sheet drew it
        // before this one, because the card only appears when the day carries entries and every Today sheet was given none, so
        // the row had no evidence of any kind. The sixth entry is the one the card must leave out: it draws five rows and then
        // "See everything", and a sheet that showed six would be a card that stopped counting.
        yield return new Sheet(
            "today-found",
            () => TodayFor(Specimen(DayState.InRhythm, FoundEntries(), 0, withPlan: true)),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-TODAY-17"],
            // The five rows the card draws, in the order they were found, with the ticket each one carries, and the way to the
            // rest. The dot, the forty-point time column and the row's own height are layout a word cannot show: the row says
            // which of its parts this sheet proves.
            Requires:
            [
                "FOUND TODAY",
                "Merged the retry budget for the capture path",
                "Reviewed the ADR for the pipe",
                "On call: paged twice, both resolved",
                "Claude Code session on the migration",
                "Wrote the migration note",
                "ACME-482913",
                "See everything",
            ],
            Forbids: ["Read the incident review"]);
        // The frame with Today in it: the toolbar and the section host, which is what the app opens on.
        // One picture, one name. There used to be a second sheet here, window-frame-inbox-none, drawn with a count of zero;
        // null and zero both draw no badge, so the two sheets were the same picture to within three pixels and the second
        // proved nothing the first did not. UI-INBOX-05's other half - the plain announced name with nothing waiting - is the
        // name this sheet requires, so it is claimed here.
        yield return new Sheet(
            "window-frame",
            () => Frame(),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-INBOX-05", "UI-WIN-02"],
            // UI-WIN-02: the toolbar's five tabs by their own names, which WindowFrame builds from its Pages array, plus the
            // Inbox button beside them. The frame registers every one of them, so a tab that stops being drawn fails the run.
            Requires: ["Today", "Log", "Insights", "Recap", "Proof", "Inbox"]);
        // The Inbox control with its count, which is the Mac's tray symbol and badge. The number is a picture of a number, so
        // the sheet requires the announced name rather than hunting for a glyph.
        yield return new Sheet(
            "window-frame-inbox-badge",
            () => Frame(inbox: 3),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-WIN-03"],
            Expects: ["Inbox, 3 waiting"]);
        // The other layouts Today draws, each from the state that decides it.
        // The hero in every day state, one sheet per row of the table: a state is what a person judges, and a sheet per
        // state means a row moves on its own picture rather than on a sheet of all twenty-three at once.
        foreach (var state in Enum.GetValues<DayState>())
        {
            // The first run is drawn once, below, under a literal name: a generated name cannot be read out of source, so a
            // loop sheet cannot claim a row, and two names for one picture is what the duplicate rule fails.
            if (state == DayState.FirstRun) continue;
            yield return new Sheet(
                $"today-{Kebab(state.ToString())}", () => TodayFor(Specimen(state, [], state is DayState.Sealed or DayState.EditedAfterWrapUp ? 3 : 0, withPlan: HasPlan(state))),
                CadenceColor.Canvas.Value(false), 2);
        }

        // The three designed widths, from the same populated day: the wide layout puts the plan beside the metrics, the narrow
        // one stacks them, and the compact one drops Tempo and tightens the hero's inset.
        // The band's table twin: the same figures the picture prints, as a table. A chart with no twin is a picture some
        // people cannot read, so the sheet requires the three heads the table draws.
        // An earlier day offers the way back, and a sealed day offers to be reopened: two quiet pills on the hero's own ink,
        // which is the only place on the page that says which day is being looked at.
        // The four metric cards with the pictures the core sends: blocks per item, the day's span, and a legend. The pictures
        // are drawings with no words on them, so the run's handle on them is the twin's toggle, which only a card that has a
        // picture and rows carries.
        yield return new Sheet(
            "today-metrics-pictures",
            () => TodayFor(Specimen(DayState.InRhythm, [], 0, withPlan: true), width: 1000),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-TODAY-15", "UI-TODAY-16", "UI-TODAY-14"],
            // UI-TODAY-14: the four cards by the names the specimen sends and TodayMetrics.Order lists. The specimen builds
            // all four for any state that draws metrics, so a card that loses its name fails the run.
            Requires: ["Table", "Delivery", "Reviews", "Day length", "Beyond the plan"]);
        yield return new Sheet(
            "today-earlier-day",
            () => TodayFor(Specimen(DayState.InRhythm, [], 0, withPlan: true), earlier: true),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-TODAY-11"],
            Requires: ["Back to today"]);
        yield return new Sheet(
            "today-sealed-day",
            () => TodayFor(
                Specimen(DayState.Sealed, [], 3, withPlan: true),
                sealedAt: new DateTimeOffset(2026, 10, 30, 18, 12, 0, TimeSpan.FromHours(5.5))),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-TODAY-11"],
            Requires: ["Reopen day"]);
        yield return new Sheet(
            "today-band-table",
            () => TodayFor(Specimen(DayState.InRhythm, [], 0, withPlan: true), bandTable: true),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-TODAY-10"],
            Requires: ["Items logged per workday", "Day", "Items", "Usual"],
            Expects: ["Show the chart"]);
        // The band's chart, which is where the usual range's ribbon is drawn: two tones split at the median, over the ground the
        // hero gives it. The row it settles is UI-TODAY-27, and its evidence is this picture: a ribbon has no words to require, and
        // a two-tone fill with the split in the wrong place looks plausible, so the split itself is pinned by BandRibbonTests.
        yield return new Sheet(
            "today-band-chart",
            () => TodayFor(Specimen(DayState.InRhythm, [], 0, withPlan: true)),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-TODAY-27"],
            // Two marks of the history, at the points this sheet drew them, checked as pixels: a dot must still be a dot. A filled shape
            // over it passes every word and tree check there is, and two sheets passed on this control while the marks were covered - the
            // points below had 0 dark pixels within twelve of them on the picture that passed. The picture's own pixels are the only
            // instrument that can say "the drawing is still there".
            // Measured on run 51435309747's own picture, which is the first run that ever drew this sheet at 1,200 points:
            // the seven dots of the history sit at x 11, 157, 303, 449, 741, 887 and 1,033 points, and the two below are the
            // second and the fifth of them. The coordinates before these were (738,290) and (169,276), which that run failed
            // with "the mark at 738,290 is not drawn: 0 dark pixel(s) within 6, expected at least 40" and the same at 169,276 -
            // the band had moved 33 points down under the old numbers, so the check was reading empty canvas and was right to
            // fail. Each dot here is a 6 by 6 point blob of about 170 dark pixels, well above the floor of 40.
            // Re-measured on run 51546203692's picture, which is the first that drew this page in the wide layout the 1,200 point
            // sheet is built for: the band sits 85 points higher than it did when the page was drawn compact, so the second dot's
            // mark moved from y 309 to y 224. The dot at 157,224 measures 70 dark pixels within six points, and the one at 741,324
            // still measures 128, both well above the floor of 40.
            ExpectsMarks: [(741, 324, 6, 40), (157, 224, 6, 40)],
            // The same page as today-yesterday-card with no last workday to wrap up: the card and its button are not drawn. Without
            // this, the pair of sheets would only prove that a card can be drawn, not that one is drawn when there is something to
            // wrap up and not otherwise.
            Absent: ["Wrap up Thursday"],
            // The three layers of the drawing, in the order that makes them all visible at once: ribbon, ticks, dots. Three faults
            // in one day were this one fault - the ribbon too faint to see, the dots under a solid fill, the ticks under it next -
            // and each time the element was in the tree and this sheet passed. The check reads the canvas's own children, so it
            // fails on the order whether or not this run's picture happens to hide one of them.
            BandLayers: true);
        // The last workday's card (the Mac's YesterdayCard, TodayCards.swift:381-410): the summary in two lines and the one
        // action that closes the day. Proves UI-TODAY-21, whose state was that nothing on Today offered the card at all.
        //
        // The day is Friday 30 October 2026, so its last workday is Thursday the 29th, and the words are the core's own: the line
        // already carries the weekday because the Mac's summary builds it that way. The action label is the control, so it is an
        // Expects; the two lines are text the sheet has to show, so they are Requires.
        yield return new Sheet(
            "today-yesterday-card",
            () => TodayFor(Specimen(
                DayState.InRhythm, [], 0, withPlan: true,
                yesterday: new YesterdayDto(
                    new DateOnly(2026, 10, 29),
                    "Thursday",
                    "Thursday: 4 of 5 planned done, 8 items logged",
                    "1 task is still open. Sealing takes under a minute.",
                    "Wrap up Thursday"))),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-TODAY-21"],
            Requires: ["Thursday: 4 of 5 planned done, 8 items logged", "1 task is still open. Sealing takes under a minute."],
            Expects: ["Wrap up Thursday"]);
        // The band under Increase Contrast: the third clause of UI-A11Y-04, which could not be drawn while the ribbon did not exist.
        // The same page as today-band-chart with the stronger values, so the difference on the sheet is the edge and the strengthened
        // hairlines and nothing else.
        yield return new Sheet(
            "today-band-contrast",
            () => TodayFor(Specimen(DayState.InRhythm, [], 0, withPlan: true)),
            CadenceColor.Canvas.Value(false),
            2,
            Contrast: true,
            Proves: ["UI-A11Y-04"],
            // The band's own label and the day's headline, so a contrast sheet cannot pass with the chart missing: the row is
            // about the chart under the stronger values, and the words are how the sheet says it is there.
            Requires: ["Items logged per workday", WordsFor(DayState.InRhythm, 0).Headline]);
        // The three designed widths, measured rather than assumed: the captures are 2000x2280, 1520x2280 and 840x2280 at 2x, which is
        // 1000, 760 and 420 points wide, the widths asked for. The classification itself is TodayGeometry's and its boundaries are
        // pinned by SystemTests at 479, 480, 800, 801 and 1200.
        yield return new Sheet(
            "today-width-wide", () => TodayFor(Specimen(DayState.InRhythm, [], 0, withPlan: true), width: 1000),
            // CORE-UI-087: three designed widths, and each sheet declares the one it must be drawn at, so a builder that used
            // the wrong number fails the run instead of drawing a convincing page at the wrong size.
            CadenceColor.Canvas.Value(false), 2, Proves: ["UI-WIN-05", "CORE-UI-087"], WidthIs: 1000,
            // CORE-UI-087's reflow, measured on the tree rather than eyeballed: the plan card announces "PLAN" and the metrics
            // card "TODAY", and at 1000 points the Mac puts the metrics to the right of the plan on the same rows.
            Placed: [("PLAN", "TODAY", Relative.Beside)],
            // The same words the compact sheet requires, so a layout that stopped keeping the day's own words at this width
            // fails here rather than passing because only the narrowest page was checked.
            Requires: [WordsFor(DayState.InRhythm, 0).Headline, WordsFor(DayState.InRhythm, 0).Sentence]);
        yield return new Sheet(
            "today-width-narrow", () => TodayFor(Specimen(DayState.InRhythm, [], 0, withPlan: true), width: 760),
            CadenceColor.Canvas.Value(false), 2, Proves: ["UI-WIN-05", "CORE-UI-087"], WidthIs: 760,
            // The same two areas at 760, where the Mac stacks them: the metrics card goes under the plan, on the same columns.
            Placed: [("PLAN", "TODAY", Relative.Below)],
            Requires: [WordsFor(DayState.InRhythm, 0).Headline, WordsFor(DayState.InRhythm, 0).Sentence]);
        yield return new Sheet(
            "today-width-compact", () => TodayFor(Specimen(DayState.InRhythm, [], 0, withPlan: true), width: 420),
            CadenceColor.Canvas.Value(false), 2, Proves: ["CORE-UI-086", "UI-WIN-05", "CORE-UI-087"], WidthIs: 420,
            // And at 420, the same stacking, so the narrowest page cannot pass with the metrics beside the plan.
            Placed: [("PLAN", "TODAY", Relative.Below)],
            // The compact page is the same day at 420 points, so the words that must survive the narrowest layout are the day's
            // own: its headline and its sentence, read from the same words the specimen draws.
            Requires: [WordsFor(DayState.InRhythm, 0).Headline, WordsFor(DayState.InRhythm, 0).Sentence]);
        // The hero with Tempo on it. No Today capture has ever drawn the figure, for two separate reasons: every one of them is
        // taken at 720 points, where the Mac hides Tempo on purpose (TodayGeometry.TempoFor), and the specimen carried no pose at
        // all, so there was nothing to draw even at a width that shows it. This sheet is 1000 points, the wide layout, and carries
        // the pose the core sends for a morning. It proves no row yet: the figure's presence in the tree is asserted here, but
        // whether it paints is a picture somebody has to read, which is the whole point of taking one.
        yield return new Sheet(
            "today-hero-tempo",
            () => TodayFor(
                Specimen(
                    DayState.Morning, [], 0, withPlan: true,
                    pose: Cadence.DesignSystem.Tempo.TempoPose.ForDayState(DayState.Morning).ToString().ToLowerInvariant()),
                width: 1000),
            CadenceColor.Canvas.Value(false), 2,
            Expects: ["Tempo"],
            // And the figure must stand on the hero's own ground: Tempo is rasterised into a bitmap, so the colour behind it is part
            // of the picture, and asking for the card's ground on a butter hero drew a white rectangle on butter. That passed every
            // word and tree check. The check asks the area the figure occupies for its most common colour and requires the world's
            // ground, from the token the hero is painted with rather than a literal.
            // The figure's own box, measured from the first picture that drew it: 870,64 to 994,236 points. The pose draws 22,205
            // pixels of its own colours there and 3.7 per cent pure white; a box built in the same place draws 0 and is 100 per
            // cent white. The thresholds sit between those two, and both numbers are in the comment because a threshold nobody can
            // check against a measurement is a number somebody made up.
            FigureIn: [(870, 64, 124, 172, 2000, 400)]);
        // The day off's card is the Mac's WeekCard: the label, "You sealed", the numeral with its unit, and the line about
        // days off. All four slots are words on the sheet, so the sheet can require them and the run fails if the card loses
        // one - which is what happened when it drew a single sentence of its own instead.
        yield return new Sheet(
            "today-day-off", () => TodayFor(Specimen(DayState.Weekend, [], 3)), CadenceColor.Canvas.Value(false), 2,
            Proves: ["UI-TODAY-19"],
            Requires: ["You sealed", "of 4 workdays", "Days off are never counted against you"]);
        // The hero's sentence box with two sentences of different lengths (UI-TODAY-05). The row says the Mac reserves two
        // lines for the sentence; one sheet cannot show a reserved height rather than a fitted one, so this draws both and
        // measures the two sentence blocks in the drawn tree, failing unless they are the same height.
        yield return new Sheet(
            "today-sentence-two-lengths",
            TodaySentenceLengths,
            CadenceColor.Canvas.Value(false),
            1,
            Proves: ["UI-TODAY-05"],
            Requires: [SentenceShort, SentenceLong]);

        // Today's log field with a line in it: the same two chips the panel draws, from the same control, plus the Log button the Mac
        // puts at the end of that row. This is the sheet UI-TODAY-18 was missing.
        yield return new Sheet("today-log-typed", () => TodayFor(Specimen(DayState.InRhythm, [], 0, withPlan: true), typed: LogLine),
            CadenceColor.Canvas.Value(false), 2,
            Proves: ["UI-TODAY-18"],
            Requires: ["Review", "PR #88"],
            // The Log button is a control, not a word. It was in Requires, which matches any text on the sheet, so this sheet passed
            // once with the button gone. Expects is the named-control rule: present under the name it announces, and visible.
            Expects: ["Log"]);
        // A workday with nothing logged yet and no metric to show: the TODAY card has no figures, so it says what will appear
        // there instead. No requirement yet - the sentence is written from the picture this draws, not from the code that
        // happens to hold it.
        yield return new Sheet(
            "today-nothing-yet",
            () => TodayFor(Specimen(DayState.NothingLogged, [], 0, withPlan: true, withMetrics: false)),
            CadenceColor.Canvas.Value(false),
            2);
        // No sheet of its own for StoreProblem: the day-state matrix above already draws it as "today-store-problem", with the
        // same specimen and the same default failure kind. Two sheets under one name is one picture lost, and the run says so.
        // The failure card's five kinds: the same layout, five different labels, bodies, actions and tones. A person who sees
        // one of these sees which failure it is from the card alone, so each kind gets its own sheet rather than one standing
        // for the set.
        yield return new Sheet(
            "today-store-busy",
            () => TodayFor(Specimen(DayState.StoreProblem, [], 0), failure: StoreFailureKind.Busy),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["CORE-UI-144"]);
        yield return new Sheet(
            "today-store-disk-full",
            () => TodayFor(Specimen(DayState.StoreProblem, [], 0), failure: StoreFailureKind.DiskFull),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["CORE-UI-147"]);
        yield return new Sheet(
            "today-store-newer-schema",
            () => TodayFor(Specimen(DayState.StoreProblem, [], 0), failure: StoreFailureKind.NewerSchema),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["CORE-UI-146"]);
        yield return new Sheet(
            "today-store-corrupt",
            () => TodayFor(Specimen(DayState.StoreProblem, [], 0), failure: StoreFailureKind.Corrupt),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["CORE-UI-148"]);
        yield return new Sheet(
            "today-store-denied",
            () => TodayFor(Specimen(DayState.StoreProblem, [], 0), failure: StoreFailureKind.Denied),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["CORE-UI-145"]);

        // Every day state the core can name, drawn. The Mac has a twenty-three-state matrix and the hero's colour world, its
        // kicker and its cards all change with the state, so a state with no sheet is a state nobody has looked at. The store
        // problem is left out of the loop because its five kinds have their own sheets above.
        foreach (var state in Enum.GetValues<Cadence.Contracts.DayState>())
        {
            if (state == Cadence.Contracts.DayState.StoreProblem) continue;
            // The first run is drawn below under a literal name, so it can claim UI-TODAY-24: a generated name cannot be read
            // out of source, and a claim that cannot be read is a claim the gate cannot check.
            if (state == Cadence.Contracts.DayState.FirstRun) continue;
            // A state's sheet claims the ledger row that describes it, where one exists. Until now none of these claimed
            // anything, because the name is generated and a generated name cannot be read out of source: a row proven by one
            // of these pictures was DONE on a read picture that nothing tied back to it. Weekend is the first, read on run
            // 51236931415: the mint world, "It is the weekend.", the sentence under it, the counts, and the week card's "No
            // sealed days yet this week.", which is the specimen's own zero rather than a gap (CORE-UI-075).
            yield return new Sheet(
                $"today-state-{Kebab(state.ToString())}",
                () => TodayFor(Specimen(state, [], 0, withPlan: true)),
                CadenceColor.Canvas.Value(false),
                2,
                Proves: state switch
                {
                    Cadence.Contracts.DayState.Weekend => ["CORE-UI-075"],
                    _ => null,
                });
        }
        // The first run, under its own literal name so it can claim its row. There used to be three sheets for this one
        // picture - today-state-first-run from the loop, today-setup-placeholder beside it, and a sweep copy - all identical to
        // the pixel, which the duplicate rule caught on run 51506177512. One state, one picture, one name.
        yield return new Sheet(
            "today-first-run",
            () => TodayFor(Specimen(Cadence.Contracts.DayState.FirstRun, [], 0, withPlan: false)),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-TODAY-24"],
            Requires: ["Cadence could not start setup."]);
        // The section head: the label and the search field on the first line, the page's title on the second
        // (LogParts.swift:57-80).
        yield return new Sheet(
            "log-entries",
            () => Log(),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-LOG-01", "UI-LOG-02", "CORE-UI-088"],
            Requires: ["Everything, in order.", "LOG"],
            // CORE-UI-088: day groups run newest first. Read off log-entries.png: Fri 30 Oct is above Thu 29 Oct. A picture
            // cannot prove this - the two headings are the same colour and either order draws - so it is asserted on the tree.
            OrderedWords: [("Fri 30 Oct", "Thu 29 Oct")]);
        // The Log with discreet mode on: rows are their place in the day and no ticket key is drawn (LogView.swift:339-376).
        yield return new Sheet(
            "log-entries-discreet",
            () => Log(discreet: true),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["CORE-UI-094"],
            Requires: ["Item 1"]);
        // The Log narrowed by a chip and a search, and the Log with nothing matching: two different facts, two sentences.
        yield return new Sheet("log-filtered", () => Log(new LogFilterState("retry", Family.Delivery)), CadenceColor.Canvas.Value(false), 2);
        // The log with no entries at all, which is not the same thing as a filter that matches nothing: nothing-matches keeps
        // the filter bar and says "Nothing matches", while a log nobody has written in has no groups and no rows to search.
        // No log-empty sheet here: empty-log-light-200 below draws the same empty Log at the same scale, and run 51435309747
        // failed the pair as "identical to log-empty: 100% of pixels the same, so one of the two pictures is lost". The older
        // name stays because it carries the light and dark pair and the 100 and 200 per cent pair with it.
        yield return new Sheet(
            "log-nothing-matches",
            () => Log(new LogFilterState("zzz")),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-LOG-10"],
            Requires: ["Nothing matches"]);
        // An entry logged after its day was wrapped: the mark beside its title.
        // The late entry's own badge (CORE-UI-093). LogView draws the words "After wrap-up" on the row and adds them to what the row
        // announces; the sheet drew the page for a month without asserting either, so the row had no evidence at all. This requires
        // the words, which is the mark a person reads.
        yield return new Sheet(
            "log-after-wrap-up",
            () => Log(withLate: true),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["CORE-UI-093"],
            Requires: ["After wrap-up"]);
        // An entry opened: the detail beside the list, with its versions and the actor that made each.
        // The detail with its links: each one with a Remove named for what it removes, and the way to add one. The row is a
        // write that already existed (entry.update carries a links array), so the sheet is the whole proof of the control.
        // This sheet is the light member of the theme pair below as well as the detail view itself: the pair's light sheet
        // used to draw the same view at the same scale and ground, and run 51445484028 failed the two as "identical to
        // log-detail: 100% of pixels the same, so one of the two pictures is lost". The generated light member is now skipped,
        // so one picture carries the light case and the dark member still gives the theme its dark twin.
        yield return new Sheet(
            "log-detail",
            () => LogWithDetail(),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-LOG-09", "UI-LOG-02", "UI-LOG-06", "UI-LOG-07"],
            Requires: ["Add a link", "Remove"]);
        // The Log at a width where the chip rows cannot fit on one line, so the wrap has its own capture rather than being
        // inferred from the detail sheet's column.
        yield return new Sheet("log-narrow-chips", () => Log(width: 340), CadenceColor.Canvas.Value(false), 2);
        // The footnote under the list is the row: what a proposal is worth until it is accepted, and that its origin does not
        // change when it is edited. Required as words, so a sheet that lost the line cannot pass.
        yield return new Sheet(
            "inbox-proposals",
            () => Inbox(),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-INBOX-03", "UI-INBOX-02", "UI-INBOX-01"],
            Requires: ["Proposed entries count for nothing until you accept them.", "Accept all", "Edit", "INBOX"]);
        // The inbox with nothing waiting: two lines in the Mac's own words rather than a blank page.
        // No sheet called inbox-empty here: empty-inbox-light-200 below draws the same empty inbox at the same scale, and two
        // names for one picture is one picture lost. The words matrix keeps the four combinations it was built for.
        // Today and the Log, as sections: the page the app opens, fed by a bridge, so the read path above the view is what
        // the sheet shows. Both name the specimen the bridge was given.
        yield return new Sheet(
            "today-section",
            () => Section(new Cadence.UI.Screens.Today.TodaySection(new FakeBridge())),
            CadenceColor.Canvas.Value(false),
            2,
            Requires: ["Ship the retry budget for the capture path"]);
        yield return new Sheet(
            "log-section",
            () => Section(new Cadence.UI.Screens.Log.LogSection(new FakeBridge())),
            CadenceColor.Canvas.Value(false),
            2,
            Requires: ["Merged the retry budget for the capture path"]);

        // The same three sections with discreet mode on, passed the way the frame passes it. The row for each claims the page
        // renames itself above the view, so the sheet has to be the section and not the view.
        yield return new Sheet(
            "today-section-discreet",
            () => Section(new Cadence.UI.Screens.Today.TodaySection(new FakeBridge(), discreet: () => true)),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-TODAY-26"],
            Requires: ["Task 1"]);
        yield return new Sheet(
            "log-section-discreet",
            () => Section(new Cadence.UI.Screens.Log.LogSection(new FakeBridge(), () => true)),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["CORE-UI-094"],
            Requires: ["Item 1"]);
        yield return new Sheet(
            "inbox-section-discreet",
            () => Section(new Cadence.UI.Screens.Inbox.InboxSection(new FakeBridge(), () => true)),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-INBOX-06"],
            Requires: ["Item 1", "Item 2"]);

        // The skeleton, caught while the read is genuinely in flight: the section is built the way the app builds it, asked for
        // its page against a bridge that takes three seconds, and photographed at 250 ms - past the 100 ms the section waits
        // before it draws a placeholder, well before the answer. The chapters' own words are forbidden, so if the page had
        // landed the sheet would say so rather than passing as a skeleton.
        yield return new Sheet(
            "insights-section-skeleton",
            () => new Grid(),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["CORE-UI-151"],
            Forbids: ["You finished 21 of the 25 tasks you planned."],
            AsyncRoot: async () =>
            {
                var section = new Cadence.UI.Screens.Insights.InsightsSection(
                    new FakeBridge(FakeBridge.Mode.Slow, TimeSpan.FromSeconds(3)));
                _ = section.LoadAsync();
                await Task.Delay(250);
                return section;
            });

        // The two refusals: what Today and the Log draw when the store will not answer. Each names the refusal it was given, so
        // the notice on the sheet is the section's own error path rather than a caption somebody typed.
        yield return new Sheet(
            "today-section-refused",
            () => Section(new Cadence.UI.Screens.Today.TodaySection(new FakeBridge(FakeBridge.Mode.Fails))),
            CadenceColor.Canvas.Value(false),
            2,
            Requires: ["The store refused the day."]);
        yield return new Sheet(
            "log-section-refused",
            () => Section(new Cadence.UI.Screens.Log.LogSection(new FakeBridge(FakeBridge.Mode.Fails))),
            CadenceColor.Canvas.Value(false),
            2,
            Requires: ["The store refused the log."]);

        // The Insights *section*, built the way the app builds it and fed by a bridge that answers: the page, and the notice
        // it draws when the store refuses the read. Two sheets, because a page and a refusal must not look like the same thing.
        yield return new Sheet(
            "insights-section",
            () => Section(new Cadence.UI.Screens.Insights.InsightsSection(new FakeBridge())),
            CadenceColor.Canvas.Value(false),
            2,
            // The chapter labels are drawn as kickers, so the words on the sheet are upper case: a requirement in sentence case
            // fails against a page that is right, which is how this sheet failed its first run.
            Requires: ["PLAN", "STREAK"]);
        yield return new Sheet(
            "insights-section-refused",
            () => Section(new Cadence.UI.Screens.Insights.InsightsSection(new FakeBridge(FakeBridge.Mode.Fails))),
            CadenceColor.Canvas.Value(false),
            2,
            Requires: ["The store refused the Insights."]);

        // The wrap-up under discreet mode, on TODAY: today's Ready step is the one with a stand-up, and in discreet mode the
        // stand-up is withheld with a line saying so rather than left as a gap (WrapUpSheet.swift:565-567, StandupPreview).
        // Yesterday's wrap-up has no stand-up at all - the Mac draws the late-seal lead and the two buttons and nothing else
        // (WrapUpSheet.swift:545-556) - so a sheet asking for the hidden line on yesterday was asking the wrong sheet.
        yield return new Sheet(
            "wrapup-ready-discreet",
            () => WrapUp(Cadence.DesignSystem.Sheets.WrapUpStepKind.Ready, discreet: true),
            CadenceColor.Canvas.Value(false),
            2,
            Requires: [Cadence.DesignSystem.Sheets.WrapUpFlow.StandupHidden]);

        // The detail with its title open as a field: the Edit button reads Done, and the field sits where the title was. The
        // field is opened through the same method the button calls, so the sheet shows the state the button produces.
        yield return new Sheet(
            "log-detail-title-edit",
            () => LogDetailEditing(),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-LOG-08"],
            Requires: ["Done"]);

        // The Inbox *section*, built the way the app builds it and fed by a bridge that answers, so the read path above the
        // view is the one under test: the count line, the footnote, and the notice on a refusal. The switch is named on the
        // sheet, because a slow read and a failed read must not look like the same picture.
        yield return new Sheet(
            "inbox-section",
            () => Section(new Cadence.UI.Screens.Inbox.InboxSection(new FakeBridge(), () => false)),
            CadenceColor.Canvas.Value(false),
            2,
            Requires: ["2 entries waiting for you."]);
        yield return new Sheet(
            "inbox-section-empty",
            () => Section(new Cadence.UI.Screens.Inbox.InboxSection(new FakeBridge(FakeBridge.Mode.Empty), () => false)),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-INBOX-04"],
            Requires: ["Nothing to review."]);
        yield return new Sheet(
            "inbox-section-refused",
            () => Section(new Cadence.UI.Screens.Inbox.InboxSection(new FakeBridge(FakeBridge.Mode.Fails), () => false)),
            CadenceColor.Canvas.Value(false),
            2,
            Requires: ["The store refused the Inbox."]);

        // A proposal being edited: the title is a field where it stood, Edit has become Done, and the origin line beside it has
        // not moved, which is the whole claim of the row (InboxView.swift:155-215).
        yield return new Sheet(
            "inbox-editing",
            () => Inbox(editing: "01JA0000000000000000000021"),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["CORE-UI-097"],
            Requires: ["Done", "Accept", "proposed by collected"]);
        foreach (var dark in new[] { false, true })
        {
            var theme = dark ? "dark" : "light";
            var ground = dark ? CadenceColor.Canvas.Value(true) : CadenceColor.Canvas.Value(false);
            yield return new Sheet($"inbox-words-{theme}", () => Inbox(), ground, 2, dark);
            yield return new Sheet(
                $"inbox-words-{theme}-discreet",
                () => Inbox(discreet: true),
                ground,
                2,
                dark,
                Proves: ["CORE-UI-154"],
                Requires: ["Item 1", "Item 2"],
                Forbids: ["Merged the retry budget for the capture path", "Reviewed the ADR for the pipe"]);
        }

        // The two empty states the frontend agent built, drawn at both scales and in both themes: at 200 percent the 40-point
        // vertical padding and the wrap of the hint line are what can be judged, and a dark sheet is the only way dark is
        // ever looked at. Eight pictures rather than six, because leaving one of the four combinations out is how a gap
        // becomes "probably fine".
        foreach (var dark in new[] { false, true })
        {
            var theme = dark ? "dark" : "light";
            var ground = dark ? CadenceColor.Canvas.Value(true) : CadenceColor.Canvas.Value(false);
            yield return new Sheet($"empty-log-{theme}-100", () => Log(empty: true), ground, 1, dark);
            yield return new Sheet($"empty-log-{theme}-200", () => Log(empty: true), ground, 2, dark);
            yield return new Sheet($"empty-inbox-{theme}-100", () => Inbox(empty: true), ground, 1, dark);
            yield return new Sheet($"empty-inbox-{theme}-200", () => Inbox(empty: true), ground, 2, dark);
        }
        // Discreet mode, drawn rather than described: the same specimen day and the same entries twice, with the flag off and
        // on, in both themes. Each discreet sheet is held to the four rules by the run itself - the title in its placeholder
        // form, every real title and the link's address absent from every word on the sheet, Tempo not in the tree even though
        // the page was built with it switched on, and a picture that differs from its own non-discreet twin. A sheet that shows
        // a real title fails the run; there is no way for it to pass and be wrong.
        foreach (var dark in new[] { false, true })
        {
            var theme = dark ? "dark" : "light";
            var ground = dark ? CadenceColor.Canvas.Value(true) : CadenceColor.Canvas.Value(false);
            var day = Specimen(DayState.InRhythm, [], 0, withPlan: true);
            var tasks = new[] { "Ship the retry budget for the capture path", "Review the ADR for the pipe", "Write the migration note" };
            yield return new Sheet($"today-words-{theme}", () => TodayFor(day), ground, 2, dark);
            yield return new Sheet(
                $"today-words-{theme}-discreet", () => TodayFor(day, discreet: true), ground, 2, dark,
                Requires: ["Task 1", "Task 2", "Task 3"], Forbids: tasks, Absent: ["Tempo"]);

            var titles = new[]
            {
                "Merged the retry budget for the capture path", "Reviewed the ADR for the pipe",
                "On call: paged twice, both resolved", "Claude Code session on the migration",
            };
            yield return new Sheet($"log-words-{theme}", () => Log(), ground, 2, dark);
            yield return new Sheet(
                $"log-words-{theme}-discreet", () => Log(discreet: true), ground, 2, dark,
                Requires: ["Item 1", "Item 2"], Forbids: titles);

            // Only the dark member: the light one is the hand-written log-detail sheet above, and drawing both made two
            // identical pictures. A missing twin is skipped by the pair rule rather than failed, so the dark member still
            // proves its own theme against the same view.
            if (theme != "light")
            {
                yield return new Sheet($"log-detail-words-{theme}", () => LogWithDetail(), ground, 2, dark);
            }
            yield return new Sheet(
                $"log-detail-words-{theme}-discreet", () => LogWithDetail(discreet: true), ground, 2, dark,
                Requires: ["Link 1"], Forbids: ["https://example.invalid/pull/88", "PR #88"]);
        }

        // Settings, one sheet per pane: a pane is what a person judges, and the whole window at once is too small to see
        // whether a chip lines up with its row. A sheet that draws nothing fails the run, so a picture here is evidence
        // that the pane draws rather than a claim that it does.
        // Read off settings-reminders.png on run 51236931415: the row, the three times with one chosen, the way to add another,
        // and the sentence that says when a change is kept.
        yield return new Sheet(
            "settings-reminders",
            () => SettingsPane("Reminders", ReminderRows()),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-SET-05"],
            Requires:
            [
                "Reminders",
                "Wrap-up reminders",
                "17:00",
                "17:30",
                "18:00",
                "Add time",
                "Times you add are saved when you add them.",
            ]);
        // Read off settings-capture.png: the three shortcuts, each in its own key capsule.
        yield return new Sheet(
            "settings-capture",
            () => SettingsPane("Capture", CaptureRows()),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-SET-06", "CORE-UI-125", "CORE-UI-133"],
            Requires:
            [
                "Capture",
                "Capture hotkey",
                "Ctrl+Alt+L",
                "Quick note",
                "Ctrl+Alt+N",
                "Discreet mode",
                "Ctrl+Alt+D",
            ]);
        // The recorder itself, which no sheet had drawn: UI-SET-12's third part is a control that changes what it says while
        // it listens, and only a sheet can show both states at once. The two are the Capture pane's own control, built the way
        // the pane builds it, and the second is started the way a press starts it.
        yield return new Sheet(
            "settings-hotkey-recorder",
            () => HotkeyRecorderSheet(),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-SET-12"],
            // What the control draws, read off settings-hotkey-recorder.png after run 51533658714 drew it: the idle chip says its
            // chord, and the listening one says "Type a shortcut" instead. The titles are not drawn - they are what the control
            // announces - so they are asserted as names, which is the same fact a screen reader gets. The first attempt required
            // "Capture hotkey" as a word and failed correctly: nothing draws it.
            Requires: ["Ctrl+Alt+L", "Type a shortcut"],
            Expects: ["Capture hotkey shortcut", "Quick note shortcut"]);
        // The refusal a person reads when they record a shortcut another action already holds. The words are the rule's own -
        // Hotkeys.Set asked with a chord Capture already has - and the row is the one the Capture pane inserts, in the same
        // place, so the sheet shows the pane's answer rather than a sentence written here.
        yield return new Sheet(
            "settings-hotkey-refused",
            () => SettingsPane("Capture", CaptureRowsWithRefusal(), height: 620),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-SET-12"],
            Requires: ["Ctrl+Alt+L is already used by Capture."]);
        // Read off settings-sources.png on run 51236931415: the rule at the top, a source waiting for approval with its exact
        // command, and a source that has synced with its own words.
        yield return new Sheet(
            "settings-sources",
            () => SettingsPane("Sources", SourceRows()),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["CORE-UI-126"],
            Requires:
            [
                "Sources",
                "A source only runs after you approve its exact command.",
                "GitHub",
                "gh pr list --author @me",
                "Pull requests you own",
                "Needs approval",
                "Approve",
                "Synced 2 hours ago",
                "Details",
            ]);
        yield return new Sheet("settings-tickets", () => SettingsPane("Tickets", TicketRows()), CadenceColor.Canvas.Value(false), 2,
            Proves: ["UI-SET-08"],
            // The pane's own words, taken from the constants the pane builds its rows with, so the sheet cannot pass with the
            // three rules missing.
            Requires:
            [
                Cadence.DesignSystem.Settings.TicketPane.PatternTitle,
                Cadence.DesignSystem.Settings.TicketPane.SelfInitiatedTitle,
                Cadence.DesignSystem.Settings.TicketPane.WindowTitle,
            ]);
        // Read off settings-privacy.png on run 51236931415: what is private, what presence keeps, and the one line that says
        // why a notification cannot leak anything.
        yield return new Sheet(
            "settings-privacy",
            () => SettingsPane("Privacy", PrivacyRows()),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-SET-09", "CORE-UI-129"],
            Requires:
            [
                "Privacy",
                "Private notes",
                "Always private",
                "Presence",
                "Timestamps only, never apps or window titles",
                "Encrypted at rest",
                "Notifications show counts only, so there is nothing to hide.",
            ]);
        // The lock-screen sentence has two branches and settings-privacy photographs one of them: with reminders unable to name a
        // task it says there is nothing to hide. This sheet is the other branch, where they may name one and the pane says what
        // hiding titles on a locked screen would take and that this build cannot tell yet. Named for the branch, not for the
        // pane, so nobody later reads either sheet as covering both.
        yield return new Sheet(
            "settings-privacy-titles",
            () => SettingsPane("Privacy", PrivacyPane.Rows(StoreSpecimen(), notificationTitles: true)),
            CadenceColor.Canvas.Value(false),
            2);
        // Read off settings-data.png on run 51236931415: where the log lives, its size, the backup rule, the three actions and
        // the promise about quitting.
        yield return new Sheet(
            "settings-data",
            () => SettingsPane("Data", DataRows()),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-SET-10", "CORE-UI-130"],
            Requires:
            [
                "Data",
                "Your log",
                "C:/Users/you/AppData/Local/Cadence",
                "Size",
                "4.5 MB",
                "Latest backup",
                "Today. 14 daily and 8 weekly are kept.",
                "Back up now",
                "Show folder",
                "Restore",
                "Export data",
                "Delete all data",
                "Quitting never deletes anything, and uninstalling leaves your data in place.",
            ]);
        // Read off settings-about.png on run 51236931415: the version, the three facts about what leaves the app, and the font's
        // licence.
        // F-098's switch, in the pane where settings live.
        yield return new Sheet(
            "settings-about-update",
            () => SettingsPane("About", AboutUpdateRows()),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["CORE-UI-132"],
            Requires:
            [
                "About",
                "Update",
                "v0.2.0 is available: https://github.com/Lakinstinct/Cadence-winV2/releases/tag/v0.2.0",
                "One request a day, to this app's own release page, and only because you turned the update check on. Nothing is downloaded or installed.",
            ]);
        yield return new Sheet(
            "settings-about",
            () => SettingsPane("About", AboutRows()),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-SET-11", "CORE-UI-132"],
            Requires:
            [
                "About",
                "Cadence 0.1.0",
                "Network calls by this app",
                "None. Cadence makes no network calls.",
                "Network calls by approved sources",
                "None approved.",
                "App isolation",
                "On",
                "Fonts",
                "Geist Mono, SIL OFL 1.1",
            ]);
        // The approval sheet, claimed on its own picture: read on run 51236931415 and drawing "Approve GitHub?", the sentence
        // about running only after approval, the exact command, the one variable it reads by name, the purpose line, and Cancel
        // beside "Approve this command" (CORE-UI-127). The row used to cite the Sources pane's two tests, which are evidence for
        // the pane and not for this sheet.
        yield return new Sheet(
            "settings-source-sheet",
            () => SourceSheet(),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["CORE-UI-127"],
            // UI-SET-12's source half: the words the sheet draws, read off settings-source-sheet.png - the question, the
            // promise that it runs only after approval, the command, the one variable it reads, and both buttons. The row's
            // other two parts are the restore sheet (CORE-UI-131, which asserts its own) and the hotkey recorder, which no
            // sheet draws at all.
            Requires:
            [
                "Approve GitHub?",
                "It runs only after you approve",
                "gh pr list --author @me",
                "Reads one variable: GH_TOKEN",
                "Cancel",
                "Approve this command",
            ]);
        // The restore sheet, claimed on its own picture: read on run 51236931415 and drawing "Restore from a backup", the Mac's
        // sentence, three dated backups each with Show in folder, the folder they sit in, and Done (CORE-UI-131).
        yield return new Sheet(
            "settings-restore-sheet",
            () => RestoreSheet(),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["CORE-UI-131"],
            // The Mac's own sentence, required so that the copy cannot move again without the run saying so. Written from the
            // Mac's words rather than from a picture, which is the one departure from the usual order and is deliberate: the
            // picture that will draw it has not run yet, and the alternative is another window in which the sentence can drift
            // silently, which is exactly how the invented one got in.
            Requires:
            [
                "Restore from a backup",
                "Restoring never overwrites your log. Cadence cannot restore from inside the app yet, so your backups stay as they are.",
                "Show in folder",
                "Done",
            ]);
        // F-064's question, claimed on its own picture: the folder, what is in it, what happens after, and the safe answer
        // emphasised. The behaviour behind the buttons is asserted elsewhere - the core's own bridge harness empties a store and
        // finds the file that records setup gone, and DataPaneTests maps each label back to its action - because a sheet can
        // show that the question is asked and cannot show that the answer was carried out.
        yield return new Sheet(
            "settings-data-delete",
            () => DeleteAllSheet(),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["CORE-UI-130", "UI-SET-10"],
            Requires:
            [
                "Delete all data?",
                "Your log, its 3 backups and its settings will be deleted. This cannot be undone.",
                "C:/Users/you/AppData/Local/Cadence",
                "Cadence goes back to first run, as it was the first time you opened it.",
                "Cancel",
                "Delete everything",
            ]);
        // The two settings sheets with the effects setting forced on. Both are an 820-wide view with the 540-wide sheet
        // centred in it, so 410 is the sheet's own centre and, at half the padding, a point in its top band.
        yield return new Sheet(
            "settings-source-sheet-reduced",
            () => SourceSheet(),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-A11Y-05"],
            ExpectsPixels: [(410, (int)(CadenceSpace.SheetPadding / 2), CadenceTheme.ReducedGlassValue(false).ToHexRgb())],
            Reduced: true);
        yield return new Sheet(
            "settings-restore-sheet-reduced",
            () => RestoreSheet(),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-A11Y-05"],
            ExpectsPixels: [(410, (int)(CadenceSpace.SheetPadding / 2), CadenceTheme.ReducedGlassValue(false).ToHexRgb())],
            Reduced: true);
        // The window's own notice when Windows will not deliver notifications, so the one state that only appears on a machine
        // with them turned off is still judged from a capture.
        // Notifications denied: the window says so, says what it costs, and offers the one thing that fixes it. The words are
        // read off this sheet's picture on run 51230862979.
        yield return new Sheet(
            "window-notifications-off",
            () => NotificationsOff(),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-NOTIF-06"],
            Requires:
            [
                "Notifications are off for Cadence.",
                "Windows will not deliver notifications for Cadence, so reminders arrive as tray balloons without their buttons.",
                "Open Windows settings",
                "Not now",
            ]);
        // The issue banner: a write that did not land, with the text still copyable and one way to put it away. Two sheets,
        // because the banner has two shapes - with the text to copy and without it.
        // UI-WIN-07: the banner's two buttons, by the words each one carries. The sheet builds IssueBanner itself, so both
        // labels are drawn unconditionally when there is text to copy, and the no-text shape draws only the one that puts it
        // away - which the second sheet forbids rather than leaves unmentioned.
        yield return new Sheet(
            "window-issue-banner",
            () => IssueBanner(),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-WIN-07"],
            Requires: ["Copy my text", "Dismiss"]);
        yield return new Sheet(
            "window-issue-banner-no-text",
            () => IssueBanner(canCopy: false),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-WIN-07"],
            Requires: ["Dismiss"],
            Forbids: ["Copy my text"]);
        // The floating capture bar, with a line the core's parser would have chipped: the one surface that is a window rather
        // than a section, so a capture is the only way to judge it without a desktop.
        yield return new Sheet(
            "capture-bar",
            () => CaptureBar(),
            CadenceColor.Canvas.Value(false),
            2,
            // The three chips, by the whole name each one carries - the chip's visible words, not its label alone, which is what
            // a screen reader announces. These are exact: the check compares names, not substrings, so "Shipped" alone would
            // never match "kind Shipped" and the sheet would fail while the picture was right.
            // UI-CAP-03's two halves that a word and a band can carry: the Return key cap is on the line row with the label a reader
            // hears (the Mac's CaptureKeyHint, accessibilityLabel "Return saves", CaptureBarView.swift:313-325), and the app's face is
            // drawn in the 26-point slot beside it. "Return saves" is an exact name, so a bar without the cap fails this sheet.
            Expects: ["kind Shipped", "ticket ACME-482913 assigned", "duration 45m", "time now", "family Delivery", "Return saves"],
            // UI-CAP-03's icon: the slot is the line row's first column, 26 points wide and as tall as the row, so this band is that
            // column and nothing else - the field's words start eight points to its right and cannot pass it. The numbers are the
            // geometry, not a measurement: 26 by 26 points at the sheet's 2x is 2,704 pixels, and the tile's rounded corners and its
            // own light pixels leave well over 1,500 of them that are neither the card's ground nor white. An empty slot draws none of
            // them and fails. The first capture after this was written is where the drawn count gets read and the number tightened.
            FigureIn: [(16, 16, 26, 44, 1500, 800)],
            // UI-CAP-01: the bar's rounded corner, measured off capture-bar.png. The sheet is the bar itself, 1240x240 at 2x,
            // so both top corners are canvas while the ground eight pixels down the middle is the card. The width is not a pixel
            // check: the bar fills the sheet, so 1240 at 2x is 620 logical is what the run's own capture line reports.
            // Points are strictly inside the sheet, and the colours are six digits: an eight digit hex with alpha never matches.
            // Logical points: the checker multiplies by the sheet's scale before sampling, so a 2x capture's pixel
            // coordinates are these doubled. At 2x, (1,1) is pixel (2,2), (619,1) is (1238,2) and (310,4) is (620,8).
            ExpectsPixels:
            [
                (1, 1, "#F2F1F7"),
                (619, 1, "#F2F1F7"),
                (310, 4, "#FFFFFF"),
            ],
            // UI-CAP-11: the hint under the field, in the Mac's own words (CaptureAdapter.swift:52). The row is the half a person
            // reads on screen; what the words promise - Tab moving between chips, a click changing one - belongs to UI-CAP-13 and
            // UI-CAP-05 and is not claimed here. Requires matches text anywhere in the tree, so this says the words are drawn;
            // the picture is what shows them under the field, and nothing in the tree says where they sit.
            Requires: [Cadence.DesignSystem.Capture.CaptureBar.Hint],
            Proves: ["CORE-UI-043", "UI-CAP-03", "UI-CAP-11", "UI-CAP-01"]);
        // The bar before anything is typed: the empty line's own message, which is the one state with no chips on it.
        yield return new Sheet(
            "capture-bar-empty",
            () => CaptureBar(text: null),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["CORE-UI-042"]);
        // The bar just after an empty line's Enter: the message it says instead of saving, which is UI-CAP-08's other half,
        // and now named on the sheet rather than only in the row's prose.
        // Nothing is substituted - the view runs the same refusal the keypress runs.
        yield return new Sheet(
            "capture-bar-empty-save",
            () => CaptureBar(text: null, refused: true),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-CAP-08"],
            Requires: ["Write a few words first, and I will work out the rest"]);
        // A save that did not land (UI-CAP-09): the reason takes the line under the field, the words stay where they were, and
        // the bar does not close. A sheet cannot press Enter, so the builder asks for the same save the key makes and throws
        // if the field lost its words or the bar closed - the two things a still would have to be trusted about otherwise.
        yield return new Sheet(
            "capture-bar-save-failure",
            () => CaptureBar(saveFailure: "The store is busy."),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-CAP-09"],
            Requires: ["The store is busy."]);

        // The bar's own field with a line longer than it can show, unfocused (UI-CAP-03). Same rule as the panel's field and
        // the same Mac reference: the line ends in an ellipsis while the field is idle. The builder throws unless the trimmed
        // line is the one showing.
        yield return new Sheet(
            "capture-bar-long-line",
            CaptureBarLongLine,
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-CAP-03"],
            Requires: [LongLine]);

        // A log field with more words than it can show, unfocused (UI-PANEL-16). The Mac's field truncates at the tail with an
        // ellipsis when it is not being edited (CaptureBarView.swift:390-393); a WinUI text box clips instead, which cut the
        // panel's own line to "Review the retry budge". The picture is for a person to read, and the builder throws unless the
        // trimmed line is the one showing, which is the half a tree cannot see.
        yield return new Sheet(
            "panel-log-long-line",
            LogFieldLongLine,
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-PANEL-16"],
            Requires: [LongLine]);

        // The up arrow's recall (UI-CAP-12): the field carries the last line logged today and says it is editing, and saving
        // replaces that line rather than adding a second one. A sheet cannot press a key, so the builder asks for the recall
        // and then the save, and throws if either half of the rule did not happen.
        yield return new Sheet(
            "capture-bar-recall",
            // An empty field, because up belongs to the caret when there are words: CaptureBar.Recall refuses a line when the
            // field already holds one, which is why this sheet brought nothing back on run 51506177512.
            () => CaptureBar(text: null, recalled: true),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-CAP-12"],
            Requires: [Cadence.DesignSystem.Capture.CaptureBar.EditingHint]);

        // The quick-note shortcut's bar: the kind starts as a note rather than being read from the words.
        yield return new Sheet(
            "capture-bar-note",
            () => CaptureBar(note: true),
            CadenceColor.Canvas.Value(false),
            2,
            // The kind the shortcut starts with, and the same tokens under it: what makes this sheet its own picture is the
            // kind chip reading Note where the words would have given Shipped.
            Expects: ["kind Note", "ticket ACME-482913 assigned", "duration 45m", "time now"]);
        // The duplicate offer: an entry a collector already found that this line looks like, with the two answers the core's
        // own sentence names.
        yield return new Sheet(
            "capture-bar-duplicate",
            () => CaptureBar(duplicate: true),
            CadenceColor.Canvas.Value(false),
            2,
            // The offer's own sentence, which is the one thing this variant draws that the plain bar does not: without it the
            // sheet is the plain bar under a second name, which is what it was until the answer became known.
            Requires: ["Looks like the same entry already found: Shipped the parser."],
            Proves: ["CORE-UI-047"]);
        // First run, at the three steps that carry something besides words: the store's own facts, a command to approve, and
        // the one permission that exists on this side.
        // The words are read off this sheet's own picture (first-run-welcome.png on run 51236931415): the headline, the promise
        // that the log stays on this PC, and the two things the step says about what it sends.
        yield return new Sheet(
            "first-run-welcome",
            () => FirstRun(FirstRunStep.Welcome),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-FR-01", "UI-FR-03", "UI-FR-04", "UI-FR-06", "UI-FR-02", "CORE-UI-134"],
            Requires:
            [
                "Hello. I keep time for your work.",
                "Your log stays on this PC.",
                "runs only a command you approve",
                "Get started",
            ],
            // UI-FR-02: art and text share the width five to seven. Measured off first-run-welcome.png: at 2x the lavender art
            // ends at pixel 633 and the white text panel starts at 634, which is 5/12 of 1520 to within a pixel. The pair
            // pins the boundary, so a split that drifted fails the run. The row's other half, a minimum step height of 56,
            // is a layout rule no sheet can measure.
            ExpectsPixels:
            [
                (316, 280, "#D9CCFF"),
                (317, 280, "#FFFFFF"),
            ]);
        // Read off first-run-your-data.png on the same run: where the log lives, that it is optional, and the drive's own fact.
        yield return new Sheet(
            "first-run-your-data",
            () => FirstRun(FirstRunStep.YourData),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-FR-01", "UI-FR-03", "UI-FR-04", "UI-FR-06", "CORE-UI-135"],
            Requires:
            [
                "Your log lives here.",
                "It is optional, and you can change it in Settings.",
                "~/AppData/Roaming/Cadence",
                "BitLocker is on for this drive, so your log is encrypted at rest.",
                "Back",
                "Continue",
            ]);
        // Read off first-run-github.png on the same run: the exact command, what it reads and sends, and the three ways on.
        yield return new Sheet(
            "first-run-github",
            () => FirstRun(FirstRunStep.GitHub),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-FR-01", "UI-FR-03", "UI-FR-04", "UI-FR-06", "CORE-UI-136"],
            Requires:
            [
                "Bring in your GitHub work?",
                "gh pr list --author @me --json number,title,mergedAt",
                "Every 30 minutes. Talks to github.com.",
                "Reads your PRs and reviews, and sends nothing from your log.",
                "Approve this command",
                "Skip for now",
                "Continue",
            ]);
        // The two steps that had no sheet: Claude Code and History, the pair that offer Skip.
        // Read off first-run-claude-code.png: the command, what it does not read, and the three ways on.
        yield return new Sheet(
            "first-run-claude-code",
            () => FirstRun(FirstRunStep.ClaudeCode),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-FR-01", "UI-FR-03", "UI-FR-04", "UI-FR-06", "CORE-UI-137"],
            Requires:
            [
                "Log your Claude Code sessions?",
                "cadence setup claude-code --apply",
                "Nothing from your code or prompts is read.",
                "Copy the command",
                "Skip for now",
                "Continue",
            ]);
        // Read off first-run-history.png: the import command, that the dry run writes nothing, and that it sends nothing.
        yield return new Sheet(
            "first-run-history",
            () => FirstRun(FirstRunStep.History),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-FR-01", "UI-FR-03", "UI-FR-04", "UI-FR-06", "CORE-UI-138"],
            Requires:
            [
                "Start with some history?",
                "Backfilled entries are always labelled as backfilled.",
                "cadence import genai ~/Downloads/october-usage.csv --map maps/october-app.json --dry-run",
                "The dry run writes nothing; run it again without --dry-run to import. It reads only that file and sends nothing.",
                "Copy the import command",
                "Skip for now",
                "Continue",
            ]);
        // Read off first-run-permissions.png: the one switch, and the honest sentence about what Windows does not have yet.
        yield return new Sheet(
            "first-run-permissions",
            () => FirstRun(FirstRunStep.Permissions),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-FR-01", "UI-FR-03", "UI-FR-04", "UI-FR-06", "CORE-UI-139"],
            Requires:
            [
                "One small permission.",
                "Both are optional, and you can change them in Settings.",
                "Open Cadence at login",
                "So your day is tracked without you thinking about it.",
                "Plan and wrap-up reminders do not run on Windows yet, so there is no switch for them here.",
                "Finish",
            ]);
        // The forming state: the page under fifteen counted workdays. It gives the count it has, the reason the chapters
        // wait, and what is still true - not a bare sentence saying there is not enough yet.
        yield return new Sheet(
            "insights-forming",
            () =>
            {
                var view = new InsightsView { Width = 876 };
                view.Show(InsightsFormingSpecimen());
                return view;
            },
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["CORE-UI-098"],
            Requires: ["YOUR PATTERNS", "5", "of 15 workdays", "Trends appear after three weeks, because two points are not a pattern.", "Until then, here is what is already true."]);
        // The page as it opens: the range segments, and the chapters under them. It asserted nothing of its own until CORE-UI-108
        // came to it - a sheet that draws a whole page and requires no words is a sheet that only has to be non-blank.
        yield return new Sheet("insights-chapters", () => Insights(), CadenceColor.Canvas.Value(false), 2,
            Proves: ["UI-INSIGHT-01", "CORE-UI-108", "UI-INSIGHT-13"],
            // The three segments in the Mac's own order, from the design system's own labels rather than retyped here, and the twin
            // link every chapter with a picture carries while its picture is up.
            Requires:
            [
                .. Cadence.DesignSystem.Insights.InsightsRanges.All.Select(range => Cadence.DesignSystem.Insights.InsightsRanges.Title(range)),
                "Show table",
            ],
            // UI-INSIGHT-13's voice half: each chart is one named element whose name is the sentence the core sent with its figures, so a
            // screen reader reads the chart rather than announcing an image. The name is asserted as a control name, not as words on the
            // sheet, because that is what it is.
            Expects: ["Share of plan done by week."]);
        // The same page with every picture put away: each chapter shows its table and the capsule says Show chart, which is the other
        // half of the twin. Without this sheet the label's second word would be a claim about code rather than a picture.
        yield return new Sheet("insights-chapter-tables", () => Insights(tables: true), CadenceColor.Canvas.Value(false), 2,
            Proves: ["UI-INSIGHT-13"],
            Requires: ["Show chart"],
            // The picture must be gone, not merely hidden behind the table: the label is the same either way, so the absence is what
            // says the switch happened.
            Forbids: ["Show table"]);
        // One sheet per picture, so each chart can be judged on its own and its parity row can move by itself.
        yield return new Sheet("insights-plan-weeks", () => Insights(ChartKind.PlanWeeks), CadenceColor.Canvas.Value(false), 2,
            Proves: ["CORE-UI-099", "CORE-UI-109"],
            Requires: ChapterWords(ChartKind.PlanWeeks));
        yield return new Sheet("insights-streak-road", () => Insights(ChartKind.StreakRoad), CadenceColor.Canvas.Value(false), 2,
            Proves: ["CORE-UI-100", "CORE-UI-109"],
            Requires: ChapterWords(ChartKind.StreakRoad));
        yield return new Sheet("insights-consistency-calendar", () => Insights(ChartKind.ConsistencyCalendar), CadenceColor.Canvas.Value(false), 2,
            Proves: ["CORE-UI-101", "CORE-UI-109"],
            Requires: ChapterWords(ChartKind.ConsistencyCalendar));
        yield return new Sheet("insights-split-bar", () => Insights(ChartKind.SplitBar), CadenceColor.Canvas.Value(false), 2,
            Proves: ["CORE-UI-102", "CORE-UI-109"],
            Requires: ChapterWords(ChartKind.SplitBar));
        yield return new Sheet("insights-week-bars", () => Insights(ChartKind.WeekBars), CadenceColor.Canvas.Value(false), 2,
            Proves: ["CORE-UI-103", "CORE-UI-109"],
            Requires: ChapterWords(ChartKind.WeekBars));
        yield return new Sheet("insights-strata", () => Insights(ChartKind.Strata), CadenceColor.Canvas.Value(false), 2,
            Proves: ["CORE-UI-104", "CORE-UI-109"],
            Requires: ChapterWords(ChartKind.Strata));
        yield return new Sheet("insights-slip-reasons", () => Insights(ChartKind.SlipReasons), CadenceColor.Canvas.Value(false), 2,
            Proves: ["CORE-UI-105", "CORE-UI-109"],
            Requires: ChapterWords(ChartKind.SlipReasons));
        yield return new Sheet("insights-day-shape", () => Insights(ChartKind.DayShape), CadenceColor.Canvas.Value(false), 2,
            Proves: ["CORE-UI-106", "CORE-UI-109"],
            Requires: ChapterWords(ChartKind.DayShape));
        yield return new Sheet("insights-count-tiles", () => Insights(ChartKind.CountTiles), CadenceColor.Canvas.Value(false), 2,
            Proves: ["CORE-UI-107", "CORE-UI-109"],
            Requires: ChapterWords(ChartKind.CountTiles));
        // The streak chapter with the setting that hides it: the chapter is gone rather than drawn at zero, and the other
        // eight are still there, which is what UI-INSIGHT-17 claims (InsightsView.swift:39-52, 82-85).
        yield return new Sheet(
            "insights-streak-hidden",
            () => Insights(showStreak: false),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-INSIGHT-17"],
            Forbids: ["Streak"]);
        // Proof: the four cards from a specimen range, and the same cards after an export that passed.
        // Proof draws no Tempo: the screen is what leaves the app, and a mood figure on it would be a claim about the person
        // rather than about the work. The sheet says so by absence, which is the only way a still can prove nothing is there.
        yield return new Sheet(
            "proof-cards",
            () => Proof(),
            CadenceColor.Canvas.Value(false),
            2,
            // Words read off the picture this sheet drew on run 51230862979: the check control in the head, the two cards' own
            // headings, and no Tempo anywhere - which is the row that says a proof carries no mood figure.
            // The four core rows joined them after this sheet's picture was read against each one: the four cards with the
            // range's presets and This month chosen (CORE-UI-117), the inclusion list with a policy and a count on every line
            // (CORE-UI-118), and the manager preview rows each carrying time, title, ticket where there is one, and origin
            // (CORE-UI-119). CORE-UI-121 is not here: its card and its Copy codes button are drawn, but half of what it
            // claims is the codes reaching the clipboard, and nothing in this tree asserts that.
            Proves: ["UI-PROOF-01", "UI-PROOF-02", "UI-PROOF-03", "UI-PROOF-04", "UI-PROOF-08", "UI-PROOF-10", "CORE-UI-117", "CORE-UI-118", "CORE-UI-119", "CORE-UI-121"],
            Requires:
            [
                // The four cards and their headings.
                "COVERAGE", "WHAT YOUR MANAGER SEES", "CODES YOU COPIED", "WHAT LEAVES THIS MAC",
                // The range's four presets, which is what a custom range sits beside.
                "This week", "This month", "This cycle", "Custom",
                // The export policies, one plain line each.
                "Task and entry titles, ticket keys and links", "Notes and digest entries, title kept back",
                "Entries you excluded, hashes only", "Private notes and reasons", "AI sessions and usage",
                // The rows the manager sees, with the origin beside each.
                "Planned done on counted days", "self", "observed", "agent", "collected",
                "Check a file",
            ],
            Absent: ["Tempo"]);
        // The screen after an export that passed: the codes that went into a stand-up, what leaves the machine in plain lines,
        // the export's own button and the status block that says the chain is intact. Every word here was read off the picture
        // this sheet drew on run 51230862979.
        yield return new Sheet(
            "proof-exported",
            () => Proof(withOutcome: true),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-PROOF-05", "UI-PROOF-06", "UI-PROOF-07", "UI-PROOF-09"],
            Requires:
            [
                "CODES YOU COPIED", "Copy codes", "W7K2QD",
                "WHAT LEAVES THIS MAC", "The app itself makes no network calls.",
                "Export and check", "Exported and checked.", "Chain intact",
            ]);
        // Recap's hub: four cards on their colour worlds, the earlier list, and the line under them.
        // The hub's four cards and the earlier list: last full week, this month, the cycle and since the last 1:1
        // (RecapHub, the Mac's four kinds). The words are required, so a hub missing a kind cannot pass.
        yield return new Sheet(
            "recap-hub",
            () => Recap(),
            CadenceColor.Canvas.Value(false),
            2,
            // The four kinds the Mac offers, and the line that says what a recap can be copied as - both read off this sheet's
            // picture on run 51230862979.
            Proves: ["UI-RECAP-01", "UI-RECAP-06", "UI-RECAP-07"],
            Requires:
            [
                "WEEK 44", "OCTOBER", "THIS CYCLE", "SINCE YOUR LAST 1:1", "EARLIER",
                "Every recap copies as plain text or Markdown.",
            ]);
        // Tempo: every pose on one page with its note, and one state at three hours of a day.
        yield return new Sheet("tempo-poses", () => new Cadence.UI.Tempo.TempoSheet(), CadenceColor.Canvas.Value(false), 2);
        // The panel in every row of its table, one sheet per row, from the Mac's own twelve specimens of the same names
        // (PanelSpecimens.swift): the same state, the same plan, the same note. A row can be judged and moved on its own.
        yield return new Sheet("panel-first-run", () => Panel(DayState.FirstRun), CadenceColor.Canvas.Value(false), 2,
            Proves: ["CORE-UI-029"]);
        // The panel's field with a line in it. This is the sheet UI-PANEL-16 was missing: the Mac's kind chip and link chip inside
        // the field, in the place of the key hint, and the hint gone because the chips take its place (PanelView.swift:355-360).
        yield return new Sheet("panel-log-typed", () => Panel(DayState.Morning, typed: LogLine), CadenceColor.Canvas.Value(false), 2,
            Proves: ["UI-PANEL-16"],
            Requires: ["Review", "PR #88"],
            Absent: ["Ctrl+Alt+L"]);
        yield return new Sheet(
            "panel-morning-no-plan", () => Panel(DayState.Morning, carried: PanelTasks(SpecimenDay, [TaskStatus.Open, TaskStatus.Open], Origin.SelfReported)),
            CadenceColor.Canvas.Value(false), 2,
            // The three areas a wide-open day draws, read on this sheet's own picture: the headline and the day under it, the
            // carried tasks with their count, the log field with its shortcut, the day's one action ("Plan your day") and the
            // footer. The row used to add "Enjoy the day" with "Working after all" to this list; that pair belongs to the day-off
            // panel (PanelContent.swift:132), which is panel-day-off's picture, not this one's.
            Proves: ["CORE-UI-030", "UI-PANEL-14", "UI-PANEL-18"],
            // UI-PANEL-18: the day's one action, by the words the panel builds it from (PanelContent.PlanDay).
            Requires: ["Plan your day"]);
        yield return new Sheet(
            "panel-yesterday-open", () => Panel(
                DayState.YesterdayOpen,
                carried: PanelTasks(SpecimenDay, [TaskStatus.Open, TaskStatus.Open, TaskStatus.Open], Origin.SelfReported)),
            CadenceColor.Canvas.Value(false), 2,
            Proves: ["CORE-UI-031"]);
        // The tick that waits for Undo: the held row reads done and the count says so.
        yield return new Sheet(
            "panel-in-rhythm", () => Panel(
                DayState.InRhythm,
                plan: PanelTasks(
                    SpecimenDay,
                    [TaskStatus.Done, TaskStatus.Done, TaskStatus.Open, TaskStatus.Open, TaskStatus.Open, TaskStatus.Open, TaskStatus.Open]),
                held: PanelId(2),
                items: 8,
                startedAt: "09:41"),
            CadenceColor.Canvas.Value(false), 2,
            Proves: ["CORE-UI-032", "CORE-UI-040", "UI-PANEL-06", "UI-PANEL-12", "UI-PANEL-01"],
            // UI-PANEL-12: a done row is dimmer than an open one. The two areas are the first done row's line and the first open
            // row's line on this sheet, and the measure is each area's ink - the mean of its darkest tenth - so the shared ground
            // cancels. Measured on the capture at 2x: the done row's ink is 134.8 against the open row's 105.9.
            DimmerThan: [(67, 133, 280, 20, 67, 253, 280, 20, 12)],
            // Read off panel-in-rhythm.png on run 51236931415: the tick that is still waiting for its four seconds, the count
            // that says so, and the one action that takes it back.
            Requires:
            [
                "Right in your rhythm.",
                "Today's plan",
                "Logged, 3 of 7",
                "Undo",
                "Ship the retry budget for the ACME capture path",
                "1 more in Today",
                "Log something",
                "Open Cadence",
                "Insights",
                "Recap",
                "Day off",
            ],
            // UI-PANEL-01: the panel's 340 width and its rounded corner, measured off panel-in-rhythm.png rather than described.
            // The sheet is the panel plus the host's 24 padding, so at 2x the panel runs x48..x727 with the canvas either side,
            // and its top-left corner at (48,48) is canvas because the corner is round - a square corner would be panel there.
            // The shadow is still not asserted by anything.
            // Logical points, as above: the panel is 340 wide at x24..x363, its corner starts at (24,24), and the middle of a
            // 527 high sheet is y263. At 2x those are pixels 48..727 across, which is what the capture measures.
            ExpectsPixels:
            [
                (23, 263, "#F2F1F7"),
                (24, 263, "#FFFFFF"),
                (363, 263, "#FFFFFF"),
                (364, 263, "#F2F1F7"),
                (24, 24, "#F2F1F7"),
                (48, 24, "#FFFFFF"),
            ]);
        yield return new Sheet(
            "panel-wrap-up-due", () => Panel(
                DayState.WrapUpDue,
                plan: PanelTasks(SpecimenDay, [TaskStatus.Done, TaskStatus.Done, TaskStatus.Dropped, TaskStatus.Open, TaskStatus.Open]),
                items: 9,
                startedAt: "09:41"),
            CadenceColor.Canvas.Value(false), 2,
            Proves: ["CORE-UI-033", "UI-PANEL-18"],
            // UI-PANEL-18: wrap-up due, with the count the panel puts in the button.
            Requires: ["Wrap up"]);
        // A11Y-05: glass becomes the solid panel colour. The two sheets are the same panel at the same state, one built with the
        // setting off and one with it on, and each states the colour its card is drawn in at a point inside the card's own ground.
        // That is the requirement measured rather than described: if the flag reached nothing, the second sheet asserts the panel
        // colour and the run fails on the pixel.
        yield return new Sheet(
            "panel-nothing-logged",
            () => Panel(DayState.NothingLogged),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-A11Y-05", "CORE-UI-034"],
            ExpectsPixels: [(32, 60, CadenceColor.Card.Value(false).ToHex())]);
        yield return new Sheet(
            "panel-nothing-logged-reduced",
            () => Panel(DayState.NothingLogged),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-A11Y-05"],
            ExpectsPixels: [(32, 60, CadenceTheme.ReducedGlassValue(false).ToHexRgb())],
            Reduced: true);
        // The floating surface on its own, with the effects setting forced on. It is the sixth caller of the setting and the
        // only one with no screen of its own, so it is drawn here as itself rather than inside somebody else's picture. The
        // point is in its top padding band, which is InnerPadding, where nothing but the ground is drawn.
        yield return new Sheet(
            "surface-floating-reduced",
            () => new Cadence.UI.Components.CadenceSurface { Kind = Cadence.UI.Components.SurfaceKind.Floating, Width = 400, Height = 160 },
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-A11Y-05"],
            ExpectsPixels: [(200, (int)(CadenceSpace.S16 / 2), CadenceTheme.ReducedGlassValue(false).ToHexRgb())],
            Reduced: true);
        yield return new Sheet(
            "panel-sealed", () => Panel(
                DayState.Sealed,
                plan: PanelTasks(SpecimenDay, [TaskStatus.Done, TaskStatus.Done, TaskStatus.Done, TaskStatus.Slipped, TaskStatus.Done]),
                items: 8,
                sealedAt: "18:12"),
            CadenceColor.Canvas.Value(false),
            2,
            // Read off panel-sealed.png on run 51236931415: the seal's own line with its time and count, the plan under a sealed
            // heading, the slipped row drawn as a dashed circle rather than a tick, and the one action the state offers.
            Proves: ["CORE-UI-035"],
            Requires:
            [
                "Day sealed.",
                "Sealed at 18:12, 8 items logged.",
                "Plan, sealed",
                "4 of 5",
                "Log something",
                "See last week's recap",
            ]);
        yield return new Sheet("panel-day-off", () => Panel(DayState.Leave), CadenceColor.Canvas.Value(false), 2,
            Proves: ["CORE-UI-036"]);
        yield return new Sheet(
            "panel-paused", () => Panel(
                DayState.Paused,
                plan: PanelTasks(SpecimenDay, [TaskStatus.Done, TaskStatus.Done, TaskStatus.Open, TaskStatus.Open, TaskStatus.Open]),
                items: 7,
                startedAt: "09:41",
                pausedUntil: "15:00"),
            CadenceColor.Canvas.Value(false),
            2,
            // Read off panel-paused.png on run 51236931415: the pause's own strip with the time and Resume, the plan beneath it
            // still tickable, and the field still there because logging by hand is not paused.
            Proves: ["CORE-UI-037", "UI-PANEL-08"],
            Requires:
            [
                "Capture is paused.",
                "7 items logged since 09:41.",
                "Capture paused until 15:00.",
                "Resume",
                "Today's plan",
                "2 of 5",
                "Log something",
            ]);
        yield return new Sheet(
            "panel-source-behind", () => Panel(
                DayState.SourceBehind,
                plan: PanelTasks(SpecimenDay, [TaskStatus.Done, TaskStatus.Done, TaskStatus.Open, TaskStatus.Open, TaskStatus.Open]),
                items: 7,
                startedAt: "09:41",
                behindSource: "GitHub",
                behindLastSync: "13:40"),
            CadenceColor.Canvas.Value(false),
            2,
            // Read off panel-source-behind.png on run 51236931415: the source's own line with its last sync, the one action that
            // opens Sources, and the day's plan beneath it untouched by the lag.
            Proves: ["CORE-UI-038", "UI-PANEL-09"],
            Requires:
            [
                "A source is behind.",
                "7 items logged since 09:41.",
                "GitHub last synced at 13:40.",
                "Sources",
                "Today's plan",
                "2 of 5",
                "Log something",
            ]);
        // Read off panel-store-problem.png on run 51236931415: "I cannot read your log.", the disabled field that says logging is
        // off until it is fixed, the one action that opens the window, and a footer without Day off.
        yield return new Sheet(
            "panel-store-problem",
            () => Panel(DayState.StoreProblem),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["CORE-UI-039", "UI-PANEL-10", "UI-PANEL-17"],
            Requires:
            [
                "I cannot read your log.",
                "Nothing can be saved until this is fixed.",
                "Logging is off until the log is fixed",
                "Open Cadence to fix",
                "Open Cadence",
                "Insights",
                "Recap",
            ]);
        yield return new Sheet(
            "panel-discreet", () => Panel(
                DayState.Planned,
                plan: PanelTasks(SpecimenDay, [TaskStatus.Done, TaskStatus.Done, TaskStatus.Open, TaskStatus.Open, TaskStatus.Open]),
                items: 8,
                startedAt: "09:41",
                discreet: true),
            CadenceColor.Canvas.Value(false), 2);
        // The sheets: the morning plan, the wrap-up at three of its steps, and the sealing moment's end state.
        // The plan sheet's frame: one width, one top edge, the same corner as every sheet, and the actions with the primary
        // rightmost (SheetFrame, SheetLayout.swift).
        yield return new Sheet(
            "plan-sheet",
            () => PlanSheet(planned: 2),
            CadenceColor.Canvas.Value(false),
            2,
            // From the picture: the question, the three groups, the field's own button, the quiet note and the two footer actions.
            Proves: ["UI-SHEET-01", "UI-SHEET-02", "UI-SHEET-03", "UI-SHEET-04", "UI-SHEET-06", "CORE-UI-049"],
            Requires:
            [
                "What matters today?", "Carried over", "Suggested from your sources", "Added by you",
                "Start the day", "Later", "Not working today:", "Leave", "Sick", "Holiday",
            ]);
        // The same plan sheet with the effects setting forced on. UI-A11Y-05 is the rule that glass becomes the solid panel
        // colour, and the plan sheet is one of the five surfaces that ask the setting and had no sheet to prove it. The
        // point is in the top padding band at the border's own centre, where nothing but the ground is drawn.
        yield return new Sheet(
            "plan-sheet-reduced",
            () => PlanSheet(planned: 2),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-A11Y-05"],
            ExpectsPixels: [((int)(CadenceSize.SheetWidth / 2), (int)(CadenceSpace.SheetPadding / 2), CadenceTheme.ReducedGlassValue(false).ToHexRgb())],
            Reduced: true);
        // Eleven planned: a quiet note under the field rather than a block, and Start the day still there. The words are read off
        // its own picture on run 51230862979.
        yield return new Sheet(
            "plan-sheet-quiet-note",
            () => PlanSheet(planned: 9),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-SHEET-05", "CORE-UI-050"],
            Requires:
            [
                "That is a lot for one day. You can still start, and anything open can move to tomorrow.",
                "Start the day",
            ]);
        // One open task, with the three answers and their keys: Done with D, Move to tomorrow with M, Drop it with X
        // (WrapUpSheet.swift:520-560, docs/SPEC.md 4.8). No requirement on its first commit: the harness draws only on Windows,
        // so a requirement written before the first run is an assumption, and three runs went red tonight on assumptions about
        // sheets that were right. It gets the words the picture carries once a run has drawn it.
        yield return new Sheet(
            "wrapup-task",
            () => WrapUp(Cadence.DesignSystem.Sheets.WrapUpStepKind.Task),
            CadenceColor.Canvas.Value(false),
            2,
            // The words are the ones the sheet carries, read off its own picture on run 51230862979 rather than assumed.
            // One question at a time, with the step bar above it, is UI-SHEET-07: the picture shows one task and four steps.
            Proves: ["UI-SHEET-07", "UI-SHEET-08", "UI-SHEET-12", "CORE-UI-052"],
            Requires: ["How did this one go?", "Done", "Move to tomorrow", "Drop it", "Not yet"]);
        // Yesterday, still inside its grace window: the sheet says which day, leads with the late seal, and has no tiles.
        // Yesterday's wrap-up in the two places it says something different. The task step names the day it belongs to; the
        // ready step is where the late-seal sentence is drawn (WrapUpSheetView.ReadyStep), so that is the sheet that can prove
        // it. The specimen day is Thursday 29 October, so yesterday is Wednesday the 28th - the earlier sheet asserted
        // "Thursday", which was the assertion being wrong rather than the sheet.
        yield return new Sheet(
            "wrapup-yesterday",
            () => WrapUp(Cadence.DesignSystem.Sheets.WrapUpStepKind.Task, yesterday: true),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["CORE-UI-055"],
            Requires: ["Wrap up Wednesday, 2 left"],
            Forbids: ["Anything else today?"]);
        yield return new Sheet(
            "wrapup-yesterday-ready",
            () => WrapUp(Cadence.DesignSystem.Sheets.WrapUpStepKind.Ready, yesterday: true),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["CORE-UI-055"],
            Requires: ["Ready to close Wednesday", Cadence.DesignSystem.Sheets.WrapUpFlow.LateSeal, "Seal Wednesday"]);
        // The two loading states: Insights' skeleton lines, and the section placeholder a section with no model draws.
        yield return new Sheet(
            "insights-skeleton",
            () => new Cadence.UI.Screens.Insights.InsightsSkeleton { Width = 720 },
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["CORE-UI-151"]);
        yield return new Sheet(
            "section-placeholder",
            () => new Cadence.UI.Screens.Insights.SectionPlaceholder("Insights") { Width = 720 },
            CadenceColor.Canvas.Value(false),
            2,
            // No Proves: nothing draws this placeholder yet, and a sheet that named a row would be claiming a person sees it.
            // It is here so the component's own drawing is on record; the row moves when a section actually shows it.
            Requires: ["Cadence could not find where it keeps your work log"]);
        // The four tiles, one of them counted twice and one carrying a note, which is the state the taps and the hold produce
        // (WrapUpSheet.swift:600-640). The four labels are required, so a step missing a tile cannot pass.
        // Move on an open task opens its reason chips. No requirement yet: this sheet has never been drawn, and the words it
        // carries are written after a run shows them (the rule the three red runs earned).
        yield return new Sheet(
            "wrapup-reason",
            () => WrapUp(Cadence.DesignSystem.Sheets.WrapUpStepKind.Reason),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-SHEET-09"]);
        yield return new Sheet(
            "wrapup-signals",
            () => WrapUp(Cadence.DesignSystem.Sheets.WrapUpStepKind.Signals),
            CadenceColor.Canvas.Value(false),
            2,
            // From the picture: the four tiles and their counts, and the line that says what a tap and a hold do. The note the
            // harness sets is not drawn on the tile, so it is not required - requiring it would fail a sheet that is right.
            Proves: ["UI-SHEET-10", "CORE-UI-053"],
            Requires: ["Tap what happened.", "Led a meeting", "Challenged a decision", "Mentored someone", "Handled an incident", "Continue"]);
        // Ready to close: how many tasks are done of how many, the items logged, the stand-up preview and its copy hint, and the
        // seal with its key (WrapUpSheet.swift:544-570).
        yield return new Sheet(
            "wrapup-ready",
            () => WrapUp(Cadence.DesignSystem.Sheets.WrapUpStepKind.Ready),
            CadenceColor.Canvas.Value(false),
            2,
            // From the picture: the kicker, the count line, the copy hint and the two controls.
            Proves: ["UI-SHEET-11", "CORE-UI-054"],
            Requires: ["Ready to close", "3 of 3 done, and 9 items logged.", "Seal Thursday", "Not yet"]);
        // The same ready step with the effects setting forced on: the same rule on a second surface, at the same point in the
        // sheet's own padding band.
        yield return new Sheet(
            "wrapup-ready-reduced",
            () => WrapUp(Cadence.DesignSystem.Sheets.WrapUpStepKind.Ready),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-A11Y-05"],
            ExpectsPixels: [((int)(CadenceSize.SheetWidth / 2), (int)(CadenceSpace.SheetPadding / 2), CadenceTheme.ReducedGlassValue(false).ToHexRgb())],
            Reduced: true);
        // The sealing moment, in the two frames worth having: half way through the sweep, when the circle has covered the
        // ground the sheet was read on but not its words, and the end state it holds. A sheet of the end state alone could not
        // tell a sweep from a cut.
        yield return new Sheet(
            "sealing-mid-sweep",
            () => Sealing(0.5),
            ColorWorld.Forest.Bg.Value(false),
            2,
            // UI-SHEET-13 is this frame: the sweep, with Tempo tucked in under its blanket and the words over it. The words are required
            // by name as well as expected as a set, so a sheet that lost one of them fails for the row and not only for the set.
            Proves: ["CORE-UI-056", "UI-SHEET-13"],
            Expects: [$"{SealingView.Headline} {SealingView.Line}"],
            Requires: ["Sealed.", "Everything is accounted for. Rest well."]);
        yield return new Sheet(
            "sealing",
            () => Sealing(),
            ColorWorld.Forest.Bg.Value(false),
            2,
            Proves: ["CORE-UI-056"],
            Expects: [$"{SealingView.Headline} {SealingView.Line}"]);
        // The recap story, which had never been captured: its first frame, over the world it is drawn on.
        // The other three ranges, drawn from the week's own frames and compared against them before they are drawn, so
        // CORE-UI-115's claim is checked rather than inferred from a picture of one range.
        yield return new Sheet(
            "recap-story-ranges",
            () => RecapStoryForRanges(),
            CadenceColor.Canvas.Value(false),
            1,
            Proves: ["CORE-UI-115"],
            // The words required are the captions the sheet itself draws, taken from the same array the drawing reads, so a
            // caption cannot change without the requirement changing with it. The first version of this sheet required the
            // recap's own uppercase name ("OCTOBER"), which the story frame does not draw: the frame draws the sentence-case
            // caption, so run 51469135324 failed a sheet that was drawing exactly what it should.
            Requires: [
                RecapStoryRanges.Month, RecapStoryRanges.Cycle, RecapStoryRanges.OneOnOne,
                "The week you planned, told back."]);
        // Frame 1, the first page of the story. It used to assert nothing at all: CORE-UI-110 was DONE on a picture somebody
        // read, and a frame that lost its headline tomorrow would still pass.
        //
        // It does not carry the tiles band its siblings carry, and this is not an omission. Read on the capture from run
        // 51514111968: frame 1 is the opening page - the pager's five dashes with the first one filled, "Week 44", Close, the
        // Tempo figure, the headline, the sentence, "Copy as text" and "Next". There is no tiles grid on it and no "Back",
        // because it is the first frame. The guard that was put here first asked for both and failed the sheet on run
        // 51521006292 with "nothing is drawn in the figure's area" and "the sheet should say Back and does not" - the check
        // was wrong, not the frame. What it asserts now is what it draws.
        yield return new Sheet(
            "recap-story",
            () => RecapStory(),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["CORE-UI-110"],
            Requires:
            [
                "Week 44",
                "The week you planned, told back.",
                "Four of five workdays, and the plan held its shape.",
                "Copy as text",
                "Next",
            ]);
        // The five frames from the core's own payload, drawn one under another. This is the sheet CORE-UI-110 to 114 are
        // proven by: the other story sheets build their frames here, and a row that says "from the core's own frames" cannot
        // be proven by a frame this file invented. The band under each frame that carries tiles is asked for 10,000 drawn
        // pixels, the same floor as the other story sheets, at the same place in that frame.
        // One to one, not 2x: five frames one under another are 2,800 points tall, and a 2x capture of that is 5,600 pixels,
        // past the 4,096 a render target will hold - the sheet came back 1,317x4,096 with the frames squeezed to fit and every
        // band in it measured at the wrong place. At 1x the sheet is 900x2,800, the bands are where the points say they are, and
        // the tiles are still 56 pixels each.
        yield return new Sheet(
            "recap-story-from-the-core",
            RecapStoryFromWire,
            CadenceColor.Canvas.Value(false),
            1,
            Proves: ["CORE-UI-110", "CORE-UI-111", "CORE-UI-112", "CORE-UI-113", "CORE-UI-114"],
            Requires: [
                "The week you planned, told back.", "21 of 25 planned tasks done.", "Nine merges, six reviews.",
                "In rhythm four days of five.", "Sealed on Friday, 30 October.",
                "25 Planned", "21 Done", "9 Merged", "6 Reviewed", "9 Usual start", "18 Usual end",
                "Back", "Next", "Done",
            ],
            FigureIn: [
                (511, 68 + 560, 357, 300, 10000, 850),
                (511, 68 + 1120, 357, 300, 10000, 850),
                (511, 68 + 1680, 357, 300, 10000, 850),
            ]);
        // Discreet mode on the two screens most likely to be on a shared one: a recap is named after what happened and a proof is
        // the thing people send each other, so both say "Item 1" and neither prints a real title or a ticket key.
        yield return new Sheet(
            "recap-hub-discreet",
            () => Recap(discreet: true),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-RECAP-08"],
            // Only the place form is required here, and nothing is forbidden: a recap is named after a range, so "Week 44" is a
            // date label rather than a work title, and forbidding it would fail a correct sheet. The rule this row carries is
            // about a recap's own name, which is what EarlierRow and the card's announced name redact.
            Requires: ["Item 1"]);
        yield return new Sheet(
            "proof-discreet",
            () => Proof(discreet: true),
            CadenceColor.Canvas.Value(false),
            2,
            Proves: ["UI-PROOF-11"],
            Requires: ["Item 1"],
            Forbids: ["Merged the retry budget for the capture path", "ACME-482913"]);
        // One sheet per frame of the story, so each frame's row can be judged on its own page rather than on the first one. Each
        // requires the pager's own two words and its frame's caption, which is what UI-RECAP-03 claims a frame carries; the five
        // together are the five colour worlds UI-RECAP-04 claims.
        for (var frame = 1; frame < 5; frame++)
        {
            yield return new Sheet(
                $"recap-story-frame{frame + 1}",
                () => RecapStory(frame),
                CadenceColor.Canvas.Value(false),
                2,
                Proves: ["UI-RECAP-03", "UI-RECAP-04"],
                // The last frame's pager reads Done rather than Next, because there is nothing after it: requiring Next there
                // failed a sheet that was right, which is the same class of mistake as the upper-case chapter labels.
                // The legend prints every count beside its tile, which is the Mac's rule for a frame's table. Requiring one of
                // the frame's own lines makes the sheet prove the legend is drawn, not only that the tiles are.
                Requires: (frame == 4 ? new[] { "Back", "Done" } : new[] { "Back", "Next" })
                    .Concat(Legend(frame)).ToArray(),
                FigureIn: TilesBand(frame));
        }
    }

    /// <summary>Recap's hub, built the way the core answers one.</summary>
    private static FrameworkElement Recap(bool discreet = false)
    {
        var view = new RecapView { Width = 1000, Discreet = discreet };
        RecapDto Card(RecapKind kind, string name, string title, string span, DateOnly from, DateOnly to, int percent, string note) =>
            new(kind, new RangeDto(RangeKind.Week, from, to, title), Frames(title), name, title, span, percent, null, note);

        var today = new DateOnly(2026, 10, 30);
        var hub = new RecapHubDto(
            today,
            Card(RecapKind.Weekly, "Week 44", "Week 44, 26 to 30 Oct", "26 to 30 Oct", new DateOnly(2026, 10, 26), today, 79, "Most of your plan got done."),
            Card(RecapKind.Monthly, "October", "October", "1 to 30 Oct", new DateOnly(2026, 10, 1), today, 71, "October ran ahead of September."),
            Card(RecapKind.Cycle, "This cycle", "This cycle, 1 Oct to 30 Oct", "1 to 30 Oct", new DateOnly(2026, 10, 1), today, 64, "The cycle is 12 days in."),
            Card(RecapKind.OneOnOne, "Since my last 1:1", "Since my last 1:1", "16 to 30 Oct", new DateOnly(2026, 10, 16), today, 82, "Two weeks of steady delivery."),
            new DateOnly(2026, 10, 16),
            new List<RecapRefDto>
            {
                new("week 43", RecapKind.Weekly, "Week 43", new DateOnly(2026, 10, 19), new DateOnly(2026, 10, 23)),
                new("week 42", RecapKind.Weekly, "Week 42", new DateOnly(2026, 10, 12), new DateOnly(2026, 10, 16)),
                new("month 9", RecapKind.Monthly, "September", new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 30)),
            },
            "Every recap copies as plain text or Markdown.");
        view.Show(hub);
        return view;
    }

    /// <summary>
    /// The band a frame's tiles land in, in the sheet's own points before the 2x scale: below the words, above the footer.
    /// Null for the first and last frames, which carry no tiles and so are not asked for any.
    /// <para>
    /// On 23 Dec this sheet passed with that band empty. Run 51392632629 reported recap-story-frame3 green at 1,015 colours
    /// and 5.9 per cent drawn, and the picture was a headline, a paragraph and four buttons over 530 consecutive rows of bare
    /// ground: zero non-ground pixels at all 1,800 columns. Both of those figures are the whole sheet, and the words alone
    /// supply them, so neither says anything about where the ink is. The tile count was no better: it counted squares in the
    /// tree, and the tree is not the picture.
    /// </para>
    /// <para>
    /// So the sheet asks the picture, with the rule the figure check already uses: the area's own dominant colour is its
    /// ground, everything that is neither that nor white is drawn. Twenty thousand drawn pixels is far below the smallest
    /// frame here - nine solid 56-point tiles are 112,896 at 2x - and far above the 0 an empty band measures.
    /// </para>
    /// </summary>
    private static IReadOnlyList<(int X, int Y, int W, int H, int MinDrawn, int MaxWhitePermille)>? TilesBand(int frame)
    {
        if (frame >= 4) return null;
        // The frame lays itself out as the Mac does: above 720 points the words take 1.25 shares of the inner width and the
        // tiles take the rest, right-aligned. On a 900-point sheet that is the words to x 479 and the figures from 511 to 868,
        // under the caption at y 68. The old band was the full width under the words, which is where a stacked frame puts its
        // tiles - and the frames are not stacked at this width.
        //
        // The floor is 10,000 and the lightest banded frame here draws 47,000: fifteen tiles of 56 points on the 15-tile frame,
        // 54,000 on the 27-tile one and 81,000 on the 46-tile one, all at 2x. An empty band draws 0, so the floor sits five times
        // below the emptiest drawn frame and above nothing at all.
        //
        // The white cap is 850 rather than the 100 this check used to carry, because on four of the five deep worlds the frame's
        // ink IS #FFFFFF: a band of white tiles is 700 to 760 per mille white and is the drawing, not a box over it. The floor is
        // what catches a missing drawing; a box covering the whole band still fails it, because then the band's dominant colour
        // is white itself and nothing is left that is not the ground.
        return [(511, 68, 357, 300, 10000, 850)];
    }

    /// <summary>
    /// The story's five frames, each on its own deep world, which is what the Mac's story does: opening, plan, delivery,
    /// rhythm and closing. One frame was enough for a sheet that only showed the opening; it made the four frame sheets four
    /// names for one picture, which is worse than no sheet because it looks like proof.
    /// </summary>
    private static List<RecapFrameDto> Frames(string title) =>
    [
        new(0, title, "The week you planned, told back.", "reviewer",
            Headline: "The week you planned, told back.",
            Paragraph: "Four of five workdays, and the plan held its shape.",
            Deep: Deep(Cadence.DesignSystem.Recap.RecapTokens.Butter)),
        new(1, title, "What you planned, and what held.", "tick", 0.8,
            Tiles: [new RecapTileDto("Planned", 25), new RecapTileDto("Done", 21, Outlined: true)],
            Headline: "21 of 25 planned tasks done.",
            Paragraph: "Two moved to next week, two dropped.",
            Deep: Deep(Cadence.DesignSystem.Recap.RecapTokens.Blue)),
        new(2, title, "What reached other people.", "parcel", 0.6,
            Tiles: [new RecapTileDto("Merged", 9, Cadence.Contracts.Family.Delivery), new RecapTileDto("Reviewed", 6, Cadence.Contracts.Family.Review)],
            Headline: "Nine merges, six reviews.",
            Paragraph: "Four of the merges were your own idea.",
            Deep: Deep(Cadence.DesignSystem.Recap.RecapTokens.Mint)),
        new(3, title, "The shape of your days.", "friend", 0.5,
            Tiles: [new RecapTileDto("Usual start", 9), new RecapTileDto("Usual end", 18)],
            Headline: "In rhythm four days of five.",
            Paragraph: "One day ran long; the week still closed on time.",
            Deep: Deep(Cadence.DesignSystem.Recap.RecapTokens.Rose)),
        new(4, title, "Sealed, and what it is worth.", "chat",
            Headline: "Sealed on Friday, 30 October.",
            Paragraph: "Everything above is on your proof, and nothing is sent unless you send it.",
            Deep: Deep(Cadence.DesignSystem.Recap.RecapTokens.Lilac)),
    ];

    /// <summary>
    /// The words a frame's legend prints, one line per run with a count: "21 Done". Read off the frames' own tiles rather than
    /// written again, so a frame whose counts change cannot leave the requirement behind.
    /// </summary>
    private static IEnumerable<string> Legend(int frame) =>
        Frames("Week 44")[frame].Tiles?.Where(tile => tile.Count > 0).Select(tile => $"{tile.Count} {tile.Label}") ?? [];

    /// <summary>
    /// A frame's deep world, taken from the design tokens rather than written here: the five hexes used to be literals in this
    /// file, and four of the five were not the Mac's - the rose frame was drawn on #4A1220 where the Mac draws #A8124A, which
    /// is a different colour and not a shading of it. A fixture that writes its own tokens cannot be wrong about them.
    /// </summary>
    private static RecapDeepDto Deep(Cadence.DesignSystem.Recap.RecapDeep deep) =>
        new(deep.Name, deep.Background, deep.Ink);

    /// <summary>Proof's four cards, from a range built the way the core answers one.</summary>
    private static FrameworkElement Proof(bool withOutcome = false, bool discreet = false)
    {
        var view = new ProofView { Width = 960, Discreet = discreet };
        var range = new RangeDto(RangeKind.Month, new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 30), "1 to 30 Oct");
        var day = new DateOnly(2026, 10, 29);
        List<ProofPreviewItemDto> preview =
        [
            new("01JA0000000000000000000011", "Merged the retry budget for the capture path", "Merged the retry budget for the capture path", "ACME-482913", "14:02", "pr.merged", "delivery", "collected", day),
            new("01JA0000000000000000000012", "Reviewed the ADR for the pipe", "Reviewed the ADR for the pipe", null, "11:40", "review.given", "review", "self", day),
            new("01JA0000000000000000000013", "incident.handled, title hidden", null, null, "09:12", "incident.handled", "ownership", "observed", day.AddDays(-1)),
            new("01JA0000000000000000000014", "Claude Code session on the migration", "Claude Code session on the migration", null, "16:15", "genai.session", "ai", "agent", day.AddDays(-1)),
        ];
        var coverage = new ProofCoverageDto(
            range, 412, 356, 48, 8, 21, 1, 412, 19, 19, 15, 19, preview);
        List<WitnessDto> witnesses =
        [
            new("W7K2QD", new DateOnly(2026, 10, 29), new DateTimeOffset(2026, 10, 29, 17, 40, 0, TimeSpan.FromHours(5.5))),
            new("M4XB91", new DateOnly(2026, 10, 28), new DateTimeOffset(2026, 10, 28, 18, 2, 0, TimeSpan.FromHours(5.5))),
        ];
        view.Show(coverage, witnesses);
        view.ShowSources(["github"]);
        if (withOutcome)
        {
            view.ShowOutcome(
                "Exported and checked.",
                "2026-10-01_2026-10-30.cadence-proof.json, in Proofs. Chain intact, and 2 codes can be checked against your stand-ups.",
                true, "9f2c41e07ab3d6c1d4e5f60718293a4b5c6d7e8f90a1b2c3d4e5f60718293a4b", false);
        }
        return view;
    }

    /// <summary>The Log with a few entries, one per family so every colour is on the sheet.</summary>
    private static FrameworkElement Log(
        LogFilterState? filter = null, bool withLate = false, double width = 720, bool empty = false, bool discreet = false)
    {
        var view = new LogView { Width = width, Discreet = discreet };
        if (filter is not null) view.ApplyFilter(filter);
        var entries = empty ? [] : LogEntries(withLate);
        view.Show(filter is { IsClear: false } ? entries.Where(e => Matches(e, filter)).ToList() : entries);
        return view;
    }

    private static List<EntryDto> LogEntries(bool withLate = false)
    {
        var day = new DateOnly(2026, 10, 30);
        List<EntryDto> entries =
        [
            Entry("01JA0000000000000000000011", day, EntryKind.PrMerged, Family.Delivery, "Merged the retry budget for the capture path", new DateTimeOffset(2026, 10, 30, 14, 2, 0, TimeSpan.FromHours(5.5))),
            Entry("01JA0000000000000000000012", day, EntryKind.ReviewGiven, Family.Review, "Reviewed the ADR for the pipe", new DateTimeOffset(2026, 10, 30, 11, 40, 0, TimeSpan.FromHours(5.5))),
            Entry("01JA0000000000000000000013", day.AddDays(-1), EntryKind.IncidentHandled, Family.Ownership, "On call: paged twice, both resolved", null),
            Entry("01JA0000000000000000000014", day.AddDays(-1), EntryKind.GenaiSession, Family.Ai, "Claude Code session on the migration", new DateTimeOffset(2026, 10, 29, 16, 15, 0, TimeSpan.FromHours(5.5))),
        ];
        if (withLate)
        {
            entries.Add(Entry(
                "01JA0000000000000000000015", day, EntryKind.WorkDone, Family.Delivery,
                "Wrote the migration note after wrapping the day up",
                new DateTimeOffset(2026, 10, 30, 21, 5, 0, TimeSpan.FromHours(5.5)), afterSeal: true));
        }
        return entries;
    }

    /// <summary>
    /// Six entries for the found card (UI-TODAY-17): the five the card draws and a sixth it must leave for the whole list, with a
    /// ticket on the first so the row's ticket chip has something to carry. The sixth is the assertion: a card that drew every
    /// entry it was given would be a card that stopped counting at five and never said there was more.
    /// </summary>
    private static List<EntryDto> FoundEntries()
    {
        var day = new DateOnly(2026, 10, 30);
        return
        [
            Entry("01JA0000000000000000000021", day, EntryKind.PrMerged, Family.Delivery, "Merged the retry budget for the capture path", new DateTimeOffset(2026, 10, 30, 14, 2, 0, TimeSpan.FromHours(5.5)))
                with { Ticket = new TicketDto("ACME-482913", true) },
            Entry("01JA0000000000000000000022", day, EntryKind.ReviewGiven, Family.Review, "Reviewed the ADR for the pipe", new DateTimeOffset(2026, 10, 30, 11, 40, 0, TimeSpan.FromHours(5.5))),
            Entry("01JA0000000000000000000023", day, EntryKind.IncidentHandled, Family.Ownership, "On call: paged twice, both resolved", new DateTimeOffset(2026, 10, 30, 9, 15, 0, TimeSpan.FromHours(5.5))),
            Entry("01JA0000000000000000000024", day, EntryKind.GenaiSession, Family.Ai, "Claude Code session on the migration", new DateTimeOffset(2026, 10, 30, 16, 15, 0, TimeSpan.FromHours(5.5))),
            Entry("01JA0000000000000000000025", day, EntryKind.WorkDone, Family.Delivery, "Wrote the migration note", new DateTimeOffset(2026, 10, 30, 17, 5, 0, TimeSpan.FromHours(5.5))),
            Entry("01JA0000000000000000000026", day, EntryKind.ReviewGiven, Family.Review, "Read the incident review", new DateTimeOffset(2026, 10, 30, 18, 30, 0, TimeSpan.FromHours(5.5))),
        ];
    }

    /// <summary>
    /// The Log's filter bar with only the parts asked for, in the same arrangement the Log uses: a ScrollViewer with
    /// horizontal scrolling disabled around a StackPanel. Three sheets off this name the control that throws.
    /// </summary>
    private static FrameworkElement LogBar(bool search, bool chips, bool clear)
    {
        var bar = new StackPanel { Spacing = CadenceSpace.S8 };
        if (search) bar.Children.Add(new TextBox { PlaceholderText = "Search titles, tickets and notes" });
        if (chips)
        {
            var families = new StackPanel { Orientation = Orientation.Horizontal, Spacing = CadenceSpace.S8 };
            foreach (var family in LogFilterState.Families) families.Children.Add(new CadenceFilterChip { Label = family.ToString() });
            bar.Children.Add(families);
            var origins = new StackPanel { Orientation = Orientation.Horizontal, Spacing = CadenceSpace.S8 };
            foreach (var origin in LogFilterState.Origins) origins.Children.Add(new CadenceFilterChip { Label = origin.ToString() });
            bar.Children.Add(origins);
        }
        if (clear) bar.Children.Add(new CadenceButton { Kind = ButtonKind.Quiet, Label = "Clear filters" });
        return new ScrollViewer
        {
            Width = 720,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = bar,
            Padding = new Thickness(CadenceSpace.WindowContent),
        };
    }

    /// <summary>A TextBox on its own, with nothing else on the sheet, optionally given an explicit size.</summary>
    private static FrameworkElement TextBoxSheet(bool sized)
    {
        var field = new TextBox { PlaceholderText = "Search titles, tickets and notes" };
        if (sized)
        {
            field.Width = 480;
            field.Height = 32;
        }
        var stack = new StackPanel { Spacing = CadenceSpace.S8, Padding = new Thickness(CadenceSpace.S24) };
        stack.Children.Add(field);
        return stack;
    }

    /// <summary>The filter chip in its three states, alone, so a render failure is unambiguous.</summary>
    private static FrameworkElement FilterChips()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = CadenceSpace.S8, Padding = new Thickness(CadenceSpace.S24) };
        row.Children.Add(new CadenceFilterChip { Label = "Delivery" });
        row.Children.Add(new CadenceFilterChip { Label = "Observed", IsOn = true });
        row.Children.Add(new CadenceFilterChip { Label = "Unavailable", IsEnabled = false });
        return row;
    }

    /// <summary>The Log with one entry open, which is the detail beside the list.</summary>
    private static FrameworkElement LogWithDetail(bool discreet = false)
    {
        // The first entry carries a link, because the detail's link row is the one place an address could reach a sheet.
        var entry = LogEntries().First() with
        {
            Links = [new LinkDto("https://example.invalid/pull/88", "PR #88")],
        };
        var entries = LogEntries();
        entries[0] = entry;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var list = new LogView { Width = 460, Discreet = discreet };
        list.Show(entries);
        grid.Children.Add(list);
        var detail = new LogDetail { Width = 300, Discreet = discreet };
        detail.Show(entry,
        [
            new EntryVersionDto(entry.Id, 1, new DateTimeOffset(2026, 10, 30, 14, 2, 0, TimeSpan.FromHours(5.5)), "self-reported", "Logged"),
            new EntryVersionDto(entry.Id, 2, new DateTimeOffset(2026, 10, 30, 14, 9, 0, TimeSpan.FromHours(5.5)), "cli", "Title changed"),
        ]);
        Grid.SetColumn(detail, 1);
        grid.Children.Add(detail);
        return grid;
    }

    /// <summary>
    /// Which of the fixed specimens a filtered sheet shows. The core owns what matches; this only picks from the sheet's
    /// own entries, so a capture never shows an entry that is not there.
    /// </summary>
    private static bool Matches(EntryDto entry, LogFilterState filter) =>
        (filter.Family is not { } family || entry.Family == family)
        && (filter.Origin is not { } origin || entry.Origin == origin)
        && (filter.SearchText is not { } text || entry.Title.Contains(text, StringComparison.OrdinalIgnoreCase));

    private static EntryDto Entry(
        string id, DateOnly day, EntryKind kind, Family family, string title, DateTimeOffset? at, bool afterSeal = false) =>
        new(id, day, kind, family, title, at, null, 1, null, Array.Empty<LinkDto>(), Array.Empty<string>(),
            Origin.SelfReported, null, null, EntryStatus.Accepted, false, afterSeal, ExportPolicy.TitlesAndKeys);

    /// <summary>
    /// The Inbox with two proposals: what a collector saw, and why it thought it counted. With <paramref name="editing"/> set,
    /// the first card's title is a field, which is the state an edit puts it in (InboxView.swift:168-176).
    /// </summary>
    private static FrameworkElement Inbox(bool empty = false, bool discreet = false, string? editing = null)
    {
        var day = new DateOnly(2026, 10, 30);
        var view = new InboxView { Width = 680, Discreet = discreet };
        if (empty)
        {
            view.Show([]);
            return view;
        }

        IReadOnlyList<InboxItemDto> items =
        [
            new InboxItemDto("01JA0000000000000000000021", Family.Delivery, "Merged the retry budget for the capture path",
                day, new DateTimeOffset(2026, 10, 30, 14, 2, 0, TimeSpan.FromHours(5.5)),
                "A pull request of yours was merged in acme/ledger.", Origin.Collected),
            new InboxItemDto("01JA0000000000000000000022", Family.Review, "Reviewed the ADR for the pipe",
                day, new DateTimeOffset(2026, 10, 30, 11, 40, 0, TimeSpan.FromHours(5.5)),
                "You approved a review on someone else's change.", Origin.Collected),
        ];
        view.Show(items);
        if (editing is not null) view.BeginEdit(editing, items);
        return view;
    }

    /// <summary>Settings' General pane, with the rows a real config answers.</summary>
    /// <summary>The eight panes, in the order the Mac lists them.</summary>
    private static readonly string[] PaneNames = ["General", "Reminders", "Capture", "Sources", "Tickets", "Privacy", "Data", "About"];

    /// <summary>
    /// One Settings pane, drawn from the rows its own pane model builds - the same rows the app draws, from specimen values
    /// rather than a production read. The specimen day is fixed so a sheet does not change from one run to the next.
    /// </summary>
    /// <summary>
    /// One first-run step, drawn from the same flow and facts the window draws. The facts are the ones a machine with a map, a
    /// GitHub source waiting for approval and BitLocker on would give, so the sheet shows the step with something in it rather
    /// than an empty one.
    /// </summary>
    private static FrameworkElement FirstRun(FirstRunStep step)
    {
        var facts = new FirstRunFacts(
            Folder: "~/AppData/Roaming/Cadence",
            Map: "october-app.json",
            Encryption: DiskEncryptionState.On,
            GitHub: new FirstRunGitHub(
                "github",
                "gh pr list --author @me --json number,title,mergedAt",
                "github.com",
                "Every 30 minutes.",
                Approved: false),
            OpenAtLogin: true);
        return new FirstRunView(facts, new FirstRunFlow(step)) { Width = 760 };
    }

    private static FrameworkElement SettingsPane(string pane, IReadOnlyList<SettingsRow> rows, int height = 560)
    {
        var view = new SettingsView(PaneNames, new Dictionary<string, IReadOnlyList<(string Label, string Value)>>(StringComparer.Ordinal))
        {
            Width = 860,
            Height = height,
        };
        view.Show(pane, rows);
        return view;
    }

    private static IReadOnlyList<SettingsRow> GeneralRows() =>
        GeneralPane.Rows(new GeneralSnapshot(OpenAtLogin: true, ShowTempo: true, ShowStreak: true, AgentSound: false, Discreet: false, Sounds: SoundLevel.Subtle));

    // The pane's own rows, not two written here. ReminderPane.Rows adds the sentence about what reminders never do, the plan
    // prompt, the titles switch and the hour the day ends - four of the five things UI-SET-05 is about - and a hand-built pair
    // of rows could never show them. Same fault as settings-capture, found by the same sweep.
    private static IReadOnlyList<SettingsRow> ReminderRows() =>
        ReminderPane.Rows(
            ["17:30", "18:00"],
            SettingsChips.Shown(["17:00", "17:30", "18:00"], ["17:30", "18:00"]),
            titles: true,
            dayBoundaryHour: 4,
            dayBoundaryMinute: 0,
            reminders: [new ReminderDto(ReminderKind.Plan, At: "09:15")]);

    // The pane's own rows, not the three hotkey rows alone: CapturePane.Rows adds the after-wrap-up switch, the default kind
    // and the recorder's sentence, and the sheet used to skip all three. So settings-capture drew a fragment of the pane while
    // CORE-UI-125 said the sheet draws the pane, and UI-SET-06 could never close, because the two stated rows it is about were
    // not in the picture at all.
    private static IReadOnlyList<SettingsRow> CaptureRows() =>
        CapturePane.Rows(HotkeyRows.From("Ctrl+Alt+L", "Ctrl+Alt+N", "Ctrl+Alt+D"));

    /// <summary>
    /// The shortcut recorder in both of its states: idle, showing the shortcut, and listening, which says "Type a shortcut"
    /// instead of the chord. The control is the Capture pane's own, so what the sheet draws is what the pane draws.
    /// </summary>
    private static FrameworkElement HotkeyRecorderSheet()
    {
        var idle = new HotkeyRecorder(HotkeyAction.Capture, "Capture hotkey", "Ctrl+Alt+L", _ => { });
        var listening = new HotkeyRecorder(HotkeyAction.QuickNote, "Quick note", "Ctrl+Alt+N", _ => { });
        listening.Start();
        var column = new StackPanel { Orientation = Orientation.Vertical, Spacing = CadenceSpace.S16 };
        column.Children.Add(idle);
        column.Children.Add(listening);
        return new Border
        {
            Width = 520,
            Background = CadenceTheme.Current.Brush(CadenceColor.Card),
            Padding = new Thickness(CadenceSpace.S24),
            Child = column,
        };
    }

    /// <summary>
    /// The Capture pane's rows with the refusal the pane puts above the shortcut it is about. The chord is the one Capture
    /// already holds, so Hotkeys.Set is the thing that decides there is a clash and the thing that writes the sentence.
    /// </summary>
    private static IReadOnlyList<SettingsRow> CaptureRowsWithRefusal()
    {
        var held = HotkeyRows.From("Ctrl+Alt+L", "Ctrl+Alt+N", "Ctrl+Alt+D");
        List<SettingsRow> rows = [.. CapturePane.Rows(held)];
        var taken = Hotkeys.Set(
            held.Select(row => row.Binding).ToList(),
            HotkeyRows.Chord(HotkeyAction.QuickNote, 0x4C, Cadence.Platform.Hotkeys.Control | Cadence.Platform.Hotkeys.Alt));
        // Index 3 is where SettingsSection puts it: after the three shortcuts and before the pane's two stated rows. If the rule
        // ever stops refusing this chord the row is missing and the sheet fails on the words it must carry, which is the loud
        // version of the same fault.
        if (!taken.Accepted && taken.Clash is { } clash) rows.Insert(3, new SettingsStatusRow("hotkey", clash, false));
        return rows;
    }

    private static IReadOnlyList<SettingsRow> SourceRows() =>
        SourcePane.Rows(
            [
                SourceSpecimen(CollectorState.NeedsApproval, SourceAction.Approve, "Needs approval"),
                SourceSpecimen(CollectorState.Ok, SourceAction.Details, "Synced 2 hours ago"),
            ],
            null);

    private static CollectorStatusDto SourceSpecimen(CollectorState state, SourceAction action, string stateText) =>
        new(
            "github",
            "GitHub",
            "gh",
            ["pr", "list", "--author", "@me"],
            ["GH_TOKEN"],
            "Pull requests you own",
            state,
            action,
            stateText);

    private static IReadOnlyList<SettingsRow> PrivacyRows() => PrivacyPane.Rows(StoreSpecimen(), notificationTitles: false);

    private static IReadOnlyList<SettingsRow> TicketRows() =>
        Cadence.DesignSystem.Settings.TicketPane.Rows(new TicketRulesDto("^[A-Z]+-[0-9]+$", "^[A-Z]+-0", 80));

    private static IReadOnlyList<SettingsRow> DataRows() => DataPane.Rows(StoreSpecimen(), new DateOnly(2026, 12, 22));

    private static IReadOnlyList<SettingsRow> AboutRows() =>
        AboutPane.Rows(PrivacySpecimen(), "Cadence 0.1.0");

    private static PrivacyFactsDto PrivacySpecimen() =>
        new(
            "None. Cadence makes no network calls.",
            "None approved.",
            true,
            "Running in an AppContainer without the internet capability.",
            "Geist Mono, SIL OFL 1.1");

    /// <summary>
    /// The About pane with the update check on and a release waiting. F-098's two halves are one claim, so the sheet that shows the network
    /// line saying "none" and the sheet that shows it saying "one request a day" have to exist together.
    /// </summary>
    private static IReadOnlyList<SettingsRow> AboutUpdateRows() =>
        AboutPane.Rows(
            PrivacySpecimen(), "Cadence 0.1.0", updateCheckOn: true, availableTag: "v0.2.0",
            availablePage: "https://github.com/Lakinstinct/Cadence-winV2/releases/tag/v0.2.0");

    /// <summary>A store with three backups, so the newest one, the size and the restore list all have something to draw.</summary>
    private static StoreFactsDto StoreSpecimen() =>
        new(
            "C:/Users/you/AppData/Local/Cadence",
            4_718_592,
            [
                new BackupDto("C:/Users/you/AppData/Local/Cadence/backups/2026-12-22.db", new DateOnly(2026, 12, 22), 4096, false),
                new BackupDto("C:/Users/you/AppData/Local/Cadence/backups/2026-12-21.db", new DateOnly(2026, 12, 21), 4096, false),
                new BackupDto("C:/Users/you/AppData/Local/Cadence/backups/2026-12-19.db", new DateOnly(2026, 12, 19), 4096, true),
            ],
            false);

    /// <summary>The approval sheet, as it looks for a source waiting to be approved.</summary>
    private static FrameworkElement SourceSheet() =>
        new SourceSheetView(SourcePane.Row(SourceSpecimen(CollectorState.NeedsApproval, SourceAction.Approve, "Needs approval"))) { Width = 820, Height = 420 };

    private static FrameworkElement CaptureBar(
        string? text = "shipped the parser ACME-482913 for 45m", bool note = false, bool duplicate = false,
        bool refused = false, bool allChips = false, string? saveFailure = null, bool recalled = false)
    {
        // A known answer, not the bridge. These sheets used to supply a parse written here, which made the picture prove the
        // drawing of a chip the app never draws - and then, when that was removed, drew a bar with no chips at all and could
        // not say why. The answer below is a stub: it returns synchronously from a fixed value, so it cannot hang, and the
        // sheet's job becomes what a sheet is for - that the view draws the right chips for a given parse result. The parse
        // itself is not proven here and is not meant to be: the core's own CaptureParserTests covers it, and the rule that
        // decides whether a set parses at all is pinned in CaptureBarTests.
        var bar = new Cadence.UI.Screens.Capture.CaptureBarView
        {
            Width = Cadence.DesignSystem.Capture.CaptureBar.BarWidth,
            KindHint = Cadence.DesignSystem.Capture.CaptureBar.StartKind(
                note ? Cadence.DesignSystem.Capture.CaptureMode.Note : Cadence.DesignSystem.Capture.CaptureMode.Capture),
        };
        // The four chips the core's own adapter answers with for this line, copied from CaptureAdapter.chips and pinned there
        // by core/Tests/CadenceLogicTests/CaptureAdapterChipsTests.swift: kind, ticket, duration, and the "now" the bar adds
        // when the line names no time. A stub that answered three would draw a bar the app never draws, which is the fault
        // this seam replaced.
        // Eight roles on one line, which is what UI-CAP-04 asks for and what no sheet drew: the four above are the adapter's
        // answer for this line, and the other four are drawn here so the bar's handling of every role has a picture. That the
        // parser can find all eight on one line is the core's business (CaptureAdapterChipsTests), not this stub's.
        var chips = allChips
            ? new[]
              {
                  // The kind carries its family, which is the dot before the label, and the ticket is a figure, which is the face its value
                  // is set in - the two facts the Mac draws a chip from (CaptureBarView.swift:207-214).
                  new Cadence.Contracts.CaptureChipDto(Cadence.Contracts.CaptureChipType.Kind, "kind", "Shipped", Editable: false, Family: Cadence.Contracts.Family.Delivery),
                  new Cadence.Contracts.CaptureChipDto(Cadence.Contracts.CaptureChipType.Ticket, "ticket", "ACME-482913", Editable: true, Detail: "assigned", IsFigure: true),
                  new Cadence.Contracts.CaptureChipDto(Cadence.Contracts.CaptureChipType.Link, "link", "PR #88", Editable: true),
                  new Cadence.Contracts.CaptureChipDto(Cadence.Contracts.CaptureChipType.Time, "time", "now", Editable: false),
                  new Cadence.Contracts.CaptureChipDto(Cadence.Contracts.CaptureChipType.Day, "day", "yesterday", Editable: true),
                  new Cadence.Contracts.CaptureChipDto(Cadence.Contracts.CaptureChipType.Duration, "duration", "45m", Editable: true),
                  new Cadence.Contracts.CaptureChipDto(Cadence.Contracts.CaptureChipType.Count, "count", "3 times", Editable: true),
                  new Cadence.Contracts.CaptureChipDto(Cadence.Contracts.CaptureChipType.Tag, "tag", "#release", Editable: true),
              }
            : new[]
              {
                  new Cadence.Contracts.CaptureChipDto(
                      Cadence.Contracts.CaptureChipType.Kind, "kind", note ? "Note" : "Shipped", Editable: false,
                      Family: note ? Cadence.Contracts.Family.Presence : Cadence.Contracts.Family.Delivery),
                  new Cadence.Contracts.CaptureChipDto(
                      Cadence.Contracts.CaptureChipType.Ticket, "ticket", "ACME-482913", Editable: true, Detail: "assigned", IsFigure: true),
                  new Cadence.Contracts.CaptureChipDto(Cadence.Contracts.CaptureChipType.Duration, "duration", "45m", Editable: true),
                  new Cadence.Contracts.CaptureChipDto(Cadence.Contracts.CaptureChipType.Time, "time", "now", Editable: false, IsFigure: true),
              };
        bar.Parse = _ => Task.FromResult<Cadence.Contracts.CaptureParseDto?>(
            new Cadence.Contracts.CaptureParseDto(
                chips,
                duplicate
                    ? [new Cadence.Contracts.DuplicateOfferDto(
                        "entry-1", "Shipped the parser", new DateOnly(2026, 10, 29), Cadence.Contracts.EntryKind.Shipped,
                        "Looks like the same entry already found: Shipped the parser.")]
                    : []));
        if (text is { } line) bar.SetText(line);
        // The empty line's Enter, which a sheet cannot press: the bar is asked to refuse the line it holds, through the same
        // call the save makes.
        if (refused) bar.ShowRefusal();
        // The save that did not land, through the same call Enter makes. The stub answers with a reason and nothing else, so
        // it cannot hang; the two assertions are the parts of UI-CAP-09 a picture cannot carry, because a field's words are
        // not words on the sheet and a bar that closed is not in the picture at all.
        if (saveFailure is { } reason)
        {
            var closed = false;
            bar.Closed += () => closed = true;
            bar.Save = _ => Task.FromResult<string?>(reason);
            bar.SaveOnce().GetAwaiter().GetResult();
            if (closed) throw new InvalidOperationException("the bar closed on a save that did not land");
            if (bar.Text != text)
            {
                throw new InvalidOperationException(
                    $"the field lost its words after a save that did not land: it reads \"{bar.Text}\"");
            }
        }

        // The up arrow's recall, then a save of what came back (UI-CAP-12). The last line is the store's answer, the save is a
        // stub that records what it was handed, and the three checks are the parts a still cannot carry: the field's words,
        // the line the save received, and the recalled state being dismissed once the new version landed.
        if (recalled)
        {
            string? saved = null;
            var dismissed = false;
            bar.LastLine = () => Task.FromResult<string?>(RecalledLine);
            bar.DismissRecalled = () => { dismissed = true; return Task.CompletedTask; };
            bar.Save = line => { saved = line; return Task.FromResult<string?>(null); };
            if (!bar.RecallLast().GetAwaiter().GetResult())
            {
                throw new InvalidOperationException("the up arrow brought nothing back, so the sheet has no recalled state to show");
            }

            if (bar.Text != RecalledLine)
            {
                throw new InvalidOperationException($"the field did not take the recalled line: it reads \"{bar.Text}\"");
            }

            bar.SaveOnce().GetAwaiter().GetResult();
            if (saved != RecalledLine)
            {
                throw new InvalidOperationException($"saving a recalled line saved \"{saved}\" instead of the line it recalled");
            }

            if (!dismissed)
            {
                throw new InvalidOperationException("the recalled state was not dismissed after its new version was saved");
            }

            // Put the bar back into the recalled state the sheet is a picture of: a save that landed clears the editing hint
            // and returns the field to the plain one, so a sheet drawn after the save would show a field with no editing hint
            // at all - and the requirement on that hint would fail on a sheet that was drawing the wrong moment.
            // The field still holds the saved line, and the up arrow only acts on an empty field, so it is emptied first: that
            // is the state the arrow is pressed in, not a trick to make the recall succeed.
            bar.SetText(string.Empty);
            bar.Save = _ => Task.FromResult<string?>(null);
            if (!bar.RecallLast().GetAwaiter().GetResult())
            {
                throw new InvalidOperationException("the bar would not return to the recalled state after a save");
            }
        }

        return bar;
    }

    /// <summary>The line the up arrow brings back: a real entry as the store returns it, worded by the bar's own rule.</summary>
    private const string RecalledLine = "Review the retry budget ACME-4821 @14:30";

    private static FrameworkElement IssueBanner(bool canCopy = true) => new StackPanel
    {
        Width = 760,
        Children =
        {
            new Cadence.UI.Screens.IssueBanner(
                new Cadence.Contracts.CadenceError(Cadence.Contracts.CadenceErrorKind.Busy, "The log is busy right now.", "timeout: log.entry"),
                canCopy,
                copy: () => { },
                dismiss: () => { }),
        },
    };

    private static FrameworkElement NotificationsOff() => new StackPanel
    {
        Width = 760,
        Children =
        {
            new Cadence.UI.Screens.NotificationsOffBanner(
                new Cadence.DesignSystem.Notifications.NotificationCapability(
                    ShortcutRegistered: true, ToastRegistered: true, SystemAllowsToasts: false),
                openSettings: () => { },
                dismiss: () => { }),
        },
    };

    /// <summary>The restore sheet, which lists the backups and restores nothing.</summary>
    private static FrameworkElement DeleteAllSheet()
    {
        var store = StoreSpecimen();
        return new DeleteAllSheetView(store.FolderDisplay, store) { Width = 820, Height = 460 };
    }

    private static FrameworkElement RestoreSheet()
    {
        var store = StoreSpecimen();
        return new RestoreSheetView(store.Backups, store.FolderDisplay, new DateOnly(2026, 12, 22)) { Width = 820, Height = 460 };
    }

    /// <summary>
    /// Insights with all nine chapters and all nine pictures. The figures are the Mac's own specimen shapes, not a
    /// production read: the harness exists to prove every shape renders, and the capture names each one.
    /// </summary>
    /// <summary>
    /// The chapters, or only the one whose picture is `only`. One sheet per picture is what lets a row in UI-PARITY move on
    /// its own: a sheet of nine proves they all render, and cannot be looked at closely enough to judge one of them.
    /// </summary>
    private static FrameworkElement Insights(ChartKind? only = null, bool showStreak = true, bool tables = false)
    {
        var view = new InsightsView { Width = 876, ShowsStreak = showStreak };
        var specimen = InsightsSpecimen(only);
        view.Show(specimen);
        if (!tables) return view;

        // The other half of the twin: every chapter that has a picture is put into its table, through the same call the capsule
        // makes, so the sheet draws the state a press produces rather than a state built beside it.
        foreach (var chapter in specimen.Chapters.Where(chapter => chapter.Chart is not null)) view.ToggleTwin(chapter.Id);
        return view;
    }

    /// <summary>
    /// The same page at the DTO level, so a section fed by the fake bridge draws the specimen these bare-view sheets draw
    /// rather than a second copy that could drift. <paramref name="only"/> keeps one chapter, as the chart sheets do.
    /// </summary>
    internal static InsightsDto InsightsSpecimen(ChartKind? only = null)
    {
        var day = new DateOnly(2026, 10, 30);
        var range = new RangeDto(RangeKind.Cycle, day.AddDays(-90), day, "1 Aug to 30 Oct");
        return new InsightsDto(range, InsightsChapters(only), false);
    }

    /// <summary>
    /// The forming read: five counted workdays of fifteen, which is the state under which the page stops short of chapters
    /// (the Mac's InsightsView.swift:385-411). It had no sheet, so CORE-UI-098 had no picture to move it.
    /// </summary>
    internal static InsightsDto InsightsFormingSpecimen()
    {
        var day = new DateOnly(2026, 10, 30);
        var range = new RangeDto(RangeKind.Cycle, day.AddDays(-90), day, "1 Aug to 30 Oct");
        return new InsightsDto(range, [], true, null, 5, 15);
    }

    /// <summary>
    /// The words a chapter's sheet must carry: the chapter's own label, number and claim, read from the specimen the sheet draws.
    /// These sheets were registered with a Proves line and no requirement at all, so "passed every check the harness makes" meant
    /// "it drew" and the run could not tell a chapter that lost its claim from one that kept it. Reading the words from the same
    /// chapter the sheet draws means a chapter that changes its words changes what its sheet requires.
    /// </summary>
    private static IReadOnlyList<string> ChapterWords(ChartKind kind)
    {
        var chapter = InsightsSpecimen(kind).Chapters[0];
        // The view draws the chapter's label uppercased (InsightsView.swift:170 in the Mac, InsightsView.cs:170 here), so the
        // sheet asks for the label as it is drawn. Requiring the mixed-case label failed six sheets on run 51506177512.
        return [chapter.Label.ToUpperInvariant(), chapter.Number, chapter.Claim];
    }

    /// <summary>The nine chapters in the Mac's order, each with the figures and the table rows it draws.</summary>
    private static List<InsightsChapterDto> InsightsChapters(ChartKind? only)
    {
        // `var x = new List<T>` followed by a collection expression reads as an array creation and wants a size, so the
        // type is written out and the expression is the initialiser.
        List<InsightsChapterDto> chapters =
        [
            Chapter(InsightsChapter.Plan, "Plan", "84", "%", "You finished 21 of the 25 tasks you planned.",
                "Same point last month: 79%", ChartKind.PlanWeeks, WeekBars(100, true), [["Week", "Done", "Share"], ["W42", "5 of 6", "83%"], ["W43", "6 of 6", "100%"], ["W44", "4 of 6", "67%"], ["W45", "6 of 7", "86%"]], "up"),
            Chapter(InsightsChapter.Streak, "Streak", "12", null, "Workdays sealed in a row.", "Days off never break it.",
                ChartKind.StreakRoad, Road(current: 12, paused: 2), [["Streak", "Workdays"], ["Sealed in a row", "12"], ["Milestones passed", "5, 10"], ["Next milestone", "20"]]),
            Chapter(InsightsChapter.Consistency, "Consistency", "58", "of 61", "Days closed this cycle. 3 are not sealed.",
                "Same point last month: 54 of 58", ChartKind.ConsistencyCalendar, Calendar(), [["Day", "State"], ["Mon 26 Oct", "Sealed"], ["Tue 27 Oct", "Not sealed"]]),
            Chapter(InsightsChapter.Delivery, "Delivery", "23", null, "9 of 23 merged PRs were your own idea.",
                "Same point last month: 19", ChartKind.SplitBar, Split(), [["Ticket", "Merged PRs"], ["Assigned", "14"], ["Self-started", "9"], ["No ticket", "0"]]),
            Chapter(InsightsChapter.Reviews, "Reviews", "17", null, "Reviews given this cycle.", "Same point last month: 15",
                ChartKind.WeekBars, Reviews(), [["Week", "Reviews"], ["W42", "4"], ["W43", "5"], ["W44", "3"], ["W45", "5"]]),
            Chapter(InsightsChapter.Beyond, "Beyond the plan", "26", null, "Things you did that were never on the plan.",
                "Same point last month: 22", ChartKind.Strata, Strata(), [["Kind", "Count"], ["Led meetings", "9"], ["Challenged decisions", "6"], ["Mentored", "5"]]),
            Chapter(InsightsChapter.Slipped, "Slipped", "7", null, "All 7 slips were blocked.", "Same point last month: 5",
                ChartKind.SlipReasons, Slips(), [["Reason", "Slips"], ["Blocked", "4"], ["Too big", "2"], ["Reprioritised", "1"]]),
            Chapter(InsightsChapter.DayShape, "Day shape", "09:40", null, "Your usual start and end.",
                "From workdays only, so days off never move it.", ChartKind.DayShape, DayShape(), [["Day", "Usual start", "Usual end"], ["Mon", "09:40", "18:10"]]),
            Chapter(InsightsChapter.Ai, "AI", "19", null, "Claude Code sessions, on 12 of 20 workdays.",
                "7 of your 23 merged PRs were AI-assisted.", ChartKind.CountTiles, Tiles(), [["Count", "Value"], ["Claude Code sessions", "19"]]),
        ];

        return only is { } kind ? chapters.Where(c => c.Chart == kind).ToList() : chapters;
    }

    private static InsightsChapterDto Chapter(
        InsightsChapter id, string label, string number, string? unit, string claim, string comparison,
        ChartKind kind, ChartFiguresDto figures, IReadOnlyList<IReadOnlyList<string>> rows, string? trend = null) =>
        new(id, label, number, unit, claim, comparison, kind, figures, rows, trend, trend == "up");

    private static ChartFiguresDto WeekBars(double scale, bool partial) => new(
        "Share of plan done by week.", Scale: scale,
        Marks:
        [
            new ChartMarkDto("W42", "83%", 83, "5 of 6", partial),
            new ChartMarkDto("W43", "100%", 100, "6 of 6", false),
            new ChartMarkDto("W44", "67%", 67, "4 of 6", false),
            new ChartMarkDto("W45", "86%", 86, "6 of 7", true),
            new ChartMarkDto("W46", "-", null, null, false),
        ]);

    /// <summary>Reviews by week: counts on a baseline of the largest, not shares. Its own shape, so the sheet does not
    /// show plan percentages under a Reviews heading.</summary>
    private static ChartFiguresDto Reviews() => new(
        "Reviews given by week.", Scale: 5,
        Marks:
        [
            new ChartMarkDto("W42", "4", 4),
            new ChartMarkDto("W43", "5", 5),
            new ChartMarkDto("W44", "3", 3),
            new ChartMarkDto("W45", "5", 5),
        ]);

    private static ChartFiguresDto Road(int current, int paused) => new(
        "12 workdays sealed in a row. Milestones passed: 5 and 10. The next is 20.",
        Scale: 20, Current: current, Paused: paused,
        Marks: [new ChartMarkDto("5", "5", 5, State: "passed"), new ChartMarkDto("10", "10", 10, State: "passed"), new ChartMarkDto("20", "20", 20, State: "next")]);

    private static ChartFiguresDto Calendar()
    {
        var marks = new List<ChartMarkDto>();
        var monday = new DateOnly(2026, 9, 28);
        for (var i = 0; i < 25; i++)
        {
            var date = monday.AddDays(i);
            var state = date.DayOfWeek switch
            {
                DayOfWeek.Saturday or DayOfWeek.Sunday => "off_weekend",
                _ when i == 8 => "not_sealed",
                _ when i == 22 => "open",
                _ => "sealed",
            };
            marks.Add(new ChartMarkDto(date.ToString("yyyy-MM-dd"), State: state));
        }
        return new ChartFiguresDto("58 of 61 workdays closed, 1 Aug to 30 Oct.", marks,
            Heads: ["Mon", "Tue", "Wed", "Thu", "Fri"]);
    }

    private static ChartFiguresDto Split() => new(
        "23 PRs merged: 14 assigned, 9 self-started, 0 with no ticket.", Scale: 23,
        Marks:
        [
            new ChartMarkDto("Assigned", "14", 14, Family: Family.Delivery),
            new ChartMarkDto("Self-started", "9", 9, Family: Family.Initiative),
        ]);

    private static ChartFiguresDto Strata() => new(
        "26 beyond the plan: 9 led meetings, 6 challenged decisions, 5 mentored, 4 raised discussions, 2 wrote docs.",
        Marks:
        [
            new ChartMarkDto("Led meetings", "9", 9, Family: Family.Leadership),
            new ChartMarkDto("Challenged decisions", "6", 6, Family: Family.Leadership),
            new ChartMarkDto("Mentored", "5", 5, Family: Family.Presence),
            new ChartMarkDto("Raised discussions", "4", 4, Family: Family.Review),
            new ChartMarkDto("Wrote docs", "2", 2, Family: Family.Ownership),
        ]);

    private static ChartFiguresDto Slips() => new(
        "7 slipped: 4 blocked, 2 too big, 1 reprioritised.", Scale: 4,
        Marks:
        [
            new ChartMarkDto("Blocked", "4", 4),
            new ChartMarkDto("Too big", "2", 2),
            new ChartMarkDto("Reprioritised", "1", 1),
        ]);

    private static ChartFiguresDto DayShape() => new(
        "Usual first and last activity on workdays: Monday 09:40 to 18:10, and so on.",
        Ticks: ["09:00", "13:00", "19:00"],
        Marks:
        [
            new ChartMarkDto("Mon", "09:40", 20, "18:10"),
            new ChartMarkDto("Tue", "09:20", 20, "18:40"),
            new ChartMarkDto("Wed", "09:55", 18, "17:30"),
            new ChartMarkDto("Thu", "09:35", 19, "18:05"),
            new ChartMarkDto("Fri", "10:05", 14, "16:20"),
        ]);

    private static ChartFiguresDto Tiles() => new(
        "Claude Code sessions: 19. Workdays with AI: 12 of 20. Merged PRs AI-assisted: 7 of 23.",
        Marks:
        [
            new ChartMarkDto("Claude Code sessions", "19", Family: Family.Ai),
            new ChartMarkDto("Workdays with AI", "12 of 20", Family: Family.Ai),
            new ChartMarkDto("Merged PRs AI-assisted", "7 of 23", Family: Family.Ai),
        ]);

    /// <summary>
    /// The window's frame with the app's own sections registered, which is the app's own shape. The comment here used to say
    /// Today alone, which stopped being true when the frame started carrying every section: a comment that describes a shape
    /// the code no longer has is how the two-segment toolbar survived this long.
    /// </summary>
    /// <summary>
    /// Every screen the app has, drawn inside the real <see cref="WindowFrame"/> at the window's real first size, in both
    /// themes and at both pixel scales.
    ///
    /// This is not the parity sheet set: a sheet proves a row and carries assertions, and most of them are one section at
    /// content width. These are pictures of the window a person would open, for a person to look at - which is why they carry
    /// no assertions and prove nothing. What they are is the app's own classes: the same <see cref="WindowFrame"/>, the same
    /// sections, the same pane views, drawn offscreen by the same code the app hosts. The one thing a picture cannot show is
    /// the OS window chrome, which Windows draws, not this app.
    ///
    /// The list is the app's own, taken from where the app declares it: the seven <c>frame.Register</c> calls in
    /// Cadence.App/MainWindow.xaml.cs, the eight panes in SettingsSection's own list, and the surfaces that are not the window
    /// (the tray's panel, the capture bar, the first-run card, the recap's story pager) plus the six sheets the window hosts.
    /// </summary>
    public static IEnumerable<Sheet> Screens()
    {
        // The same specimens the sheets draw: without them the real sections read an empty bridge and draw an empty window.
        PrepareBridges();
        // The window's real first size is Cadence.Platform.WindowFrameSize.Initial (the Mac's own 1100 by 760), and Framed
        // sets it: these screens are that window, not a section on a page of its own.

        // Each screen twice: once at 1x for a person to look at, once at 2x for a copy that stays sharp when it is scaled.
        foreach (var scale in new[] { 1.0, 2.0 })
        {
            var suffix = scale == 1 ? "1x" : "2x";

            // The six pages that are tabs or the toolbar's own controls.
            foreach (var page in new[] { "Today", "Log", "Insights", "Recap", "Proof", "Inbox" })
            {
                var name = page.ToLowerInvariant();
                // Today is drawn through its own view rather than through the section, and the section is why: the page
                // decides its arrangement from the window's width, and a section built before it is measured has no width to
                // decide with - it drew the arrangement a zero-width window produces, inside a scroller, so the plan card was
                // below the viewport and the picture stopped at 490 of 760. The view is given the window's width and told not
                // to scroll, which is what a still of a page is.
                Func<FrameworkElement> built = page == "Today"
                    ? () => Framed(page, today: () => TodayFor(Specimen(DayState.InRhythm, [], 0, withPlan: true), width: 1100))
                    : () => Framed(page);
                // A page whose content always overruns the window must reach the bottom edge, and that is the difference
                // between a page and a page clipped by a scroller - the defect three runs missed. The band is declared only
                // for Today and Insights because their content is known to overrun whatever the width class: Log with four
                // entries and Inbox with two can honestly end halfway down, and from the outside a short page and a clipped
                // one look the same. It asks against the page's own ground, not against white, because Today's last card is
                // white on a white page and a white ceiling failed a picture that was right.
                var bottom = page is "Today" or "Insights"
                    ? new[] { (0, 700, 1100, 44, 200) }
                    : null;
                yield return new Sheet($"screen-{name}-light-{suffix}", built, CadenceColor.Canvas.Value(false), scale, DiffersFromGround: bottom);
                yield return new Sheet($"screen-{name}-dark-{suffix}", built, CadenceColor.Canvas.Value(true), scale, Dark: true, DiffersFromGround: bottom);
            }

            // The Settings page opens on General, and the other seven panes are the screens the nav reaches.
            foreach (var (pane, _) in PanesForScreens())
            {
                var name = "settings-" + pane.ToLowerInvariant();
                yield return new Sheet($"screen-{name}-light-{suffix}", () => Framed("Settings", pane), CadenceColor.Canvas.Value(false), scale);
                yield return new Sheet($"screen-{name}-dark-{suffix}", () => Framed("Settings", pane), CadenceColor.Canvas.Value(true), scale, Dark: true);
            }

            // The sheets the window hosts, drawn over the window: in the app they are a card on a scrim, not a page.
            foreach (var (name, build) in SheetsOverTheWindow())
            {
                yield return new Sheet($"screen-{name}-light-{suffix}", () => Framed("Today", overlay: build), CadenceColor.Canvas.Value(false), scale);
                yield return new Sheet($"screen-{name}-dark-{suffix}", () => Framed("Today", overlay: build), CadenceColor.Canvas.Value(true), scale, Dark: true);
            }

            // The first run: the window's own content before there is a store, so it is the window's size with the card in it.
            yield return new Sheet($"screen-first-run-light-{suffix}", () => WindowSized(() => FirstRun(FirstRunStep.Welcome)), CadenceColor.Canvas.Value(false), scale);
            yield return new Sheet($"screen-first-run-dark-{suffix}", () => WindowSized(() => FirstRun(FirstRunStep.Welcome)), CadenceColor.Canvas.Value(true), scale, Dark: true);

            // Two surfaces that are their own windows in the app, so each is drawn at its own real size rather than the window's:
            // the tray's panel is 340 wide by design and the capture bar 620, and a panel stretched to 1100 would be a picture of
            // something the app never draws.
            yield return new Sheet($"screen-panel-light-{suffix}", () => Panel(DayState.InRhythm, plan: PanelPlan(), held: PanelId(2), items: 8), CadenceColor.Canvas.Value(false), scale);
            yield return new Sheet($"screen-panel-dark-{suffix}", () => Panel(DayState.InRhythm, plan: PanelPlan(), held: PanelId(2), items: 8), CadenceColor.Canvas.Value(true), scale, Dark: true);
            yield return new Sheet($"screen-capture-bar-light-{suffix}", () => CaptureBar(), CadenceColor.Canvas.Value(false), scale);
            yield return new Sheet($"screen-capture-bar-dark-{suffix}", () => CaptureBar(), CadenceColor.Canvas.Value(true), scale, Dark: true);

            // One picture each, not a theme pair, and the run's own rule is why: the recap's story is drawn on the frame's deep
            // colour world rather than on the app's theme, and the sealing moment is drawn over the window in its own colour.
            // A "dark" version of either would be the same picture under a second name, which is the fault the harness has a
            // near-duplicate pass to catch - it caught exactly that on the first screens run.
            yield return new Sheet($"screen-recap-story-{suffix}", () => RecapStory(), ColorWorld.Forest.Bg.Value(false), scale);
            yield return new Sheet($"screen-sealing-{suffix}", () => Framed("Today", overlay: () => Sealing()), ColorWorld.Forest.Bg.Value(false), scale);
        }
    }

    /// <summary>The panel's day, the same one the sheet "panel-in-rhythm" draws.</summary>
    private static IReadOnlyList<PlanTaskDto> PanelPlan() => PanelTasks(
        SpecimenDay,
        [TaskStatus.Done, TaskStatus.Done, TaskStatus.Open, TaskStatus.Open, TaskStatus.Open, TaskStatus.Open, TaskStatus.Open]);

    /// <summary>The five sheets the window hosts, each built by the same builder the parity sheets use.</summary>
    private static IEnumerable<(string Name, Func<FrameworkElement> Build)> SheetsOverTheWindow()
    {
        yield return ("plan-sheet", () => PlanSheet(planned: 2));
        yield return ("wrapup-sheet", () => WrapUp(Cadence.DesignSystem.Sheets.WrapUpStepKind.Ready));
        yield return ("restore-sheet", RestoreSheet);
        yield return ("source-sheet", SourceSheet);
        yield return ("delete-all-sheet", DeleteAllSheet);
    }

    /// <summary>
    /// A section laid out at the page's own height rather than at the height its content happened to want. The window gives
    /// its content the whole page; a section measured on its own does not, and the difference is a page that stops halfway.
    /// </summary>
    private static FrameworkElement Stretched(FrameworkElement section)
    {
        section.VerticalAlignment = VerticalAlignment.Stretch;
        section.Height = 704;   // the window's 760 less the toolbar's own 56
        return section;
    }

    /// <summary>A surface that is the window's content before there is a store, at the window's own size.</summary>
    private static FrameworkElement WindowSized(Func<FrameworkElement> content)
    {
        var host = new Grid { Width = 1100, Height = 760 };
        var inner = content();
        inner.HorizontalAlignment = HorizontalAlignment.Center;
        inner.VerticalAlignment = VerticalAlignment.Center;
        host.Children.Add(inner);
        return host;
    }

    /// <summary>
    /// The panes the Settings nav reaches, each with the rows its own pane builds. General is here too: the Settings page
    /// opens on it, and a picture of the page and a picture of the pane are the same screen drawn twice, so the list is the
    /// seven others and the page itself carries General.
    /// </summary>
    private static IEnumerable<(string Pane, IReadOnlyList<SettingsRow> Rows)> PanesForScreens()
    {
        yield return ("General", GeneralRows());
        yield return ("Reminders", ReminderRows());
        yield return ("Capture", CaptureRows());
        yield return ("Sources", SourceRows());
        yield return ("Tickets", TicketRows());
        yield return ("Privacy", PrivacyRows());
        yield return ("Data", DataRows());
        yield return ("About", AboutRows());
    }

    /// <summary>
    /// One page of the app, inside the real frame at the window's real size, with the app's own sections registered in the
    /// app's own order (Cadence.App/MainWindow.xaml.cs). A section is built by <see cref="Section"/>, so it is the loaded
    /// view and not an empty one.
    /// </summary>
    private static FrameworkElement Framed(
        string page, string? pane = null, Func<FrameworkElement>? overlay = null, Func<FrameworkElement>? today = null)
    {
        var frame = new WindowFrame { Width = 1100, Height = 760 };
        // Each section is stretched to the page's own height, which is what the window does with it: a section left at its
        // desired height drew Today's hero and chart and stopped at 490 of 760, with the plan cards below the fold of a
        // content host that had sized itself to the content. The window he would open fills.
        frame.Register("Today", today is null
            ? () => Stretched(Section(new Cadence.UI.Screens.Today.TodaySection(new FakeBridge())))
            : () => Stretched(today()));
        frame.Register("Log", () => Stretched(Section(new Cadence.UI.Screens.Log.LogSection(new FakeBridge()))));
        frame.Register("Insights", () => Stretched(Section(new Cadence.UI.Screens.Insights.InsightsSection(new FakeBridge()))));
        frame.Register("Recap", () => Stretched(Section(new Cadence.UI.Screens.Recap.RecapSection(new FakeBridge()))));
        frame.Register("Proof", () => Stretched(Section(new Cadence.UI.Screens.Proof.ProofSection(new FakeBridge()))));
        frame.Register("Inbox", () => Stretched(Section(new Cadence.UI.Screens.Inbox.InboxSection(new FakeBridge(), () => false))));
        if (pane is null)
        {
            frame.Register("Settings", () => Section(new SettingsSection(new FakeBridge())));
        }
        else
        {
            var rows = PanesForScreens().First(p => p.Pane == pane).Rows;
            frame.Register("Settings", () => SettingsPane(pane, rows));
        }
        frame.SetInboxCount(0);
        frame.Open(page);
        // A sheet is drawn the way the app draws one: over the page, on the frame's own scrim.
        if (overlay is not null) frame.ShowSheet(overlay());
        return frame;
    }

    private static FrameworkElement Frame(int? inbox = null)
    {
        var frame = new WindowFrame { Width = 960, Height = 600 };
        frame.Register("Today", () => Today());
        // The app's own sections in the app's own order (Cadence.App/MainWindow.xaml.cs): Today, Log, Insights, Recap, Proof,
        // Inbox, Settings - seven, and five of them tabs. This sheet used to register Today and Inbox alone, so it drew a
        // two-segment toolbar and a Settings button, a toolbar no person ever sees. The four pages this file has no builder for
        // stand in as their own names: the sheet proves the toolbar's shape and says plainly that it is not a picture of them.
        // Panel is not among them: the Mac's window has no Panel section (WindowRoot.swift:9-13), and this app's panel is the
        // tray's. A section registered here that no control can reach would be a picture of a page nobody can open.
        foreach (var name in new[] { "Log", "Insights", "Recap", "Proof" })
        {
            var section = name;
            frame.Register(section, () => new TextBlock { Text = section, Margin = new Thickness(CadenceSpace.S24) });
        }
        frame.Register("Inbox", () => Inbox());
        frame.Register("Settings", () => new TextBlock { Text = "Settings", Margin = new Thickness(CadenceSpace.S24) });
        // The count is what the toolbar's trailing Inbox control carries: a badge when something waits, nothing when the list
        // is clear. It used to be a segment among five; the toolbar now holds five page segments and Inbox stands beside Settings
        // at the end, so the words here name the control that exists.
        // and nothing before the store has been read.
        frame.SetInboxCount(inbox);
        frame.Open("Today");
        return frame;
    }

    /// <summary>Today with a day in it. The specimen is the Mac's own ACME example, not a production path.</summary>
    private static FrameworkElement Today() => TodayFor(Specimen(DayState.InRhythm, [], 0, withPlan: true));

    /// <summary>
    /// The capture bar with a line longer than its field can show, unfocused (UI-CAP-03): the bar's own field truncates at the
    /// tail with an ellipsis, as the Mac's does, and this throws when it is letting the text box clip the line instead.
    /// </summary>
    private static FrameworkElement CaptureBarLongLine()
    {
        var bar = CaptureBar(text: LongLine);
        if (bar is not Cadence.UI.Screens.Capture.CaptureBarView view)
        {
            throw new InvalidOperationException("the long-line sheet did not build a capture bar");
        }

        // The bar is drawn at rest, so it must not take the keyboard when it loads: a focused field shows its text box and
        // scrolls, which is the state while editing, not the one this row is about. Run 51511231988 failed this sheet's words
        // because Loaded focused the field and the trimmed block went away with it - the check below had passed, the picture
        // was of the wrong state.
        view.AutoFocus = false;
        // The trimmed block is shown when the field's own layout finds the line wider than the field, and no layout has happened
        // when the builder runs. Measuring and arranging first is what the renderer would do anyway.
        view.Measure(new Windows.Foundation.Size(Cadence.DesignSystem.Capture.CaptureBar.BarWidth, double.PositiveInfinity));
        view.Arrange(new Windows.Foundation.Rect(0, 0, Cadence.DesignSystem.Capture.CaptureBar.BarWidth, view.DesiredSize.Height));
        if (!view.ShowsTrimmedLine)
        {
            throw new InvalidOperationException(
                "the bar's field is not showing its line trimmed with an ellipsis, so the picture would be of a clipped line");
        }

        return view;
    }

    /// <summary>The line the long-line sheet types: more words than the field can show at its width.</summary>
    private const string LongLine =
        "Review the retry budget for the capture path and the two follow-ups that came out of it";

    /// <summary>
    /// The panel's log field with a line longer than it can show, unfocused (UI-PANEL-16). The field must be showing its trimmed
    /// line rather than letting the text box clip it, so this throws when it is not - and the sheet requires the line's words,
    /// which are on the trimmed block and nowhere else in the tree.
    /// </summary>
    private static FrameworkElement LogFieldLongLine()
    {
        var box = new Cadence.UI.Components.LogFieldBox(
            Cadence.DesignSystem.Type.CadenceType.Body.Size, "L", "Log something")
        {
            Width = 420,
        };
        box.Parse = _ => Task.FromResult<Cadence.Contracts.CaptureParseDto?>(null);
        box.Text = LongLine;
        // Laid out before it is asked, for the same reason as the bar: the trimmed block appears when the field measures the
        // line against its own width, and nothing has measured it yet when this builder runs.
        box.Measure(new Windows.Foundation.Size(420, double.PositiveInfinity));
        box.Arrange(new Windows.Foundation.Rect(0, 0, 420, box.DesiredSize.Height));
        if (!box.ShowsTrimmedLine)
        {
            throw new InvalidOperationException(
                "the field is not showing its line trimmed with an ellipsis, so the picture would be of a clipped line");
        }

        return new StackPanel { Width = 520, Children = { box } };
    }

    /// <summary>The two sentences the reserved box is compared with: one well short of a line, one past a line.</summary>
    private const string SentenceShort = "Steady.";

    private const string SentenceLong =
        "Eight items logged, two moved to next week, and the plan held its shape through the afternoon.";

    /// <summary>
    /// The hero's sentence box at two lengths (UI-TODAY-05). Two heroes are drawn one above the other with the same day and
    /// different sentences, and both sentence blocks are measured after layout: if the box fitted its words rather than
    /// reserving two lines, the two heights would differ and this throws at capture time instead of publishing a picture
    /// nobody compared.
    /// </summary>
    private static FrameworkElement TodaySentenceLengths()
    {
        var day = Specimen(DayState.InRhythm, [], 0, withPlan: true);
        var stack = new StackPanel { Spacing = 0 };
        var heights = new List<(string Sentence, double Height)>();

        foreach (var sentence in new[] { SentenceShort, SentenceLong })
        {
            var view = (TodayView)TodayFor(day with { Story = day.Story with { Sentence = sentence } }, width: 900);
            // Twice, and the reason is the first pass: an element laid out off-screen reports its own width as zero on the pass that
            // measures it, and anything that reads that width - the reserved sentence slot does - is read one pass too early. Run
            // 51553947358 measured the slot at 0 on the first view and 40 on the second, which is that pass and not a fault in the
            // page.
            for (var pass = 0; pass < 2; pass++)
            {
                view.Measure(new Windows.Foundation.Size(900, double.PositiveInfinity));
                view.Arrange(new Windows.Foundation.Rect(0, 0, 900, view.DesiredSize.Height));
                view.UpdateLayout();
            }

            var slot = SentenceSlot(view)
                ?? throw new InvalidOperationException(
                    $"the hero does not reserve a slot for the sentence \"{sentence}\", so nothing can measure it");
            heights.Add((sentence, slot.ActualHeight));
            stack.Children.Add(view);
        }

        if (heights[0].Height != heights[1].Height)
        {
            throw new InvalidOperationException(
                $"the sentence box fitted its words rather than reserving two lines: \"{heights[0].Sentence}\" drew " +
                $"{heights[0].Height:0.#} high and \"{heights[1].Sentence}\" drew {heights[1].Height:0.#}");
        }

        return stack;
    }

    /// <summary>
    /// The slot the hero reserves for the sentence, found by the name the view announces it by. The slot is measured rather than
    /// the text block inside it: the claim is that the hero keeps its height whatever the words are, and a text block's own
    /// height is its words. The first version measured the block while the reservation was a MinHeight on it, which is not the
    /// same thing, and a one-line sentence measured 20 on run 51541026948.
    /// </summary>
    private static FrameworkElement? SentenceSlot(DependencyObject root) => Named(root, TodayView.SentenceSlotName);

    /// <summary>The first element under this root announcing this name, or null.</summary>
    private static FrameworkElement? Named(DependencyObject root, string name)
    {
        if (root is FrameworkElement element &&
            string.Equals(Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(element), name, StringComparison.Ordinal))
        {
            return element;
        }

        var children = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < children; index++)
        {
            if (Named(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, index), name) is { } found) return found;
        }

        return null;
    }

    private static FrameworkElement TodayFor(
        DayStateDto day, double width = 1200, StoreFailureKind failure = StoreFailureKind.Other, bool discreet = false,
        bool bandTable = false, bool earlier = false, DateTimeOffset? sealedAt = null, string? typed = null)
    {
        if (sealedAt is not null) day = day with { SealedAt = sealedAt };
        // A capture does not scroll: the sheet is the page's own height, the same rule for every state.
        var view = new TodayView
        {
            Width = width,
            // The page's own arrangement - the plan beside the metrics or under them - is decided when it is built, and a sheet is
            // built before it is measured. Without this every width sheet drew the page a zero width produces, which is the compact
            // arrangement, and the three width sheets were pictures of the same layout at three sizes.
            WindowWidth = width,
            Scrolls = false,
            FailureKind = failure,
            // The day's own action, from the same table the panel uses, so the sheet shows the page a person sees rather than a
            // page with its one button missing. The handlers do nothing in a capture: nothing here writes.
            Action = TodaySection.ActionFor(day),
            RunAction = _ => { },
            Tick = _ => { },
            Discreet = discreet,
            BandAsTable = bandTable,
            EarlierDay = earlier,
        };
        // The same parser answer the panel's field reads, so the two sheets prove one control rather than two drawings of it. The save
        // is a stub that does nothing and says it landed: the sheet is the row a person sees, and a Log button drawn greyed because the
        // harness has no store would be a picture of the harness rather than of the app.
        view.Parse = _ => Task.FromResult<CaptureParseDto?>(LogLineAnswer());
        view.Save = (_, _) => Task.FromResult<string?>(null);
        view.Show(day);
        if (typed is { } line) view.SetLine(line);
        return view;
    }

    /// <summary>
    /// The chips the core's adapter answers for the sheet's own line, "Review the retry budget ACME-482913 .../pull/88": the kind
    /// the words name, the ticket they carry, and the link. A stub for the drawing, named as a stub; the real answer comes from
    /// <c>entry.parse</c>, which the bar's sheet pins against CaptureAdapter.chips.
    /// </summary>
    private static CaptureParseDto LogLineAnswer() => new(
        [
            new CaptureChipDto(CaptureChipType.Kind, "kind", "Review", Editable: false, Family: Family.Review),
            new CaptureChipDto(CaptureChipType.Ticket, "ticket", "ACME-482913", Editable: true, Detail: "assigned"),
            new CaptureChipDto(CaptureChipType.Link, "link", "PR #88", Editable: false),
            new CaptureChipDto(CaptureChipType.Time, "time", "now", Editable: false),
        ],
        []);

    /// <summary>The line both log-field sheets type, which is the specimen the Mac's own panel shows.</summary>
    private const string LogLine = "Review the retry budget ACME-482913 https://github.com/acme/app/pull/88";

    /// <summary>A state's name as a sheet name: "EditedAfterWrapUp" becomes "edited-after-wrap-up".</summary>
    private static string Kebab(string name)
    {
        var text = new System.Text.StringBuilder();
        for (var index = 0; index < name.Length; index++)
        {
            if (char.IsUpper(name[index]) && index > 0) text.Append('-');
            text.Append(char.ToLowerInvariant(name[index]));
        }

        return text.ToString();
    }

    /// <summary>Whether a state's specimen carries a plan: the states that are about a planned day do, the rest do not.</summary>
    private static bool HasPlan(DayState state) => state is
        DayState.InRhythm or DayState.MoreThanUsual or DayState.FewerThanUsual or DayState.Planned or DayState.PlanSettled
        or DayState.WrapUpDue or DayState.Sealed or DayState.EditedAfterWrapUp or DayState.Paused or DayState.SourceBehind
        or DayState.OnCall;

    /// <summary>
    /// How a state's specimen ring reads: the counts a sheet shows must agree with the sentence above them, or the sheet
    /// contradicts itself and proves nothing.
    /// </summary>
    private static (int Done, int Slipped, int Dropped) RingFor(DayState state) => state switch
    {
        DayState.InRhythm or DayState.MoreThanUsual or DayState.FewerThanUsual => (1, 0, 0),
        // A settled plan is every task resolved: two done and one dropped, which is what the sheet draws under the sentence
        // "Everything you planned is done or moved". It used to carry an open task, so the sheet contradicted itself.
        DayState.PlanSettled => (2, 0, 1),
        // A wrap-up due day's sentence counts the tasks still open, so its plan has to hold that many.
        DayState.WrapUpDue => (1, 0, 0),
        DayState.Planned => (0, 0, 0),
        DayState.Paused or DayState.SourceBehind or DayState.OnCall => (2, 0, 0),
        DayState.Sealed or DayState.EditedAfterWrapUp => (3, 0, 0),
        _ => (0, 0, 0),
    };

    /// <summary>One specimen day. <paramref name="withPlan"/> adds the three tasks and the ring the populated sheet shows.</summary>
    private static DayStateDto Specimen(
        DayState state, IReadOnlyList<EntryDto> entries, int sealedThisWeek, bool withPlan = false, bool withMetrics = true,
        YesterdayDto? yesterday = null, string pose = "", IReadOnlyList<PlanTaskDto>? carried = null)
    {
        var day = new DateOnly(2026, 10, 30);
        // The plan follows the sentence. Two states' words count their open tasks - a settled plan has none, a wrap-up due
        // day says how many are left - so the same three tasks for every state made those two sheets disagree with
        // themselves, which is a picture that cannot be read as the app's words.
        var statuses = state switch
        {
            DayState.PlanSettled => new[] { TaskStatus.Done, TaskStatus.Done, TaskStatus.Dropped },
            DayState.WrapUpDue => new[] { TaskStatus.Done, TaskStatus.Open, TaskStatus.Open },
            _ => new[] { TaskStatus.Done, TaskStatus.Slipped, TaskStatus.Open },
        };
        IReadOnlyList<PlanTaskDto> tasks = withPlan
            ? new PlanTaskDto[]
              {
                  new("01JA0000000000000000000001", day, 1, "Ship the retry budget for the capture path", Origin.SelfReported, statuses[0]),
                  new("01JA0000000000000000000002", day, 2, "Review the ADR for the pipe", Origin.SelfReported, statuses[1], SlipReason: SlipReason.Blocked),
                  new("01JA0000000000000000000003", day, 3, "Write the migration note", Origin.Agent, statuses[2]),
              }
            : Array.Empty<PlanTaskDto>();
        var counts = RingFor(state);
        var words = WordsFor(state, carried?.Count ?? 0);
        var ring = withPlan
            ? new DayRingDto(3, counts.Done, counts.Slipped, counts.Dropped, statuses)
            : new DayRingDto(0, 0, 0, 0, Array.Empty<TaskStatus>());
        WeekSealsDto? week = sealedThisWeek == 0
            ? null
            : new WeekSealsDto(
                Enumerable.Range(1, sealedThisWeek).Select(i => day.AddDays(-i)).ToArray(),
                day.AddDays(-4),
                // The counts the Mac's week card draws: the workdays the week has had through this day, and how many were
                // sealed. A day off is not one of them, so the day-off sheet reads "3 of 4 workdays" - which is the whole
                // point of the card on a day that does not count against you.
                Workdays: state == DayState.Weekend ? 4 : 5,
                SealedCount: sealedThisWeek);
        return new DayStateDto(
            day,
            state == DayState.Weekend ? DayKind.Weekend : DayKind.Workday,
            null,
            null,
            new DateTimeOffset(2026, 10, 30, 9, 12, 0, TimeSpan.FromHours(5.5)),
            null,
            tasks,
            ring,
            // A store that cannot be read has no streak to report, so the specimen does not invent one.
            state == DayState.StoreProblem ? null : new StreakDto(12, day.AddDays(-1)),
            // The pose, when the sheet is about the figure: the core sends `story.pose` from its own mapping
            // (Contract.swift, TempoPose.name(for:)), and TempoPose.ForDayState is the port of that same mapping, so a
            // specimen can carry the pose the core would send for this state. Empty means no figure, which is what every
            // hero sheet carried until now - see today-hero-tempo.
            new DayStoryDto(state, "steady", words.Headline, words.Sentence, words.Voice,
                string.IsNullOrEmpty(pose)
                    ? Cadence.DesignSystem.Tempo.TempoPose.ForDayState(state).ToString().ToLowerInvariant()
                    : pose),
            new DayContextDto(
                entries,
                Array.Empty<PresenceSpanDto>(),
                null,
                // A learning day has no usual range yet, but it does have counted days, which is what the hero's dots count
                // towards ten. Without them the learning sheet drew no chart at all.
                state is DayState.Learning or DayState.FirstSync ? new RhythmDto(5, null, null, null, null) : null,
                Array.Empty<FindingDto>(),
                null,
                null,
                week,
                0))
        {
            // The four metric cards as the core sends them, so the capture shows what the wide layout puts beside the plan.
            // A band needs a usual range to draw against. A first run, a first sync and a day still being learned have none, so
            // they draw no band rather than eight specimen workdays that the day itself does not have.
            // The last workday's card, when the sheet is about it: the specimen day is Friday 30 October 2026, so its previous
            // workday is Thursday the 29th, and the words are the shape the core sends (TodayInput.yesterdaySummary).
            Yesterday = yesterday,
            // The carried tasks the sheet draws, and the same list the morning sentence counts, so a card and its sentence
            // cannot disagree about how many tasks came from yesterday.
            Carried = carried,
            Band = state is DayState.Weekend or DayState.StoreProblem or DayState.FirstRun or DayState.FirstSync
                or DayState.Learning
                ? null
                : BandSpecimen(day, entries.Count),
            Metrics = !withMetrics || state is DayState.Weekend or DayState.StoreProblem
                ? []
                :
                [
                    new DayMetricDto(
                        "Delivery", "You have shipped", [new DayMetricPartDto("2")], "More than usual",
                        [["Merges", "2"]], "Delivery. You have merged two things.",
                        new MetricPictureDto(MetricPictureKind.Blocks, Cadence.Contracts.Family.Delivery, Count: 2)),
                    new DayMetricDto(
                        "Reviews", "You have given", [new DayMetricPartDto("3", "reviews")], "About usual",
                        [["Code reviews", "2"], ["Document reviews", "1"]], "Reviews. You have given three reviews.",
                        new MetricPictureDto(MetricPictureKind.Blocks, Cadence.Contracts.Family.Review, Count: 3)),
                    new DayMetricDto(
                        "Day length", "Your day so far", [new DayMetricPartDto("4", "h"), new DayMetricPartDto("20", "m")],
                        "Within your usual range", [["First activity", "09:12"], ["Now", "13:32"]],
                        "Day length. Four hours and twenty minutes.",
                        new MetricPictureDto(MetricPictureKind.Span, SharePermille: 625)),
                    new DayMetricDto(
                        "Beyond the plan", "Logged that was not planned", [new DayMetricPartDto("1")], "About usual",
                        [["Unplanned items", "1"]], "Beyond the plan. One item.",
                        new MetricPictureDto(
                            MetricPictureKind.Legend,
                            Legend: [new MetricLegendItemDto(Cadence.Contracts.Family.Ownership, "1 unplanned")])),
                ],
        };
    }

    /// <summary>
    /// A rhythm band as the core would send it: eight counted workdays before today and today's own count, against a usual day
    /// of four to nine. The numbers are specimens, and they are the only numbers in this file that are.
    /// </summary>
    private static TodayBandDto BandSpecimen(DateOnly day, int todayItems)
    {
        int[] items = [5, 7, 4, 9, 3, 6, 8, 5];
        var history = new List<BandPointDto>();
        for (var i = 0; i < items.Length; i++)
        {
            var date = day.AddDays(-(items.Length - i));
            // The usual range as it stood on that date, with the median the ribbon splits at: six, so the two tones are the same
            // size and a picture can show the split is in the middle rather than at an edge.
            history.Add(new BandPointDto(date, items[i], 4, 9, items[i] >= 4 && items[i] <= 9, UsualMedian: 6));
        }

        // Today's own count is the day's, and null when nothing is logged: a day with nothing on it has no mark on the band
        // rather than a mark at zero, which is what the Mac's optional count means.
        var voice = todayItems == 0
            ? "Nothing logged yet today. A usual day is 4 to 9, and usually 3 to 7 by 13:32."
            : $"{todayItems} items logged today. A usual day is 4 to 9, and usually 3 to 7 by 13:32.";

        return new TodayBandDto(
            history,
            day,
            todayItems == 0 ? null : todayItems,
            4,
            9,
            3,
            7,
            false,
            "13:32",
            null,
            voice,
            "Usual day: 4 to 9. Usual by 13:32: 3 to 7. Hollow dots were outside the usual.",
            // The table twin's rows, as the core's own rows(locale:) builds them: the day, the items, and that day's usual range
            // with "-" where there was none. A band specimen without them draws a table with heads and nothing under them.
            [.. history.Select(point => (IReadOnlyList<string>)
                [
                    point.Date.ToString("d MMM", System.Globalization.CultureInfo.CurrentCulture),
                    point.Items.ToString(System.Globalization.CultureInfo.CurrentCulture),
                    point.UsualLow is { } low && point.UsualHigh is { } high
                        ? string.Format(System.Globalization.CultureInfo.CurrentCulture, "{0} to {1}", low, high)
                        : "-",
                ]),
                (IReadOnlyList<string>)
                [
                    day.ToString("d MMM", System.Globalization.CultureInfo.CurrentCulture),
                    todayItems.ToString(System.Globalization.CultureInfo.CurrentCulture),
                    "4 to 9",
                ]],
            UsualMedian: 6);
    }

    /// <summary>
    /// The day's words for a state, taken from the core's own table (<c>DayStory.words</c>) rather than written here: the
    /// headline, the sentence and the voice line a sheet shows are the ones the app shows for that state. Counts are fixed
    /// specimens, so a template's numbers are the sheet's numbers.
    /// </summary>
    private static (string Headline, string Sentence, string Voice) WordsFor(DayState state, int carried = 0) => state switch
    {
        DayState.StoreProblem => (
            "I cannot read your log.",
            "Your data is still on disk and nothing has been changed. Here is what to try.",
            "Cadence needs attention"),
        DayState.Paused => (
            "Capture is paused.",
            "Presence and collectors are off until you resume. Anything you log by hand still counts.",
            "Capture paused"),
        DayState.Sealed => ("Day sealed.", "Three done, one moved, one dropped. The stand-up is ready to copy.", "Sealed"),
        DayState.EditedAfterWrapUp => ("Sealed, then edited.", "The seal stands and the log keeps the change.", "Sealed, edited since"),
        DayState.YesterdayOpen => ("Yesterday is still open.", "It never got sealed. You can close it now, or carry on.", "Yesterday still open"),
        DayState.ClosedUnsealed => ("Yesterday closed without a seal.", "The day ended and was never wrapped up.", "Yesterday closed"),
        DayState.Leave => ("You are on leave.", "Nothing is expected today.", "On leave"),
        DayState.Sick => ("You are off sick.", "Nothing is expected today. Rest up.", "Off sick"),
        DayState.Holiday => ("It is a holiday.", "Nothing is expected today.", "Holiday"),
        DayState.Weekend => (
            "It is the weekend.",
            "Anything you log shows as a small mark, and it never counts toward your workdays.",
            "Weekend"),
        DayState.FirstRun => (
            "Hello. I keep time for your work.",
            "Your work log lives on this machine. A few steps and we are ready.",
            "Cadence, set up needed"),
        DayState.FirstSync => ("Reading today for the first time.", "This takes a moment, and nothing is changed.", "First sync running"),
        DayState.Learning => (
            "Still learning your rhythm.",
            "Five more workdays and the usual range will be yours.",
            "Still learning"),
        DayState.SourceBehind => (
            "A source is behind.",
            "GitHub last synced at 13:40, so every count here is a lower bound.",
            "A source is behind"),
        DayState.OnCall => (
            "On call today.",
            "Incidents get logged as they happen. Seven so far, and your plan can wait if it needs to.",
            "On call"),
        DayState.WrapUpDue => (
            "Time to wrap up.",
            "It is past your 17:30 reminder. Two tasks are still open. It takes under a minute.",
            "Wrap-up due"),
        DayState.NothingLogged => (
            "Nothing logged today.",
            "That can be true, or a source may be off. You can seal it as it is, or mark today as not working.",
            "Nothing logged today"),
        DayState.PlanSettled => (
            "Your plan is settled.",
            "Everything you planned is done or moved. Wrap up whenever you are ready.",
            "Plan settled"),
        // The Mac builds this sentence from the carried count (DayStory.swift:264-266): "N tasks carried from yesterday."
        // only when there are any, then "Pick what matters and the rest gets logged for you." The specimen used to say "Two
        // tasks carried" whatever it held, so a sheet with none contradicted itself.
        DayState.Morning => (
            "Friday is wide open.",
            carried > 0
                ? $"{carried} {(carried == 1 ? "task" : "tasks")} carried from yesterday. Pick what matters and the rest gets logged for you."
                : "Pick what matters and the rest gets logged for you.",
            "Plan your day"),
        DayState.Planned => (
            "Your plan is set.",
            "Three tasks for today, and nothing logged yet. Merges, reviews and sessions appear as they happen.",
            "Three tasks planned"),
        DayState.InRhythm => (
            "Right in your rhythm.",
            "Six logged, about your usual for now. One task is still open.",
            "1 of 3 planned done, 6 logged"),
        DayState.MoreThanUsual => (
            "More logged than usual.",
            "Eleven so far, and a usual day is 4 to 9. That is a count, not a verdict. One task is still open.",
            "11 logged, more than usual"),
        _ => (
            "Fewer items logged so far.",
            "Three, and a usual day is 4 to 9. Long-running work does not show here.",
            "3 logged"),
    };

    /// <summary>Every day state's mark on one bar, at tray size and at four times it, so a stroke can be judged and counted.</summary>
    private static FrameworkElement TrayMarkAndRuler()
    {
        var ink = MarkDrawing.LightBar.Ink;

        var mark = new MarkView { PixelSize = CadenceMarkTokens.Side };
        mark.Show(MarkDrawing.Of(MarkForm.ForState(DayState.InRhythm, 0.6, allResolved: false, discreet: false), MarkDrawing.LightBar));

        // One tick per point from 0 to 24. Every third tick is long, and the long ones are the ones that carry a number, so a
        // reader measures the mark's edge against the ruler rather than against a caption claiming a size.
        var ruler = new Canvas { Width = 26, Height = 30 };
        for (var i = 0; i <= 24; i++)
        {
            var tick = new Border
            {
                Width = 1,
                Height = i % 3 == 0 ? 9 : 5,
                Background = new SolidColorBrush(CadenceTheme.ToColour(ink)),
            };
            Canvas.SetLeft(tick, i);
            Canvas.SetTop(tick, 0);
            ruler.Children.Add(tick);

            // Numbers only at 0, 9 and 18: the span line under the ruler ends at 18, and a label at 24 crowded the one at 18
            // into "1824" on the first picture this sheet ever drew (run 51435309747), which is a ruler a reader cannot use.
            if (i is 0 or 9 or 18)
            {
                var label = new TextBlock { Text = i.ToString(System.Globalization.CultureInfo.InvariantCulture), FontSize = 7, Foreground = new SolidColorBrush(CadenceTheme.ToColour(ink)) };
                Canvas.SetLeft(label, i == 0 ? 0 : i - 2);
                Canvas.SetTop(label, 11);
                ruler.Children.Add(label);
            }
        }

        // The span the mark must occupy, drawn as the last thing under the ruler so the number and the picture agree.
        var span = new Border { Width = CadenceMarkTokens.Side, Height = 1, Background = new SolidColorBrush(CadenceTheme.ToColour(ink)) };
        Canvas.SetLeft(span, 0);
        Canvas.SetTop(span, 24);
        ruler.Children.Add(span);

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        row.Children.Add(new TextBlock { Text = "18 pt", FontSize = 9, Foreground = new SolidColorBrush(CadenceTheme.ToColour(ink)), VerticalAlignment = VerticalAlignment.Bottom });
        row.Children.Add(mark);
        row.Children.Add(ruler);

        var panel = new StackPanel { Padding = new Thickness(16), Spacing = 10 };
        panel.Children.Add(new TextBlock { Text = "The tray mark at its real size, beside a ruler in points", FontSize = 11, Foreground = new SolidColorBrush(CadenceTheme.ToColour(ink)) });
        panel.Children.Add(row);
        return panel;
    }

    private static FrameworkElement Marks(MarkDrawing.BarStyle bar)
    {
        var grid = new Grid { Padding = new Thickness(16) };
        var states = Enum.GetValues<DayState>();
        var columns = 6;
        for (var i = 0; i < columns; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (var r = 0; r <= states.Length / columns; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // The twenty-four marks are the Mac's own asset list, M01 to M24, and twenty-three of them are day states. The
        // twenty-fourth is discreet mode, which is not a state: it is the ring with nothing inside it. Drawing only the states
        // left the twenty-fourth cell empty while the sheet claimed twenty-four rows, so CORE-UI-024 was DONE on a picture that
        // did not contain it - a green sheet claiming a mark it never drew.
        for (var i = 0; i <= states.Length; i++)
        {
            var discreet = i == states.Length;
            var form = MarkForm.ForState(discreet ? DayState.InRhythm : states[i], 0.6, allResolved: false, discreet: discreet);
            var drawing = MarkDrawing.Of(form, bar);
            var cell = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(8) };
            var large = new MarkView { PixelSize = CadenceMarkTokens.Side * 4 };
            large.Show(drawing);
            var small = new MarkView();
            small.Show(drawing);
            cell.Children.Add(large);
            cell.Children.Add(small);
            Grid.SetColumn(cell, i % columns);
            Grid.SetRow(cell, i / columns);
            grid.Children.Add(cell);
        }
        return grid;
    }

    private static FrameworkElement Glyphs(double size, Rgba ink)
    {
        var grid = new Grid { Padding = new Thickness(16) };
        const int columns = 9;
        for (var i = 0; i < columns; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (var r = 0; r <= Cadence.DesignSystem.Icons.IconSet.All.Count / columns; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (var i = 0; i < Cadence.DesignSystem.Icons.IconSet.All.Count; i++)
        {
            var view = new GlyphView { Glyph = Cadence.DesignSystem.Icons.IconSet.All[i], Size = size, Ink = ink, Margin = new Thickness(10) };
            Grid.SetColumn(view, i % columns);
            Grid.SetRow(view, i / columns);
            grid.Children.Add(view);
        }
        return grid;
    }

    /// <summary>The component set on one sheet: a card with a header, rows in each kind, chips, the plan bar and the buttons.</summary>
    private static FrameworkElement Components()
    {
        var card = new CadenceCard { Title = "Your plan", Width = 320 };
        card.HeaderTrailing = new CadenceChip { Text = "Table" };
        card.AddRow(new CadenceRow { Label = "Ship retry budget for capture path", Trailing = new CadenceChip { Text = "ACME-482913" }, Done = true });
        card.AddRow(new CadenceRow { Label = "Review settlement batching RFC", Trailing = new CadenceChip { Text = "SELF-114" }, Done = true });
        card.AddRow(new CadenceRow { Label = "Draft webhook replay prototype", Trailing = new CadenceChip { Text = "Reprioritised" } });
        card.AddRow(new CadenceRow { Label = "Update the on-call runbook" });
        card.AddRow(new CadenceRow { Label = "Prepare design review notes" });

        var bar = new CadenceProgressBar { DoneShare = 0.4, PlannedShare = 0.3, Margin = new Thickness(0, 12, 0, 12) };

        var settings = new CadenceCard { Title = "Settings rows", Width = 320 };
        settings.AddRow(new CadenceRow { Kind = RowKind.Settings, Label = "Show Tempo", Detail = "A figure that follows the day", Trailing = new CadenceChip { Text = "On" } });
        settings.AddRow(new CadenceRow { Kind = RowKind.Found, Label = "Merged: ledger test clock fix", Detail = "collected" });

        var tiles = new CadenceCard { Title = "Tiles", Width = 320 };
        var tileRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        tileRow.Children.Add(new CadenceTile { Label = "You have merged", Figure = "≥2", Unit = "PRs", Sentence = "Merged pull requests today" });
        tileRow.Children.Add(new CadenceTile { Label = "Day length", Figure = "7", Unit = "h 07 m", Sentence = "First activity to now" });
        tiles.AddRow(tileRow);

        var toggleRow = new CadenceRow { Kind = RowKind.Settings, Label = "Show Tempo", Detail = "A figure that follows the day" };
        var switchControl = CadenceToggle.Create();
        switchControl.Label = "Show Tempo";
        switchControl.IsOn = true;
        toggleRow.Trailing = switchControl;

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(new CadenceButton { Kind = ButtonKind.Primary, Label = "Wrap up" });
        buttons.Children.Add(new CadenceButton { Kind = ButtonKind.Secondary, Label = "Plan your day" });
        buttons.Children.Add(new CadenceButton { Kind = ButtonKind.Quiet, Label = "Undo" });

        var column = new StackPanel { Padding = new Thickness(16), Spacing = 12, Width = 360 };
        column.Children.Add(card);
        column.Children.Add(bar);
        column.Children.Add(settings);
        column.Children.Add(tiles);
        column.Children.Add(toggleRow);
        column.Children.Add(buttons);
        return column;
    }

    private static FrameworkElement TypeSpecimen()
    {
        var typeface = new CadenceTypeface();
        var stack = new StackPanel { Padding = new Thickness(24), Spacing = 10, Width = 900 };
        foreach (var token in CadenceType.All)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
            line.Children.Add(new TextBlock
            {
                Text = token.ToString(),
                Width = 260,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11,
                Foreground = new SolidColorBrush(CadenceTheme.ToColour(MarkDrawing.LightBar.Ink.WithAlpha(0.6))),
                VerticalAlignment = VerticalAlignment.Center,
            });
            var sample = typeface.Block(token, token.Sample.Length == 0 ? "Type it" : token.Sample);
            sample.Foreground = new SolidColorBrush(CadenceTheme.ToColour(MarkDrawing.LightBar.Ink));
            line.Children.Add(sample);
            stack.Children.Add(line);
        }
        return stack;
    }

    /// <summary>The panel, from the same content the tray draws, on a ground so the card's own edge is visible.</summary>
    /// <summary>The specimen's day: the date every sheet in this file is drawn on.</summary>
    private static DateOnly SpecimenDay => new(2026, 10, 30);

    /// <summary>The Mac's seven specimen titles, so a plan row's words are the Mac's own in every sheet.</summary>
    private static readonly string[] PanelTitles =
    [
        "Ship the retry budget for the ACME capture path",
        "Review ACME-4821 webhook retry",
        "Write the ADR for proof export",
        "Pair on the ACME billing migration",
        "Draft the replay tool",
        "Follow up on the ACME alert",
        "Update the on-call runbook",
    ];

    /// <summary>A plan row's id, in the shape the store uses, so a held tick can name the row it holds.</summary>
    private static string PanelId(int index) => "01JA" + (index + 1).ToString("D22");

    /// <summary>One task per status, titled from the Mac's specimen list in order.</summary>
    private static IReadOnlyList<PlanTaskDto> PanelTasks(DateOnly day, TaskStatus[] statuses, Origin origin = Origin.SelfReported) =>
        statuses.Select((status, index) => new PlanTaskDto(
            PanelId(index), day, index, PanelTitles[index % PanelTitles.Length], origin, status)).ToArray();

    private static FrameworkElement Panel(
        DayState state,
        IReadOnlyList<PlanTaskDto>? plan = null,
        IReadOnlyList<PlanTaskDto>? carried = null,
        string? held = null,
        int items = 0,
        string? startedAt = null,
        string? sealedAt = null,
        string? pausedUntil = null,
        string? typed = null,
        string? behindSource = null,
        string? behindLastSync = null,
        bool discreet = false)
    {
        var day = Specimen(state, [], 0, withPlan: false);

        // Discreet mode is applied before the panel sees its input, exactly as it is in the app: titles become "Task n" and
        // Tempo is not drawn at all.
        var shown = (plan ?? []).Select((task, index) =>
            discreet ? task with { Title = $"Task {index + 1}" } : task).ToArray();

        var input = new Cadence.DesignSystem.Panel.PanelInput
        {
            Date = day.Date,
            Story = day.Story,
            Plan = shown,
            ShowsTempo = !discreet,
            Carried = carried ?? [],
            Held = held,
            Items = items,
            StartedAt = startedAt,
            SealedAt = sealedAt,
            PausedUntil = pausedUntil,
            Behind = behindSource is null ? null : new Cadence.DesignSystem.Panel.PanelBehind(behindSource, behindLastSync ?? "-"),
        };

        var content = new Cadence.DesignSystem.Panel.PanelContent(input);
        // The parser the field's chips read, answered with the four chips the core's adapter returns for this line: the kind the
        // words name, a ticket, a link, and the "now" the line carries. A stub, and named as one, so the sheet proves the drawing.
        var handlers = new Cadence.UI.Screens.Panel.PanelHandlers
        {
            Parse = _ => Task.FromResult<CaptureParseDto?>(LogLineAnswer()),
        };
        // The character the core would name for this state, drawn through the renderer the pose comparison measures. The names
        // are the core's own mapping, quoted here for the specimen only: `TempoPose.name(for:)` gives walk for a day in
        // rhythm, sleep for a sealed day, worried for a store problem and meditate for a paused one. The real pose arrives on
        // the day the core sends, so this sheet proves the drawing, not the mapping.
        //
        // It goes in through the constructor. The view builds its header while it is built, so the property this used to set
        // afterwards was read before it was assigned, and every panel sheet drew a header with no character in it.
        var tempo = discreet
            ? null
            : Cadence.UI.Components.TempoView.For(
                state switch
                {
                    DayState.InRhythm => "walk",
                    DayState.Sealed => "sleep",
                    DayState.StoreProblem => "worried",
                    DayState.Paused => "meditate",
                    _ => null,
                },
                dark: false);
        var view = new Cadence.UI.Screens.Panel.PanelView(content, handlers, tempo);
        if (typed is { } line) view.SetLine(line);

        var host = new StackPanel { Padding = new Thickness(CadenceSpace.S24) };
        host.Children.Add(view);
        return host;
    }

    /// <summary>The morning plan sheet, with a carried task, two suggestions and as many added as it is asked for.</summary>
    private static FrameworkElement PlanSheet(int planned)
    {
        var day = new DateOnly(2026, 10, 29);
        var carried = new List<Cadence.DesignSystem.Sheets.PlanRow>
        {
            new("c1", Cadence.DesignSystem.Sheets.PlanRowGroup.Carried, "Draft the replay ADR", "ACME-482913", TaskId: "t1"),
        };
        var suggested = new List<Cadence.DesignSystem.Sheets.PlanRow>
        {
            new("s1", Cadence.DesignSystem.Sheets.PlanRowGroup.Suggested, "Review the retry budget", Note: "Review requested on GitHub"),
            new("s2", Cadence.DesignSystem.Sheets.PlanRowGroup.Suggested, "ACME-481207 is still open", Note: "Touched yesterday"),
        };
        var added = new List<Cadence.DesignSystem.Sheets.PlanRow>();
        for (var index = 0; index < planned; index++)
        {
            added.Add(new Cadence.DesignSystem.Sheets.PlanRow($"a{index}", Cadence.DesignSystem.Sheets.PlanRowGroup.Added, $"Write the runbook, part {index + 1}", TaskId: $"ta{index}"));
        }

        var model = new Cadence.DesignSystem.Sheets.PlanSheetModel(
            day, carried, suggested, added, new Cadence.DesignSystem.Sheets.PlanUsual(3, 5));

        // One suggestion picked, so the picture shows a row that was chosen rather than only the defaults.
        model.Toggle("s1");
        return new Cadence.UI.Screens.Sheets.PlanSheetView(model);
    }

    /// <summary>The wrap-up at one of its steps, from the same flow the product drives.</summary>
    private static FrameworkElement WrapUp(Cadence.DesignSystem.Sheets.WrapUpStepKind step, bool yesterday = false, bool discreet = false)
    {
        var day = new DateOnly(2026, 10, 29);
        var tasks = new List<PlanTaskDto>
        {
            new("t1", day, 0, "Draft the replay ADR", Origin.SelfReported, TaskStatus.Done, Ticket: "ACME-482913"),
            new("t2", day, 1, "Review the retry budget", Origin.Collected, TaskStatus.Open, Ticket: "ACME-481207"),
            new("t3", day, 2, "Ship the capture fix", Origin.Observed, TaskStatus.Open),
        };

        // Yesterday's wrap-up is the same sheet with the day before as the day and this one as today, which is the whole of
        // what makes it late: no tiles, no stand-up, and the late-seal lead (WrapUpSheet.swift:13-37).
        var flow = new Cadence.DesignSystem.Sheets.WrapUpFlow(
            new Cadence.DesignSystem.Sheets.WrapUpDay(
                yesterday ? day.AddDays(-1) : day, day, tasks, 9, new HashSet<string> { "ACME-481207" }));

        switch (step)
        {
            case Cadence.DesignSystem.Sheets.WrapUpStepKind.Task:
                break;

            case Cadence.DesignSystem.Sheets.WrapUpStepKind.Ready when yesterday:
                // Walked, not placed. The sheet's Ready step is reached here the way a person reaches it: answer every open
                // task, one at a time, through the flow's own AnswerAsync and a writer that only records. ShowForCapture is
                // the capture-only door, and a row that claims the sheet's own flow cannot be proven through it.
                Walk(flow).GetAwaiter().GetResult();
                break;

            case Cadence.DesignSystem.Sheets.WrapUpStepKind.Reason:
                // The reason chips, reached the way the sheet reaches them: Move on the current task, which is the flow's own
                // method and writes nothing until a chip is picked.
                flow.Move();
                break;

            case Cadence.DesignSystem.Sheets.WrapUpStepKind.Signals:
                // Walked to the tiles the way a person walks there: answer every open task, which is what advances the flow.
                // The taps and the note are the sheet's own methods, so the counts are set through the same calls its
                // buttons make rather than by writing the map.
                Walk(flow).GetAwaiter().GetResult();
                flow.Tap(Cadence.DesignSystem.Sheets.WrapUpSignal.MeetingLed);
                flow.Tap(Cadence.DesignSystem.Sheets.WrapUpSignal.MeetingLed);
                flow.SetNote("One decision, two people.", Cadence.DesignSystem.Sheets.WrapUpSignal.Mentored);
                break;

            default:
                // And on to Ready: past the tasks, then past the tiles, with the preview the app asks the core for.
                Walk(flow).GetAwaiter().GetResult();
                flow.Preview = "Today: drafted the replay ADR and reviewed the retry budget. 9 items logged.";
                flow.ContinueFromSignalsAsync(new RecordingWriter()).GetAwaiter().GetResult();
                break;
        }

        // The mode is the sheet's own property, which is how the app sets it, and the sheet decides what to withhold.
        return new Cadence.UI.Screens.Sheets.WrapUpSheetView(flow) { DiscreetMode = discreet };
    }

    /// <summary>One entry's detail with its title as a field, which is the state the Edit button puts it in.</summary>
    private static FrameworkElement LogDetailEditing()
    {
        var detail = new LogDetail { Discreet = false };
        var entry = LogEntries().First();
        detail.Show(entry, []);
        detail.BeginTitleEdit();
        return detail;
    }

    /// <summary>
    /// A section built the way the app builds it, read through the bridge it was given, and laid out at a window's width so
    /// the sheet shows the page rather than a control. The read is awaited here because a sheet is drawn synchronously; the
    /// fake answers in order, so nothing is waiting on a pump this method does not own.
    /// </summary>
    private static FrameworkElement Section(Cadence.UI.Screens.ISection section)
    {
        section.LoadAsync().GetAwaiter().GetResult();
        return (FrameworkElement)section;
    }

    /// <summary>
    /// Answers every open task as done, in order, so the flow moves itself to the next step. A writer that only records is
    /// enough: what is being drawn is the sheet's Ready step, not the store's answer.
    /// </summary>
    private static async Task Walk(Cadence.DesignSystem.Sheets.WrapUpFlow flow)
    {
        var guard = 0;
        while (flow.Step.Kind != Cadence.DesignSystem.Sheets.WrapUpStepKind.Ready && guard++ < 20)
        {
            await flow.AnswerAsync(Cadence.DesignSystem.Sheets.WrapUpAnswer.Done, new RecordingWriter());
        }
    }

    /// <summary>The writer the walk uses: it accepts everything and records nothing, so the sheet draws its own state.</summary>
    private sealed class RecordingWriter : Cadence.DesignSystem.Sheets.IWrapUpWriter
    {
        public Task<bool> ResolveAsync(string taskId, TaskStatus status, string? reason) => Task.FromResult(true);
        public Task<bool> MoveAsync(string taskId, SlipReason reason) => Task.FromResult(true);
        public Task<bool> LogAsync(Cadence.DesignSystem.Sheets.WrapUpLogRequest request) => Task.FromResult(true);
        public Task<Cadence.DesignSystem.Sheets.WrapUpSealResult?> SealAsync(DateOnly day, bool standup) =>
            Task.FromResult<Cadence.DesignSystem.Sheets.WrapUpSealResult?>(null);
    }

    /// <summary>
    /// The five story frames as the core sends them, drawn: one payload in the core's own shape, read through the bridge's own
    /// options, and each frame photographed as a person sees it.
    /// <para>
    /// This sheet exists because CORE-UI-110 to 114 say the frames are "from the core's own frames", and the other five story
    /// sheets build their frames in this file. A hand-built frame would make that half of the sentence untrue, so the frames
    /// here come from JSON with the core's keys - snake_case, a level as a string, tiles with their own style - and the same
    /// payload shape is what RecapFrameWireTests reads. A key that stops arriving fails there and shows here.
    /// </para>
    /// <para>
    /// Five frames, one under another, because a story view shows one frame at a time and a row per frame is what the ledger
    /// holds. Each one is laid out before it is measured, for the reason RecapStory explains: tiles added after the arrange are
    /// in the tree and not in the picture.
    /// </para>
    /// </summary>
    /// <summary>
    /// The week's five frames as the core sends them, in one place so the sheet that draws them and the sheet that compares the
    /// other ranges against them cannot drift apart.
    /// </summary>
    private static List<RecapFrameDto> RecapWireFrames()
    {
        // The core's shape, not this file's. RecapFrameWireTests reads the same keys with the same options.
        const string json = """
        [
          { "index": 0, "caption": "Week 44, 26 to 30 Oct", "text": "The week you planned, told back.",
            "headline": "The week you planned, told back.",
            "paragraph": "Four of five workdays, and the plan held its shape.",
            "pose": "reviewer", "level": "1.000",
            "deep": { "name": "butter", "background": "#FFC53D", "ink": "#1B1500" }, "tiles": [] },
          { "index": 1, "caption": "Week 44, 26 to 30 Oct", "text": "21 of 25 planned tasks done.",
            "headline": "21 of 25 planned tasks done.",
            "paragraph": "Two moved to next week, two dropped.",
            "pose": "tick", "level": "0.800",
            "deep": { "name": "blue", "background": "#0B63A8", "ink": "#FFFFFF" },
            "tiles": [ { "label": "Planned", "count": 25, "style": "solid", "outlined": false, "family": null },
                       { "label": "Done", "count": 21, "style": "outlined", "outlined": true, "family": null } ] },
          { "index": 2, "caption": "Week 44, 26 to 30 Oct", "text": "Nine merges, six reviews.",
            "headline": "Nine merges, six reviews.",
            "paragraph": "Four of the merges were your own idea.",
            "pose": "parcel", "level": "0.600",
            "deep": { "name": "mint", "background": "#06402E", "ink": "#FFFFFF" },
            "tiles": [ { "label": "Merged", "count": 9, "style": "solid", "outlined": false, "family": null },
                       { "label": "Reviewed", "count": 6, "style": "solid", "outlined": false, "family": null } ] },
          { "index": 3, "caption": "Week 44, 26 to 30 Oct", "text": "In rhythm four days of five.",
            "headline": "In rhythm four days of five.",
            "paragraph": "One day ran long; the week still closed on time.",
            "pose": "friend", "level": "0.500",
            "deep": { "name": "rose", "background": "#A8124A", "ink": "#FFFFFF" },
            "tiles": [ { "label": "Usual start", "count": 9, "style": "solid", "outlined": false, "family": null },
                       { "label": "Usual end", "count": 18, "style": "solid", "outlined": false, "family": null } ] },
          { "index": 4, "caption": "Week 44, 26 to 30 Oct", "text": "Sealed on Friday, 30 October.",
            "headline": "Sealed on Friday, 30 October.",
            "paragraph": "Everything above is on your proof, and nothing is sent unless you send it.",
            "pose": "chat", "level": "1.000",
            "deep": { "name": "lilac", "background": "#4B2E83", "ink": "#FFFFFF" }, "tiles": [] }
        ]
        """;
        return System.Text.Json.JsonSerializer.Deserialize<List<RecapFrameDto>>(json, Cadence.Bridge.Wire.Options)!;
    }

    /// <summary>
    /// The three ranges the story sheet draws: a month, a cycle and a since-1:1, each with the caption the frame shows and
    /// the name the recap carries. The captions come from <see cref="RecapStoryRanges"/>, which the sheet's required words
    /// also come from, so the check and the drawing share one source and cannot drift apart.
    /// </summary>
    private static readonly (RecapKind Kind, RangeKind Range, string Caption, string Label, DateOnly From)[] StoryRanges =
    [
        (RecapKind.Monthly, RangeKind.Month, RecapStoryRanges.Month, "OCTOBER", new DateOnly(2026, 10, 1)),
        (RecapKind.Cycle, RangeKind.Cycle, RecapStoryRanges.Cycle, "THIS CYCLE", new DateOnly(2026, 9, 1)),
        (RecapKind.OneOnOne, RangeKind.SinceDate, RecapStoryRanges.OneOnOne, "SINCE YOUR LAST 1:1", new DateOnly(2026, 10, 12)),
    ];

    /// <summary>
    /// The same five frames over the three other ranges (CORE-UI-115). The row claims the month, the cycle and the since-1:1
    /// recap are the same frames as the week's, with only the caption and the kind changing. A picture of one range cannot say
    /// that, so this draws the three and compares them against the week first: the frame count, each frame's pose, and each
    /// frame's tile labels. A range that lost or reordered a frame throws here rather than passing as a picture nobody compared.
    /// </summary>
    private static FrameworkElement RecapStoryForRanges()
    {
        var baseline = RecapWireFrames();
        var weekShapes = baseline
            .Select(frame => (frame.Pose, Tiles: string.Join(",", frame.Tiles.Select(tile => tile.Label))))
            .ToList();

        var stack = new StackPanel { Spacing = 0 };
        foreach (var (kind, rangeKind, caption, label, from) in StoryRanges)
        {
            var frames = baseline.Select(frame => frame with { Caption = caption }).ToList();
            var shapes = frames
                .Select(frame => (frame.Pose, Tiles: string.Join(",", frame.Tiles.Select(tile => tile.Label))))
                .ToList();
            if (!shapes.SequenceEqual(weekShapes))
            {
                throw new InvalidOperationException(
                    $"the {kind} recap's frames do not match the week's: {string.Join(" | ", shapes)} against {string.Join(" | ", weekShapes)}");
            }

            var recap = new RecapDto(
                kind,
                new RangeDto(rangeKind, from, new DateOnly(2026, 10, 30), caption),
                frames,
                label,
                caption,
                "1 to 30 Oct",
                79,
                null,
                "Most of your plan got done.");

            for (var index = 0; index < frames.Count; index++)
            {
                var story = new Cadence.UI.Screens.Recap.StoryView(recap, index) { Width = 900, Height = 560, Animates = false };
                story.LayOutTiles();
                story.Measure(new Windows.Foundation.Size(900, 560));
                story.Arrange(new Windows.Foundation.Rect(0, 0, 900, 560));
                story.LayOutTiles();
                stack.Children.Add(story);
            }
        }

        return stack;
    }

    private static FrameworkElement RecapStoryFromWire()
    {
        var frames = RecapWireFrames();
        var recap = new RecapDto(
            RecapKind.Weekly,
            new RangeDto(RangeKind.Week, new DateOnly(2026, 10, 26), new DateOnly(2026, 10, 30), "Week 44, 26 to 30 Oct"),
            frames,
            "Week 44",
            "Week 44, 26 to 30 Oct",
            "26 to 30 Oct",
            79,
            null,
            "Most of your plan got done.");

        var stack = new StackPanel { Spacing = 0 };
        for (var index = 0; index < frames.Count; index++)
        {
            var story = new Cadence.UI.Screens.Recap.StoryView(recap, index) { Width = 900, Height = 560, Animates = false };
            story.LayOutTiles();
            story.Measure(new Windows.Foundation.Size(900, 560));
            story.Arrange(new Windows.Foundation.Rect(0, 0, 900, 560));
            story.LayOutTiles();
            stack.Children.Add(story);
        }
        return stack;
    }

    /// <summary>The sealing moment's end state, which needs no animation to be photographed.</summary>
    private static FrameworkElement Sealing(double? freezeAt = null) =>
        new Cadence.UI.Screens.Sheets.SealingView(tempo: null, settled: true, freezeAt: freezeAt);

    /// <summary>
    /// The recap story's first frame, which is what a person reads before paging.
    /// <para>
    /// The week number is derived, not chosen: 26 October 2026 is the Monday of ISO week 44, so "Week 44, 26 to 30 Oct" is
    /// the same week said twice rather than a number that might be wrong. The span is the Mac's own format - no year,
    /// because the hub's cards have none either.
    /// </para>
    /// </summary>
    private static FrameworkElement RecapStory(int startAt = 0)
    {
        var recap = new RecapDto(
            RecapKind.Weekly,
            new RangeDto(RangeKind.Week, new DateOnly(2026, 10, 26), new DateOnly(2026, 10, 30), "Week 44, 26 to 30 Oct"),
            Frames("Week 44"),
            "Week 44",
            "Week 44, 26 to 30 Oct",
            "26 to 30 Oct",
            79,
            null,
            "Most of your plan got done.");

        // The frame is a page, not a strip: without a height the sheet is 392 points tall and the paragraph and tiles are
        // cut off, which is how five frame sheets came out as five pictures of one headline.
        //
        // Animates is off because the tiles land by fading in from opacity zero over 360 ms, and a capture taken in the first
        // frame of that animation photographs them at zero: five frame sheets showed the words and an empty space where the tiles
        // belong. With it off the sheet is the settled state, which is what a person sees a third of a second later.
        var story = new Cadence.UI.Screens.Recap.StoryView(recap, startAt) { Width = 900, Height = 560, Animates = false };

        // The view sizes its tiles from its own width, which is only known once it has been laid out: the constructor draws the
        // frame before Width is set, so Tiles() finds a width of nothing and returns, and the SizeChanged handler that would
        // retry never fires in a capture because nothing lays the view out. So the sheet lays it out. That is what a window
        // does for a person and what a capture was skipping - the tiles were never drawn in the first place, and the count
        // assertion added in CAD0549B is what said so: frames 2, 3 and 4 supplied 46, 15 and 27 and the view drew 0.
        // The tiles are added BEFORE the layout pass, not after it. Adding them after the arrange put them in the tree and left
        // them out of the picture: the count assertion passed with 15 squares and the sheet still showed empty ground, because a
        // tree that is measured once and then given children is a tree whose children were never measured. A count is not a
        // picture either, which is the lesson this whole evening keeps teaching in a new place.
        story.LayOutTiles();
        story.Measure(new Windows.Foundation.Size(900, 560));
        story.Arrange(new Windows.Foundation.Rect(0, 0, 900, 560));
        // And ask once more afterwards, for the same reason as before: SizeChanged is an event, and a capture should not depend on
        // one firing. Both paths are here so a run cannot come back red on a callback that did not arrive.
        story.LayOutTiles();

        // The tiles the frame supplies, against the tiles drawn. A sheet that draws none of them passed every word and name check
        // for two runs; this is the assertion that would have said so, and it is here rather than in a picture because a count is
        // a fact about the tree and not a thing to squint at.
        var frame = recap.Frames[Math.Clamp(startAt, 0, recap.Frames.Count - 1)];
        var supplied = 0;
        foreach (var tile in frame.Tiles ?? []) supplied += Math.Max(0, tile.Count);
        if (supplied > Cadence.DesignSystem.Recap.RecapTokens.MaxTiles) supplied = 0;
        if (story.TilesDrawn != supplied)
        {
            throw new InvalidOperationException(
                $"recap frame {startAt + 1} supplies {supplied} tile(s) and the view drew {story.TilesDrawn}");
        }

        return story;
    }
}
