using MyShell.Core.Config;

namespace MyShell.Core.Tests;

/// <summary>快速命令存储：固定 12 项、默认空位、存读往返、坏文件与数目不对时的整理。</summary>
public sealed class QuickCommandStoreTests
{
    [Fact]
    public void 文件不存在时返回_12_个空位()
    {
        using var scratch = new Scratch();
        var store = new QuickCommandStore(scratch.File("quick_commands.json"));

        var slots = store.Load();

        Assert.Equal(12, slots.Count);
        Assert.All(slots, slot =>
        {
            Assert.Equal("", slot.Name);
            Assert.Equal("", slot.Text);
            Assert.True(slot.IsEmpty);
            Assert.True(slot.SendEnter);
            Assert.True(slot.Enabled);
        });
    }

    [Fact]
    public void 存下来再读回来_名称文字回车与启用原样保留()
    {
        using var scratch = new Scratch();
        var store = new QuickCommandStore(scratch.File("quick_commands.json"));
        var slots = QuickCommandStore.EmptySlots();
        slots[0] = new QuickCommand { Name = "查看日志", Text = "tail -f /var/log/syslog", SendEnter = true, Enabled = true };
        slots[11] = new QuickCommand { Name = "多行", Text = "echo 一\necho 二", SendEnter = false, Enabled = false };

        store.Save(slots);
        var loaded = store.Load();

        Assert.Equal(12, loaded.Count);
        Assert.Equal("查看日志", loaded[0].Name);
        Assert.Equal("tail -f /var/log/syslog", loaded[0].Text);
        Assert.True(loaded[0].SendEnter);
        Assert.True(loaded[0].Enabled);
        Assert.Equal("多行", loaded[11].Name);
        Assert.Equal("echo 一\necho 二", loaded[11].Text);
        Assert.False(loaded[11].SendEnter);
        Assert.False(loaded[11].Enabled);
        Assert.True(loaded[5].IsEmpty);
    }

    [Fact]
    public void 少于_12_项时补空位_多于_12_项时截掉()
    {
        using var scratch = new Scratch();
        var store = new QuickCommandStore(scratch.File("quick_commands.json"));

        store.Save([new QuickCommand { Name = "一", Text = "one" }, new QuickCommand { Name = "二", Text = "two" }]);
        var shortLoaded = store.Load();
        Assert.Equal(12, shortLoaded.Count);
        Assert.Equal("一", shortLoaded[0].Name);
        Assert.Equal("二", shortLoaded[1].Name);
        Assert.True(shortLoaded[2].IsEmpty);

        var many = new List<QuickCommand>();
        for (int i = 1; i <= 20; i++) many.Add(new QuickCommand { Name = "命令" + i, Text = "cmd " + i });
        store.Save(many);
        var longLoaded = store.Load();
        Assert.Equal(12, longLoaded.Count);
        Assert.Equal("命令12", longLoaded[11].Name);
        Assert.DoesNotContain(longLoaded, command => command.Name == "命令13");
    }

    [Fact]
    public void 坏文件不抛异常_返回_12_个空位()
    {
        using var scratch = new Scratch();
        string path = scratch.File("quick_commands.json");
        File.WriteAllText(path, "{ 不是 JSON");
        var store = new QuickCommandStore(path);

        var slots = store.Load();

        Assert.Equal(12, slots.Count);
        Assert.All(slots, slot => Assert.True(slot.IsEmpty));
        Assert.True(File.Exists(path));   // 坏文件留着，不删掉
    }

    [Fact]
    public void 整理时复制副本_改整理后的项不影响原来的()
    {
        var original = QuickCommandStore.EmptySlots();
        original[0].Name = "原来";
        original[0].Text = "old";

        var normalized = QuickCommandStore.Normalize(original);
        normalized[0].Name = "改了";

        Assert.Equal("原来", original[0].Name);
        Assert.Equal(12, normalized.Count);
    }

    [Fact]
    public void 默认路径在文档目录的_MyShell_下面()
    {
        var paths = new AppPaths(@"C:\Users\me\Documents\MyShell", @"C:\Users\me\AppData\Local\MyShell");

        Assert.Equal(@"C:\Users\me\Documents\MyShell\quick_commands.json", paths.QuickCommands);
    }
}