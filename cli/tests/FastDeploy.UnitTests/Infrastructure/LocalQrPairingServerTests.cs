using System.Text.Json;
using FastDeploy.Application.Ports;
using FastDeploy.Infrastructure.Qr;
using Xunit;

namespace FastDeploy.UnitTests.Infrastructure;

public sealed class LocalQrPairingServerTests
{
    [Fact]
    public async Task LocalQrPairingServer_ServesHtmlWithSvgAndLiveStatusJson()
    {
        var server = new LocalQrPairingServer();
        var payload = QrPairingPayload.Create("fastdeploy-deadbeef", "Abc123Xyz789");

        await using var session = await server.StartAsync(
            "pixel7",
            payload,
            TimeSpan.FromSeconds(60),
            openBrowser: false);

        Assert.Equal("127.0.0.1", session.LocalUrl.Host);
        Assert.False(string.IsNullOrWhiteSpace(session.TerminalQr));

        using var http = new HttpClient { BaseAddress = session.LocalUrl };

        var html = await http.GetStringAsync("/");
        Assert.Contains("<svg", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("viewBox=", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("pixel7", html);

        var initialJson = await http.GetStringAsync("/status");
        using (var doc = JsonDocument.Parse(initialJson))
        {
            Assert.Equal("waiting_for_scan", doc.RootElement.GetProperty("stage").GetString());
            Assert.Equal("pixel7", doc.RootElement.GetProperty("deviceId").GetString());
        }

        session.UpdateStatus(QrPairingStage.Pairing, "Pairing with 192.168.1.50:41234...");
        var pairingJson = await http.GetStringAsync("/status");
        using (var doc = JsonDocument.Parse(pairingJson))
        {
            Assert.Equal("pairing", doc.RootElement.GetProperty("stage").GetString());
            Assert.Contains("192.168.1.50:41234", doc.RootElement.GetProperty("message").GetString());
        }

        session.UpdateStatus(QrPairingStage.Completed, "Registered 'pixel7'!");
        var completedJson = await http.GetStringAsync("/status");
        using (var doc = JsonDocument.Parse(completedJson))
        {
            Assert.Equal("completed", doc.RootElement.GetProperty("stage").GetString());
        }
    }

    [Fact]
    public void InnoSetupScript_PathRegistration_BroadcastsEnvironmentChangeAndHasNoCheckedOnce()
    {
        var repoRoot = FindRepoRoot();
        var issPath = Path.Combine(repoRoot, "installer", "fastdeploy.iss");
        Assert.True(File.Exists(issPath), $"Expected Inno Setup script at {issPath}");

        var script = File.ReadAllText(issPath);
        Assert.Contains("Name: \"addtopath\"", script);
        Assert.DoesNotContain("Flags: checkedonce", script);
        Assert.Contains("SendMessageTimeoutW", script);
        Assert.Contains("WM_SETTINGCHANGE", script);
        Assert.Contains("BroadcastEnvironmentChange()", script);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "installer", "fastdeploy.iss")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repository root containing installer/fastdeploy.iss");
    }
}
