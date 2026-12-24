using AwAUI.UI;
using MyShell.App.Files;
using MyShell.Core.Sessions;
using MyShell.Core.Ssh;

namespace MyShell.App.Shell;

/// <summary>一个标签里跑着什么。</summary>
public enum TabKind
{
    /// <summary>终端（安全外壳协议、本地终端、串口……）。</summary>
    Terminal,
    /// <summary>文件传输。</summary>
    Files,
    /// <summary>远程桌面（RDP）：界面显示状态与打开 / 重新连接 / 关闭按钮，远程桌面在独立的宿主窗口里。</summary>
    Rdp,
}

/// <summary>
/// 一个打开的标签。连接、终端这些运行期的对象放在这里（不随界面重建而丢失），
/// 标题、连接状态是响应式的：连接在后台线程上改它们，界面自动更新。
/// </summary>
public sealed class WorkspaceTab
{
    WorkspaceTab() { }

    public static WorkspaceTab Terminal(SessionEntry entry, ITerminalConnectionHost connection)
    {
        var tab = new WorkspaceTab { Kind = TabKind.Terminal, Entry = entry, Connection = connection };
        tab.Title.Value = entry.Name;
        tab.SessionName.Value = entry.Name;
        tab.State.Value = connection.State;
        return tab;
    }

    /// <summary>
    /// 为一个终端标签打开文件标签：远端会话来源就是 <paramref name="source"/>（复用它的连接与条目），
    /// 浏览器状态（左本地、右远端两个面板）放在 <see cref="FilesState"/> 里。
    /// </summary>
    public static WorkspaceTab Files(WorkspaceTab source, FilesTabState files)
    {
        files.SourceTab = source;
        var tab = new WorkspaceTab { Kind = TabKind.Files, Entry = source.Entry, SourceTab = source, FilesState = files };
        string name = source.Entry.Name.Length > 0 ? source.Entry.Name : source.SessionName.Value;
        tab.Title.Value = FileTabTitle(name);
        tab.SessionName.Value = name;
        tab.Detail = FileTargetText(entry: source.Entry);
        files.Tab = tab;
        tab.State.Value = files.Connection.Value;
        return tab;
    }

    /// <summary>为独立的 FTP / FTPS 会话打开文件标签（没有对应的终端标签，也没有复用的安全外壳协议连接）。</summary>
    public static WorkspaceTab Files(SessionEntry entry, FilesTabState files)
    {
        var tab = new WorkspaceTab { Kind = TabKind.Files, Entry = entry, FilesState = files };
        string name = entry.Name.Length > 0 ? entry.Name : entry.Host;
        tab.Title.Value = FileTabTitle(name);
        tab.SessionName.Value = name;
        tab.Detail = FileTargetText(entry: entry);
        files.Tab = tab;
        tab.State.Value = files.Connection.Value;
        return tab;
    }

    /// <summary>为「本地选项卡」打开只浏览本地磁盘的文件标签（没有远端、没有终端连接）。</summary>
    public static WorkspaceTab LocalFiles(SessionEntry entry, FilesTabState files)
    {
        var tab = new WorkspaceTab { Kind = TabKind.Files, Entry = entry, FilesState = files };
        tab.Title.Value = string.IsNullOrWhiteSpace(entry.Name) ? "本地浏览" : entry.Name;
        tab.SessionName.Value = tab.Title.Value;
        tab.Detail = "本地浏览";
        files.Tab = tab;
        tab.State.Value = files.Connection.Value;
        return tab;
    }

    /// <summary>文件标签悬停提示里的目标说明：账户@主机:端口。</summary>
    public static string FileTargetText(SessionEntry entry)
    {
        string target = entry.Host.Length > 0 ? HostKeyStore.Name(entry.Host, entry.Port) : "";
        string user = entry.UserName.Length > 0 ? entry.UserName + "@" : "";
        return target.Length > 0 ? user + target : "";
    }

    /// <summary>为远程桌面（RDP）会话打开标签：里面显示状态与按钮，远程桌面在独立的 MyShell.RdpHost 窗口里打开。</summary>
    public static WorkspaceTab Rdp(SessionEntry entry, RdpTabState state)
    {
        var tab = new WorkspaceTab { Kind = TabKind.Rdp, Entry = entry, RdpState = state };
        state.Tab = tab;
        string name = entry.Name.Length > 0 ? entry.Name : entry.Host;
        tab.Title.Value = name;
        tab.SessionName.Value = name;
        tab.State.Value = ConnectionState.Idle;
        return tab;
    }

    /// <summary>文件标签的标题：会话名 + 「 - 文件传输」。</summary>
    public static string FileTabTitle(string sessionName) => $"{sessionName} - 文件传输";

    public string Id { get; } = SessionEntry.NewId();

    public TabKind Kind { get; private init; }

    /// <summary>这个标签连的会话条目。快速连接时是一个没有存进会话库的临时条目。</summary>
    public SessionEntry Entry { get; set; } = null!;

    /// <summary>标签上显示的文字（远端设置了标题时是远端的标题，否则是会话名）。</summary>
    public State<string> Title { get; } = new("");

    /// <summary>会话名（状态栏显示）。</summary>
    public State<string> SessionName { get; } = new("");

    /// <summary>标签的补充说明（悬停提示里显示：文件标签的来源账户与主机等）。</summary>
    public string? Detail { get; set; }

    /// <summary>终端标签的固定标题前缀（新建终端时带上主机，方便区分同名会话）；远端通过 OSC 设置标题时以远端标题为准。</summary>
    public string? TitleOverride { get; set; }

    /// <summary>连接处于什么阶段。</summary>
    public State<ConnectionState> State { get; } = new(ConnectionState.Idle);

    /// <summary>最近一次状态说明（失败原因、第几次重连）。</summary>
    public State<string?> Message { get; } = new((string?)null);

    /// <summary>服务器的版本说明。</summary>
    public State<string?> ServerVersion { get; } = new((string?)null);

    /// <summary>光标在视口里的行、列（都从 0 起）。</summary>
    public State<(int Row, int Column)> Cursor { get; } = new((0, 0));

    /// <summary>终端网格的列数与行数（状态栏显示「列x行」）；还没排出来时都是 0。</summary>
    public State<(int Columns, int Rows)> Size { get; } = new((0, 0));

    /// <summary>是否滚离了最底部。</summary>
    public State<bool> ScrolledBack { get; } = new(false);

    /// <summary>终端里当前有没有选中的文字（工具栏的复制、右键的复制等据此启用）。</summary>
    public State<bool> HasSelection { get; } = new(false);

    /// <summary>请求把键盘焦点放进这个标签的终端；每次加一。</summary>
    public State<int> FocusRequest { get; } = new(0);

    /// <summary>请求在这个标签里打开查找栏（Ctrl+Shift+F）；每次加一。现在顶部查找栏统一负责查找，见 WorkspaceStore.FindFocusRequest。</summary>
    public State<int> FindRequest { get; } = new(0);

    /// <summary>请求打开这个标签的撰写栏并把焦点放进去（Alt+I）；每次加一。</summary>
    public State<int> ComposeRequest { get; } = new(0);

    /// <summary>这个标签的终端连接（安全外壳协议连接或本地终端）。文件标签没有终端连接，为空。</summary>
    public ITerminalConnectionHost? Connection { get; set; }

    /// <summary>文件标签对应的终端标签（复用的是它的连接）；终端标签为空，独立连接的文件标签也为空。</summary>
    public WorkspaceTab? SourceTab { get; set; }

    /// <summary>文件标签的浏览器状态（左本地、右远端两个面板）；关标签时释放，包括关掉文件传输通道。</summary>
    public FilesTabState? FilesState { get; set; }

    /// <summary>RDP 标签的宿主进程状态；关标签时释放（会关掉远程桌面窗口）。</summary>
    public RdpTabState? RdpState { get; set; }

    /// <summary>连上过至少一次。之后断了只在终端顶上压一条横幅，不整屏盖住。</summary>
    public bool HasEverConnected { get; set; }

    /// <summary>连接是用户主动断开的：不显示成出错，也不自动重连。</summary>
    public bool DisconnectedByUser { get; set; }

    /// <summary>会话条目已经从会话库里删掉了（正在跑的连接不打断，但不能再保存回去了）。</summary>
    public bool Orphaned { get; set; }
}
