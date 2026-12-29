using FastDeploy.Domain;
using FastDeploy.Domain.Deployments;
using FastDeploy.Domain.Devices;
using Xunit;

namespace FastDeploy.UnitTests.Domain;

public sealed class DeviceTests
{
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("bad id")]
    [InlineData("bad/id")]
    public void Register_InvalidDeviceId_ReturnsValidationError(string invalidId)
    {
        var result = Device.Register(invalidId, null, null, null, null, DateTimeOffset.UnixEpoch);

        Assert.False(result.IsSuccess);
        Assert.Equal("Device.InvalidId", result.Error!.Code);
        Assert.Equal(ErrorType.Validation, result.Error.Type);
    }

    [Fact]
    public void RegisterAndMutate_EnforcesInvariantsAndMatchesTransports()
    {
        var t0 = new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.Zero);
        var t1 = t0.AddMinutes(5);

        var created = Device.Register("pixel-7", "SER123", "adb-SER123-xyz", "192.168.1.10:37000", "Pixel 7", t0);
        Assert.True(created.IsSuccess);

        var device = created.Value;
        Assert.True(device.MatchesTransport("192.168.1.10:37000"));
        Assert.True(device.MatchesTransport("adb-SER123-xyz._adb-tls-connect._tcp"));
        Assert.True(device.MatchesMdnsService("adb-SER123-xyz"));

        device.RecordSeen("192.168.1.10:49111", t1);
        Assert.Equal("192.168.1.10:49111", device.LastEndpoint);
        Assert.Equal(t1, device.LastSeenAtUtc);
    }

    [Fact]
    public void ApkArtifact_RejectsInvalidHash()
    {
        var res = ApkArtifact.Create("app.apk", "com.example.app", "App", "1.0", 1, 100, "too-short");
        Assert.False(res.IsSuccess);
        Assert.Equal(ErrorType.Validation, res.Error!.Type);
    }
}
