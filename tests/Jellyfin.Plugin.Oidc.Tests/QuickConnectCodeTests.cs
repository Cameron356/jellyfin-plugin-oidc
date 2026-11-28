using Jellyfin.Plugin.Oidc.Auth;
using Xunit;

namespace Jellyfin.Plugin.Oidc.Tests;

public class QuickConnectCodeTests
{
    [Theory]
    [InlineData("123456", "123456")]
    [InlineData(" 123456 ", "123456")]
    [InlineData("000000", "000000")]
    public void Accepts_six_ascii_digits(string input, string expected)
    {
        Assert.Equal(expected, QuickConnectCode.Normalize(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("12345a")]
    [InlineData("12 456")]
    [InlineData("123-56")]
    [InlineData("١٢٣٤٥٦")]
    [InlineData("<script>")]
    public void Rejects_everything_else(string? input)
    {
        Assert.Null(QuickConnectCode.Normalize(input));
    }
}
