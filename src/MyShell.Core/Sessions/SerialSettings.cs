namespace MyShell.Core.Sessions;

/// <summary>串口校验方式。</summary>
public enum SerialParity
{
    /// <summary>无校验。</summary>
    None,
    /// <summary>奇校验。</summary>
    Odd,
    /// <summary>偶校验。</summary>
    Even,
    /// <summary>标记校验。</summary>
    Mark,
    /// <summary>空格校验。</summary>
    Space,
}

/// <summary>串口停止位。</summary>
public enum SerialStopBits
{
    One,
    OnePointFive,
    Two,
}

/// <summary>串口流控方式。</summary>
public enum SerialHandshake
{
    /// <summary>无流控。</summary>
    None,
    /// <summary>软件流控（XOn/XOff）。</summary>
    XOnXOff,
    /// <summary>硬件流控（RTS/CTS）。</summary>
    RequestToSend,
    /// <summary>硬件加软件流控（RTS/CTS + XOn/XOff）。</summary>
    RequestToSendXOnXOff,
}

/// <summary>串口终端（协议为 <see cref="SessionProtocol.Serial"/>）的设置。</summary>
public sealed class SerialSettings
{
    /// <summary>串口名，例如 COM3。</summary>
    public string PortName { get; set; } = "";

    /// <summary>波特率。</summary>
    public int BaudRate { get; set; } = 9600;

    /// <summary>数据位（5 到 8）。</summary>
    public int DataBits { get; set; } = 8;

    /// <summary>校验方式。</summary>
    public SerialParity Parity { get; set; } = SerialParity.None;

    /// <summary>停止位。</summary>
    public SerialStopBits StopBits { get; set; } = SerialStopBits.One;

    /// <summary>流控方式。</summary>
    public SerialHandshake Handshake { get; set; } = SerialHandshake.None;

    /// <summary>复制出一份独立的设置。</summary>
    public SerialSettings Clone() => (SerialSettings)MemberwiseClone();

    /// <summary>检查设置是否合法，返回第一条问题；合法时为空。</summary>
    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(PortName)) return "没有填串口名";
        if (BaudRate <= 0) return "波特率要大于 0";
        if (DataBits is < 5 or > 8) return "数据位要在 5 到 8 之间";
        if (!Enum.IsDefined(typeof(SerialParity), Parity)) return "校验方式不认识";
        if (!Enum.IsDefined(typeof(SerialStopBits), StopBits)) return "停止位不认识";
        if (!Enum.IsDefined(typeof(SerialHandshake), Handshake)) return "流控方式不认识";
        return null;
    }

    /// <summary>列出本机现有的串口名；读不到时返回空列表。</summary>
    public static IReadOnlyList<string> AvailablePorts()
    {
        try
        {
            return System.IO.Ports.SerialPort.GetPortNames()
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException or InvalidOperationException)
        {
            return [];
        }
    }
}