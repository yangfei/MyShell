using MyShell.Core.Config;
using MyShell.Core.Sessions;
using MyShell.TermCore;

namespace MyShell.Core.Tests;

/// <summary>高亮集库：存成 JSON、读回来、改名、删除；坏文件跳过。</summary>
public sealed class HighlightSetStoreTests
{
    [Fact]
    public void 存下来再读回来_规则原样保留()
    {
        using var scratch = new Scratch();
        var store = new HighlightSetStore(scratch.File("HighlightSets"));
        var set = new HighlightSet
        {
            Name = "我的高亮",
            Rules =
            [
                new HighlightRule { Keyword = "ERROR", TextColor = "#ff5555", Bold = true, Description = "错误" },
                new HighlightRule { Keyword = @"\d+\.\d+", UseRegex = true, BackColor = "#ffff00", CaseSensitive = true, Enabled = false },
            ],
        };

        store.Save(set);
        var loaded = store.LoadAll();

        var one = Assert.Single(loaded);
        Assert.Equal("我的高亮", one.Name);
        Assert.Equal(2, one.Rules.Count);
        Assert.Equal("ERROR", one.Rules[0].Keyword);
        Assert.Equal("#ff5555", one.Rules[0].TextColor);
        Assert.True(one.Rules[0].Bold);
        Assert.Equal("错误", one.Rules[0].Description);
        Assert.True(one.Rules[1].UseRegex);
        Assert.Equal("#ffff00", one.Rules[1].BackColor);
        Assert.True(one.Rules[1].CaseSensitive);
        Assert.False(one.Rules[1].Enabled);
    }

    [Fact]
    public void 按名称排序_坏文件跳过_删除后读不到()
    {
        using var scratch = new Scratch();
        string directory = scratch.File("HighlightSets");
        var store = new HighlightSetStore(directory);
        store.Save(new HighlightSet { Name = "乙" });
        store.Save(new HighlightSet { Name = "甲" });
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "坏的.json"), "{ 不是 JSON");

        Assert.Equal(new[] { "乙", "甲" }.OrderBy(n => n, StringComparer.OrdinalIgnoreCase), store.LoadAll().Select(s => s.Name));

        store.Delete("甲");
        Assert.Equal("乙", Assert.Single(store.LoadAll()).Name);
    }

    [Fact]
    public void 文件里的名字以文件名为准()
    {
        using var scratch = new Scratch();
        string directory = scratch.File("HighlightSets");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "按文件名.json"), "{\"name\":\"内部名字\",\"rules\":[]}");
        var store = new HighlightSetStore(directory);

        Assert.Equal("按文件名", Assert.Single(store.LoadAll()).Name);
    }
}