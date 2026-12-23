namespace MyShell.Core.Sessions;

/// <summary>把会话条目转成远程桌面宿主程序的启动参数。</summary>
public static class RdpSessionOptions
{
    /// <summary>
    /// 从一个会话条目生成启动参数：标题用会话名，端口不合法时用 3389。
    /// <paramref name="width"/>、<paramref name="height"/> 是远程桌面最初的像素尺寸；<paramref name="embedParent"/> 是主窗口句柄（嵌入模式），
    /// <paramref name="statusFile"/> 是写连接过程的文件。
    /// </summary>
    public static RdpHostOptions FromEntry(SessionEntry entry, string? password = null, int width = RdpHostOptions.DefaultWidth, int height = RdpHostOptions.DefaultHeight,
        long embedParent = 0, string statusFile = "")
    {
        ArgumentNullException.ThrowIfNull(entry);
        return new RdpHostOptions
        {
            Server = (entry.Host ?? "").Trim(),
            Port = entry.Port is >= RdpHostOptions.MinPort and <= RdpHostOptions.MaxPort ? entry.Port : RdpHostOptions.DefaultPort,
            UserName = (entry.UserName ?? "").Trim(),
            Password = password ?? "",
            Title = string.IsNullOrWhiteSpace(entry.Name) ? (entry.Host ?? "").Trim() : entry.Name.Trim(),
            Width = width,
            Height = height,
            EmbedParent = embedParent,
            StatusFile = statusFile ?? "",
        };
    }
}
