using System.Text;
using AwAUI.Svg;
using MyShell.Core.Sessions;

namespace MyShell.App.Shell;

/// <summary>
/// 会话类型的彩色图标（会话管理器的会话树和标签上用）：每种协议一个颜色的圆角小方块，上面是白色的符号——
/// 终端类是提示符「&gt;_」，文件传输是上下箭头，远程桌面是显示器，串口是针脚。
/// <para>形状画在矢量文件里（Assets\protocols\*.svg，编译时嵌进程序），这里读出来解析一次以后复用；
/// 某一个读不到或者画不出来时退回同类的线性图标。</para>
/// </summary>
public static class ProtocolIcons
{
    const string ResourcePrefix = "MyShell.Protocols.";
    static readonly Dictionary<string, SvgDocument?> Cache = new(StringComparer.OrdinalIgnoreCase);
    static readonly object Gate = new();

    /// <summary>按协议给出彩色图标。</summary>
    public static SvgDocument For(SessionProtocol protocol) => Load(protocol switch
    {
        SessionProtocol.LocalShell => "local",
        SessionProtocol.Serial => "serial",
        SessionProtocol.Telnet => "telnet",
        SessionProtocol.Rlogin => "rlogin",
        SessionProtocol.Ftp => "ftp",
        SessionProtocol.Ftps => "ftps",
        SessionProtocol.Rdp => "rdp",
        _ => "ssh",
    }) ?? Fallback(protocol);

    /// <summary>文件传输标签的图标（青绿色的上下箭头）。</summary>
    public static SvgDocument FileTransfer => Load("sftp") ?? ShellIcons.FileTransfer;

    static SvgDocument Fallback(SessionProtocol protocol) => protocol switch
    {
        SessionProtocol.LocalShell => ShellIcons.LocalTerminal,
        SessionProtocol.Serial => ShellIcons.Serial,
        SessionProtocol.Rdp => ShellIcons.Desktop,
        SessionProtocol.Ftp or SessionProtocol.Ftps => ShellIcons.FileTransfer,
        _ => ShellIcons.Terminal,
    };

    static SvgDocument? Load(string name)
    {
        lock (Gate)
        {
            if (Cache.TryGetValue(name, out SvgDocument? cached)) return cached;
            SvgDocument? document = null;
            try
            {
                using var stream = typeof(ProtocolIcons).Assembly.GetManifestResourceStream(ResourcePrefix + name + ".svg");
                if (stream is not null)
                {
                    using var reader = new StreamReader(stream, Encoding.UTF8);
                    document = SvgDocument.Parse(reader.ReadToEnd());
                }
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or FormatException or ArgumentException or UriFormatException)
            {
                document = null;
            }
            Cache[name] = document;
            return document;
        }
    }
}
