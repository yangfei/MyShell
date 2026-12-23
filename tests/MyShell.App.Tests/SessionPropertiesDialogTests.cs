using MyShell.App.Dialogs;
using MyShell.Core.Sessions;

namespace MyShell.App.Tests;

/// <summary>会话属性对话框记着被编辑的是哪一个会话：表单里改的是副本，确定之后要按原来的编号写回去。</summary>
public sealed class SessionPropertiesDialogTests
{
    [Fact]
    public void 编辑已有的会话时记住原来的编号_表单里改的是副本()
    {
        var entry = new SessionEntry { Name = "原来的名字", Host = "10.0.0.1", Note = "原来的说明" };

        var dialog = new SessionPropertiesDialog(entry);

        Assert.False(dialog.IsNew);
        Assert.Equal("会话属性", dialog.Title);
        Assert.Equal(entry.Id, dialog.EditedId);
        Assert.NotEqual(entry.Id, dialog.Original.Id);
        dialog.Original.Name = "改过的名字";
        dialog.Original.JumpSessionIds.Add(entry.Id);
        Assert.Equal("原来的名字", entry.Name);
        Assert.Empty(entry.JumpSessionIds);
    }

    [Fact]
    public void 新建时没有原来的编号_放在指定的分组里()
    {
        var dialog = new SessionPropertiesDialog(null, "生产环境");

        Assert.True(dialog.IsNew);
        Assert.Equal("新建会话属性", dialog.Title);
        Assert.Null(dialog.EditedId);
        Assert.Equal("生产环境", dialog.Original.Folder);
        Assert.Equal("", new SessionPropertiesDialog(null).Original.Folder);
    }
}
