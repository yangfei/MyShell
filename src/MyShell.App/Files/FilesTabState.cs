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

/// <summary>
/// 一个文件标签的全部状态：左边本地、右边远端两个文件面板，外加一个「变了就重画」的版本号。
/// 文件浏览器本身的状态在 <see cref="FilePaneState"/> 和它包着的 <see cref="FileNavigator"/> 里，界面组件只照着画。
/// </summary>
public sealed class FilesTabState : IDisposable
{
    readonly CancellationTokenSource _cancellation = new();
    int _disposed;

    /// <summary>给一个终端标签建文件状态：左边是本地磁盘，右边用终端那条安全外壳协议连接开文件传输通道。</summary>
    public FilesTabState(WorkspaceStore workspace, SessionEntry entry, SshConnection connection)
        : this(workspace, entry, new SftpFileSystem(connection))
    {
    }

    /// <summary>给一个会话建文件状态：左边是本地磁盘，右边是给定的远端文件系统（FTP / FTPS 等）。</summary>
    public FilesTabState(WorkspaceStore workspace, SessionEntry entry, IFileSystem remote)
        : this(workspace, entry.LocalDirectory, entry.RemoteDirectory, new LocalFileSystem(), remote)
    {
    }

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

    /// <summary>复用的是哪个终端标签的连接（「在终端中打开」把命令发给它）；独立 FTP 文件标签或测试用文件状态为空。</summary>
    public WorkspaceTab? SourceTab { get; set; }

    readonly Dictionary<string, string> _editCopies = new(StringComparer.Ordinal);
    readonly string _editDirectory = Path.Combine(Path.GetTempPath(), "MyShell", "Edit");

    /// <summary>传输通道（取远端文件系统的）；远端通道还没打开时为空。</summary>
    public ITransferChannel? TransferChannel =>
        Remote.FileSystem is ITransferChannelProvider provider ? provider.TransferChannel : null;

    /// <summary>本地一栏选中的是普通文件、远端已连上时可以上传（「上传 →」按钮是否可用）。</summary>
    public bool CanUpload =>
        !IsDisposed && Local.SelectedEntry is { IsDirectory: false } && Remote.Navigator.CurrentPath.Length > 0 && TransferChannel is not null;

    /// <summary>远端一栏选中的是普通文件、本地有当前目录时可以下载（「← 下载」按钮是否可用）。</summary>
    public bool CanDownload =>
        !IsDisposed && Remote.SelectedEntry is { IsDirectory: false } && Local.Navigator.CurrentPath.Length > 0 && TransferChannel is not null;

    /// <summary>路径、列表、选择变一次就加一；界面组件读它，变了就重画。</summary>
    public State<int> Revision { get; } = new(0);

    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    /// <summary>两边的起始目录同时开始读取。</summary>
    public async Task InitializeAsync()
    {
        try
        {
            await Task.WhenAll(Local.InitializeAsync(_cancellation.Token), Remote.InitializeAsync(_cancellation.Token));
        }
        catch (Exception error) when (error is not OutOfMemoryException) { }
    }

    /// <summary>把本地当前选中的文件上传到远端当前目录；返回任务编号，没有选中文件时提示并返回空。</summary>
    public string? UploadSelected()
    {
        if (Local.SelectedEntry is not { } entry || entry.IsDirectory)
        {
            _workspace.ShowNotice("先在本地一栏选中一个文件，再点「上传」。", isError: true);
            return null;
        }
        return Upload(entry);
    }

    /// <summary>把本地列表里的一项上传到远端当前目录；返回任务编号。</summary>
    public string? Upload(FileSystemEntry entry)
    {
        if (entry.IsDirectory || IsDisposed) return null;
        ITransferChannel? channel = TransferChannel;
        if (channel is null || Remote.Navigator.CurrentPath.Length == 0)
        {
            _workspace.ShowNotice("远端还没有连上，不能上传文件。", isError: true);
            return null;
        }
        Local.Select(entry.Name);
        string remotePath = Remote.FileSystem.Combine(Remote.Navigator.CurrentPath, entry.Name);
        Transfer.Expanded.Value = true;
        string id = Transfer.EnqueueUpload(channel, entry.FullPath, remotePath);
        _workspace.ShowNotice($"开始上传：{entry.Name} → {remotePath}");
        return id;
    }

    /// <summary>把远端当前选中的文件下载到本地当前目录；返回任务编号，没有选中文件时提示并返回空。</summary>
    public string? DownloadSelected()
    {
        if (Remote.SelectedEntry is not { } entry || entry.IsDirectory)
        {
            _workspace.ShowNotice("先在远端一栏选中一个文件，再点「下载」。", isError: true);
            return null;
        }
        return Download(entry);
    }

    /// <summary>把远端列表里的一项下载到本地当前目录；返回任务编号。</summary>
    public string? Download(FileSystemEntry entry)
    {
        if (entry.IsDirectory || IsDisposed) return null;
        ITransferChannel? channel = TransferChannel;
        if (channel is null || Local.Navigator.CurrentPath.Length == 0)
        {
            _workspace.ShowNotice("没有可用的文件传输通道，不能下载文件。", isError: true);
            return null;
        }
        Remote.Select(entry.Name);
        string localPath = Local.FileSystem.Combine(Local.Navigator.CurrentPath, entry.Name);
        Transfer.Expanded.Value = true;
        string id = Transfer.EnqueueDownload(channel, localPath, entry.FullPath);
        _workspace.ShowNotice($"开始下载：{entry.Name} → {localPath}");
        return id;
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

    /// <summary>在终端中打开：把 cd 命令（加回车）发给复用的那个终端标签的会话；没有对应终端时提示。</summary>
    public void OpenInTerminal(string remotePath)
    {
        WorkspaceTab? source = SourceTab;
        ITerminalConnectionHost? connection = source?.Connection;
        if (source is null || connection is null || source.State.Value != ConnectionState.Connected)
        {
            _workspace.ShowNotice("这个文件标签没有对应的终端会话，不能发送 cd 命令。", isError: true);
            return;
        }
        string normalized = Remote.FileSystem.Normalize(remotePath);
        string escaped = normalized.Replace("'", "'\\''");
        string command = $"cd '{escaped}'";
        connection.Session.Send(command + "\r");
        _workspace.ShowNotice($"已在终端中执行：{command}");
    }

    /// <summary>有没有用「用记事本编辑」下载过这个远端文件的临时副本。</summary>
    public bool HasEditedCopy(FileSystemEntry entry) => _editCopies.ContainsKey(Remote.FileSystem.Normalize(entry.FullPath));

    /// <summary>
    /// 用记事本编辑(E)：把远端文件下载到临时目录，再用系统默认程序打开。
    /// 改完后在右键菜单点「上传已修改的文件」写回远端。
    /// </summary>
    public async Task OpenForEditAsync(FileSystemEntry entry)
    {
        if (IsDisposed || entry.IsDirectory) return;
        string? tempPath = await DownloadForEditAsync(entry);
        if (tempPath is null) return;
        try
        {
            Process.Start(new ProcessStartInfo(tempPath) { UseShellExecute = true });
            _workspace.ShowNotice($"已用默认程序打开：{entry.Name}；改完后在右键菜单点「上传已修改的文件」。");
        }
        catch (Exception error) when (error is Win32Exception or IOException or InvalidOperationException)
        {
            _workspace.ShowNotice("打不开编辑器：" + error.Message, isError: true);
        }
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

    /// <summary>本地文件用系统默认程序打开（记事本等）。</summary>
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
/// 一个文件面板的界面状态：包着 <see cref="FileNavigator"/>，再加上当前选中的项、是否正在读取、路径输入框里的文字。
/// 每次状态变化都触发 <see cref="Changed"/>（在界面线程上）。
/// </summary>
public sealed class FilePaneState : IDisposable
{
    readonly WorkspaceStore _workspace;
    readonly SemaphoreSlim _gate = new(1, 1);
    readonly string? _preferredPath;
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

    /// <summary>当前选中的那一项的名称；没有选中时为空。</summary>
    public string? SelectedName { get; private set; }

    /// <summary>正在读取目录。</summary>
    public bool IsLoading { get; private set; }

    /// <summary>路径输入框里的文字。</summary>
    public string InputPath { get; private set; } = "";

    /// <summary>状态变了（路径、列表、选择、读取中）；在界面线程上触发。</summary>
    public event Action? Changed;

    public FileSystemEntry? SelectedEntry =>
        SelectedName is null ? null : Navigator.Entries.FirstOrDefault(entry => entry.Name == SelectedName);

    /// <summary>打开起始目录（会话里配置的起始目录打不开时退回默认起始目录）。</summary>
    public Task<bool> InitializeAsync(CancellationToken cancellationToken = default) => RunAsync(async () =>
    {
        bool ok = await Navigator.InitializeAsync(_preferredPath, cancellationToken).ConfigureAwait(false);
        if (Navigator.CurrentPath.Length > 0) InputPath = Navigator.CurrentPath;
        return ok;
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
            if (!string.Equals(before, Navigator.CurrentPath, FileSystem.PathComparison)) SelectedName = null;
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

    /// <summary>选中列表里的一项（单击）。</summary>
    public void Select(string? name)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (string.Equals(SelectedName, name, StringComparison.Ordinal)) return;
        SelectedName = name;
        Changed?.Invoke();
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
                    if (SelectedName is not null && Navigator.Entries.All(entry => !string.Equals(entry.Name, SelectedName, StringComparison.Ordinal)))
                        SelectedName = null;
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