namespace FastDeploy.Domain.Devices;

public static class DeviceErrors
{
    public static Error InvalidId(string? deviceId) =>
        new("Device.InvalidId", $"Device ID '{deviceId}' must be 1-64 non-whitespace characters (letters, digits, '.', '_', '-').", ErrorType.Validation);

    public static Error PairingCodeRequired() =>
        new("Device.PairingCodeRequired", "--code is required when using --pair.", ErrorType.Validation);

    public static Error NotFound(string deviceId) =>
        new("Device.NotFound", $"Device '{deviceId}' is not registered.", ErrorType.NotFound);

    public static Error AlreadyRegistered(string deviceId) =>
        new("Device.AlreadyRegistered", $"Device '{deviceId}' is already registered. Use --force to update it.", ErrorType.Conflict);

    public static Error Offline(string deviceId) =>
        new("Device.Offline", $"Device '{deviceId}' could not be reached via Wireless ADB or mDNS.", ErrorType.Conflict);

    public static Error AmbiguousDiscovery() =>
        new("Device.AmbiguousDiscovery", "No unique device found. Pass --host <ip:port> or ensure Wireless Debugging is active on the same network.", ErrorType.Conflict);

    public static Error QrConflictingOptions() =>
        new("Device.ConflictingOptions", "--qr cannot be combined with --host, --pair, --code, or --tcpip.", ErrorType.Validation);

    public static Error TcpIpConflictingOptions() =>
        new("Device.ConflictingOptions", "--tcpip cannot be combined with --qr, --pair, or --code.", ErrorType.Validation);

    public static Error InvalidTcpIpPort(int port) =>
        new("Device.InvalidTcpIpPort", $"TCP/IP port {port} must be between 1024 and 65535.", ErrorType.Validation);

    public static Error UsbDeviceRequired() =>
        new("Device.UsbDeviceRequired", "No USB-connected Android device found. Connect the phone via USB with USB Debugging enabled to initialize --tcpip.", ErrorType.Conflict);

    public static Error MultipleUsbDevices() =>
        new("Device.MultipleUsbDevices", "Multiple USB-connected Android devices found. Keep only the target device connected via USB when using --tcpip.", ErrorType.Conflict);

    public static Error TcpIpAddressNotFound() =>
        new("Device.TcpIpAddressNotFound", "Could not detect a Wi-Fi or hotspot IP address on the USB-connected device. Ensure Wi-Fi or Mobile Hotspot is active, or pass --host <ip> with --tcpip.", ErrorType.Conflict);

    public static Error InvalidQrTimeout(int timeoutSeconds) =>
        new("Device.InvalidQrTimeout", $"QR pairing timeout {timeoutSeconds}s must be between 15 and 600 seconds.", ErrorType.Validation);

    public static Error QrPairingTimeout(int timeoutSeconds) =>
        new("Device.QrPairingTimeout", $"Timed out after {timeoutSeconds}s waiting for Android Wireless Debugging QR scan.", ErrorType.Conflict);

    public static Error QrPairingUnavailable() =>
        new("Device.QrPairingUnavailable", "QR pairing server is not configured.", ErrorType.Failure);
}
