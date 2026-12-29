using FastDeploy.Cli.Services;
using Xunit;

namespace FastDeploy.Cli.Tests;

public sealed class AdbParsingTests
{
    [Fact]
    public void ParseDevicesOutput_ParsesOnlineOfflineAndMetadata()
    {
        const string sample = """
            * daemon not running; starting now at tcp:5037
            * daemon started successfully
            List of devices attached
            192.168.1.42:37891     device product:panther model:Pixel_7 device:panther transport_id:4
            adb-R5CR123456-xyz._adb-tls-connect._tcp device product:dm1q model:SM_S911B device:dm1q transport_id:5
            192.168.1.99:5555      offline
            """;

        var devices = AdbRunner.ParseDevicesOutput(sample);

        Assert.Equal(3, devices.Count);
        Assert.Equal("192.168.1.42:37891", devices[0].TransportId);
        Assert.Equal("device", devices[0].State);
        Assert.Equal("Pixel_7", devices[0].Model);
        Assert.Equal("panther", devices[0].DeviceName);

        Assert.Equal("adb-R5CR123456-xyz._adb-tls-connect._tcp", devices[1].TransportId);
        Assert.Equal("SM_S911B", devices[1].Model);

        Assert.Equal("offline", devices[2].State);
    }

    [Fact]
    public void ParseMdnsOutput_ParsesTlsConnectAndPairingServices()
    {
        const string sample = """
            List of discovered mdns services
            adb-R5CR123456-xyz	_adb-tls-connect._tcp	192.168.1.42:41235
            adb-R5CR123456-xyz	_adb-tls-pairing._tcp	192.168.1.42:38111
            """;

        var services = AdbRunner.ParseMdnsOutput(sample);

        Assert.Equal(2, services.Count);
        Assert.Equal("adb-R5CR123456-xyz", services[0].ServiceName);
        Assert.Equal("_adb-tls-connect._tcp", services[0].ServiceType);
        Assert.Equal("192.168.1.42:41235", services[0].Endpoint);
    }
}
