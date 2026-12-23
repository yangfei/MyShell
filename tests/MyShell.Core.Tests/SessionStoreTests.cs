using MyShell.Core.Sessions;

namespace MyShell.Core.Tests;

public class SessionStoreTests
{
    static SessionEntry New(string name, string folder = "", string? id = null) => new() { Name = name, Folder = folder, Id = id ?? SessionEntry.NewId(), Host = "10.0.0.1" };

    [Fact]
    public void 保存后能按分组读出来()
    {
        using var scratch = new Scratch();
        var store = new SessionStore(Path.Combine(scratch.Directory, "Sessions"));
        store.Save(New("乙", "生产/华东"));
        store.Save(New("甲", "生产"));
        store.Save(New("丙"));

        SessionCatalog catalog = store.Load();
        Assert.Equal(new[] { "丙", "甲", "乙" }, catalog.Sessions.Select(s => s.Name));
        Assert.Equal(new[] { "生产", "生产/华东" }, catalog.Folders);
        Assert.Empty(catalog.Problems);
        Assert.True(File.Exists(Path.Combine(store.Root, "生产", "华东", "乙.msh.json")));
    }

    [Fact]
    public void 同一分组重名时加上序号()
    {
        using var scratch = new Scratch();
        var store = new SessionStore(scratch.Directory);
        var first = New("web");
        var second = New("web");
        string path1 = store.Save(first);
        string path2 = store.Save(second);
        Assert.Equal("web.msh.json", Path.GetFileName(path1));
        Assert.Equal("web (2).msh.json", Path.GetFileName(path2));

        // 再保存第一个：还是原来那个文件，不会多出一个 (3)
        first.Note = "改过了";
        Assert.Equal(path1, store.Save(first));
        var third = New("web (2)");
        Assert.Equal("web (2) (2).msh.json", Path.GetFileName(store.Save(third)));

        var sessions = store.Load().Sessions;
        Assert.Equal(3, sessions.Count);
        Assert.Equal("改过了", sessions.Single(s => s.Id == first.Id).Note);
    }

    [Fact]
    public void 改名时文件名跟着改()
    {
        using var scratch = new Scratch();
        var store = new SessionStore(scratch.Directory);
        var session = New("旧名");
        store.Save(session);
        store.Save(New("占用"));

        store.Rename(session, "占用");

        SessionEntry renamed = store.Load().Sessions.Single(s => s.Id == session.Id);
        Assert.Equal("占用", renamed.Name);
        Assert.True(File.Exists(Path.Combine(store.Root, "占用 (2).msh.json")));
        Assert.False(File.Exists(Path.Combine(store.Root, "旧名.msh.json")));
        Assert.Throws<ArgumentException>(() => store.Rename(session, "  "));
    }

    [Fact]
    public void 挪到别的分组后旧分组空了就收掉_特意建的分组留着()
    {
        using var scratch = new Scratch();
        var store = new SessionStore(scratch.Directory);
        store.CreateFolder("空的");
        var session = New("a", "临时");
        store.Save(session);

        store.MoveToFolder(session, "空的");

        Assert.False(Directory.Exists(Path.Combine(store.Root, "临时")));
        SessionCatalog catalog = store.Load();
        Assert.Equal("空的", Assert.Single(catalog.Sessions).Folder);
        Assert.Equal(new[] { "空的" }, catalog.Folders);
    }

    [Fact]
    public void 分组可以重命名和删除_里面的会话跟着走()
    {
        using var scratch = new Scratch();
        var store = new SessionStore(scratch.Directory);
        store.Save(New("a", "甲"));
        store.Save(New("b", "甲/乙"));
        store.CreateFolder("丙");

        store.RenameFolder("甲", "丁");

        SessionCatalog catalog = store.Load();
        Assert.Equal(new[] { "丁", "丁/乙", "丙" }, catalog.Folders);
        Assert.Equal("丁/乙", catalog.Sessions.Single(s => s.Name == "b").Folder);

        store.DeleteFolder("丁");
        catalog = store.Load();
        Assert.Equal(new[] { "丙" }, catalog.Folders);
        Assert.Empty(catalog.Sessions);
        Assert.Throws<ArgumentException>(() => store.DeleteFolder(""));
        store.CreateFolder("x");
        Assert.Throws<IOException>(() => store.RenameFolder("丙", "x"));
    }

    [Fact]
    public void 坏文件不拖累其它会话()
    {
        using var scratch = new Scratch();
        var store = new SessionStore(scratch.Directory);
        store.Save(New("好的"));
        File.WriteAllText(Path.Combine(store.Root, "坏的.msh.json"), "{ 不是 JSON");
        File.WriteAllText(Path.Combine(store.Root, "不是会话.msh.json"), "{\"format\":1}");

        SessionCatalog catalog = store.Load();
        Assert.Single(catalog.Sessions);
        Assert.Equal(2, catalog.Problems.Count);
        Assert.Contains(catalog.Problems, p => Path.GetFileName(p.File) == "坏的.msh.json");
    }

    [Fact]
    public void 编号重复时后者换一个编号()
    {
        using var scratch = new Scratch();
        var store = new SessionStore(scratch.Directory);
        store.Save(New("原件", id: "fixed"));
        File.Copy(Path.Combine(store.Root, "原件.msh.json"), Path.Combine(store.Root, "副本.msh.json"));

        var sessions = store.Load().Sessions;
        Assert.Equal(2, sessions.Count);
        Assert.Equal(2, sessions.Select(s => s.Id).Distinct().Count());
    }

    [Fact]
    public void 分组路径不能跑到根目录外面()
    {
        using var scratch = new Scratch();
        var store = new SessionStore(scratch.Directory);
        Assert.Throws<ArgumentException>(() => store.Save(New("x", "../外面")));
        Assert.Throws<ArgumentException>(() => store.CreateFolder(".."));
        Assert.Throws<ArgumentException>(() => store.Save(New("x", "a/./b")));
    }

    [Fact]
    public void 用户在资源管理器里改过的文件也认得()
    {
        using var scratch = new Scratch();
        var store = new SessionStore(scratch.Directory);
        var session = New("原名");
        string original = store.Save(session);
        // 库不知道的情况下：文件被改名、又被挪进了新分组
        Directory.CreateDirectory(Path.Combine(store.Root, "新组"));
        string moved = Path.Combine(store.Root, "新组", "新名.msh.json");
        File.Move(original, moved);

        session.Name = "新名";
        session.Folder = "新组";
        string saved = store.Save(session);

        Assert.Equal(moved, saved);   // 认出是同一个会话，原地覆盖，不留旧文件
        Assert.Single(Directory.GetFiles(store.Root, "*.json", SearchOption.AllDirectories));
        Assert.Single(store.Load().Sessions);
    }

    [Fact]
    public void 复制会话时内容各份独立()
    {
        var source = New("a");
        source.JumpSessionIds.Add("j");
        source.Terminal.ColorScheme = "X";

        SessionEntry copy = source.Clone();
        copy.JumpSessionIds.Add("k");
        copy.Terminal.ColorScheme = "Y";

        Assert.Single(source.JumpSessionIds);
        Assert.Equal("X", source.Terminal.ColorScheme);
        Assert.NotEqual(source.Id, copy.Id);
    }
}
