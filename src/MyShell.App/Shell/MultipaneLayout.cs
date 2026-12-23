namespace MyShell.App.Shell;

/// <summary>主窗口内容区分屏布局的方式。</summary>
public enum LayoutMode
{
    /// <summary>单窗格（默认）：只显示当前标签。</summary>
    Single,
    /// <summary>两栏：左右各一个窗格。</summary>
    TwoColumns,
    /// <summary>两行：上下各一个窗格。</summary>
    TwoRows,
    /// <summary>四宫格：两行两列共四个窗格。</summary>
    FourGrid,
}

/// <summary>分屏布局的纯逻辑：窗格数、循环切换顺序，以及每个窗格分到哪个标签。</summary>
public static class MultipaneLayout
{
    /// <summary>这种布局有几个窗格。</summary>
    public static int PaneCount(LayoutMode mode) => mode switch
    {
        LayoutMode.TwoColumns or LayoutMode.TwoRows => 2,
        LayoutMode.FourGrid => 4,
        _ => 1,
    };

    /// <summary>更改布局（Alt+L）：单窗格 → 两栏 → 两行 → 四宫格 → 单窗格。</summary>
    public static LayoutMode Next(LayoutMode mode) => mode switch
    {
        LayoutMode.Single => LayoutMode.TwoColumns,
        LayoutMode.TwoColumns => LayoutMode.TwoRows,
        LayoutMode.TwoRows => LayoutMode.FourGrid,
        LayoutMode.FourGrid => LayoutMode.Single,
        _ => LayoutMode.Single,
    };

    /// <summary>向上选择布局（Shift+Alt+L）：单窗格 → 四宫格 → 两行 → 两栏 → 单窗格。</summary>
    public static LayoutMode Previous(LayoutMode mode) => mode switch
    {
        LayoutMode.Single => LayoutMode.FourGrid,
        LayoutMode.FourGrid => LayoutMode.TwoRows,
        LayoutMode.TwoRows => LayoutMode.TwoColumns,
        LayoutMode.TwoColumns => LayoutMode.Single,
        _ => LayoutMode.Single,
    };

    /// <summary>
    /// 按顺序给每个窗格分配标签下标：活动标签固定占第一个窗格，其余窗格依次取活动标签后面的标签
    /// （到末尾绕回最前面），每个标签只出现一次；标签不够时剩下的窗格为空（null）。没有标签时返回空列表。
    /// </summary>
    public static IReadOnlyList<int?> Allocate(LayoutMode mode, int tabCount, int activeIndex)
    {
        if (tabCount <= 0) return [];
        int panes = PaneCount(mode);
        int active = Math.Clamp(activeIndex, 0, tabCount - 1);
        var result = new List<int?>(panes);
        for (int pane = 0; pane < panes; pane++)
        {
            if (pane >= tabCount) result.Add(null);
            else result.Add((active + pane) % tabCount);
        }
        return result;
    }
}