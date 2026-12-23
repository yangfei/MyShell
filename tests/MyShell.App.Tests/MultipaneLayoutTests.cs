using MyShell.App.Shell;

namespace MyShell.App.Tests;

/// <summary>分屏布局的纯逻辑：窗格数量、布局循环顺序、活动标签与其它标签的窗格分配，以及新建窗口的启动参数。</summary>
public sealed class MultipaneLayoutTests
{
    [Fact]
    public void 布局循环顺序_正向与反向()
    {
        Assert.Equal(LayoutMode.TwoColumns, MultipaneLayout.Next(LayoutMode.Single));
        Assert.Equal(LayoutMode.TwoRows, MultipaneLayout.Next(LayoutMode.TwoColumns));
        Assert.Equal(LayoutMode.FourGrid, MultipaneLayout.Next(LayoutMode.TwoRows));
        Assert.Equal(LayoutMode.Single, MultipaneLayout.Next(LayoutMode.FourGrid));

        Assert.Equal(LayoutMode.FourGrid, MultipaneLayout.Previous(LayoutMode.Single));
        Assert.Equal(LayoutMode.TwoRows, MultipaneLayout.Previous(LayoutMode.FourGrid));
        Assert.Equal(LayoutMode.TwoColumns, MultipaneLayout.Previous(LayoutMode.TwoRows));
        Assert.Equal(LayoutMode.Single, MultipaneLayout.Previous(LayoutMode.TwoColumns));

        Assert.Equal(1, MultipaneLayout.PaneCount(LayoutMode.Single));
        Assert.Equal(2, MultipaneLayout.PaneCount(LayoutMode.TwoColumns));
        Assert.Equal(2, MultipaneLayout.PaneCount(LayoutMode.TwoRows));
        Assert.Equal(4, MultipaneLayout.PaneCount(LayoutMode.FourGrid));
    }

    [Fact]
    public void 窗格分配_活动标签占第一个窗格_其余依次取后面的标签且不重复()
    {
        Assert.Equal<int?>([1], MultipaneLayout.Allocate(LayoutMode.Single, 3, 1).ToArray());
        Assert.Equal<int?>([1, 2], MultipaneLayout.Allocate(LayoutMode.TwoColumns, 3, 1).ToArray());
        // 活动标签在最后一个：下一个窗格绕回最前面的标签
        Assert.Equal<int?>([2, 0], MultipaneLayout.Allocate(LayoutMode.TwoColumns, 3, 2).ToArray());
        // 标签不够时剩下的窗格为空
        Assert.Equal<int?>([1, 0, null, null], MultipaneLayout.Allocate(LayoutMode.FourGrid, 2, 1).ToArray());
        Assert.Equal<int?>([1, 2, 0, null], MultipaneLayout.Allocate(LayoutMode.FourGrid, 3, 1).ToArray());
        // 标签多于窗格：只取包括活动标签在内的前几个，每个标签只出现一次
        Assert.Equal<int?>([0, 1, 2, 3], MultipaneLayout.Allocate(LayoutMode.FourGrid, 5, 0).ToArray());
        var allocation = MultipaneLayout.Allocate(LayoutMode.FourGrid, 3, 2);
        Assert.Equal(2, allocation[0]);
        Assert.Equal(allocation.Count(value => value is not null), allocation.Where(value => value is not null).Distinct().Count());

        // 没有标签；活动下标越界时夹到有效范围
        Assert.Empty(MultipaneLayout.Allocate(LayoutMode.FourGrid, 0, -1));
        Assert.Equal<int?>([2, 0], MultipaneLayout.Allocate(LayoutMode.TwoColumns, 3, 99).ToArray());
        Assert.Equal<int?>([0, 1], MultipaneLayout.Allocate(LayoutMode.TwoColumns, 3, -5).ToArray());
    }

    [Fact]
    public void 新建窗口的启动参数_dotnet启动带dll路径_直接运行程序时不带参数()
    {
        var viaDotnet = WorkspaceStore.BuildNewWindowStartInfo(@"C:\Program Files\dotnet\dotnet.exe", @"D:\project\MyShell\MyShell.dll");
        Assert.Equal(@"C:\Program Files\dotnet\dotnet.exe", viaDotnet.FileName);
        Assert.Equal([@"D:\project\MyShell\MyShell.dll"], viaDotnet.ArgumentList);
        Assert.False(viaDotnet.UseShellExecute);

        var direct = WorkspaceStore.BuildNewWindowStartInfo(@"D:\project\MyShell\MyShell.exe", @"D:\project\MyShell\MyShell.dll");
        Assert.Equal(@"D:\project\MyShell\MyShell.exe", direct.FileName);
        Assert.Empty(direct.ArgumentList);

        // 进程名是 dotnet 但第一个参数不是 dll（比如别的宿主程序）：不乱加参数
        var other = WorkspaceStore.BuildNewWindowStartInfo(@"C:\dotnet.exe", "MyShell.exe");
        Assert.Empty(other.ArgumentList);
    }
}