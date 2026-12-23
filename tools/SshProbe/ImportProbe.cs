using System.Text;
using MyShell.Core.Security;
using MyShell.Core.Sessions;
using MyShell.Core.Sessions.Import;

/// <summary>
/// 对真实会话文件的副本跑导入。输出里只有统计与「有/无」：名称、主机、用户名可能就是用户的真实信息，不往外打。
/// 用法：import 会话目录（里面是 .xsh / .xfp，可以带子目录）
/// </summary>
static class ImportProbe
{
    public static void Run(string directory)
    {
        // Xshell 的用户密钥放在「版本目录\SECSH\UserKeys」（与会话目录「版本目录\Xshell\Sessions」平级）：按会话目录的位置推
        string keys = Path.GetFullPath(Path.Combine(directory, "..", "..", "SECSH", "UserKeys"));
        var protector = new DpapiSecretProtector();
        var importer = new NetsarangImporter(NetsarangImportOptions.ForCurrentUser(protector, Directory.Exists(keys) ? keys : null));

        ImportReport report = importer.ImportDirectory(directory);
        Console.WriteLine($"导入会话 {report.Entries.Count} 个；密码迁移 {report.PasswordsMigrated} 个，未解开 {report.PasswordsUnresolved} 个；提示 {report.Issues.Count} 条");
        int index = 0;
        foreach (var entry in report.Entries)
        {
            index++;
            string Has(string? value) => string.IsNullOrEmpty(value) ? "无" : "有";
            string secret = entry.Password.IsEmpty ? "空" : protector.Unprotect(entry.Password) is { } plain ? $"已迁移（{plain.Length} 字符）" : "解不开";
            string passphrase = entry.KeyPassphrase.IsEmpty ? "" : protector.Unprotect(entry.KeyPassphrase) is null ? "，口令解不开" : "，口令已迁移";
            string key = entry.PrivateKeyPath is null ? "无" : Path.Exists(entry.PrivateKeyPath) ? "已找到" : "路径未解析";
            Console.WriteLine($"  #{index} {entry.SourceFormat,-9} {entry.Protocol,-10} 分组={Has(entry.Folder)} 端口={entry.Port} 主机={Has(entry.Host)} 用户={Has(entry.UserName)} "
                + $"登录方式={entry.AuthMethod} 密码={secret}{passphrase} 私钥={key} "
                + $"超时={entry.ConnectTimeoutSeconds} 保活={entry.KeepAliveSeconds} 重连={(entry.AutoReconnect ? entry.ReconnectLimit.ToString() : "关")} "
                + $"字体={Has(entry.Terminal.FontFamily)}/{Has(entry.Terminal.WideFontFamily)} 字号={entry.Terminal.FontSize?.ToString() ?? "默认"} 配色={Has(entry.Terminal.ColorScheme)} "
                + $"回滚={entry.Terminal.ScrollbackLines?.ToString() ?? "默认"} 编码={entry.Terminal.Encoding ?? "默认"} 终端类型={entry.Terminal.TerminalType ?? "默认"} "
                + $"远程命令={Has(entry.RemoteCommand)} 日志={(entry.Logging.AutoStart ? "自动" : "手动")} 备注={Has(entry.Note)}");
        }
        foreach (var issue in report.Issues)
            Console.WriteLine($"  提示（{issue.File}）：{issue.Message}");

        // 再存进会话库并读回来：确认落盘无损
        string storePath = Path.Combine(Path.GetTempPath(), "myshell-importprobe-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var store = new SessionStore(storePath);
            foreach (var entry in report.Entries) store.Save(entry);
            SessionCatalog catalog = store.Load();
            var byId = catalog.Sessions.ToDictionary(s => s.Id);
            int intact = report.Entries.Count(e => byId.TryGetValue(e.Id, out var back) && back.Password.Data == e.Password.Data && back.Host == e.Host && back.Port == e.Port && back.UserName == e.UserName);
            Console.WriteLine($"存进会话库再读回：{catalog.Sessions.Count} 个会话，与导入结果一致的 {intact} 个，坏文件 {catalog.Problems.Count} 个");
        }
        finally { if (Directory.Exists(storePath)) Directory.Delete(storePath, recursive: true); }
    }
}
