using Cadence.DesignSystem.Log;
using Xunit;

namespace Cadence.DesignSystem.Tests;

/// <summary>
/// The one rule an entry's link field enforces (the Mac's <c>LinkEdit.looksWeb</c>): http or https with a host, and two
/// different answers for two different mistakes - nothing typed, and something typed that is not a link.
/// </summary>
public sealed class LinkEditTests
{
    [Theory]
    [InlineData("https://example.invalid/pull/88")]
    [InlineData("http://example.invalid")]
    [InlineData("  https://example.invalid/x  ")]
    public void AWebAddressIsALink(string address) => Assert.True(LinkEdit.LooksWeb(address));

    [Theory]
    [InlineData("example.invalid")]
    [InlineData("mailto:someone@example.invalid")]
    [InlineData("ftp://example.invalid/file")]
    [InlineData("javascript:alert(1)")]
    [InlineData("JavaScript:alert(1)")]
    [InlineData("data:text/html,<b>x</b>")]
    [InlineData("https://")]
    [InlineData("")]
    [InlineData("   ")]
    public void AnythingElseIsNot(string address) => Assert.False(LinkEdit.LooksWeb(address));

    [Fact]
    public void NothingTypedAndSomethingWrongAreTwoDifferentSentences()
    {
        Assert.Equal(LinkEdit.Empty, LinkEdit.Problem("  "));
        Assert.Equal(LinkEdit.NotWeb, LinkEdit.Problem("example.invalid"));
        Assert.Null(LinkEdit.Problem("https://example.invalid/x"));
    }
}
