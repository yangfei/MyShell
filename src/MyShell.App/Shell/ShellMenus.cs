using System.Globalization;
using AwAUI.Platform;
using AwAUI.Svg;
using AwAUI.UI;

namespace MyShell.App.Shell;

/// <summary>
/// 统一的菜单画面：工具栏下拉、菜单栏下拉和右键菜单都用它。
/// 支持勾选、禁用、快捷键文字、任意层子菜单、悬停切换、靠近右边缘时向内展开、方向键 / 回车 / 退出键和助记字母。
/// </summary>
public sealed partial class MenuSurface : Component
{
    const double RowHeight = 24, SeparatorHeight = 7, PaddingY = 6;

    public IReadOnlyList<DropdownItem> Items { get; set; } = [];

    /// <summary>左上角位置（窗口客户区坐标，逻辑像素）。</summary>
    public double Left { get; set; }

    public double Top { get; set; }

    /// <summary>右键菜单的样式（不是工具栏下拉）。</summary>
    public bool IsContext { get; set; }

    /// <summary>菜单栏下拉：左右方向键在顶级菜单之间切换。</summary>
    public bool IsMainMenu { get; set; }

    /// <summary>关闭整个菜单（退出键、执行条目后调用）。</summary>
    public Action? Close { get; set; }

    /// <summary>菜单栏下拉里左右切换顶级菜单：参数是方向（+1 向右，-1 向左）。</summary>
    public Action<int>? MoveMain { get; set; }

    /// <summary>当前高亮 / 选中的路径：每层一个条目下标，用逗号分隔。</summary>
    [State] private string _activePath = "";

    /// <summary>已经展开到第几层子菜单：0 表示只显示主菜单；1 表示主菜单当前项的下一级已展开；依此类推。</summary>
    [State] private int _openLevels;

    readonly Ref<Element> _root = new();

    protected override Node Build()
    {
        UseEffect(() =>
        {
            if (ActivePath.Length == 0 && OpenLevels == 0) return null;
            ActivePath = "";
            OpenLevels = 0;
            return null;
        }, Items);

        // 每次重建（换了高亮 / 子菜单，或者切换了顶级菜单）以后都把键盘焦点留在菜单上，方向键和退出键才收得到
        UseEffect(() =>
        {
            Root?.RequestAfterLayout(() =>
            {
                if (_root.Current is { IsVisible: true } root && !ReferenceEquals(Root?.FocusManager.FocusedElement, root))
                    root.Focus();
            });
            return null;
        }, Items, ActivePath, OpenLevels);

        var viewport = Root?.ViewportSize ?? default;
        double viewportWidth = viewport.Width > 0 ? viewport.Width : 1200;
        double viewportHeight = viewport.Height > 0 ? viewport.Height : 800;
        double width = MenuWidth(Items);
        double height = MenuHeight(Items);
        double x = Math.Clamp(Left, 2, Math.Max(2, viewportWidth - width - 4));
        double y = Math.Clamp(Top, 2, Math.Max(2, viewportHeight - height - 4));

        var path = ParsePath(ActivePath);
        int openLevels = OpenLevels;
        List<DropdownItem> items = [.. Items];
        var box = BuildLevel(items, 0, x, y, width, path, openLevels, [], viewportWidth);
        box.Ref = _root;
        box.TabIndex = 0;
        box.Role = Role.Menu;
        box.OnKeyDown = e => OnKeyDown(e);
        box.Attributes["role"] = "menu";
        box.Attributes["tabindex"] = "0";
        box.Class = Cx(IsContext ? "sh-contextmenu sh-dropdown sh-menu-surface" : "sh-dropdown sh-menu-surface");
        box.Style = $"position: fixed; left: {x.ToString("0.#", CultureInfo.InvariantCulture)}px; top: {y.ToString("0.#", CultureInfo.InvariantCulture)}px; width: {width.ToString("0", CultureInfo.InvariantCulture)}px;";
        return box;
    }

    Div BuildLevel(IReadOnlyList<DropdownItem> items, int depth, double x, double y, double width, List<int> path,
        int openLevels, List<int> prefix, double viewportWidth)
    {
        bool submenu = depth > 0;
        var box = new Div
        {
            Class = submenu ? "sh-dropdown sh-submenu" : IsContext ? "sh-contextmenu-inner" : "sh-dropdown-root",
        };
        if (submenu) box.Style = $"width: {width.ToString("0", CultureInfo.InvariantCulture)}px;";
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            int index = i;
            if (item.IsSeparator)
            {
                box.Children.Add(new Div { Key = "sep:" + index, Class = "sh-dropdown-separator" });
                continue;
            }
            bool active = path.Count > depth && path[depth] == index;
            bool hasChildren = item.HasChildren;
            bool open = hasChildren && active && openLevels > depth;
            var row = new Div
            {
                Key = "row:" + index,
                Class = Cx("sh-dropdown-row", ("is-disabled", !item.IsEnabled), ("is-active", active), ("is-open", open)),
                Role = Role.MenuItem,
                AriaLabel = item.AriaLabel ?? item.Header,
            };
            if (!item.IsEnabled) row.Attributes["aria-disabled"] = "true";
            if (item.IsChecked == true) row.Attributes["aria-checked"] = "true";
            if (hasChildren) row.Attributes["aria-haspopup"] = "menu";
            var parentPrefix = new List<int>(prefix);
            if (item.IsEnabled)
            {
                row.OnPointerEnter = _ =>
                {
                    var next = new List<int>(parentPrefix) { index };
                    string encoded = EncodePath(next);
                    int levels = hasChildren ? depth + 1 : depth;
                    if (ActivePath != encoded || OpenLevels != levels)
                    {
                        ActivePath = encoded;
                        OpenLevels = levels;
                    }
                };
                row.OnClick = _ =>
                {
                    if (hasChildren)
                    {
                        var next = new List<int>(parentPrefix) { index };
                        ActivePath = EncodePath(next);
                        OpenLevels = depth + 1;
                        return;
                    }
                    Run(item);
                };
            }
            if (item.IsChecked == true) row.Children.Add(new Icon(ShellIcons.Check) { Key = "check", Size = "13px", Class = "sh-dropdown-check" });
            row.Children.Add(new Text(item.Header));
            if (item.Gesture is { Length: > 0 } gesture) row.Children.Add(new Div { Class = "sh-dropdown-gesture", Children = { new Text(gesture) } });
            if (hasChildren)
            {
                row.Children.Add(new Icon(ShellIcons.ChevronRight) { Key = "arrow", Size = "11px", Class = "sh-dropdown-arrow" });
                if (open)
                {
                    var children = item.Children!;
                    var childPrefix = new List<int>(parentPrefix) { index };
                    double childWidth = MenuWidth(children);
                    bool flip = x + width + childWidth > viewportWidth - 4 && x - childWidth >= 2;
                    double childX = flip ? x - childWidth : x + width;
                    var surface = BuildLevel(children, depth + 1, childX, y, childWidth, path, openLevels, childPrefix, viewportWidth);
                    surface.Style = $"position: absolute; top: -4px; width: {childWidth.ToString("0", CultureInfo.InvariantCulture)}px; "
                        + (flip ? "right: 100%; left: auto;" : "left: 100%;");
                    row.Children.Add(surface);
                }
            }
            box.Children.Add(row);
        }
        return box;
    }

    // ------------------------------------------------------------ 键盘

    void OnKeyDown(KeyEvent e)
    {
        if (e.DefaultPrevented) return;
        var path = ParsePath(ActivePath);
        string key = e.Key;
        if (key == "Escape")
        {
            e.PreventDefault();
            e.StopPropagation();
            if (OpenLevels > 0)
            {
                // 先收最里面一层子菜单，把高亮还给它的父项
                if (path.Count > OpenLevels) ActivePath = EncodePath(path.GetRange(0, OpenLevels));
                OpenLevels = OpenLevels - 1;
                return;
            }
            Close?.Invoke();
            return;
        }
        bool plain = (e.Modifiers & ~KeyModifiers.Alt) == 0;
        if (key == "ArrowDown" && plain)
        {
            e.PreventDefault();
            e.StopPropagation();
            Move(1);
            return;
        }
        if (key == "ArrowUp" && plain)
        {
            e.PreventDefault();
            e.StopPropagation();
            Move(-1);
            return;
        }
        if (key == "ArrowRight" && plain)
        {
            e.PreventDefault();
            e.StopPropagation();
            GoRight();
            return;
        }
        if (key == "ArrowLeft" && plain)
        {
            e.PreventDefault();
            e.StopPropagation();
            if (path.Count > 1)
            {
                int newCount = path.Count - 1;
                ActivePath = EncodePath(path.GetRange(0, newCount));
                OpenLevels = Math.Max(0, Math.Min(OpenLevels - 1, newCount - 1));
            }
            else if (OpenLevels > 0)
            {
                OpenLevels = 0;
            }
            else if (IsMainMenu)
            {
                MoveMain?.Invoke(-1);
            }
            return;
        }
        if ((key is "Enter" or " ") && plain)
        {
            e.PreventDefault();
            e.StopPropagation();
            ActivateCurrent();
            return;
        }
        if (e.Modifiers == KeyModifiers.None && key.Length == 1 && char.IsAsciiLetterOrDigit(key[0]))
        {
            if (TryMnemonic(char.ToUpperInvariant(key[0])))
            {
                e.PreventDefault();
                e.StopPropagation();
            }
        }
    }

    void Move(int direction)
    {
        var path = ParsePath(ActivePath);
        int depth = path.Count == 0 ? 0 : path.Count - 1;
        var items = ItemsAtDepth(path.Count == 0 ? [] : path.GetRange(0, path.Count - 1), depth);
        var selectable = SelectableIndices(items);
        if (selectable.Count == 0) return;
        int current = path.Count == 0 ? -1 : selectable.IndexOf(path[^1]);
        int next = current < 0
            ? (direction > 0 ? 0 : selectable.Count - 1)
            : ((current + direction) % selectable.Count + selectable.Count) % selectable.Count;
        var prefix = path.Count == 0 ? new List<int>() : path.GetRange(0, path.Count - 1);
        prefix.Add(selectable[next]);
        ActivePath = EncodePath(prefix);
        OpenLevels = depth;
    }

    void GoRight()
    {
        var path = ParsePath(ActivePath);
        if (path.Count > 0)
        {
            var currentRow = RowAt(path);
            if (currentRow is { HasChildren: true })
            {
                var selectable = SelectableIndices(currentRow.Children!);
                if (selectable.Count > 0)
                {
                    path.Add(selectable[0]);
                    ActivePath = EncodePath(path);
                    OpenLevels = path.Count - 1;
                    return;
                }
            }
        }
        if (IsMainMenu) MoveMain?.Invoke(+1);
    }

    void ActivateCurrent()
    {
        var path = ParsePath(ActivePath);
        if (path.Count == 0)
        {
            Move(1);
            return;
        }
        var row = RowAt(path);
        if (row is null || !row.IsEnabled) return;
        if (row.HasChildren)
        {
            var selectable = SelectableIndices(row.Children!);
            if (selectable.Count > 0)
            {
                path.Add(selectable[0]);
                ActivePath = EncodePath(path);
                OpenLevels = path.Count - 1;
            }
            return;
        }
        Run(row);
    }

    bool TryMnemonic(char key)
    {
        var path = ParsePath(ActivePath);
        int depth;
        var prefix = new List<int>();
        if (OpenLevels > 0 && path.Count == OpenLevels)
        {
            // 当前高亮的是一个已经展开子菜单的父项：字母在它的子菜单里找
            depth = OpenLevels;
            prefix = new List<int>(path);
        }
        else if (path.Count > 0)
        {
            depth = path.Count - 1;
            prefix = path.GetRange(0, path.Count - 1);
        }
        else
        {
            depth = 0;
        }
        var items = ItemsAtDepth(prefix, depth);
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.IsSeparator || !item.IsEnabled) continue;
            if (MenuMnemonic.Parse(item.Header) != key) continue;
            var next = new List<int>(prefix) { i };
            if (item.HasChildren)
            {
                ActivePath = EncodePath(next);
                OpenLevels = depth + 1;
            }
            else
            {
                Run(item);
            }
            return true;
        }
        return false;
    }

    void Run(DropdownItem item)
    {
        if (!item.IsEnabled) return;
        Close?.Invoke();
        item.Action?.Invoke();
    }

    // ------------------------------------------------------------ 路径与估算

    static List<int> ParsePath(string text)
    {
        var result = new List<int>();
        if (string.IsNullOrEmpty(text)) return result;
        foreach (string part in text.Split(','))
            if (int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)) result.Add(value);
        return result;
    }

    static string EncodePath(IEnumerable<int> path) => string.Join(",", path);

    IReadOnlyList<DropdownItem> ItemsAtDepth(List<int> prefix, int depth)
    {
        if (depth == 0) return Items;
        IReadOnlyList<DropdownItem> items = Items;
        for (int level = 0; level < depth; level++)
        {
            if (level >= prefix.Count || prefix[level] < 0 || prefix[level] >= items.Count) return [];
            items = items[prefix[level]].Children ?? [];
        }
        return items;
    }

    DropdownItem? RowAt(List<int> path)
    {
        IReadOnlyList<DropdownItem> items = Items;
        DropdownItem? row = null;
        for (int level = 0; level < path.Count; level++)
        {
            if (path[level] < 0 || path[level] >= items.Count) return null;
            row = items[path[level]];
            items = row.Children ?? [];
        }
        return row;
    }

    static List<int> SelectableIndices(IReadOnlyList<DropdownItem> items)
    {
        var result = new List<int>();
        for (int i = 0; i < items.Count; i++)
            if (!items[i].IsSeparator && items[i].IsEnabled) result.Add(i);
        return result;
    }

    static double TextWidth(string text)
    {
        double width = 0;
        foreach (char c in text) width += c > 0x2E7F ? 12.5 : 7.0;
        return width;
    }

    public static double MenuWidth(IReadOnlyList<DropdownItem> items)
    {
        double width = 160;
        foreach (var item in items)
        {
            if (item.IsSeparator) continue;
            double w = 44 + TextWidth(item.Header);
            if (item.Gesture is { Length: > 0 } gesture) w += 28 + TextWidth(gesture);
            if (item.HasChildren) w += 18;
            if (w > width) width = w;
        }
        return Math.Ceiling(width);
    }

    public static double MenuHeight(IReadOnlyList<DropdownItem> items)
    {
        double height = PaddingY;
        foreach (var item in items) height += item.IsSeparator ? SeparatorHeight : RowHeight;
        return height;
    }
}

/// <summary>把右键菜单条目和菜单栏节点换成统一的菜单条目。</summary>
public static class MenuConvert
{
    public static IReadOnlyList<DropdownItem> FromContext(IReadOnlyList<ContextMenuItem> items)
    {
        var result = new List<DropdownItem>(items.Count);
        foreach (var item in items)
        {
            if (item.IsSeparator)
            {
                result.Add(DropdownItem.Separator);
                continue;
            }
            result.Add(new DropdownItem(item.Header, item.Action, item.Gesture, item.IsChecked,
                item.Children is { } children ? FromContext(children) : null, item.IsEnabled));
        }
        return result;
    }

    public static IReadOnlyList<DropdownItem> FromNodes(IReadOnlyList<MenuNode> nodes, WorkspaceStore workspace, bool fileMode = false)
    {
        var map = fileMode ? workspace.FileShortcuts : workspace.Shortcuts;
        var result = new List<DropdownItem>(nodes.Count);
        foreach (var node in nodes)
        {
            switch (node)
            {
                case MenuSeparator:
                    result.Add(DropdownItem.Separator);
                    break;
                case MenuGroup group:
                    result.Add(new DropdownItem(group.Header, Children: FromNodes(group.Items, workspace, fileMode), IsEnabled: group.Enabled?.Invoke() ?? true));
                    break;
                case MenuAction action:
                    result.Add(new DropdownItem(action.Header,
                        () => workspace.RunCommand(action.CommandId, action.Argument),
                        GestureFor(map, action.CommandId, action.Argument),
                        IsEnabled: action.Enabled?.Invoke() ?? true));
                    break;
                case MenuCheck check:
                    bool next = !check.IsChecked;
                    result.Add(new DropdownItem(check.Header,
                        () => check.Set(next),
                        check.CommandId is null ? null : GestureFor(map, check.CommandId, 0),
                        IsChecked: check.IsChecked,
                        IsEnabled: check.Enabled?.Invoke() ?? true));
                    break;
                case MenuCustom custom:
                    result.Add(new DropdownItem(custom.Header, custom.Run, IsEnabled: custom.Enabled?.Invoke() ?? true));
                    break;
            }
        }
        return result;
    }

    static string? GestureFor(ShortcutMap map, string id, int argument)
    {
        if (id == ShellCommands.Refresh) return "F5";
        if (id == ShellCommands.OpenHelp) return "F1";
        return map.GestureFor(id, argument);
    }
}
