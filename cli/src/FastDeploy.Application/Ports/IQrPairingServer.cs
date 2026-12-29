namespace FastDeploy.Application.Ports;

public enum QrPairingStage
{
    WaitingForScan,
    Pairing,
    Connecting,
    Completed,
    Failed
}

public sealed record QrPairingPayload(
    string ServiceName,
    string Password,
    string QrText
)
{
    public static QrPairingPayload Create(string serviceName, string password) =>
        new(serviceName, password, $"WIFI:T:ADB;S:{serviceName};P:{password};;");
}

public interface IQrPairingSession : IAsyncDisposable
{
    Uri LocalUrl { get; }
    string TerminalQr { get; }
    void UpdateStatus(QrPairingStage stage, string message);
}

public interface IQrPairingServer
{
    Task<IQrPairingSession> StartAsync(
        string deviceId,
        QrPairingPayload payload,
        TimeSpan timeout,
        bool openBrowser,
        CancellationToken cancellationToken = default);
}
