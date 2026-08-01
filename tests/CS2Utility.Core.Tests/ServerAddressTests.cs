using CS2Utility.Core.Models;
using Xunit;

namespace CS2Utility.Core.Tests;

public sealed class ServerAddressTests
{
    [Theory]
    [InlineData("103.90.1.5:27015", "103.90.1.5", 27015)]
    [InlineData("  103.90.1.5:27015  ", "103.90.1.5", 27015)]
    [InlineData("103.90.1.5", "103.90.1.5", 27015)]
    [InlineData("connect 74.91.124.21:27016", "74.91.124.21", 27016)]
    [InlineData("steam://connect/74.91.124.21:27015", "74.91.124.21", 27015)]
    [InlineData("steam://connect/74.91.124.21:27015/secret", "74.91.124.21", 27015)]
    [InlineData("cs.example.com:27015", "cs.example.com", 27015)]
    public void TryParse_AcceptsCommonForms(string raw, string host, int port)
    {
        Assert.True(ServerAddress.TryParse(raw, out var address, out _));
        Assert.Equal(host, address.Host);
        Assert.Equal(port, address.Port);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData(":27015")]
    [InlineData("103.90.1.5:0")]
    [InlineData("103.90.1.5:70000")]
    [InlineData("103.90.1.5:abc")]
    [InlineData("khong phai server")]
    [InlineData("-bad.example.com")]
    public void TryParse_RejectsInvalidInput(string? raw)
    {
        Assert.False(ServerAddress.TryParse(raw, out var address, out var error));
        Assert.Null(address);
        Assert.NotEmpty(error);
    }

    [Fact]
    public void ToString_RoundTripsHostAndPort()
    {
        Assert.True(ServerAddress.TryParse("103.90.1.5:27016", out var address, out _));
        Assert.Equal("103.90.1.5:27016", address.ToString());
    }
}
