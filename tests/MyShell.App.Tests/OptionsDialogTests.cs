using MyShell.App.Dialogs;
using MyShell.Core.Config;

namespace MyShell.App.Tests;

/// <summary>选项对话框：改的是设置副本，确定时把副本交出去；原来的设置对象在确定之前不动。</summary>
public sealed class OptionsDialogTests
{
    [Fact]
    public void 编辑的是副本_确定之前不影响原来的设置()
    {
        var settings = new AppSettings { ColorScheme = "XTerm", CopyOnSelect = true };
        settings.Terminal.FontSize = 14;
        var dialog = new OptionsDialog(settings);

        dialog.Edited.ColorScheme = "别的";
        dialog.Edited.Terminal.FontSize = 20;
        dialog.Edited.CopyOnSelect = false;

        Assert.Equal("选项", dialog.Title);
        Assert.False(dialog.IsCompleted);
        Assert.Equal("XTerm", settings.ColorScheme);
        Assert.Equal(14, settings.Terminal.FontSize);
        Assert.True(settings.CopyOnSelect);
    }

    [Fact]
    public void 复制设置时带上托盘开关_改副本不影响原设置()
    {
        var settings = new AppSettings { MinimizeToTray = true, CloseToTray = false };
        var dialog = new OptionsDialog(settings);

        Assert.True(dialog.Edited.MinimizeToTray);
        Assert.False(dialog.Edited.CloseToTray);
        dialog.Edited.MinimizeToTray = false;
        dialog.Edited.CloseToTray = true;

        Assert.True(settings.MinimizeToTray);
        Assert.False(settings.CloseToTray);
    }

    [Fact]
    public async Task 确定之后调用方拿到的是改好的设置()
    {
        var settings = new AppSettings();
        var dialog = new OptionsDialog(settings);
        dialog.Edited.ConfirmOnExit = false;

        dialog.Submit(dialog.Edited);

        AppSettings? result = await dialog.Result;
        Assert.NotNull(result);
        Assert.False(result!.ConfirmOnExit);
        Assert.True(dialog.IsCompleted);
    }

    [Fact]
    public async Task 取消时没有结果()
    {
        var dialog = new OptionsDialog(new AppSettings());
        dialog.Cancel();
        Assert.Null(await dialog.Result);
    }
}