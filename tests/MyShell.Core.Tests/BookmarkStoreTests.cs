using MyShell.Core.Config;

namespace MyShell.Core.Tests;

/// <summary>目录书签的存储：文档\MyShell\bookmarks.json 的读写、坏文件处理、默认名字。</summary>
public sealed class BookmarkStoreTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "myshell-bookmarks-" + Guid.NewGuid().ToString("N"));
    readonly string _file;

    public BookmarkStoreTests()
    {
        Directory.CreateDirectory(_root);
        _file = Path.Combine(_root, "bookmarks.json");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    [Fact]
    public void 文件不存在时返回空列表()
    {
        var store = new BookmarkStore(_file);
        Assert.Empty(store.Load());
    }

    [Fact]
    public void 保存再读回_保留名称方向路径_写进bookmarks点json()
    {
        var store = new BookmarkStore(_file);
        store.Save([
            new Bookmark { Name = "本地文档", Side = BookmarkSide.Local, Path = @"C:\Users\me\Documents" },
            new Bookmark { Name = "远端根目录", Side = BookmarkSide.Remote, Path = "/" },
        ]);
        Assert.True(File.Exists(_file));
        string text = File.ReadAllText(_file);
        Assert.Contains("\"side\": \"local\"", text);
        Assert.Contains("\"side\": \"remote\"", text);
        Assert.Contains("\"bookmarks\"", text);

        List<Bookmark> loaded = store.Load();
        Assert.Equal(2, loaded.Count);
        Assert.Equal("本地文档", loaded[0].Name);
        Assert.Equal(BookmarkSide.Local, loaded[0].Side);
        Assert.Equal(@"C:\Users\me\Documents", loaded[0].Path);
        Assert.Equal("远端根目录", loaded[1].Name);
        Assert.Equal(BookmarkSide.Remote, loaded[1].Side);
        Assert.Equal("/", loaded[1].Path);
    }

    [Fact]
    public void 内容坏了时不抛异常_返回空列表()
    {
        File.WriteAllText(_file, "{不是合法的 JSON");
        Assert.Empty(new BookmarkStore(_file).Load());
    }

    [Fact]
    public void 没名字的补默认名字_没路径的跳过()
    {
        File.WriteAllText(_file, """
            {"format":1,"bookmarks":[{"name":"","side":"local","path":""},{"name":"","side":"remote","path":"/docs"}]}
            """);
        List<Bookmark> loaded = new BookmarkStore(_file).Load();
        Bookmark only = Assert.Single(loaded);
        Assert.Equal("docs", only.Name);
        Assert.Equal(BookmarkSide.Remote, only.Side);
        Assert.Equal("/docs", only.Path);
    }

    [Fact]
    public void 没给名字时按路径取名()
    {
        Assert.Equal("Documents", BookmarkStore.SuggestName(BookmarkSide.Local, @"C:\Users\me\Documents\"));
        Assert.Equal(@"D:\", BookmarkStore.SuggestName(BookmarkSide.Local, @"D:\"));
        Assert.Equal("根目录", BookmarkStore.SuggestName(BookmarkSide.Remote, "/"));
        Assert.Equal("docs", BookmarkStore.SuggestName(BookmarkSide.Remote, "/docs/"));
    }
}