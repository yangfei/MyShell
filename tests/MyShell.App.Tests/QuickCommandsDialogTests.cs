using MyShell.App.Dialogs;
using MyShell.Core.Config;

namespace MyShell.App.Tests;

/// <summary>快速命令编辑对话框：改的是 12 项副本，取消没有结果。</summary>
public sealed class QuickCommandsDialogTests
{
    [Fact]
    public void 编辑的是副本_确定之前不影响传入的列表()
    {
        var current = QuickCommandStore.EmptySlots();
        current[0] = new QuickCommand { Name = "原来", Text = "old", SendEnter = true, Enabled = true };
        var dialog = new QuickCommandsDialog(current);

        dialog.Edited[0].Name = "改了";
        dialog.Edited[0].SendEnter = false;

        Assert.Equal("编辑快速命令", dialog.Title);
        Assert.Equal(12, dialog.Edited.Count);
        Assert.Equal("原来", current[0].Name);
        Assert.True(current[0].SendEnter);
    }

    [Fact]
    public async Task 确定后得到真_取消后得到假()
    {
        var dialog = new QuickCommandsDialog(QuickCommandStore.EmptySlots());
        dialog.Submit(true);
        Assert.True(await dialog.Result);

        var cancelled = new QuickCommandsDialog(QuickCommandStore.EmptySlots());
        cancelled.Cancel();
        Assert.False(await cancelled.Result);
    }
}