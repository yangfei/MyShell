using MyShell.Core.Sessions;

namespace MyShell.App.Sessions;

/// <summary>会话管理器里的一行：一个分组，或者一个会话。</summary>
/// <param name="Depth">层级，0 是最外层。</param>
/// <param name="Path">所在分组（斜线分隔，空字符串是最外层）。</param>
public sealed record SessionRow(int Depth, bool IsFolder, string Path, string Name, SessionEntry? Session);

/// <summary>把会话库的目录排成会话管理器里的行。</summary>
public static class SessionTreeBuilder
{
    sealed class Folder(string path, string name)
    {
        public string Path { get; } = path;
        public string Name { get; } = name;
        public SortedDictionary<string, Folder> Folders { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<SessionEntry> Sessions { get; } = [];
    }

    /// <summary>
    /// 分组和会话各自按名称排，同一层里分组在前；名称的比较方式与会话库一致。
    /// 搜索时只留名称、主机、用户名或说明里含关键字的会话，它们所在的分组全部展开，别的分组不列出来。
    /// </summary>
    public static IReadOnlyList<SessionRow> Build(SessionCatalog catalog, string? filter, IReadOnlySet<string> collapsed)
    {
        bool searching = filter is { Length: > 0 };
        var known = new Dictionary<string, Folder>(StringComparer.OrdinalIgnoreCase) { [""] = new("", "") };
        // 搜索时只留匹配的会话所在的路径：空分组不用列出来挡眼
        if (!searching)
            foreach (string path in catalog.Folders) Ensure(known, path);

        var root = known[""];
        foreach (var session in catalog.Sessions)
        {
            if (searching && !Matches(session, filter!)) continue;
            (session.Folder.Length > 0 ? Ensure(known, session.Folder) : root).Sessions.Add(session);
        }

        var rows = new List<SessionRow>();
        Walk(root, 0);
        return rows;

        void Walk(Folder folder, int depth)
        {
            // 搜索的时候全部展开；否则按用户的折叠状态
            foreach (var child in folder.Folders.Values)
            {
                rows.Add(new SessionRow(depth, true, child.Path, child.Name, null));
                if (searching || !collapsed.Contains(child.Path)) Walk(child, depth + 1);
            }
            // 分组已经按名称排好了；会话也按名称排（与会话库同一个比法），不依赖传进来的顺序
            foreach (var session in folder.Sessions.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
                rows.Add(new SessionRow(depth, false, folder.Path, session.Name, session));
        }
    }

    /// <summary>按斜线一级一级地找到（没有就建出）这个分组。</summary>
    static Folder Ensure(Dictionary<string, Folder> known, string path)
    {
        var current = known[""];
        int start = 0;
        while (start < path.Length)
        {
            int slash = path.IndexOf('/', start);
            string name = slash < 0 ? path[start..] : path[start..slash];
            string full = slash < 0 ? path : path[..slash];
            if (name.Length > 0)
            {
                if (!known.TryGetValue(full, out var child))
                {
                    child = new Folder(full, name);
                    known[full] = child;
                    current.Folders[name] = child;
                }
                current = child;
            }
            if (slash < 0) break;
            start = slash + 1;
        }
        return current;
    }

    static bool Matches(SessionEntry session, string filter) =>
        session.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
        session.Host.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
        session.UserName.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
        (session.Note ?? "").Contains(filter, StringComparison.OrdinalIgnoreCase);
}
