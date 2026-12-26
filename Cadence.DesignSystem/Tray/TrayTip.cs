namespace Cadence.DesignSystem.Tray;

/// <summary>
/// What a tray tooltip may hold. Windows' <c>NOTIFYICONDATA.szTip</c> is 128 characters including its terminator, and the Mac's tooltip is the
/// day's own headline, which can be longer than that: an entry's words are cut to the field rather than handed over to be truncated by the
/// marshaller, because a string over the field's size is an exception at the call site rather than a shorter tooltip.
///
/// The rule was written twice, once in the constructor and once in the setter that every later change goes through, and two copies of a rule are
/// one copy that gets changed. It is one function here so it can be tested where a test runs, and so the tray cannot show a tooltip the shell
/// would refuse.
/// </summary>
public static class TrayTip
{
    /// <summary>The most characters a tooltip carries. Eight under the field's 128, which leaves room for the terminator and for a
    /// surrogate pair being cut in half: a tooltip is not worth a crash on an emoji.</summary>
    public const int Limit = 120;

    /// <summary>The words to put in the tooltip: the headline as it is when it fits, cut at the limit when it does not.</summary>
    public static string Cut(string? tip)
    {
        if (string.IsNullOrEmpty(tip)) return string.Empty;
        if (tip.Length <= Limit) return tip;
        // Never leave half a surrogate pair behind: a cut between the two halves of an emoji is a string Windows will draw as a
        // replacement character, and the person sees a broken glyph in a tooltip that was meant to be their own words.
        var cut = Limit;
        if (char.IsHighSurrogate(tip[cut - 1])) cut--;
        return tip[..cut];
    }
}
