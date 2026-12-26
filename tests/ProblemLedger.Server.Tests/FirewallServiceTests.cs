using System.Net;
using System.Net.Sockets;
using ProblemLedger.Server.Infrastructure;

namespace ProblemLedger.Server.Tests;

public class FirewallServiceTests
{
    [Theory]
    [InlineData("17860", true)]
    [InlineData("17861,17860", true)]
    [InlineData("17860,17861", true)]
    [InlineData("17800-17899", true)]
    [InlineData("17859-17860", true)]
    [InlineData("*", true)]
    [InlineData("Any", true)]
    [InlineData("", true)]
    [InlineData("17861", false)]
    [InlineData("17800-17850", false)]
    [InlineData("80,443", false)]
    public void PortSpecMatches(string spec, bool expected)
        => Assert.Equal(expected, FirewallService.PortSpecMatches(spec, 17860));

    [Theory]
    [InlineData(2, 2, true)]          // 专用 ↔ 专用
    [InlineData(2, 4, false)]         // 专用 ↔ 公用
    [InlineData(2147483647, 4, true)] // 全网络配置（Windows 默认 0x7FFFFFFF）
    [InlineData(6, 4, true)]          // 专用+公用 ↔ 公用
    [InlineData(1, 4, false)]         // 域 ↔ 公用
    public void ProfilesOverlap(int ruleProfiles, int currentProfiles, bool expected)
        => Assert.Equal(expected, FirewallService.ProfilesOverlap(ruleProfiles, currentProfiles));

    [Fact]
    public void ProfilesLabel_CoversAllCombinations()
    {
        Assert.Equal("域/专用/公用", FirewallService.ProfilesLabel(7));
        Assert.Equal("专用", FirewallService.ProfilesLabel(2));
        Assert.Equal("公用", FirewallService.ProfilesLabel(4));
        Assert.Equal("未知", FirewallService.ProfilesLabel(0));
    }

    [Fact]
    public void AppNameMatches_OnlyWildcardOrSelf()
    {
        var self = @"D:\app\ProblemLedger.exe";
        Assert.True(FirewallService.AppNameMatches("", self));
        Assert.True(FirewallService.AppNameMatches("*", self));
        Assert.True(FirewallService.AppNameMatches(@"D:\APP\problemledger.EXE", self));
        Assert.False(FirewallService.AppNameMatches(@"D:\other\app.exe", self));
        Assert.False(FirewallService.AppNameMatches(@"D:\other\app.exe", null));
    }

    [Fact]
    public void RemoteAllowsLan_AcceptsWildcardAndLocalSubnet()
    {
        Assert.True(FirewallService.RemoteAllowsLan("*"));
        Assert.True(FirewallService.RemoteAllowsLan("Any"));
        Assert.True(FirewallService.RemoteAllowsLan("LocalSubnet"));
        Assert.True(FirewallService.RemoteAllowsLan(""));
        Assert.False(FirewallService.RemoteAllowsLan("10.1.2.3"));
    }

    [Fact]
    public void RuleName_IncludesPort()
        => Assert.Equal("ProblemLedger LAN 17860", FirewallService.RuleName(17860));

    [Fact]
    public void IsListening_DetectsOpenAndClosedPorts()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Assert.True(FirewallService.IsListening(port));
            listener.Stop();
            Assert.False(FirewallService.IsListening(port));
        }
        finally
        {
            try { listener.Stop(); } catch { /* 已停止时忽略 */ }
        }
    }
}
