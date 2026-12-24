using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using AwAUI.UI;
using MyShell.App.Dialogs;
using MyShell.App.Shell;
using MyShell.Core.Files;
using MyShell.Core.Sessions;
using MyShell.Core.Ssh;
using MyShell.Core.Transfer;

namespace MyShell.App.Files;

/// <summary>文件标签里的一栏（本地或远端）。</summary>
public enum FileSide
{
    Local,
    Remote,
}

/// <summary>文件传输的数据类型（Xftp 的「迁移类型」）。</summary>
public enum FileTransferMode
{
    Auto,
    Ascii,
    Binary,
}

/// <summary>文件列表里复制下来的一项（同一个窗口里的标签之间共用）。</summary>
public sealed record FileClipboardItem(FileSide Side, string FullPath, bool IsDirectory, string Name);

/// <summary>
/// 一个文件标签的全部状态：左边本地、右边远端两个文件面板，外加一个「变了就重画」的版本号。
/// 文件浏览器本身的状态在 <see cref="FilePaneState"/> 和它包着的 <see cref="FileNavigator"/> 里，界面组件只照着画。
/// </summary>
public sealed class FilesTabState : IDisposable
{
    readonly CancellationTokenSource _cancellation = new();
    int _disposed;

    /// <summary>给一个终端标签建文件状态：左边是本地磁盘，右边用终端那条安全外壳协议连接开文件传输通道。
    /// <paramref name="remoteStart"/> 是远端起始目录（终端实时当前目录优先）；为空时用会话里配置的起始目录。</summary>
    public FilesTabState(WorkspaceStore workspace, SessionEntry entry, SshConnection connection, string? remoteStart = null)
        : this(workspace, entry, new SftpFileSystem(connection), remoteStart)
    {
    }

    /// <summary>给一个会话建文件状态：左边是本地磁盘，右边是给定的远端文件系统（FTP / FTPS 等）。</summary>
    public FilesTabState(WorkspaceStore workspace, SessionEntry entry, IFileSystem remote, string? remoteStart = null)
        : this(workspace, entry.LocalDirectory, remoteStart ?? entry.RemoteDirectory, new LocalFileSystem(), remote)
    {
    }

    /// <summary>建一个只浏览本地磁盘的文件标签（Xftp 的「本地选项卡」）：没有远端，也不能传输。</summary>
    public static FilesTabState LocalOnly(WorkspaceStore workspace, string? localStart) =>
        new(workspace, localStart, null, new LocalFileSystem(), new LocalFileSystem()) { IsLocalOnly = true };

    /// <summary>是不是只浏览本地磁盘的「本地选项卡」。</summary>
    public bool IsLocalOnly { get; init; }

    /// <summary>直接用给定的两个文件系统（单元测试用）。</summary>
    public FilesTabState(WorkspaceStore workspace, string? localStart, string? remoteStart, IFileSystem local, IFileSystem remote)
    {
        _workspace = workspace;
        Local = new FilePaneState(workspace, local, localStart);
        Remote = new FilePaneState(workspace, remote, remoteStart);
        Local.Changed += Bump;
        Remote.Changed += Bump;
        Transfer = new TransferQueueState(workspace);
        Transfer.Finished += OnTransferFinished;
    }

    readonly WorkspaceStore _workspace;

    /// <summary>本地（左）面板。</summary>
    public FilePaneState Local { get; }

    /// <summary>远端（右）面板。</summary>
    public FilePaneState Remote { get; }

    /// <summary>这个文件标签的传输队列（上传、下载、取消、重试都在这里）。</summary>
    public TransferQueueState Transfer { get; }

    /// <summary>对应的标签（工作区建好文件标签后设置）：连接状态同步到标签上，标签上的状态圆点和状态栏跟着变。</summary>
    public WorkspaceTab? Tab { get; set; }

    /// <summary>复用的是哪个终端标签的连接（「在终端中打开」把命令发给它）；独立 FTP 文件标签或测试用文件状态为空。</summary>
    public WorkspaceTab? SourceTab { get; set; }

    /// <summary>文件连接的阶段：正在读取、已连接、已断开、连不上。</summary>
    public State<ConnectionState> Connection { get; } = new(ConnectionState.Idle);

    /// <summary>文件连接的状态说明（失败原因等）。</summary>
    public State<string?> ConnectionMessage { get; } = new((string?)null);

    /// <summary>当前有焦点的文件栏（方向键、刷新、复制路径等操作作用在它上面）。</summary>
    public State<FileSide> ActiveSide { get; } = new(FileSide.Local);

    /// <summary>请求把焦点放进当前文件栏的列表；每次加一。</summary>
    public State<int> FocusRequest { get; } = new(0);

    /// <summary>当前选中的文件栏。</summary>
    public FilePaneState ActivePane => IsLocalOnly || ActiveSide.Value == FileSide.Local ? Local : Remote;

    /// <summary>切换焦点栏（点哪一栏，方向键和命令就作用在哪一栏）。</summary>
    public void SetActiveSide(FileSide side)
    {
        if (ActiveSide.Peek() == side) return;
        ActiveSide.Value = side;
        Bump();
    }

    /// <summary>迁移类型（自动 / ASCII / 二进制）。</summary>
    public State<FileTransferMode> TransferMode { get; } = new(FileTransferMode.Auto);

    readonly Dictionary<string, string> _editCopies = new(StringComparer.Ordinal);
    readonly string _editDirectory = Path.Combine(Path.GetTempPath(), "MyShell", "Edit");

    /// <summary>传输通道（取远端文件系统的）；远端通道还没打开时为空。</summary>
    public ITransferChannel? TransferChannel =>
        Connection.Value == ConnectionState.Connected && Remote.FileSystem is ITransferChannelProvider provider ? provider.TransferChannel : null;

    /// <summary>本地一栏选中的是普通文件、远端已连上时可以上传（「上传 →」按钮是否可用）。</summary>
    public bool CanUpload =>
        !IsDisposed && !IsLocalOnly && Connection.Value == ConnectionState.Connected && Local.SelectedEntries.Any(entry => !entry.IsDirectory)
        && Remote.Navigator.CurrentPath.Length > 0 && TransferChannel is not null;

    /// <summary>远端一栏选中的是普通文件、本地有当前目录时可以下载（「← 下载」按钮是否可用）。</summary>
    public bool CanDownload =>
        !IsDisposed && !IsLocalOnly && Connection.Value == ConnectionState.Connected && Remote.SelectedEntries.Any(entry => !entry.IsDirectory)
        && Local.Navigator.CurrentPath.Length > 0 && TransferChannel is not null;

    /// <summary>能不能断开文件连接（连接着或正在连接时可以）。</summary>
    public bool CanDisconnect => !IsLocalOnly && Connection.Value is ConnectionState.Connected or ConnectionState.Connecting;

    /// <summary>能不能重新连接（断开或失败时可以）。</summary>
    public bool CanReconnect => !IsLocalOnly && Connection.Value is ConnectionState.Disconnected or ConnectionState.Failed;

    /// <summary>有没有可以返回的原终端标签。</summary>
    public bool CanReturnToTerminal => SourceTab is not null && !IsDisposed;

    /// <summary>会话显示用的目标：账户@主机:端口。</summary>
    public string TargetText
    {
        get
        {
            var entry = Tab?.Entry;
            if (entry is null) return "";
            string host = entry.Host.Length > 0 ? HostKeyStore.Name(entry.Host, entry.Port) : "";
            return entry.UserName.Length > 0 ? $"{entry.UserName}@{host}" : host;
        }
    }

    /// <summary>路径、列表、选择变一次就加一；界面组件读它，变了就重画。</summary>
    public State<int> Revision { get; } = new(0);

    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    void SetConnectionState(ConnectionState state, string? message = null)
    {
        ConnectionMessage.Value = message;
        if (Connection.Peek() != state) Connection.Value = state;
        if (Tab is { } tab)
        {
            if (tab.State.Peek() != state) tab.State.Value = state;
            if (tab.Message.Peek() != message) tab.Message.Value = message;
        }
    }

    /// <summary>两边的起始目录同时开始读取；<paramref name="fromTerminalDirectory"/> 表示远端起始目录取自终端当前目录。</summary>
    public async Task InitializeAsync(bool fromTerminalDirectory = false)
    {
        SetConnectionState(ConnectionState.Connecting, IsLocalOnly ? "正在读取本地目录…" : "正在读取远端目录…");
        try
        {
            if (IsLocalOnly) await Local.InitializeAsync(_cancellation.Token);
            else await Task.WhenAll(Local.InitializeAsync(_cancellation.Token), Remote.InitializeAsync(_cancellation.Token));
        }
        catch (Exception error) when (error is not OutOfMemoryException) { }
        await _workspace.ToUi();
        if (IsDisposed) return;
        if (IsLocalOnly)
        {
            if (Local.Navigator.CurrentPath.Length > 0) SetConnectionState(ConnectionState.Connected);
            else SetConnectionState(ConnectionState.Failed, Local.Navigator.Error ?? "打不开本地目录。");
            return;
        }
        if (Remote.Navigator.CurrentPath.Length > 0)
        {
            SetConnectionState(ConnectionState.Connected);
            if (Remote.StartedAtFallback)
            {
                string requested = Remote.RequestedPath ?? "";
                string landed = Remote.Navigator.CurrentPath;
                _workspace.ShowNotice($"无法访问{(fromTerminalDirectory ? "终端当前目录" : "起始目录")}「{requested}」，已打开「{landed}」。", isError: true);
            }
        }
        else
        {
            string message = Remote.Navigator.Error ?? "打不开远端目录。";
            SetConnectionState(ConnectionState.Failed, message);
        }
    }

    /// <summary>
    /// 来源终端连接状态变了：终端断开或失败时把文件页也标成断开 / 失败（可重连）；
    /// 终端重新连上后自动把文件通道重新打开。
    /// </summary>
    public void OnSourceConnectionChanged(ConnectionState state, string? message)
    {
        if (IsDisposed || IsLocalOnly) return;
        if (state == ConnectionState.Connected)
        {
            if (Connection.Value is ConnectionState.Disconnected or ConnectionState.Failed) _ = ReconnectAsync();
            return;
        }
        if (state is ConnectionState.Disconnected or ConnectionState.Failed or ConnectionState.Reconnecting)
        {
            CloseRemoteChannel();
            string text = state == ConnectionState.Failed ? (message ?? "终端连接失败。")
                : state == ConnectionState.Reconnecting ? "终端连接正在重新连接…"
                : (message ?? "终端连接已断开。");
            SetConnectionState(state == ConnectionState.Failed ? ConnectionState.Failed : ConnectionState.Disconnected, text);
        }
    }

    /// <summary>断开文件连接（共用连接时只关文件通道，不影响来源终端）。</summary>
    public void Disconnect()
    {
        if (IsDisposed) return;
        CloseRemoteChannel();
        SetConnectionState(ConnectionState.Disconnected, "已断开连接。");
        _workspace.ShowNotice("文件传输已断开连接。");
    }

    void CloseRemoteChannel()
    {
        try
        {
            switch (Remote.FileSystem)
            {
                case SftpFileSystem sftp: sftp.CloseConnection(); break;
                case FtpFileSystem ftp: ftp.CloseConnection(); break;
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException) { }
    }

    /// <summary>重新连接文件目标：只重连这个文件标签对应的目标，不误断来源终端。</summary>
    public async Task ReconnectAsync()
    {
        if (IsDisposed) return;
        SetConnectionState(ConnectionState.Connecting, "正在重新连接…");
        CloseRemoteChannel();
        // 复用的终端连接也断了：先重连同一台主机的终端连接，等它连上再重新打开文件通道
        if (SourceTab is { } source && source.State.Value is ConnectionState.Disconnected or ConnectionState.Failed && source.Connection is not null)
        {
            _workspace.Reconnect(source);
            for (int i = 0; i < 150 && !IsDisposed; i++)
            {
                await Task.Delay(100, _cancellation.Token);
                await _workspace.ToUi();
                if (source.State.Value == ConnectionState.Connected) break;
                if (source.State.Value is ConnectionState.Failed or ConnectionState.Disconnected) break;
            }
        }
        await _workspace.ToUi();
        if (IsDisposed) return;
        bool ok;
        try
        {
            ok = Remote.Navigator.CurrentPath.Length > 0
                ? await Remote.RefreshAsync(_cancellation.Token)
                : await Remote.InitializeAsync(_cancellation.Token);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            ok = false;
            await _workspace.ToUi();
        }
        await _workspace.ToUi();
        if (IsDisposed) return;
        if (ok && Remote.Navigator.CurrentPath.Length > 0)
        {
            SetConnectionState(ConnectionState.Connected);
            _workspace.ShowNotice("已重新连接：" + (Tab?.Title.Value ?? ""));
        }
        else
        {
            string message = Remote.Navigator.Error ?? "重新连接失败。";
            SetConnectionState(ConnectionState.Failed, message);
            _workspace.ShowNotice("重新连接失败：" + message, isError: true);
        }
    }

    /// <summary>刷新焦点栏。</summary>
    public Task<bool> RefreshActiveAsync() => ActiveSide.Value == FileSide.Local
        ? Local.RefreshAsync(_cancellation.Token)
        : Remote.RefreshAsync(_cancellation.Token);

    // ------------------------------------------------------------ 上传下载

    /// <summary>把本地当前选中的文件上传到远端当前目录；返回第一个任务编号，没有选中文件时提示并返回空。</summary>
    public async Task<string?> UploadSelectedAsync(CancellationToken cancellationToken = default)
    {
        var entries = Local.SelectedEntries.Where(entry => !entry.IsDirectory).ToList();
        if (entries.Count == 0)
        {
            _workspace.ShowNotice("先在本地一栏选中一个文件，再点「向右传输」。", isError: true);
            return null;
        }
        string? first = null;
        foreach (var entry in entries)
        {
            string? id = await UploadAsync(entry, cancellationToken);
            first ??= id;
        }
        return first;
    }

    /// <summary>把本地列表里的一项上传到远端当前目录（目标已存在时先确认是否覆盖）；返回任务编号。</summary>
    public async Task<string?> UploadAsync(FileSystemEntry entry, CancellationToken cancellationToken = default)
    {
        if (entry.IsDirectory || IsDisposed) return null;
        ITransferChannel? channel = TransferChannel;
        if (Connection.Value != ConnectionState.Connected || channel is null || Remote.Navigator.CurrentPath.Length == 0)
        {
            _workspace.ShowNotice("远端还没有连上，不能上传文件。", isError: true);
            return null;
        }
        string remotePath = Remote.FileSystem.Combine(Remote.Navigator.CurrentPath, entry.Name);
        string localPath = entry.FullPath;
        // 目标已存在：先确认，取消后两端内容不变
        bool exists = false;
        try { exists = await Remote.FileSystem.GetEntryAsync(remotePath, cancellationToken) is not null; }
        catch (Exception error) when (error is not OperationCanceledException) { }
        await _workspace.ToUi();
        if (IsDisposed) return null;
        if (exists)
        {
            bool overwrite = await _workspace.Dialogs.ShowAsync(new ConfirmDialog
            {
                Title = "确认覆盖",
                Description = $"要上传的文件：{localPath}\n远端已经存在同名文件：\n{remotePath}\n目标目录：{Remote.Navigator.CurrentPath}\n\n要覆盖它吗？",
                YesText = "覆盖",
                IsDestructive = true,
            }, cancellationToken);
            await _workspace.ToUi();
            if (IsDisposed) return null;
            if (!overwrite)
            {
                _workspace.ShowNotice($"已取消上传：{entry.Name}");
                return null;
            }
        }
        Local.Select(entry.Name);
        Transfer.Expanded.Value = true;
        string id = Transfer.EnqueueUpload(channel, localPath, remotePath);
        _workspace.ShowNotice($"开始上传：{localPath} → {remotePath}");
        return id;
    }

    /// <summary>把远端当前选中的文件下载到本地当前目录；返回第一个任务编号，没有选中文件时提示并返回空。</summary>
    public async Task<string?> DownloadSelectedAsync(CancellationToken cancellationToken = default)
    {
        var entries = Remote.SelectedEntries.Where(entry => !entry.IsDirectory).ToList();
        if (entries.Count == 0)
        {
            _workspace.ShowNotice("先在远端一栏选中一个文件，再点「向左传输」。", isError: true);
            return null;
        }
        string? first = null;
        foreach (var entry in entries)
        {
            string? id = await DownloadAsync(entry, cancellationToken);
            first ??= id;
        }
        return first;
    }

    /// <summary>把远端列表里的一项下载到本地当前目录（目标已存在时先确认是否覆盖）；返回任务编号。</summary>
    public async Task<string?> DownloadAsync(FileSystemEntry entry, CancellationToken cancellationToken = default)
    {
        if (entry.IsDirectory || IsDisposed) return null;
        ITransferChannel? channel = TransferChannel;
        if (Connection.Value != ConnectionState.Connected || channel is null || Local.Navigator.CurrentPath.Length == 0)
        {
            _workspace.ShowNotice("没有可用的文件传输通道，不能下载文件。", isError: true);
            return null;
        }
        string localPath = Local.FileSystem.Combine(Local.Navigator.CurrentPath, entry.Name);
        string remotePath = entry.FullPath;
        bool exists = File.Exists(localPath);
        if (exists)
        {
            bool overwrite = await _workspace.Dialogs.ShowAsync(new ConfirmDialog
            {
                Title = "确认覆盖",
                Description = $"要下载的文件：{remotePath}\n本地已经存在同名文件：\n{localPath}\n目标目录：{Local.Navigator.CurrentPath}\n\n要覆盖它吗？",
                YesText = "覆盖",
                IsDestructive = true,
            }, cancellationToken);
            await _workspace.ToUi();
            if (IsDisposed) return null;
            if (!overwrite)
            {
                _workspace.ShowNotice($"已取消下载：{entry.Name}");
                return null;
            }
        }
        Remote.Select(entry.Name);
        Transfer.Expanded.Value = true;
        string id = Transfer.EnqueueDownload(channel, localPath, remotePath);
        _workspace.ShowNotice($"开始下载：{remotePath} → {localPath}");
        return id;
    }

    /// <summary>向左传输（远端 → 本地）：下载远端选中的文件。</summary>
    public Task<string?> TransferLeftAsync() => DownloadSelectedAsync();

    /// <summary>向右传输（本地 → 远端）：上传本地选中的文件。</summary>
    public Task<string?> TransferRightAsync() => UploadSelectedAsync();

    /// <summary>设置迁移类型。</summary>
    public void SetTransferMode(FileTransferMode mode)
    {
        TransferMode.Value = mode;
        _workspace.ShowNotice("传输模式：" + mode switch
        {
            FileTransferMode.Ascii => "ASCII",
            FileTransferMode.Binary => "二进制",
            _ => "自动",
        });
    }

    // ------------------------------------------------------------ 权限、编辑器、终端联动

    /// <summary>权限(P)…：读远端权限，弹对话框编辑八进制权限，确定后写回并刷新远端列表。</summary>
    public async Task EditPermissionsAsync(FileSystemEntry entry)
    {
        if (IsDisposed) return;
        IFileSystem fileSystem = Remote.FileSystem;
        if (!fileSystem.SupportsPermissions)
        {
            _workspace.ShowNotice("这个文件系统不支持修改权限。", isError: true);
            return;
        }
        int? current;
        try { current = await fileSystem.GetPermissionsAsync(entry.FullPath); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            await _workspace.ToUi();
            _workspace.ShowNotice("读不到权限：" + error.Message, isError: true);
            return;
        }
        await _workspace.ToUi();
        if (IsDisposed) return;
        if (current is not { } mode)
        {
            _workspace.ShowNotice("读不到这个文件的权限信息。", isError: true);
            return;
        }
        var dialog = new PermissionsDialog { Path = entry.FullPath, Mode = mode };
        int? result = await _workspace.Dialogs.ShowAsync(dialog, CancellationToken.None);
        await _workspace.ToUi();
        if (IsDisposed || result is not { } newMode || newMode == mode) return;
        try
        {
            await fileSystem.ChangePermissionsAsync(entry.FullPath, newMode);
            await _workspace.ToUi();
            if (IsDisposed) return;
            _workspace.ShowNotice($"已修改权限：{entry.Name} → {UnixMode.Format(newMode)}");
            _ = Remote.RefreshAsync();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            await _workspace.ToUi();
            _workspace.ShowNotice("修改权限失败：" + error.Message, isError: true);
        }
    }

    /// <summary>更改权限(H)…：对远端当前选中的项修改权限。</summary>
    public Task EditSelectedPermissionsAsync()
    {
        if (Remote.SelectedEntry is { } entry) return EditPermissionsAsync(entry);
        _workspace.ShowNotice("先在远端一栏选中一个文件或文件夹。", isError: true);
        return Task.CompletedTask;
    }

    /// <summary>
    /// 在终端中打开：把目的终端切到前台并获得焦点，确认终端在命令行提示符时再发送 cd 命令加回车；
    /// 终端正在运行别的程序时不盲发按键。只确认发送，不宣称切换成功。
    /// </summary>
    public void OpenInTerminal(string remotePath)
    {
        WorkspaceTab? source = SourceTab;
        ITerminalConnectionHost? connection = source?.Connection;
        if (source is null || connection is null || source.State.Value != ConnectionState.Connected)
        {
            _workspace.ShowNotice("这个文件标签没有对应的终端会话，不能在终端中打开。", isError: true);
            return;
        }
        // 先把目的终端切到前台并给焦点
        _workspace.Activate(source.Id);
        source.FocusRequest.Value++;
        string normalized = Remote.FileSystem.Normalize(remotePath);
        string escaped = normalized.Replace("'", "'\\''");
        string command = $"cd '{escaped}'";
        if (!LooksLikeShellPrompt(connection.Session.ScreenText))
        {
            _workspace.ShowNotice("已切换到终端；当前终端可能正在运行程序，为免打断没有发送 cd 命令。");
            return;
        }
        connection.Session.Send(command + "\r");
        _workspace.ShowNotice($"已切换到终端并发送：{command}");
    }

    static bool LooksLikeShellPrompt(string screen)
    {
        string[] lines = screen.Replace("\r", "").Split('\n');
        for (int i = lines.Length - 1; i >= 0; i--)
        {
            string line = lines[i].TrimEnd();
            if (line.Length == 0) continue;
            string trimmed = line.TrimEnd();
            char last = trimmed[^1];
            return last is '$' or '#' or '>' or '%' or ']' or ')' or ':';
        }
        return true;   // 屏幕还是空的（刚连上）：当成可以输入
    }

    /// <summary>返回原终端：只把焦点切回对应的终端标签，不改目录、不发送按键。</summary>
    public void ReturnToTerminal()
    {
        if (SourceTab is not { } source)
        {
            _workspace.ShowNotice("这个文件标签没有对应的原终端。");
            return;
        }
        _workspace.Activate(source.Id);
        source.FocusRequest.Value++;
    }

    /// <summary>有没有用「用记事本编辑」下载过这个远端文件的临时副本。</summary>
    public bool HasEditedCopy(FileSystemEntry entry) => _editCopies.ContainsKey(Remote.FileSystem.Normalize(entry.FullPath));

    /// <summary>
    /// 用记事本编辑(E)：把远端文件下载到临时目录，再用记事本打开。
    /// 改完后在右键菜单点「上传已修改的文件」写回远端。
    /// </summary>
    public async Task OpenForEditAsync(FileSystemEntry entry)
    {
        if (IsDisposed || entry.IsDirectory) return;
        string? tempPath = await DownloadForEditAsync(entry);
        if (tempPath is null) return;
        try
        {
            StartNotepad(tempPath);
            _workspace.ShowNotice($"已用记事本打开：{entry.Name}；改完后在右键菜单点「上传已修改的文件」。");
        }
        catch (Exception error) when (error is Win32Exception or IOException or InvalidOperationException)
        {
            _workspace.ShowNotice("打不开记事本：" + error.Message, isError: true);
        }
    }

    /// <summary>打开远端文件：下载临时副本后用系统默认程序打开。</summary>
    public async Task OpenRemoteFileAsync(FileSystemEntry entry)
    {
        if (IsDisposed || entry.IsDirectory) return;
        string? tempPath = await DownloadForEditAsync(entry);
        if (tempPath is null) return;
        try
        {
            Process.Start(new ProcessStartInfo(tempPath) { UseShellExecute = true });
            _workspace.ShowNotice($"已用默认程序打开：{entry.Name}");
        }
        catch (Exception error) when (error is Win32Exception or IOException or InvalidOperationException)
        {
            _workspace.ShowNotice("打不开：" + error.Message, isError: true);
        }
    }

    static void StartNotepad(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = true });
            return;
        }
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    /// <summary>把远端文件下载到临时目录（每个远端路径一个子目录，文件名保持原名）；返回临时文件路径。</summary>
    public async Task<string?> DownloadForEditAsync(FileSystemEntry entry)
    {
        if (IsDisposed || entry.IsDirectory) return null;
        IFileSystem remote = Remote.FileSystem;
        string normalized = remote.Normalize(entry.FullPath);
        string tempDirectory = Path.Combine(_editDirectory, PathHash(normalized));
        string tempPath = Path.Combine(tempDirectory, PosixPath.SafeLocalName(entry.Name));
        try
        {
            await remote.PrepareAsync();
            await Task.Run(() =>
            {
                Directory.CreateDirectory(tempDirectory);
                using Stream source = remote.OpenRead(normalized);
                using var target = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.Read);
                source.CopyTo(target);
            });
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            await _workspace.ToUi();
            _workspace.ShowNotice("下载到临时目录失败：" + error.Message, isError: true);
            return null;
        }
        await _workspace.ToUi();
        if (IsDisposed) return null;
        _editCopies[normalized] = tempPath;
        return tempPath;
    }

    /// <summary>上传已修改的文件(U)：把「用记事本编辑」下载的临时副本写回远端，并刷新远端列表。</summary>
    public async Task UploadEditedAsync(FileSystemEntry entry)
    {
        if (IsDisposed || entry.IsDirectory) return;
        IFileSystem remote = Remote.FileSystem;
        string normalized = remote.Normalize(entry.FullPath);
        if (!_editCopies.TryGetValue(normalized, out string? tempPath) || !File.Exists(tempPath))
        {
            _workspace.ShowNotice("还没有用「用记事本编辑」打开过这个文件。", isError: true);
            return;
        }
        try
        {
            await remote.PrepareAsync();
            await Task.Run(() =>
            {
                using var source = new FileStream(tempPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using Stream target = remote.OpenWrite(normalized);
                source.CopyTo(target);
                target.Flush();
            });
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            await _workspace.ToUi();
            _workspace.ShowNotice("上传修改后的文件失败：" + error.Message, isError: true);
            return;
        }
        await _workspace.ToUi();
        if (IsDisposed) return;
        _workspace.ShowNotice($"已上传修改后的文件：{entry.Name}");
        _ = Remote.RefreshAsync();
    }

    /// <summary>本地文件用系统默认程序打开（编辑）。</summary>
    public void OpenLocalFile(FileSystemEntry entry)
    {
        try
        {
            Process.Start(new ProcessStartInfo(entry.FullPath) { UseShellExecute = true });
        }
        catch (Exception error) when (error is Win32Exception or IOException or InvalidOperationException)
        {
            _workspace.ShowNotice("打不开：" + error.Message, isError: true);
        }
    }

    // ------------------------------------------------------------ 编辑菜单：复制、粘贴、全选、路径

    /// <summary>全选当前文件栏的列表项。</summary>
    public void SelectAll() => ActivePane.SelectAll();

    /// <summary>复制当前文件栏选中的路径文字到剪贴板，并把文件项记到窗口的剪贴板里供粘贴。</summary>
    public async Task CopySelectedAsync()
    {
        FilePaneState pane = ActivePane;
        var entries = pane.SelectedEntries;
        if (entries.Count == 0)
        {
            _workspace.ShowNotice("先在文件列表里选中要复制的项。");
            return;
        }
        var items = entries.Select(entry => new FileClipboardItem(ActiveSide.Value, entry.FullPath, entry.IsDirectory, entry.Name)).ToList();
        _workspace.FileClipboard = items;
        _workspace.FileClipboardVersion.Value++;
        string text = string.Join(Environment.NewLine, items.Select(item => item.FullPath));
        await _workspace.CopyAsync(text);
        _workspace.ShowNotice($"已复制 {items.Count} 项");
    }

    /// <summary>复制焦点栏当前选中项的路径；没有选中项时复制当前目录。</summary>
    public async Task CopySelectedPathAsync()
    {
        FilePaneState pane = ActivePane;
        var entries = pane.SelectedEntries;
        string text = entries.Count > 0
            ? string.Join(Environment.NewLine, entries.Select(entry => entry.FullPath))
            : pane.Navigator.CurrentPath;
        if (text.Length == 0) return;
        await _workspace.CopyAsync(text);
        _workspace.ShowNotice("已复制路径：" + text.Replace(Environment.NewLine, "、"));
    }

    /// <summary>复制焦点栏当前目录的路径。</summary>
    public async Task CopyFolderPathAsync()
    {
        string path = ActivePane.Navigator.CurrentPath;
        if (path.Length == 0) return;
        await _workspace.CopyAsync(path);
        _workspace.ShowNotice("已复制文件夹路径：" + path);
    }

    /// <summary>粘贴窗口剪贴板里的文件项到焦点栏当前目录。</summary>
    public async Task PasteAsync(CancellationToken cancellationToken = default)
    {
        var items = _workspace.FileClipboard;
        if (items.Count == 0)
        {
            _workspace.ShowNotice("文件剪贴板是空的，先用 Ctrl+C 复制文件。");
            return;
        }
        FileSide targetSide = ActiveSide.Value;
        FilePaneState target = ActivePane;
        if (target.Navigator.CurrentPath.Length == 0) return;
        foreach (var item in items)
        {
            if (item.IsDirectory)
            {
                _workspace.ShowNotice("暂不支持粘贴文件夹：" + item.Name, isError: true);
                continue;
            }
            try
            {
                if (targetSide == FileSide.Local)
                {
                    if (item.Side == FileSide.Remote)
                    {
                        var entry = new FileSystemEntry(item.Name, item.FullPath, false, false, 0, null);
                        await DownloadAsync(entry, cancellationToken);
                    }
                    else
                    {
                        string destination = Path.Combine(target.Navigator.CurrentPath, item.Name);
                        if (File.Exists(destination))
                        {
                            bool overwrite = await _workspace.Dialogs.ShowAsync(new ConfirmDialog
                            {
                                Title = "确认覆盖",
                                Description = $"本地已经存在同名文件：\n{destination}\n\n要覆盖它吗？",
                                YesText = "覆盖",
                                IsDestructive = true,
                            }, cancellationToken);
                            await _workspace.ToUi();
                            if (!overwrite) continue;
                        }
                        File.Copy(item.FullPath, destination, overwrite: true);
                        await _workspace.ToUi();
                        _workspace.ShowNotice($"已粘贴：{item.Name} → {destination}");
                        _ = target.RefreshAsync(cancellationToken);
                    }
                }
                else
                {
                    if (item.Side == FileSide.Local)
                    {
                        var entry = new FileSystemEntry(item.Name, item.FullPath, false, false, new FileInfo(item.FullPath).Length, File.GetLastWriteTimeUtc(item.FullPath));
                        await UploadAsync(entry, cancellationToken);
                    }
                    else
                    {
                        string destination = Remote.FileSystem.Combine(target.Navigator.CurrentPath, item.Name);
                        ITransferChannel? channel = TransferChannel;
                        if (channel is null) { _workspace.ShowNotice("远端还没有连上，不能粘贴文件。", isError: true); continue; }
                        bool exists = await Remote.FileSystem.GetEntryAsync(destination, cancellationToken) is not null;
                        await _workspace.ToUi();
                        if (exists)
                        {
                            bool overwrite = await _workspace.Dialogs.ShowAsync(new ConfirmDialog
                            {
                                Title = "确认覆盖",
                                Description = $"远端已经存在同名文件：\n{destination}\n\n要覆盖它吗？",
                                YesText = "覆盖",
                                IsDestructive = true,
                            }, cancellationToken);
                            await _workspace.ToUi();
                            if (!overwrite) continue;
                        }
                        // 远端到远端：在后台用流复制
                        IFileSystem remote = Remote.FileSystem;
                        await Task.Run(() =>
                        {
                            using Stream input = remote.OpenRead(item.FullPath);
                            using Stream output = remote.OpenWrite(destination);
                            input.CopyTo(output);
                            output.Flush();
                        }, cancellationToken);
                        await _workspace.ToUi();
                        _workspace.ShowNotice($"已粘贴：{item.Name} → {destination}");
                        _ = target.RefreshAsync(cancellationToken);
                    }
                }
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                await _workspace.ToUi();
                _workspace.ShowNotice("粘贴失败：" + error.Message, isError: true);
            }
        }
    }

    static string PathHash(string path) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..12].ToLowerInvariant();

    void OnTransferFinished(TransferTask task)
    {
        if (IsDisposed || task.Status != TransferStatus.Done || task.Skipped) return;
        // 传完的文件列出来：上传刷新远端一栏，下载刷新本地一栏（在界面线程上触发）
        if (task.Direction == TransferDirection.Upload) _ = Remote.RefreshAsync();
        else _ = Local.RefreshAsync();
    }

    void Bump()
    {
        if (Volatile.Read(ref _disposed) == 0) Revision.Value = Revision.Value + 1;
    }

    /// <summary>关掉文件标签：取消还在进行的读取和传输，关掉文件传输通道（共用连接时不影响终端）。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Local.Changed -= Bump;
        Remote.Changed -= Bump;
        Transfer.Finished -= OnTransferFinished;
        _cancellation.Cancel();
        Transfer.Dispose();
        Local.Dispose();
        Remote.Dispose();
        _cancellation.Dispose();
    }
}

/// <summary>
/// 一个文件面板的界面状态：包着 <see cref="FileNavigator"/>，再加上当前选中的项、是否正在读取、路径输入框里的文字和查找过滤。
/// 每次状态变化都触发 <see cref="Changed"/>（在界面线程上）。
/// </summary>
public sealed class FilePaneState : IDisposable
{
    readonly WorkspaceStore _workspace;
    readonly SemaphoreSlim _gate = new(1, 1);
    readonly string? _preferredPath;
    readonly HashSet<string> _selected = new(StringComparer.Ordinal);
    string _filter = "";
    int _disposed;

    public FilePaneState(WorkspaceStore workspace, IFileSystem fileSystem, string? preferredPath)
    {
        _workspace = workspace;
        FileSystem = fileSystem;
        _preferredPath = string.IsNullOrWhiteSpace(preferredPath) ? null : preferredPath!.Trim();
        Navigator = new FileNavigator(fileSystem);
    }

    public IFileSystem FileSystem { get; }

    public FileNavigator Navigator { get; }

    /// <summary>打开时请求的起始目录；没有配置时为空。</summary>
    public string? RequestedPath => _preferredPath;

    /// <summary>请求的起始目录打不开、退回默认起始目录时为真。</summary>
    public bool StartedAtFallback { get; private set; }

    /// <summary>当前选中的那一项的名称（最后选中的项）；没有选中时为空。</summary>
    public string? SelectedName { get; private set; }

    /// <summary>全部选中的名称（多选、全选）。</summary>
    public IReadOnlyCollection<string> SelectedNames => _selected;

    /// <summary>当前选中的条目。</summary>
    public FileSystemEntry? SelectedEntry =>
        SelectedName is null ? null : Navigator.Entries.FirstOrDefault(entry => entry.Name == SelectedName);

    /// <summary>全部选中的条目。</summary>
    public IReadOnlyList<FileSystemEntry> SelectedEntries =>
        _selected.Count == 0 ? [] : Navigator.Entries.Where(entry => _selected.Contains(entry.Name)).ToList();

    public bool IsSelected(string name) => _selected.Contains(name);

    /// <summary>正在读取目录。</summary>
    public bool IsLoading { get; private set; }

    /// <summary>路径输入框里的文字。</summary>
    public string InputPath { get; private set; } = "";

    /// <summary>查找过滤词（文件页顶部查找栏用）；为空时列出全部。</summary>
    public string Filter => _filter;

    /// <summary>过滤后的条目（文件名包含过滤词，忽略大小写）。</summary>
    public IReadOnlyList<FileSystemEntry> VisibleEntries =>
        _filter.Length == 0
            ? Navigator.Entries
            : Navigator.Entries.Where(entry => entry.Name.Contains(_filter, StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>状态变了（路径、列表、选择、读取中、过滤）；在界面线程上触发。</summary>
    public event Action? Changed;

    /// <summary>打开起始目录（会话里配置的起始目录打不开时退回默认起始目录）。</summary>
    public Task<bool> InitializeAsync(CancellationToken cancellationToken = default) => RunAsync(async () =>
    {
        bool result = await Navigator.InitializeAsync(_preferredPath, cancellationToken).ConfigureAwait(false);
        if (Navigator.CurrentPath.Length > 0) InputPath = Navigator.CurrentPath;
        if (_preferredPath is not null && Navigator.CurrentPath.Length > 0)
        {
            string normalized;
            try { normalized = FileSystem.Normalize(_preferredPath); }
            catch (Exception error) when (error is not OutOfMemoryException) { normalized = _preferredPath; }
            StartedAtFallback = !string.Equals(normalized, Navigator.CurrentPath, FileSystem.PathComparison);
        }
        return result;
    }, cancellationToken);

    /// <summary>跳到路径输入框里输入的目录。</summary>
    public Task<bool> NavigateAsync(string path, CancellationToken cancellationToken = default)
    {
        string submitted = (path ?? "").Trim();
        // 输入的文字先放进输入框：读取期间重画界面时不会被旧路径顶回去
        InputPath = submitted;
        return RunAsync(async () =>
        {
            bool ok = await Navigator.NavigateAsync(submitted, cancellationToken).ConfigureAwait(false);
            if (ok)
            {
                InputPath = Navigator.CurrentPath;
                _selected.Clear();
                SelectedName = null;
            }
            return ok;
        }, cancellationToken);
    }

    public Task<bool> GoBackAsync(CancellationToken cancellationToken = default) => NavigateCoreAsync(Navigator.BackAsync, cancellationToken);

    public Task<bool> GoForwardAsync(CancellationToken cancellationToken = default) => NavigateCoreAsync(Navigator.ForwardAsync, cancellationToken);

    public Task<bool> GoUpAsync(CancellationToken cancellationToken = default) => NavigateCoreAsync(Navigator.UpAsync, cancellationToken);

    public Task<bool> RefreshAsync(CancellationToken cancellationToken = default) => RunAsync(() => Navigator.RefreshAsync(cancellationToken), cancellationToken);

    async Task<bool> NavigateCoreAsync(Func<CancellationToken, Task<bool>> navigate, CancellationToken cancellationToken) => await RunAsync(async () =>
    {
        string before = Navigator.CurrentPath;
        bool ok = await navigate(cancellationToken).ConfigureAwait(false);
        if (ok)
        {
            InputPath = Navigator.CurrentPath;
            if (!string.Equals(before, Navigator.CurrentPath, FileSystem.PathComparison))
            {
                _selected.Clear();
                SelectedName = null;
            }
        }
        return ok;
    }, cancellationToken).ConfigureAwait(false);

    /// <summary>双击文件夹：进入这个文件夹（普通文件、符号链接不进入）。</summary>
    public Task OpenAsync(FileSystemEntry entry, CancellationToken cancellationToken = default)
    {
        if (!entry.IsDirectory) return Task.CompletedTask;
        Select(entry.Name);
        return NavigateAsync(FileSystem.Combine(Navigator.CurrentPath, entry.Name), cancellationToken);
    }

    /// <summary>选中列表里的一项（单击）；<paramref name="additive"/> 为真时切换多选。</summary>
    public void Select(string? name, bool additive = false)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (name is null)
        {
            if (_selected.Count == 0 && SelectedName is null) return;
            _selected.Clear();
            SelectedName = null;
            Changed?.Invoke();
            return;
        }
        bool changed;
        if (additive)
        {
            if (!_selected.Remove(name)) _selected.Add(name);
            SelectedName = _selected.Contains(name) ? name : _selected.FirstOrDefault();
            changed = true;
        }
        else
        {
            changed = !string.Equals(SelectedName, name, StringComparison.Ordinal) || _selected.Count != 1 || !_selected.Contains(name);
            _selected.Clear();
            _selected.Add(name);
            SelectedName = name;
        }
        if (changed) Changed?.Invoke();
    }

    /// <summary>全选当前列出的全部条目。</summary>
    public void SelectAll()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        _selected.Clear();
        foreach (var entry in VisibleEntries) _selected.Add(entry.Name);
        SelectedName = VisibleEntries.FirstOrDefault()?.Name;
        Changed?.Invoke();
    }

    /// <summary>清掉选中。</summary>
    public void ClearSelection()
    {
        if (_selected.Count == 0 && SelectedName is null) return;
        _selected.Clear();
        SelectedName = null;
        Changed?.Invoke();
    }

    /// <summary>设置查找过滤词（文件页查找栏用）。</summary>
    public void SetFilter(string? filter)
    {
        string value = (filter ?? "").Trim();
        if (string.Equals(_filter, value, StringComparison.Ordinal)) return;
        _filter = value;
        Changed?.Invoke();
    }

    /// <summary>在当前过滤结果里把选中项移到上/下一项；返回 (当前位置从 0 起, 总数)。</summary>
    public (int Current, int Total) StepSelection(int direction)
    {
        var entries = VisibleEntries;
        if (entries.Count == 0) return (0, 0);
        int index = entries.ToList().FindIndex(entry => string.Equals(entry.Name, SelectedName, StringComparison.Ordinal));
        int next = index < 0
            ? (direction >= 0 ? 0 : entries.Count - 1)
            : ((index + direction) % entries.Count + entries.Count) % entries.Count;
        Select(entries[next].Name);
        return (next + 1, entries.Count);
    }

    /// <summary>当前过滤结果里的位置（1 起）和总数。</summary>
    public (int Current, int Total) FilterPosition()
    {
        var entries = VisibleEntries;
        if (entries.Count == 0) return (0, 0);
        int index = entries.ToList().FindIndex(entry => string.Equals(entry.Name, SelectedName, StringComparison.Ordinal));
        return (index < 0 ? 1 : index + 1, entries.Count);
    }

    async Task<bool> RunAsync(Func<Task<bool>> action, CancellationToken cancellationToken)
    {
        await _workspace.ToUi();
        if (Volatile.Read(ref _disposed) != 0) return false;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _workspace.ToUi();
            if (Volatile.Read(ref _disposed) != 0) return false;
            IsLoading = true;
            Changed?.Invoke();
            try
            {
                return await action().ConfigureAwait(false);
            }
            finally
            {
                await _workspace.ToUi();
                if (Volatile.Read(ref _disposed) == 0)
                {
                    IsLoading = false;
                    var names = Navigator.Entries.Select(entry => entry.Name).ToHashSet(StringComparer.Ordinal);
                    _selected.RemoveWhere(name => !names.Contains(name));
                    if (SelectedName is not null && !names.Contains(SelectedName)) SelectedName = _selected.FirstOrDefault();
                    if (Navigator.CurrentPath.Length > 0 && InputPath.Length == 0) InputPath = Navigator.CurrentPath;
                    Changed?.Invoke();
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { FileSystem.Dispose(); }
        catch (Exception error) when (error is not OutOfMemoryException) { }
    }
}
