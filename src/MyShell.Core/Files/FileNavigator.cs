using Renci.SshNet.Common;

namespace MyShell.Core.Files;

/// <summary>
/// 一个文件面板的目录导航状态：当前目录、列出的内容、后退/前进历史、最近一次错误。
/// 只管导航和排序，不碰界面；界面层照着它的状态画出来。
/// </summary>
public sealed class FileNavigator
{
    readonly IFileSystem _fileSystem;
    readonly List<string> _back = [];
    readonly List<string> _forward = [];

    public FileNavigator(IFileSystem fileSystem)
    {
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
    }

    public IFileSystem FileSystem => _fileSystem;

    /// <summary>当前目录；还没列出过时为空。</summary>
    public string CurrentPath { get; private set; } = "";

    /// <summary>当前目录的内容：文件夹在前，按名称排。</summary>
    public IReadOnlyList<FileSystemEntry> Entries { get; private set; } = [];

    /// <summary>最近一次操作失败的原因；成功时为空。</summary>
    public string? Error { get; private set; }

    /// <summary>能不能后退。</summary>
    public bool CanGoBack => _back.Count > 0;

    /// <summary>能不能前进。</summary>
    public bool CanGoForward => _forward.Count > 0;

    /// <summary>能不能去上级目录（已经在根目录时不能）。</summary>
    public bool CanGoUp
    {
        get
        {
            if (CurrentPath.Length == 0) return false;
            string? parent = _fileSystem.Parent(CurrentPath);
            return parent is not null && !PathsEqual(parent, CurrentPath);
        }
    }

    /// <summary>
    /// 打开起始目录：<paramref name="preferredPath"/> 给了就先试它（会话里配置的起始目录），
    /// 打不开就退回这个文件系统的默认起始目录。
    /// </summary>
    public async Task<bool> InitializeAsync(string? preferredPath = null, CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(preferredPath))
        {
            if (await NavigateAsync(preferredPath.Trim(), recordHistory: false, cancellationToken).ConfigureAwait(false)) return true;
        }
        string fallback;
        try
        {
            fallback = await _fileSystem.GetInitialPathAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Error = "打不开起始目录：" + error.Message;
            return false;
        }
        if (fallback.Length == 0) return false;
        return await NavigateAsync(fallback, recordHistory: false, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>跳到指定目录；成功时把原来的目录记进后退历史，并清空前进历史。</summary>
    public Task<bool> NavigateAsync(string path, CancellationToken cancellationToken = default) =>
        NavigateAsync(path, recordHistory: true, cancellationToken);

    /// <summary>跳到指定目录；<paramref name="recordHistory"/> 为假表示这次跳转不记进后退历史（刷新、起始目录）。</summary>
    public async Task<bool> NavigateAsync(string path, bool recordHistory, CancellationToken cancellationToken = default)
    {
        string normalized;
        try { normalized = _fileSystem.Normalize(path ?? ""); }
        catch (OperationCanceledException) { return false; }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Error = "路径不对：" + error.Message;
            return false;
        }
        if (normalized.Length == 0)
        {
            Error = "路径是空的。";
            return false;
        }
        try
        {
            IReadOnlyList<FileSystemEntry> entries = await LoadAsync(normalized, cancellationToken).ConfigureAwait(false);
            if (recordHistory && CurrentPath.Length > 0 && !PathsEqual(CurrentPath, normalized))
            {
                _back.Add(CurrentPath);
                _forward.Clear();
            }
            CurrentPath = normalized;
            Entries = Sort(entries);
            Error = null;
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Error = Describe(normalized, error);
            return false;
        }
    }

    /// <summary>回到上一个目录。</summary>
    public Task<bool> BackAsync(CancellationToken cancellationToken = default) => StepAsync(_back, _forward, cancellationToken);

    /// <summary>前进到刚才后退离开的那个目录。</summary>
    public Task<bool> ForwardAsync(CancellationToken cancellationToken = default) => StepAsync(_forward, _back, cancellationToken);

    async Task<bool> StepAsync(List<string> from, List<string> to, CancellationToken cancellationToken)
    {
        if (from.Count == 0) return false;
        string target = from[^1];
        string before = CurrentPath;
        try
        {
            IReadOnlyList<FileSystemEntry> entries = await LoadAsync(target, cancellationToken).ConfigureAwait(false);
            from.RemoveAt(from.Count - 1);
            if (before.Length > 0 && !PathsEqual(before, target)) to.Add(before);
            CurrentPath = target;
            Entries = Sort(entries);
            Error = null;
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Error = Describe(target, error);
            return false;
        }
    }

    /// <summary>到上级目录（记进后退历史）。</summary>
    public Task<bool> UpAsync(CancellationToken cancellationToken = default)
    {
        if (CurrentPath.Length == 0) return Task.FromResult(false);
        string? parent = _fileSystem.Parent(CurrentPath);
        if (parent is null || PathsEqual(parent, CurrentPath)) return Task.FromResult(false);
        return NavigateAsync(parent, cancellationToken);
    }

    /// <summary>重新列出当前目录（不记历史）。</summary>
    public Task<bool> RefreshAsync(CancellationToken cancellationToken = default) =>
        CurrentPath.Length == 0 ? Task.FromResult(false) : NavigateAsync(CurrentPath, recordHistory: false, cancellationToken);

    async Task<IReadOnlyList<FileSystemEntry>> LoadAsync(string path, CancellationToken cancellationToken)
    {
        await _fileSystem.PrepareAsync(cancellationToken).ConfigureAwait(false);
        return await _fileSystem.ListAsync(path, cancellationToken).ConfigureAwait(false);
    }

    bool PathsEqual(string left, string right) => string.Equals(left, right, _fileSystem.PathComparison);

    /// <summary>文件夹在前，同类型按名称排（不分大小写；名称只差大小写时再按原文排，保证顺序稳定）。</summary>
    public static IReadOnlyList<FileSystemEntry> Sort(IEnumerable<FileSystemEntry> entries) =>
        entries
            .OrderByDescending(entry => entry.IsDirectory)
            .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.Name, StringComparer.Ordinal)
            .ToList();

    static string Describe(string path, Exception error) => error switch
    {
        UnauthorizedAccessException => $"没有权限访问「{path}」：{error.Message}",
        SftpPermissionDeniedException => $"没有权限访问「{path}」：{error.Message}",
        DirectoryNotFoundException or FileNotFoundException => $"找不到文件夹「{path}」",
        SftpPathNotFoundException => $"找不到文件夹「{path}」",
        _ => $"打不开「{path}」：{error.Message}",
    };
}