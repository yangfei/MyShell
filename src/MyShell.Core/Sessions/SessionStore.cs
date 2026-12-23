using System.Text;
using MyShell.Core.Security;

namespace MyShell.Core.Sessions;

/// <summary>读会话库时遇到的问题：某个文件读不出来。其余会话照常读出。</summary>
public sealed record SessionProblem(string File, string Message);

/// <summary>一次读出的全部会话。</summary>
public sealed record SessionCatalog(IReadOnlyList<SessionEntry> Sessions, IReadOnlyList<string> Folders, IReadOnlyList<SessionProblem> Problems);

/// <summary>
/// 会话库：一个根目录，里面的子目录就是分组，每个会话一个文件。
/// 用户建的分组里放一个 <c>.group</c> 标记文件，这样会话挪走后分组也还在；目录结构可以直接看、直接备份。
/// 读写都在进程内串行化。
/// </summary>
public sealed class SessionStore
{
    /// <summary>标记「这个分组是用户建的」的文件名。</summary>
    public const string GroupMarker = ".group";

    readonly object _gate = new();
    readonly Dictionary<string, string> _filesById = new(StringComparer.Ordinal);   // 编号 → 文件路径（缓存，找不到时重扫）

    public SessionStore(string rootDirectory)
    {
        Root = Path.GetFullPath(rootDirectory);
    }

    public string Root { get; }

    /// <summary>读出全部会话与分组（含空分组）。坏文件不丢，记在 <see cref="SessionCatalog.Problems"/> 里。</summary>
    public SessionCatalog Load()
    {
        lock (_gate)
        {
            var sessions = new List<SessionEntry>();
            var problems = new List<SessionProblem>();
            var folders = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            _filesById.Clear();
            foreach (string directory in Directories())
            {
                string folder = ToFolder(directory);
                if (folder.Length > 0) folders.Add(folder);
            }
            foreach (string file in Files())
            {
                string folder = ToFolder(Path.GetDirectoryName(file)!);
                try
                {
                    var session = SessionFile.Read(file);
                    if (string.IsNullOrEmpty(session.Name)) session.Name = Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(file));
                    session.Folder = folder;
                    // 同一个编号出现两次（用户手工复制了文件）：给后出现的换一个，免得跳板机引用错乱
                    if (!_filesById.TryAdd(session.Id, file)) session.Id = SessionEntry.NewId();
                    sessions.Add(session);
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    problems.Add(new SessionProblem(file, error.Message));
                }
            }
            static int Compare(SessionEntry a, SessionEntry b)
            {
                int byFolder = string.Compare(a.Folder, b.Folder, StringComparison.OrdinalIgnoreCase);
                return byFolder != 0 ? byFolder : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            }
            sessions.Sort(Compare);
            return new SessionCatalog(sessions, folders.ToList(), problems);
        }
    }

    /// <summary>新建或更新一个会话（按编号找到已有文件就覆盖它），返回文件路径。</summary>
    public string Save(SessionEntry session)
    {
        lock (_gate)
        {
            session.Folder = CleanFolder(session.Folder);
            string? existing = FindFile(session.Id);
            // 已有文件就在这个分组里、名字也对得上：原地覆盖；否则换个位置或名字（重名时加序号）
            string path = existing is { } file
                          && string.Equals(Path.GetDirectoryName(file), FolderPath(session.Folder), StringComparison.OrdinalIgnoreCase)
                          && IsSameName(file, session.Name)
                ? file
                : UniquePath(session.Folder, session.Name, session.Id);
            if (existing is { } old && !string.Equals(old, path, StringComparison.OrdinalIgnoreCase)) File.Delete(old);
            SessionFile.Write(path, session);
            _filesById[session.Id] = path;
            return path;
        }
    }

    public void Delete(SessionEntry session)
    {
        lock (_gate)
        {
            if (FindFile(session.Id) is { } file) File.Delete(file);
            _filesById.Remove(session.Id);
        }
    }

    /// <summary>把会话移到另一个分组（空字符串表示根）。</summary>
    public void MoveToFolder(SessionEntry session, string folder)
    {
        lock (_gate)
        {
            folder = CleanFolder(folder);
            if (FindFile(session.Id) is not { } file) { session.Folder = folder; Save(session); return; }
            string oldFolder = ToFolder(Path.GetDirectoryName(file)!);
            if (oldFolder == folder) return;
            string target = UniquePath(folder, session.Name, session.Id);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(file, target);
            _filesById[session.Id] = target;
            TidyEmptyGroups(oldFolder);
            session.Folder = folder;
        }
    }

    /// <summary>改会话名（文件名跟着改）。</summary>
    public void Rename(SessionEntry session, string newName)
    {
        lock (_gate)
        {
            newName = newName.Trim();
            if (newName.Length == 0) throw new ArgumentException("名称不能为空", nameof(newName));
            if (FindFile(session.Id) is not { } file) { session.Name = newName; Save(session); return; }
            if (!IsSameName(file, newName))
            {
                string target = UniquePath(ToFolder(Path.GetDirectoryName(file)!), newName, session.Id);
                File.Move(file, target);
                file = target;
                _filesById[session.Id] = file;
            }
            session.Name = newName;
            SessionFile.Write(file, session);
        }
    }

    /// <summary>
    /// 把全部会话里的密码与私钥口令从旧保护方案换成新保护方案。
    /// 先把所有密文用旧方案解开验证一遍，全部能解开才开始写；任何一个解不开就抛 <see cref="InvalidDataException"/>，一个文件都不改。
    /// 写回过程中出错时把已经改过的文件恢复原样。返回改写过的会话数。
    /// </summary>
    public int ReencryptSecrets(ISecretProtector oldProtector, ISecretProtector newProtector)
    {
        lock (_gate)
        {
            var catalog = Load();
            if (catalog.Problems.Count > 0)
                throw new InvalidDataException("有会话文件读不出来，不能更换密码保护方式：" + catalog.Problems[0].Message);

            var plans = new List<(SessionEntry Entry, string Path, byte[] Backup, Secret Password, Secret Passphrase)>();
            foreach (SessionEntry session in catalog.Sessions)
            {
                Secret password = ReencryptSecret(session.Password, oldProtector, newProtector, session, "密码");
                Secret passphrase = ReencryptSecret(session.KeyPassphrase, oldProtector, newProtector, session, "私钥口令");
                if (password == session.Password && passphrase == session.KeyPassphrase) continue;
                if (!_filesById.TryGetValue(session.Id, out string? path) || !File.Exists(path))
                    throw new InvalidDataException("找不到会话文件：" + session.Name);
                plans.Add((session, path, File.ReadAllBytes(path), password, passphrase));
            }

            var written = new List<(string Path, byte[] Backup)>();
            try
            {
                foreach (var plan in plans)
                {
                    plan.Entry.Password = plan.Password;
                    plan.Entry.KeyPassphrase = plan.Passphrase;
                    SessionFile.Write(plan.Path, plan.Entry);
                    written.Add((plan.Path, plan.Backup));
                }
            }
            catch
            {
                foreach (var item in written)
                {
                    try { File.WriteAllBytes(item.Path, item.Backup); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
                throw;
            }
            return written.Count;

            static Secret ReencryptSecret(Secret secret, ISecretProtector oldProtector, ISecretProtector newProtector, SessionEntry session, string what)
            {
                if (secret.IsEmpty) return secret;
                string? plain = oldProtector.Unprotect(secret);
                if (plain is null) throw new InvalidDataException($"会话「{session.Name}」的{what}解不开，无法更换密码保护方式");
                return newProtector.Protect(plain);
            }
        }
    }

    /// <summary>建一个（可以是空的）分组。</summary>
    public void CreateFolder(string folder)
    {
        lock (_gate)
        {
            string path = FolderPath(CleanFolder(folder));
            Directory.CreateDirectory(path);
            File.WriteAllText(Path.Combine(path, GroupMarker), "");
        }
    }

    /// <summary>删掉一个分组连同里面的全部会话。</summary>
    public void DeleteFolder(string folder)
    {
        lock (_gate)
        {
            folder = CleanFolder(folder);
            if (folder.Length == 0) throw new ArgumentException("不能删除根分组", nameof(folder));
            Directory.Delete(FolderPath(folder), recursive: true);
            foreach (var pair in _filesById.Where(p => ToFolder(Path.GetDirectoryName(p.Value)!) == folder).ToList()) _filesById.Remove(pair.Key);
        }
    }

    /// <summary>分组名改成别的；里面的会话跟着挪。</summary>
    public void RenameFolder(string folder, string newName)
    {
        lock (_gate)
        {
            folder = CleanFolder(folder);
            if (folder.Length == 0) throw new ArgumentException("不能重命名根分组", nameof(folder));
            newName = newName.Trim().Trim('/');
            if (newName.Length == 0 || newName.Contains('/')) throw new ArgumentException("新的分组名不能为空，也不能带斜线", nameof(newName));
            string parent = Parent(folder);
            string target = parent.Length > 0 ? parent + "/" + newName : newName;
            if (target == folder) return;
            if (Directory.Exists(FolderPath(target))) throw new IOException("已经有叫「" + target + "」的分组");
            Directory.CreateDirectory(FolderPath(parent));
            Directory.Move(FolderPath(folder), FolderPath(target));
            foreach (var key in _filesById.Keys.ToList())
            {
                string old = ToFolder(Path.GetDirectoryName(_filesById[key])!);
                if (old == folder || old.StartsWith(folder + "/", StringComparison.Ordinal))
                    _filesById[key] = Path.Combine(FolderPath(target), Path.GetRelativePath(FolderPath(folder), _filesById[key]));
            }
        }
    }

    // ------------------------------------------------------------ 内部

    IEnumerable<string> Directories()
    {
        if (!Directory.Exists(Root)) yield break;
        foreach (string directory in Directory.EnumerateDirectories(Root, "*", SearchOption.AllDirectories))
            if (!IsHidden(ToFolder(directory))) yield return directory;
    }

    IEnumerable<string> Files()
    {
        if (!Directory.Exists(Root)) yield break;
        foreach (string file in Directory.EnumerateFiles(Root, "*" + SessionFile.Extension, SearchOption.AllDirectories))
            if (!IsHidden(ToFolder(Path.GetDirectoryName(file)!))) yield return file;
    }

    /// <summary>磁盘路径 → 分组路径（各层用斜线分隔；根目录对应空字符串）。</summary>
    string ToFolder(string directory)
    {
        string relative = Path.GetRelativePath(Root, directory);
        return relative == "." ? "" : relative.Replace(Path.DirectorySeparatorChar, '/');
    }

    /// <summary>分组路径 → 磁盘目录。</summary>
    string FolderPath(string folder)
    {
        var full = Root;
        foreach (string part in folder.Split('/', StringSplitOptions.RemoveEmptyEntries)) full = Path.Combine(full, part);
        return full;
    }

    /// <summary>规范分组路径：去掉首尾与重复的斜线；不允许「..」跑到根目录外面。</summary>
    static string CleanFolder(string folder)
    {
        var parts = folder.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(part => part is "." or "..")) throw new ArgumentException("分组路径不能包含「..」：" + folder, nameof(folder));
        return string.Join('/', parts.Select(part => part.Trim()));
    }

    static string Parent(string folder)
    {
        int at = folder.LastIndexOf('/');
        return at < 0 ? "" : folder[..at];
    }

    static bool IsHidden(string folder) => folder.Split('/').Any(part => part.StartsWith('.'));

    /// <summary>按编号找会话文件：先查缓存，缓存里没有就重扫一遍（用户可能在资源管理器里动过文件）。</summary>
    string? FindFile(string id)
    {
        if (_filesById.TryGetValue(id, out string? cached) && File.Exists(cached)) return cached;
        _filesById.Remove(id);
        foreach (string file in Files())
        {
            try
            {
                if (SessionFile.Read(file).Id == id && !_filesById.ContainsKey(id))
                {
                    _filesById[id] = file;
                }
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { }
        }
        return _filesById.TryGetValue(id, out cached) ? cached : null;
    }

    /// <summary>文件名对应的会话名是否就是 <paramref name="name"/>。</summary>
    static bool IsSameName(string file, string name) =>
        string.Equals(Path.GetFileName(file), SessionFile.FileNameFor(name), StringComparison.OrdinalIgnoreCase);

    /// <summary>这个分组里还没有被占用的文件名：重名时加上「(2)」「(3)」。</summary>
    string UniquePath(string folder, string name, string id)
    {
        Directory.CreateDirectory(FolderPath(folder));
        string candidate = Path.Combine(FolderPath(folder), SessionFile.FileNameFor(name));
        for (int n = 2; File.Exists(candidate) && !OwnedBy(candidate, id); n++)
            candidate = Path.Combine(FolderPath(folder), SessionFile.FileNameFor($"{name} ({n})"));
        return candidate;
    }

    /// <summary>这个文件是不是这个编号的会话。</summary>
    bool OwnedBy(string file, string id)
    {
        try { return SessionFile.Read(file).Id == id; }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>会话挪走之后，把因此空掉的分组收掉（留着标记文件的说明是用户特意建的，不收）。</summary>
    void TidyEmptyGroups(string folder)
    {
        for (string current = folder; current.Length > 0; current = Parent(current))
        {
            string path = FolderPath(current);
            if (!Directory.Exists(path) || Directory.EnumerateFileSystemEntries(path).Any(entry => Path.GetFileName(entry) != GroupMarker)) break;
            Directory.Delete(path);
        }
    }
}
