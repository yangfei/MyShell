using System.Text;

namespace MyShell.Core.Protocols;

/// <summary>Telnet 命令字节（RFC 854）。</summary>
public static class TelnetCommands
{
    public const byte Se = 240;
    public const byte Nop = 241;
    public const byte DataMark = 242;
    public const byte Break = 243;
    public const byte InterruptProcess = 244;
    public const byte AbortOutput = 245;
    public const byte AreYouThere = 246;
    public const byte EraseCharacter = 247;
    public const byte EraseLine = 248;
    public const byte GoAhead = 249;
    public const byte Sb = 250;
    public const byte Will = 251;
    public const byte Wont = 252;
    public const byte Do = 253;
    public const byte Dont = 254;
    public const byte Iac = 255;
}

/// <summary>Telnet 选项编号。</summary>
public static class TelnetOptions
{
    public const byte Binary = 0;
    public const byte Echo = 1;
    public const byte SuppressGoAhead = 3;
    public const byte TerminalType = 24;

    /// <summary>窗口大小（NAWS，Negotiate About Window Size，RFC 1073）。</summary>
    public const byte WindowSize = 31;
    public const byte TerminalSpeed = 32;
}

/// <summary>
/// Telnet 协议状态机：处理远端送来的字节（IAC 转义、命令、选项协商、子协商），
/// 给出送进终端的普通数据和要写回远端的应答；发送方向把 0xFF 转义成 0xFF 0xFF。
/// 只做终端需要的那部分：同意远端回显（ECHO）与抑制继续（SGA，Suppress Go Ahead），
/// 本端提供 SGA、NAWS、TERMINAL-TYPE，其余选项一律拒绝；本端不回显（收到 DO ECHO 回 WONT ECHO）。
/// </summary>
public sealed class TelnetProtocol
{
    /// <summary>一次处理的结果：<see cref="Data"/> 送进终端，<see cref="Reply"/> 写回远端。</summary>
    public readonly record struct Result(byte[] Data, byte[] Reply);

    enum State
    {
        Data,
        Iac,
        Will,
        Wont,
        Do,
        Dont,
        Subnegotiation,
        SubnegotiationIac,
    }

    readonly string _terminalType;
    readonly bool[] _localOn = new bool[256];    // 本端（客户端）提供的选项
    readonly bool[] _remoteOn = new bool[256];   // 远端（服务端）提供的选项
    readonly List<byte> _subPayload = [];
    readonly List<byte> _data = [];
    readonly List<byte> _reply = [];
    State _state = State.Data;
    byte _subOption;
    bool _inSubOption;
    int _columns, _rows;

    public TelnetProtocol(int columns, int rows, string terminalType = "xterm-256color")
    {
        _columns = Math.Max(columns, 0);
        _rows = Math.Max(rows, 0);
        _terminalType = string.IsNullOrEmpty(terminalType) ? "xterm-256color" : terminalType;
    }

    /// <summary>本端窗口的列数。</summary>
    public int Columns => _columns;

    /// <summary>本端窗口的行数。</summary>
    public int Rows => _rows;

    /// <summary>远端是否已经同意回显（收到 WILL ECHO 并回了 DO ECHO）。</summary>
    public bool RemoteEcho => _remoteOn[TelnetOptions.Echo];

    /// <summary>本端 NAWS 是否已经协商打开（收到 DO NAWS 并回了 WILL NAWS）。</summary>
    public bool WindowSizeEnabled => _localOn[TelnetOptions.WindowSize];

    /// <summary>客户端要终端类型时用的名字。</summary>
    public string TerminalType => _terminalType;

    /// <summary>
    /// 窗口大小变了：记下新的大小；如果远端已经协商打开 NAWS，返回要写回远端的
    /// <c>IAC SB NAWS 宽(2) 高(2) IAC SE</c>（大端，值为 0xFF 的字节按规则重复一次）；没协商时返回空数组。
    /// </summary>
    public byte[] Resize(int columns, int rows)
    {
        _columns = Math.Max(columns, 0);
        _rows = Math.Max(rows, 0);
        return _localOn[TelnetOptions.WindowSize] ? BuildWindowSize() : [];
    }

    /// <summary>处理一段远端发来的字节。可以分片调用：没解析完的序列留到下次继续。</summary>
    public Result Process(ReadOnlySpan<byte> input)
    {
        _data.Clear();
        _reply.Clear();
        foreach (byte value in input)
        {
            switch (_state)
            {
                case State.Data:
                    if (value == TelnetCommands.Iac) _state = State.Iac;
                    else _data.Add(value);
                    break;
                case State.Iac:
                    HandleIac(value);
                    break;
                case State.Will:
                    _state = State.Data;
                    HandleWill(value);
                    break;
                case State.Wont:
                    _state = State.Data;
                    HandleWont(value);
                    break;
                case State.Do:
                    _state = State.Data;
                    HandleDo(value);
                    break;
                case State.Dont:
                    _state = State.Data;
                    HandleDont(value);
                    break;
                case State.Subnegotiation:
                    if (value == TelnetCommands.Iac)
                    {
                        _state = State.SubnegotiationIac;
                    }
                    else if (!_inSubOption)
                    {
                        _subOption = value;
                        _inSubOption = true;
                        _subPayload.Clear();
                    }
                    else
                    {
                        _subPayload.Add(value);
                    }
                    break;
                case State.SubnegotiationIac:
                    if (value == TelnetCommands.Iac)
                    {
                        // 子协商内容里的 0xFF 被写成了两个 0xFF
                        if (_inSubOption) _subPayload.Add(TelnetCommands.Iac);
                        _state = State.Subnegotiation;
                    }
                    else if (value == TelnetCommands.Se)
                    {
                        HandleSubnegotiation();
                        ResetSubnegotiation();
                        _state = State.Data;
                    }
                    else
                    {
                        // 子协商里出现别的 IAC 命令不合法：忽略那个字节，继续收集
                        _state = State.Subnegotiation;
                    }
                    break;
            }
        }
        return new Result(_data.ToArray(), _reply.ToArray());
    }

    /// <summary>发送方向的数据转义：每个 0xFF 写成两个 0xFF。</summary>
    public static byte[] EscapeData(ReadOnlySpan<byte> data)
    {
        int extra = 0;
        foreach (byte value in data)
            if (value == TelnetCommands.Iac) extra++;
        if (extra == 0) return data.ToArray();
        byte[] result = new byte[data.Length + extra];
        int at = 0;
        foreach (byte value in data)
        {
            result[at++] = value;
            if (value == TelnetCommands.Iac) result[at++] = value;
        }
        return result;
    }

    // ------------------------------------------------------------ 选项协商

    static bool SupportsRemote(byte option) => option is TelnetOptions.Echo or TelnetOptions.SuppressGoAhead;

    static bool SupportsLocal(byte option) => option is TelnetOptions.SuppressGoAhead or TelnetOptions.TerminalType or TelnetOptions.WindowSize;

    void HandleIac(byte value)
    {
        switch (value)
        {
            case TelnetCommands.Iac:
                // 数据里的 0xFF 写成两个 0xFF：还原成一个 0xFF
                _data.Add(TelnetCommands.Iac);
                _state = State.Data;
                break;
            case TelnetCommands.Will:
                _state = State.Will;
                break;
            case TelnetCommands.Wont:
                _state = State.Wont;
                break;
            case TelnetCommands.Do:
                _state = State.Do;
                break;
            case TelnetCommands.Dont:
                _state = State.Dont;
                break;
            case TelnetCommands.Sb:
                _inSubOption = false;
                _subOption = 0;
                _subPayload.Clear();
                _state = State.Subnegotiation;
                break;
            default:
                // NOP、GA、AYT 之类的命令终端不需要处理
                _state = State.Data;
                break;
        }
    }

    void HandleWill(byte option)
    {
        // 远端说「我要启用选项」：同意 ECHO、SGA，其余拒绝
        if (SupportsRemote(option))
        {
            if (!_remoteOn[option])
            {
                _remoteOn[option] = true;
                Reply(TelnetCommands.Do, option);
            }
            return;
        }
        _remoteOn[option] = false;
        Reply(TelnetCommands.Dont, option);
    }

    void HandleWont(byte option)
    {
        // 远端说「我不启用选项」：只有之前启用过才回 DONT 确认
        if (_remoteOn[option]) Reply(TelnetCommands.Dont, option);
        _remoteOn[option] = false;
    }

    void HandleDo(byte option)
    {
        // 远端请求本端启用选项：同意 SGA、TERMINAL-TYPE、NAWS，其余拒绝（包括本地回显 ECHO）
        if (SupportsLocal(option))
        {
            if (!_localOn[option])
            {
                _localOn[option] = true;
                Reply(TelnetCommands.Will, option);
                if (option == TelnetOptions.WindowSize) AppendWindowSize();
            }
            return;
        }
        _localOn[option] = false;
        Reply(TelnetCommands.Wont, option);
    }

    void HandleDont(byte option)
    {
        if (_localOn[option]) Reply(TelnetCommands.Wont, option);
        _localOn[option] = false;
    }

    // ------------------------------------------------------------ 子协商

    void HandleSubnegotiation()
    {
        if (!_inSubOption) return;
        // TERMINAL-TYPE（RFC 1091）：远端发来 SEND(1)，回 IS(0) + 终端类型名字
        if (_subOption != TelnetOptions.TerminalType || _subPayload.Count == 0 || _subPayload[0] != 1) return;
        _reply.Add(TelnetCommands.Iac);
        _reply.Add(TelnetCommands.Sb);
        _reply.Add(TelnetOptions.TerminalType);
        AddEscapedReplyByte(0);   // IS
        foreach (byte value in Encoding.UTF8.GetBytes(_terminalType)) AddEscapedReplyByte(value);
        _reply.Add(TelnetCommands.Iac);
        _reply.Add(TelnetCommands.Se);
    }

    void ResetSubnegotiation()
    {
        _inSubOption = false;
        _subOption = 0;
        _subPayload.Clear();
    }

    // ------------------------------------------------------------ 应答字节

    void Reply(byte command, byte option)
    {
        _reply.Add(TelnetCommands.Iac);
        _reply.Add(command);
        _reply.Add(option);
    }

    void AppendWindowSize()
    {
        Reply(TelnetCommands.Sb, TelnetOptions.WindowSize);
        int columns = Math.Clamp(_columns, 0, ushort.MaxValue);
        int rows = Math.Clamp(_rows, 0, ushort.MaxValue);
        AddEscapedReplyByte((byte)(columns >> 8));
        AddEscapedReplyByte((byte)(columns & 0xFF));
        AddEscapedReplyByte((byte)(rows >> 8));
        AddEscapedReplyByte((byte)(rows & 0xFF));
        _reply.Add(TelnetCommands.Iac);
        _reply.Add(TelnetCommands.Se);
    }

    void AddEscapedReplyByte(byte value)
    {
        _reply.Add(value);
        if (value == TelnetCommands.Iac) _reply.Add(TelnetCommands.Iac);
    }

    byte[] BuildWindowSize()
    {
        var bytes = new List<byte>(8);
        bytes.Add(TelnetCommands.Iac);
        bytes.Add(TelnetCommands.Sb);
        bytes.Add(TelnetOptions.WindowSize);
        int columns = Math.Clamp(_columns, 0, ushort.MaxValue);
        int rows = Math.Clamp(_rows, 0, ushort.MaxValue);
        AddEscaped((byte)(columns >> 8));
        AddEscaped((byte)(columns & 0xFF));
        AddEscaped((byte)(rows >> 8));
        AddEscaped((byte)(rows & 0xFF));
        bytes.Add(TelnetCommands.Iac);
        bytes.Add(TelnetCommands.Se);
        return bytes.ToArray();

        void AddEscaped(byte value)
        {
            bytes.Add(value);
            if (value == TelnetCommands.Iac) bytes.Add(value);
        }
    }
}