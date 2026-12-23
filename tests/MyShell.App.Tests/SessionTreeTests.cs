using MyShell.App.Sessions;
using MyShell.Core.Sessions;

namespace MyShell.App.Tests;

/// <summary>会话管理器的行：分组在前、各自按名称排，折叠的分组不展开，搜索时全部展开并只留匹配的。</summary>
public sealed class SessionTreeTests
{
    static SessionCatalog Catalog(params SessionEntry[] sessions) =>
        new(sessions, sessions.Select(s => s.Folder).Where(f => f.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), []);

    static SessionEntry Entry(string name, string folder = "", string host = "10.0.0.1", string user = "root", string? note = null) =>
        new() { Name = name, Folder = folder, Host = host, UserName = user, Note = note };

    /// <summary>每行缩进两个空格乘以层级，分组的名字加方括号。</summary>
    static string Outline(IReadOnlyList<SessionRow> rows) =>
        string.Join("|", rows.Select(r => new string(' ', r.Depth * 2) + (r.IsFolder ? "[" : "") + r.Name + (r.IsFolder ? "]" : "")));

    [Fact]
    public void 同一层里分组在前_分组和会话各自按名称排()
    {
        // 故意乱序地给：会话树自己排，不依赖传进来的顺序
        var catalog = Catalog(
            Entry("web", "生产/华东"), Entry("zeta", "生产"), Entry("跳板", "办公"),
            Entry("数据库", "生产/华东"), Entry("alpha", ""));

        Assert.Equal(
            "[办公]|  跳板|[生产]|  [华东]|    web|    数据库|  zeta|alpha",
            Outline(SessionTreeBuilder.Build(catalog, "", new HashSet<string>())));
    }

    [Fact]
    public void 折叠的分组不展开_它的下一层也不展开()
    {
        var catalog = Catalog(Entry("web", "生产/华东"), Entry("跳板", "办公"));

        var rows = SessionTreeBuilder.Build(catalog, "", new HashSet<string> { "生产" });

        Assert.Equal("[办公]|  跳板|[生产]", Outline(rows));
        Assert.Equal("生产", rows[^1].Path);
        Assert.Equal("生产", rows[^1].Name);
        Assert.Null(rows[^1].Session);
    }

    [Fact]
    public void 空分组也列出来()
    {
        var catalog = new SessionCatalog([Entry("a", "")], ["空的", "空的外层/空的里层"], []);

        Assert.Equal(
            "[空的]|[空的外层]|  [空的里层]|a",
            Outline(SessionTreeBuilder.Build(catalog, "", new HashSet<string>())));
    }

    [Fact]
    public void 搜索时全部展开_按名称_主机_用户名_说明匹配()
    {
        var catalog = Catalog(
            Entry("web-1", "生产/华东", host: "10.0.1.11", user: "deploy"),
            Entry("web-2", "生产/华东", host: "10.0.1.12", user: "deploy"),
            Entry("数据库", "生产/华北", host: "10.0.2.11", user: "dba", note: "主库"),
            Entry("跳板", "办公", host: "10.9.9.9", user: "ops"));
        var folded = new HashSet<string> { "生产" };

        // 不搜索：折叠照常生效
        Assert.Equal("[办公]|  跳板|[生产]", Outline(SessionTreeBuilder.Build(catalog, "", folded)));
        Assert.Equal("[办公]|  跳板|[生产]|  [华东]|    web-1|    web-2|  [华北]|    数据库", Outline(SessionTreeBuilder.Build(catalog, "", new HashSet<string>())));
        // 搜索：全部展开，只留匹配的会话和它所在的分组
        Assert.Equal("[生产]|  [华东]|    web-2", Outline(SessionTreeBuilder.Build(catalog, "WEB-2", folded)));
        Assert.Equal("[生产]|  [华东]|    web-1|    web-2", Outline(SessionTreeBuilder.Build(catalog, "deploy", folded)));
        Assert.Equal("[生产]|  [华北]|    数据库", Outline(SessionTreeBuilder.Build(catalog, "10.0.2", folded)));
        Assert.Equal("[生产]|  [华北]|    数据库", Outline(SessionTreeBuilder.Build(catalog, "主库", folded)));
        Assert.Empty(SessionTreeBuilder.Build(catalog, "不存在的名字", folded));
    }

    [Fact]
    public void 行里带着会话_分组的行带着分组路径()
    {
        var catalog = Catalog(Entry("web", "生产/华东"));

        var rows = SessionTreeBuilder.Build(catalog, "", new HashSet<string>());

        Assert.Equal(new SessionRow(2, false, "生产/华东", "web", catalog.Sessions[0]), rows[^1]);
        Assert.Equal(new[]
        {
            new SessionRow(0, true, "生产", "生产", null),
            new SessionRow(1, true, "生产/华东", "华东", null),
        }, rows.Take(2));
    }
}
