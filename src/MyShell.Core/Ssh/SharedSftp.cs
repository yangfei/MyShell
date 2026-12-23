using System.Reflection;
using Renci.SshNet;

namespace MyShell.Core.Ssh;

/// <summary>
/// 在一条已经认证过的连接上开文件传输通道：不重新握手，也不重新认证（双因素、跳板机都只需走一遍）。
/// 底层库没有公开这个入口（它的文件传输客户端只会自己新建连接），这里借它的内部工厂在现有会话上开一个子系统通道。
/// 用到的是库的内部成员；版本升级后若对不上，<see cref="TryOpen"/> 返回空，调用方退回另开一条连接。
/// </summary>
public static class SharedSftp
{
    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    const string FactoryInterface = "Renci.SshNet.IServiceFactory";
    const string SubsystemSessionInterface = "Renci.SshNet.ISubsystemSession";

    static readonly Lazy<Layout> Layouts = new(Layout.Build);

    /// <summary>最近一次打不开的原因（自测与排错用）。</summary>
    public static string? LastError { get; private set; }

    /// <summary>为真时不共用连接、一律另开（验证退回路径用）。</summary>
    public static bool Disabled { get; set; }

    sealed class Layout
    {
        public FieldInfo? SessionField, FactoryField, SftpSessionField;
        public MethodInfo? CreateSftpSession, CreateResponseFactory, Connect;
        public string? Problem;

        public static Layout Build()
        {
            var layout = new Layout();
            layout.SessionField = Member(typeof(BaseClient), "ISession");
            layout.FactoryField = Member(typeof(BaseClient), "IServiceFactory");
            layout.SftpSessionField = Member(typeof(SftpClient), "ISftpSession");
            var factory = typeof(SshClient).Assembly.GetType(FactoryInterface);
            var subsystem = typeof(SshClient).Assembly.GetType(SubsystemSessionInterface);
            layout.CreateSftpSession = factory?.GetMethod("CreateSftpSession");
            layout.CreateResponseFactory = factory?.GetMethod("CreateSftpResponseFactory");
            layout.Connect = subsystem?.GetMethod("Connect");
            if (layout.SessionField is null) layout.Problem = "找不到客户端上放会话的成员";
            else if (layout.FactoryField is null) layout.Problem = "找不到客户端上放工厂的成员";
            else if (layout.SftpSessionField is null) layout.Problem = "找不到文件传输客户端上放会话的成员";
            else if (layout.CreateSftpSession is null) layout.Problem = "找不到工厂上建文件传输会话的方法";
            else if (layout.CreateResponseFactory is null) layout.Problem = "找不到工厂上建应答解析器的方法";
            else if (layout.Connect is null) layout.Problem = "找不到子系统会话上的连接方法";
            return layout;
        }

        /// <summary>在类型上按成员类型名找一个实例字段或属性（不依赖它的名字）。</summary>
        static FieldInfo? Member(Type type, string memberTypeName)
        {
            foreach (var field in type.GetFields(Any))
                if (field.FieldType.Name == memberTypeName) return field;
            return null;
        }
    }

    /// <summary>
    /// 在 <paramref name="ssh"/> 的会话上开一个文件传输客户端。成功时返回的客户端由调用方释放（释放只关它自己的通道，不影响会话）。
    /// 打不开时返回空，原因在 <see cref="LastError"/>。
    /// </summary>
    public static SftpClient? TryOpen(SshClient ssh)
    {
        var layout = Layouts.Value;
        if (Disabled) { LastError = "已停用共用"; return null; }
        if (layout.Problem is { } problem) { LastError = problem; return null; }
        try
        {
            object session = layout.SessionField!.GetValue(ssh)!;
            object factory = layout.FactoryField!.GetValue(ssh)!;
            var info = ssh.ConnectionInfo;
            var sftp = new BorrowedSessionClient(info);
            layout.SessionField.SetValue(sftp, session);
            object responseFactory = layout.CreateResponseFactory!.Invoke(factory, null)!;
            // 操作超时沿用连接的超时
            int operationTimeout = info.Timeout < TimeSpan.Zero ? -1 : (int)Math.Min(info.Timeout.TotalMilliseconds, int.MaxValue);
            object sftpSession = layout.CreateSftpSession!.Invoke(factory, [session, operationTimeout, info.Encoding, responseFactory])!;
            layout.SftpSessionField!.SetValue(sftp, sftpSession);
            layout.Connect!.Invoke(sftpSession, null);
            LastError = null;
            return sftp;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            LastError = error.GetBaseException().Message;
            return null;
        }
    }

    /// <summary>借用别人会话的文件传输客户端：释放时只关自己的文件传输通道，会话留给终端那条连接。</summary>
    sealed class BorrowedSessionClient : SftpClient
    {
        public BorrowedSessionClient(ConnectionInfo connectionInfo) : base(connectionInfo) { }

        protected override void Dispose(bool disposing)
        {
            if (!disposing) return;
            var layout = Layouts.Value;
            if (layout.SftpSessionField?.GetValue(this) is IDisposable channel)
            {
                layout.SftpSessionField.SetValue(this, null);
                channel.Dispose();
            }
            // 故意不调用基类：基类会把会话一起关掉
        }
    }
}
