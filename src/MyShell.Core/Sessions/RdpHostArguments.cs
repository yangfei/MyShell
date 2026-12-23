using System.Diagnostics;
using System.Globalization;

namespace MyShell.Core.Sessions;

/// <summary>
/// 远程桌面宿主程序（MyShell.RdpHost.exe）的启动参数。
/// 宿主程序用 Windows 自带的远程桌面 ActiveX 控件显示远程桌面：给了 <see cref="RdpHostOptions.EmbedParent"/> 时作为子窗口嵌进主程序的窗口
/// （显示在 RDP 标签的内容区里），否则打开一个独立窗口；主程序负责准备参数、启动进程并跟踪它的退出。
/// </summary>
public sealed record RdpHostOptions
{
    public const int DefaultPort = 3389;
    public const int DefaultWidth = 1280;
    public const int DefaultHeight = 800;
    public const int DefaultColorDepth = 32;
    public const int MinPort = 1, MaxPort = 65535;
    public const int MinWidth = 320, MaxWidth = 8192;
    public const int MinHeight = 240, MaxHeight = 4320;

    /// <summary>
    /// 密码优先通过这个环境变量传给宿主程序：命令行参数会被别的进程（任务管理器、WMI）看到，
    /// 环境变量不出现在进程命令行里。取舍是子进程会继承环境变量，而且同一用户的进程能读它的环境。
    /// </summary>
    public const string PasswordEnvironmentVariable = "MYSHELL_RDP_PASSWORD";

    /// <summary>服务器地址（主机名或 IP，必填）。</summary>
    public string Server { get; init; } = "";

    /// <summary>远程桌面端口，默认 3389。</summary>
    public int Port { get; init; } = DefaultPort;

    /// <summary>登录用户名；为空时由远程桌面控件提示输入。</summary>
    public string UserName { get; init; } = "";

    /// <summary>登录密码；为空时不传（由远程桌面控件提示输入）。</summary>
    public string Password { get; init; } = "";

    /// <summary>窗口标题；为空时用「远程桌面 - 服务器」。</summary>
    public string Title { get; init; } = "";

    /// <summary>远程桌面宽度（像素）。</summary>
    public int Width { get; init; } = DefaultWidth;

    /// <summary>远程桌面高度（像素）。</summary>
    public int Height { get; init; } = DefaultHeight;

    /// <summary>颜色深度（位），默认 32。</summary>
    public int ColorDepth { get; init; } = DefaultColorDepth;

    /// <summary>
    /// 嵌入模式：主程序主窗口的句柄。宿主程序把自己的窗口改成无边框的子窗口挂到这个窗口下，
    /// 位置和大小由主程序随标签内容区调整；0 表示打开独立窗口。
    /// </summary>
    public long EmbedParent { get; init; }

    /// <summary>
    /// 状态文件：给定后宿主程序把连接过程逐行追加进去（connecting / connected / failed 加原因 / disconnected 加原因），
    /// 主程序读出来显示在标签上，连接失败时不再单独弹提示框；为空时不写文件、失败时弹提示框。
    /// </summary>
    public string StatusFile { get; init; } = "";

    /// <summary>是不是作为子窗口嵌在主窗口里显示。</summary>
    public bool IsEmbedded => EmbedParent != 0;

    /// <summary>检查参数是否合法；有问题返回中文说明，没问题返回空。</summary>
    public string? Validate()
    {
        string server = (Server ?? "").Trim();
        if (server.Length == 0) return "缺少服务器地址（--server）。";
        if (server.Any(char.IsWhiteSpace) || server.Any(char.IsControl)) return "服务器地址不能包含空白或控制字符。";
        if (Port is < MinPort or > MaxPort) return $"端口必须在 {MinPort} 到 {MaxPort} 之间。";
        if (Width is < MinWidth or > MaxWidth) return $"宽度必须在 {MinWidth} 到 {MaxWidth} 之间。";
        if (Height is < MinHeight or > MaxHeight) return $"高度必须在 {MinHeight} 到 {MaxHeight} 之间。";
        if (ColorDepth is not (8 or 15 or 16 or 24 or 32)) return "颜色深度只能是 8、15、16、24 或 32。";
        if (EmbedParent < 0) return "父窗口句柄不能是负数。";
        if (StatusFile.Any(char.IsControl)) return "状态文件的路径不能包含控制字符。";
        return null;
    }

    /// <summary>窗口标题：没有指定时用「远程桌面 - 服务器」。</summary>
    public string ResolvedTitle => string.IsNullOrWhiteSpace(Title) ? "远程桌面 - " + Server.Trim() : Title.Trim();
}

/// <summary>
/// 命令行参数的解析与构造。宿主程序用它解析 <c>--server</c>、<c>--port</c>、<c>--user</c>、<c>--password</c>、
/// <c>--title</c>、<c>--width</c>、<c>--height</c>、<c>--embed</c>、<c>--status</c>；主程序用它拼启动参数（密码不放命令行，放环境变量）。
/// </summary>
public static class RdpHostArguments
{
    public const string ServerOption = "--server";
    public const string PortOption = "--port";
    public const string UserOption = "--user";
    public const string PasswordOption = "--password";
    public const string TitleOption = "--title";
    public const string WidthOption = "--width";
    public const string HeightOption = "--height";
    public const string EmbedOption = "--embed";
    public const string StatusOption = "--status";

    /// <summary>解析命令行参数；出错时返回 false 并给出中文说明。</summary>
    /// <param name="args">命令行参数（不含程序名）。</param>
    /// <param name="environmentPassword">环境变量里带的密码（命令行没有 --password 时用）；没有时为空。</param>
    public static bool TryParse(IReadOnlyList<string> args, out RdpHostOptions options, out string error, string? environmentPassword = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        string server = "", user = "", title = "", statusFile = "";
        string? password = null;
        long embedParent = 0;
        int port = RdpHostOptions.DefaultPort;
        int width = RdpHostOptions.DefaultWidth;
        int height = RdpHostOptions.DefaultHeight;

        for (int i = 0; i < args.Count; i++)
        {
            string raw = args[i] ?? "";
            string name = raw;
            string? inline = null;
            if (raw.StartsWith("--", StringComparison.Ordinal))
            {
                int equals = raw.IndexOf('=');
                if (equals > 0)
                {
                    name = raw[..equals];
                    inline = raw[(equals + 1)..];
                }
            }
            if (name is not (ServerOption or PortOption or UserOption or PasswordOption or TitleOption or WidthOption or HeightOption or EmbedOption or StatusOption))
                return Fail("不认识的参数：" + raw, out options, out error);
            if (!TryReadValue(args, ref i, name, inline, out string value, out string valueError))
                return Fail(valueError, out options, out error);
            switch (name)
            {
                case ServerOption:
                    server = value;
                    break;
                case PortOption:
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out port))
                        return Fail("端口不是整数：" + value, out options, out error);
                    break;
                case UserOption:
                    user = value;
                    break;
                case PasswordOption:
                    password = value;
                    break;
                case TitleOption:
                    title = value;
                    break;
                case WidthOption:
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out width))
                        return Fail("宽度不是整数：" + value, out options, out error);
                    break;
                case HeightOption:
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out height))
                        return Fail("高度不是整数：" + value, out options, out error);
                    break;
                case EmbedOption:
                    // 句柄按十进制整数读，也接受 0x 开头的十六进制
                    if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out embedParent)
                        && !(value.Length > 2 && value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                            && long.TryParse(value[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out embedParent)))
                        return Fail("父窗口句柄不是整数：" + value, out options, out error);
                    break;
                case StatusOption:
                    statusFile = value;
                    break;
            }
        }

        var parsed = new RdpHostOptions
        {
            Server = server.Trim(),
            Port = port,
            UserName = user.Trim(),
            Password = password ?? environmentPassword ?? "",
            Title = title.Trim(),
            Width = width,
            Height = height,
            EmbedParent = embedParent,
            StatusFile = statusFile.Trim(),
        };
        if (parsed.Validate() is { } problem)
        {
            options = parsed;
            error = problem;
            return false;
        }
        options = parsed;
        error = "";
        return true;
    }

    /// <summary>解析命令行参数；出错抛 <see cref="ArgumentException"/>（宿主程序在启动早期用）。</summary>
    public static RdpHostOptions Parse(IReadOnlyList<string> args, string? environmentPassword = null)
    {
        if (!TryParse(args, out RdpHostOptions options, out string error, environmentPassword))
            throw new ArgumentException(error);
        return options;
    }

    static bool Fail(string message, out RdpHostOptions options, out string error)
    {
        options = new RdpHostOptions();
        error = message;
        return false;
    }

    static bool TryReadValue(IReadOnlyList<string> args, ref int index, string name, string? inline, out string value, out string error)
    {
        if (inline is not null)
        {
            value = inline;
            error = "";
            return true;
        }
        if (index + 1 >= args.Count)
        {
            value = "";
            error = $"参数 {name} 后面缺少值。";
            return false;
        }
        index++;
        value = args[index] ?? "";
        error = "";
        return true;
    }

    /// <summary>
    /// 拼给宿主程序的命令行参数（不含密码；密码由 <see cref="CreateStartInfo"/> 放进环境变量）。
    /// 参数不合法时抛 <see cref="ArgumentException"/>。
    /// </summary>
    public static IReadOnlyList<string> BuildArguments(RdpHostOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Validate() is { } problem) throw new ArgumentException(problem, nameof(options));
        var arguments = new List<string> { ServerOption, options.Server.Trim(), PortOption, options.Port.ToString(CultureInfo.InvariantCulture) };
        if (!string.IsNullOrWhiteSpace(options.UserName))
        {
            arguments.Add(UserOption);
            arguments.Add(options.UserName.Trim());
        }
        if (!string.IsNullOrWhiteSpace(options.Title))
        {
            arguments.Add(TitleOption);
            arguments.Add(options.Title.Trim());
        }
        arguments.Add(WidthOption);
        arguments.Add(options.Width.ToString(CultureInfo.InvariantCulture));
        arguments.Add(HeightOption);
        arguments.Add(options.Height.ToString(CultureInfo.InvariantCulture));
        if (options.EmbedParent != 0)
        {
            arguments.Add(EmbedOption);
            arguments.Add(options.EmbedParent.ToString(CultureInfo.InvariantCulture));
        }
        if (!string.IsNullOrWhiteSpace(options.StatusFile))
        {
            arguments.Add(StatusOption);
            arguments.Add(options.StatusFile.Trim());
        }
        return arguments;
    }

    /// <summary>构造启动宿主程序的 <see cref="ProcessStartInfo"/>；密码放在环境变量里，不放进命令行。</summary>
    public static ProcessStartInfo CreateStartInfo(RdpHostOptions options, string executablePath)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(executablePath)) throw new ArgumentException("远程桌面宿主程序的路径不能是空的。", nameof(executablePath));
        if (options.Validate() is { } problem) throw new ArgumentException(problem, nameof(options));
        var start = new ProcessStartInfo { FileName = executablePath, UseShellExecute = false };
        foreach (string argument in BuildArguments(options)) start.ArgumentList.Add(argument);
        if (options.Password.Length > 0) start.Environment[RdpHostOptions.PasswordEnvironmentVariable] = options.Password;
        else start.Environment.Remove(RdpHostOptions.PasswordEnvironmentVariable);
        return start;
    }
}

/// <summary>找远程桌面宿主程序（MyShell.RdpHost.exe）在哪：发布目录、RdpHost 子目录，或者开发构建时 App 旁边的同级工程。</summary>
public static class RdpHostLocator
{
    public const string ExecutableName = "MyShell.RdpHost.exe";
    public const string EnvironmentVariable = "MYSHELL_RDPHOST";

    /// <summary>按当前程序目录和环境变量找宿主程序；找不到返回空。</summary>
    public static string? FindFromApp() => Find(AppContext.BaseDirectory, Environment.GetEnvironmentVariable(EnvironmentVariable));

    /// <summary>
    /// 从 <paramref name="baseDirectory"/> 出发找宿主程序：先看 <paramref name="overridePath"/>，
    /// 再看同目录和 RdpHost 子目录，最后在开发构建布局里把 src\MyShell.App 换成 src\MyShell.RdpHost 找 bin 下的 exe。
    /// </summary>
    public static string? Find(string baseDirectory, string? overridePath = null)
    {
        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath)) return Path.GetFullPath(overridePath);
        if (string.IsNullOrWhiteSpace(baseDirectory)) return null;
        string baseFull;
        try { baseFull = Path.GetFullPath(baseDirectory); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        foreach (string candidate in new[] { Path.Combine(baseFull, ExecutableName), Path.Combine(baseFull, "RdpHost", ExecutableName) })
            if (File.Exists(candidate)) return candidate;

        // 开发构建布局：...\src\MyShell.App\bin\Debug\net11.0 → ...\src\MyShell.RdpHost\bin\Debug\net11.0-windows\MyShell.RdpHost.exe
        string[] segments = baseFull.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        var configurations = new List<string>();
        foreach (string segment in segments)
            if (segment.Equals("Debug", StringComparison.OrdinalIgnoreCase) || segment.Equals("Release", StringComparison.OrdinalIgnoreCase))
                configurations.Add(segment);
        configurations.Add("Debug");
        configurations.Add("Release");
        DirectoryInfo? current = new DirectoryInfo(baseFull);
        while (current is not null)
        {
            if (current.Name.Equals("MyShell.App", StringComparison.OrdinalIgnoreCase))
            {
                DirectoryInfo? parent = current.Parent;
                DirectoryInfo? sibling = parent?.GetDirectories("MyShell.RdpHost").FirstOrDefault();
                if (sibling is not null)
                {
                    foreach (string configuration in configurations.Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        string candidate = Path.Combine(sibling.FullName, "bin", configuration, "net11.0-windows", ExecutableName);
                        if (File.Exists(candidate)) return candidate;
                    }
                    string? underBin = FindUnderBin(Path.Combine(sibling.FullName, "bin"));
                    if (underBin is not null) return underBin;
                }
                break;
            }
            current = current.Parent;
        }
        return null;
    }

    static string? FindUnderBin(string bin)
    {
        if (!Directory.Exists(bin)) return null;
        try
        {
            return Directory.EnumerateFiles(bin, ExecutableName, SearchOption.AllDirectories).FirstOrDefault();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}