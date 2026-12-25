using System.Net;
using ProblemLedger.Server.Infrastructure;

namespace ProblemLedger.Server.Tests;

public class NetworkUtilTests
{
    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("127.8.9.10", true)]
    [InlineData("::1", true)]
    [InlineData("::ffff:127.0.0.1", true)]
    [InlineData("192.168.1.20", false)]
    [InlineData("::ffff:192.168.1.20", false)]
    public void IsLoopback_MatchesAddressFamily(string address, bool expected)
    {
        Assert.Equal(expected, NetworkUtil.IsLoopback(IPAddress.Parse(address)));
    }

    [Fact]
    public void IsLoopback_NullAddress_TreatedAsInProcess()
    {
        Assert.True(NetworkUtil.IsLoopback(null));
    }

    [Theory]
    [InlineData("::ffff:192.168.0.20", "192.168.0.20")]
    [InlineData("192.168.0.20", "192.168.0.20")]
    [InlineData("::1", "::1")]
    [InlineData(null, null)]
    public void NormalizeIp_UnmapsIpv4MappedAddresses(string? input, string? expected)
    {
        Assert.Equal(expected, NetworkUtil.NormalizeIp(input));
    }
}
