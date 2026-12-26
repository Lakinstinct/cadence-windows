using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Cadence.UI.CaptureHarness;

/// <summary>
/// Where one named area of a sheet has to sit relative to another. Reflow is a claim about two areas at once - the metrics
/// beside the plan on the wide page and under it on the narrow one - and neither a picture nor a check for a word can see it:
/// both layouts draw every word, and a page that stopped reflowing passes every other check here.
/// </summary>
internal enum Relative
{
    /// <summary>The first area is to the left of the second, and they share rows.</summary>
    Beside,

    /// <summary>The first area is above the second, and they share columns.</summary>
    Below,
}

/// <summary>
/// What a picture can be asked that a person was being asked instead. The harness already refuses a blank sheet; these are the
/// three things every "I looked at it" pass checks by eye, written down so the run checks them:
///
/// 1. Every visible button says what it is to a screen reader. A button whose visible text is its name and which announces as
///    "button" is the defect the accessibility block exists to prevent, and it is invisible in a picture.
/// 2. Every visible piece of text is inside the sheet. A label drawn at a negative x was clipped off the left edge of the band for
///    two runs because no check looked, and the sheet still passed as "drawn".
/// 3. Nothing visible is zero-sized. An element laid out to nothing is a control that exists in the tree and not on the screen.
/// 4. A control the sheet says a person can use is drawn and not greyed out. A button that vanishes behind its own chips, or one
///    that stays but cannot be pressed, is invisible in a picture and passes a check for the word on it.
///
/// The first rule fails the run. The other two report: they can be wrong about a deliberately clipped or scrolled surface, so they
/// are promoted to failures only once a run's report is clean and the rule has earned it.
/// </summary>
internal static class TreeCheck
{
    public sealed record Result(IReadOnlyList<string> Failures, IReadOnlyList<string> Warnings);

    public static Result Check(
        FrameworkElement root,
        IReadOnlyList<string>? expectedNames = null,
        IReadOnlyList<string>? requires = null,
        IReadOnlyList<string>? forbids = null,
        IReadOnlyList<string>? absent = null,
        IReadOnlyList<string>? usable = null,
        IReadOnlyList<(string First, string Second)>? ordered = null,
        IReadOnlyList<(string First, string Second, Relative Where)>? placed = null)
    {
        var failures = new List<string>();
        var warnings = new List<string>();
        var found = new HashSet<string>(StringComparer.Ordinal);
        var spoken = new List<string>();
        var mustBeUsable = new HashSet<string>(usable ?? [], StringComparer.Ordinal);
        // Found, and whether it was a Control that could be asked. A name that lands on something which cannot be asked is a
        // check that cannot check, and it fails rather than passing for being drawn.
        var pressed = new Dictionary<string, (bool Askable, bool CanPress)>(StringComparer.Ordinal);
        // Where each named area ended up, in the sheet's own coordinates. The last element under a name wins, which is the one
        // a person sees when a name is used twice.
        var placedAt = new Dictionary<string, Rect>(StringComparer.Ordinal);
        var width = root.ActualWidth;
        var height = root.ActualHeight;
        Walk(root, element =>
        {
            if (element is not FrameworkElement visual || visual.Visibility != Visibility.Visible) return;

            // Every word on the sheet, for the two rules that are about words rather than about layout.
            if (element is TextBlock words && words.Text.Length > 0) spoken.Add(words.Text);
            if (element is Button labelled && labelled.Content is string caption && caption.Length > 0) spoken.Add(caption);

            var own = AutomationProperties.GetName(visual);
            if (!string.IsNullOrEmpty(own))
            {
                found.Add(own);
                // The area's own box, so a check can say where it is rather than only that it exists. A transform can throw for
                // an element that is no longer connected to this root, and an element with no box is left out rather than
                // recorded as a point at the origin.
                try
                {
                    placedAt[own] = visual.TransformToVisual(root).TransformBounds(new Rect(0, 0, visual.ActualWidth, visual.ActualHeight));
                }
                catch (ArgumentException)
                {
                }
                // Named controls the sheet says are usable: the last one under a name decides, which is the one a person sees.
                // IsEnabled is a Control's, not a FrameworkElement's. A name that lands on anything else cannot be checked,
                // and a check that cannot check says so instead of passing.
                if (mustBeUsable.Contains(own))
                {
                    pressed[own] = visual is Control control ? (true, control.IsEnabled) : (false, false);
                }
            }

            // 1. A button the platform cannot name by itself. A button whose content is a string announces that string, so it
            // needs nothing; a button whose content is a picture, a grid or a row of text announces "button" and nothing else,
            // which is the defect this rule is for. The rule used to read Content?.ToString(), so it reported the type name
            // ("a button reading Microsoft.UI.Xaml.Controls.Border") 331 times on one run and the type name of every string
            // button's text was never the problem.
            if (element is Button button)
            {
                var name = AutomationProperties.GetName(button);
                var text = button.Content as string;
                if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(text))
                {
                    var what = button.Content is null ? "nothing in it" : $"a {button.Content.GetType().Name} in it";
                    failures.Add($"a button with {what} has no automation name, so it announces only \"button\"");
                }
            }

            // 3. A visible element laid out to nothing.
            if ((visual.ActualWidth <= 0 || visual.ActualHeight <= 0) && !(element is Panel) && !(element is Border))
            {
                var what = element is TextBlock block && block.Text.Length > 0 ? $"the text \"{Trim(block.Text)}\"" : element.GetType().Name;
                warnings.Add($"{what} is visible but laid out to {visual.ActualWidth:0}x{visual.ActualHeight:0}");
            }

            // 2. Text outside the sheet.
            if (element is TextBlock label && label.Text.Length > 0 && InsideScrollViewer(label) is false && width > 0 && height > 0)
            {
                Rect bounds;
                try
                {
                    bounds = label.TransformToVisual(root).TransformBounds(new Rect(0, 0, label.ActualWidth, label.ActualHeight));
                }
                catch (ArgumentException)
                {
                    return;
                }

                if (bounds.Left < -1 || bounds.Top < -1 || bounds.Right > width + 1 || bounds.Bottom > height + 1)
                {
                    warnings.Add($"the text \"{Trim(label.Text)}\" is drawn outside the sheet " +
                        $"({bounds.Left:0},{bounds.Top:0} to {bounds.Right:0},{bounds.Bottom:0} in {width:0}x{height:0})");
                }
            }
        });

        // 4. The names this sheet is supposed to contain. A row that says "the day's action is drawn" is proven by the control
        // being in the tree under the name it is announced by, which the run can check and a picture cannot.
        // One line per sheet, found before missing. "The sheet should contain X and does not" cannot tell a tree with no
        // chips from a tree with three chips named differently, and that ambiguity cost a run on the capture bar: the
        // found list says whether the elements were built and misnamed, or never built at all.
        var missing = (expectedNames ?? []).Where(expected => !found.Contains(expected)).ToList();
        if (missing.Count > 0)
        {
            var present = found.Count == 0
                ? "nothing"
                : string.Join(", ", found.OrderBy(name => name, StringComparer.Ordinal));
            failures.Add(
                $"found: {present}. missing: {string.Join(", ", missing.OrderBy(name => name, StringComparer.Ordinal))}");
        }

        // 4b. Names the sheet must not contain. Discreet mode's Tempo is a picture with no words on it, so the only thing a run
        // can check about its absence is that the element is not in the tree under the name it announces.
        foreach (var unexpected in absent ?? [])
        {
            if (found.Contains(unexpected)) failures.Add($"the sheet must not contain \"{unexpected}\" and does");
        }

        // 5. Words the sheet must carry, and words it must not. Discreet mode is the case these exist for: a title must appear in
        // its placeholder form, a link must appear as "Link 1", and the real address must appear nowhere at all - which is a claim
        // about the whole sheet that a picture cannot make.
        foreach (var required in requires ?? [])
        {
            if (!spoken.Any(text => text.Contains(required, StringComparison.Ordinal)))
            {
                failures.Add($"the sheet should say \"{required}\" and does not");
            }
        }

        // Words the sheet must carry in this order. Order is the one thing a picture cannot show: two headings look the
        // same whichever way round they are, and every other check here would pass a list that had been reversed. The walk
        // has already collected every word in tree order, so this compares positions in that list.
        foreach (var (first, second) in ordered ?? [])
        {
            var atFirst = spoken.FindIndex(text => text.Contains(first, StringComparison.Ordinal));
            var atSecond = spoken.FindIndex(text => text.Contains(second, StringComparison.Ordinal));
            if (atFirst < 0 || atSecond < 0)
            {
                // Named apart from the word checks' own `missing`, which is in scope here: CS0136 cost a run when it was not.
                var wordNotOnTheSheet = atFirst < 0 ? first : second;
                failures.Add($"the sheet should say \"{wordNotOnTheSheet}\" to be checked for order, and does not");
                continue;
            }
            if (atFirst > atSecond)
            {
                failures.Add($"the sheet says \"{first}\" after \"{second}\", and the order it claims is the other way round");
            }
        }

        foreach (var forbidden in forbids ?? [])
        {
            var where = spoken.FirstOrDefault(text => text.Contains(forbidden, StringComparison.Ordinal));
            if (where is not null)
            {
                failures.Add($"the sheet must not say \"{forbidden}\" and says it in \"{Trim(where)}\"");
            }
        }

        // 6. Controls the sheet says a person can use. A button drawn greyed out is a control that exists and cannot be pressed,
        // and neither a picture nor the word on it can tell that from a button that is there and works. The walk skips anything
        // not Visible, so a collapsed control is reported as not on the sheet rather than as greyed out, which is what it is.
        foreach (var name in usable ?? [])
        {
            if (!pressed.TryGetValue(name, out var found1))
            {
                failures.Add($"\"{name}\" was expected to be usable and is not on the sheet");
            }
            else if (!found1.Askable)
            {
                failures.Add($"\"{name}\" was expected to be usable and cannot be checked: it is not a control");
            }
            else if (!found1.CanPress)
            {
                failures.Add($"\"{name}\" was expected to be usable and is greyed out");
            }
        }

        // 9. Where one named area sits relative to another. This is the reflow claim and nothing else: the wide page puts the
        // metrics beside the plan, the narrow page puts them under it, and every word is drawn either way, so no other check
        // here can tell the two layouts apart. It fails loudly when either area is missing rather than passing for want of
        // something to measure.
        foreach (var (first, second, where) in placed ?? [])
        {
            if (!placedAt.TryGetValue(first, out var one) || !placedAt.TryGetValue(second, out var other))
            {
                var absentArea = placedAt.ContainsKey(first) ? second : first;
                failures.Add($"\"{first}\" should be {Word(where)} \"{second}\" and \"{absentArea}\" is not on the sheet to measure");
                continue;
            }

            var (inPlace, wanted) = where switch
            {
                Relative.Beside => (one.Right <= other.Left + 1 && Overlaps(one.Top, one.Bottom, other.Top, other.Bottom), "to the left of, on the same rows as"),
                _ => (one.Bottom <= other.Top + 1 && Overlaps(one.Left, one.Right, other.Left, other.Right), "above, on the same columns as"),
            };
            if (!inPlace)
            {
                failures.Add(
                    $"\"{first}\" should be {wanted} \"{second}\" and is drawn at " +
                    $"({one.Left:0},{one.Top:0} to {one.Right:0},{one.Bottom:0}) against ({other.Left:0},{other.Top:0} to {other.Right:0},{other.Bottom:0})");
            }
        }

        return new Result(failures, warnings);
    }

    /// <summary>The word a person would use for a placement, so a failure reads as the claim rather than as the enum.</summary>
    private static string Word(Relative where) => where == Relative.Beside ? "beside" : "below";

    /// <summary>Whether two extents share any of their length, which is what makes "beside" mean the same row.</summary>
    private static bool Overlaps(double fromA, double toA, double fromB, double toB) => Math.Min(toA, toB) - Math.Max(fromA, fromB) > 1;

    /// <summary>
    /// 7. The order a drawing's layers are painted in, which no other check in this file can see.
    ///
    /// Three faults in one day were this one fault: the band's ribbon was drawn at a tone too faint to see, then the dots were
    /// drawn before the ribbon and a solid fill covered them, then the tick numbers were drawn before the ribbon and a solid fill
    /// covered those. Each time the element was in the tree, the sheet passed its words and its names, and the pixels showed
    /// nothing. One assertion per element would have us chasing a fourth; this is the assertion about the class.
    ///
    /// It reads the band canvas's own children, in the order they are painted, and requires the three layers to be in the order
    /// the drawing needs: every ribbon polygon before every tick's text, every tick before every dot. A layer drawn after another
    /// that it should sit under fails here whether or not this run's picture happens to hide it, because the order is what makes
    /// it hide.
    /// </summary>
    public static IReadOnlyList<string> LayerOrder(FrameworkElement root)
    {
        var failures = new List<string>();
        var band = Find(root, element => element.GetType().Name == "TodayBandView") as Panel;
        if (band is null) return failures; // A sheet with no band has no order to check.

        static string? LayerOf(object child) => child switch
        {
            Microsoft.UI.Xaml.Shapes.Polygon => "ribbon",
            TextBlock => "ticks",
            Microsoft.UI.Xaml.Shapes.Ellipse => "dots",
            _ => null,
        };

        var order = new List<(int Index, string Layer)>();
        for (var i = 0; i < band.Children.Count; i++)
        {
            if (LayerOf(band.Children[i]) is { } layer) order.Add((i, layer));
        }

        foreach (var required in new[] { "ribbon", "ticks", "dots" })
        {
            if (!order.Any(pair => pair.Layer == required))
            {
                failures.Add($"the band's {required} layer is not on the sheet at all");
            }
        }

        // The ribbon must come first among these three, the ticks after it and the dots last. Anything else means a layer is
        // painted over a layer it exists to sit under.
        var ranking = new Dictionary<string, int> { ["ribbon"] = 0, ["ticks"] = 1, ["dots"] = 2 };
        for (var i = 1; i < order.Count; i++)
        {
            if (ranking[order[i].Layer] < ranking[order[i - 1].Layer])
            {
                failures.Add(
                    $"the band draws its {order[i].Layer} at child {order[i].Index} after its {order[i - 1].Layer} at child " +
                    $"{order[i - 1].Index}: the {order[i].Layer} is painted over the {order[i - 1].Layer} it belongs under");
            }
        }

        return failures;
    }

    private static DependencyObject? Find(DependencyObject element, Func<DependencyObject, bool> match)
    {
        if (match(element)) return element;
        var count = VisualTreeHelper.GetChildrenCount(element);
        for (var i = 0; i < count; i++)
        {
            if (Find(VisualTreeHelper.GetChild(element, i), match) is { } found) return found;
        }

        return null;
    }

    private static bool InsideScrollViewer(DependencyObject element)
    {
        for (var parent = VisualTreeHelper.GetParent(element); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is ScrollViewer) return true;
        }

        return false;
    }

    private static void Walk(DependencyObject element, Action<DependencyObject> visit)
    {
        visit(element);
        var count = VisualTreeHelper.GetChildrenCount(element);
        for (var i = 0; i < count; i++) Walk(VisualTreeHelper.GetChild(element, i), visit);
    }

    private static string Trim(string text) => text.Length <= 48 ? text : text[..48] + "...";
}
