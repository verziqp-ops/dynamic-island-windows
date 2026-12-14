using DynamicIsland.Services;
using Xunit;

namespace DynamicIsland.Tests;

public sealed class AndroidWirelessLinkTests
{
    [Fact]
    public void DiscoversOnlyThePairingEndpointAdvertisedForThisQr()
    {
        const string services = """
            List of discovered mdns services
            studio-other     _adb-tls-pairing._tcp.      192.168.1.10:37000
            studio-my-code   _adb-tls-connect._tcp.      192.168.1.11:37001
            studio-my-code   _adb-tls-pairing._tcp.      invalid:37001
            studio-my-code   _adb-tls-pairing._tcp.      192.168.1.12:37002
            """;

        Assert.Equal("192.168.1.12:37002", AndroidWirelessLink.PairingEndpoint(services, "studio-my-code"));
        Assert.Null(AndroidWirelessLink.PairingEndpoint(services, "studio-expired"));
    }

    [Fact]
    public void DevicesExcludeOfflineUnauthorizedAndMalformedRows()
    {
        var device = Assert.Single(AndroidWirelessLink.ParseDevices("""
           List of devices attached
           P1 offline
           P2 unauthorized
           --bad device
           adb-test._adb-tls-connect._tcp device product:x model:Pixel_9 transport_id:3
           """));
        Assert.Equal("adb-test._adb-tls-connect._tcp", device.Serial);
        Assert.Equal("Pixel 9", device.Description);
    }

    [Theory]
    [InlineData("../private.txt")]
    [InlineData(@"folder\private.txt")]
    [InlineData("..")]
    public void ReceivingAcceptsASingleDownloadName(string name) =>
        Assert.False(AndroidWirelessLink.IsDownloadName(name));
}
