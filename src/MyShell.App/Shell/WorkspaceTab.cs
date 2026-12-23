using AwAUI.UI;
using MyShell.Core.Sessions;

namespace MyShell.App.Shell;

/// <summary>一个标签里跑着什么。</summary>
public enum TabKind
{
    /// <summary>终端（安全外壳协议、本地终端、串口……）。</summary>
    Terminal,
    /// <summary>文件传输。</summary>
    Files,
}

/// <summary>
/// 一个打开的标签。连接、终端这些运行期的对象放在这里（不随界面重建而丢失），
/// 标题、连接状态是响应式的：连接在后台线程上改它们，界面自动更新。
/// </summary>
public sealed class WorkspaceTab
{
    WorkspaceTab() { }

    public static WorkspaceTab Terminal(SessionEntry entry, TerminalConnection connection)
    {
        var tab = new WorkspaceTab { Kind = TabKind.Terminal, Entry = entry, Connection = connection };
        tab.Title.Value = entry.Name;
        tab.SessionName.Value = entry.Name;
        tab.State.Value = connection.State;
        return tab;
    }

    public string Id { get; } = SessionEntry.NewId();

    public TabKind Kind { get; private init; }

    /// <summary>这个标签连的会话条目。快速连接时是一个没有存进会话库的临时条目。</summary>
    public SessionEntry Entry { get; set; } = null!;

    /// <summary>标签上显示的文字（远端设置了标题时是远端的标题，否则是会话名）。</summary>
    public State<string> Title { get; } = new("");

    /// <summary>会话名（状态栏显示）。</summary>
    public State<string> SessionName { get; } = new("");

    /// <summary>连接处于什么阶段。</summary>
    public State<ConnectionState> State { get; } = new(ConnectionState.Idle);

    /// <summary>最近一次状态说明（失败原因、第几次重连）。</summary>
    public State<string?> Message { get; } = new((string?)null);

    /// <summary>服务器的版本说明。</summary>
    public State<string?> ServerVersion { get; } = new((string?)null);

    /// <summary>光标在视口里的行、列（都从 0 起）。</summary>
    public State<(int Row, int Column)> Cursor { get; } = new((0, 0));

    /// <summary>是否滚离了最底部。</summary>
    public State<bool> ScrolledBack { get; } = new(false);

    /// <summary>请求把键盘焦点放进这个标签的终端；每次加一。</summary>
    public State<int> FocusRequest { get; } = new(0);

    public TerminalConnection? Connection { get; set; }

    /// <summary>连上过至少一次。之后断了只在终端顶上压一条横幅，不整屏盖住。</summary>
    public bool HasEverConnected { get; set; }

    /// <summary>连接是用户主动断开的：不显示成出错，也不自动重连。</summary>
    public bool DisconnectedByUser { get; set; }

    /// <summary>会话条目已经从会话库里删掉了（正在跑的连接不打断，但不能再保存回去了）。</summary>
    public bool Orphaned { get; set; }
}
