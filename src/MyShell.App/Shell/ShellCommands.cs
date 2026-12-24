using AwAUI.Platform;

namespace MyShell.App.Shell;

/// <summary>
/// 程序里所有操作的标识，以及 Xshell 的默认快捷键表。
/// 标识是稳定不变的字符串：按键映射文件、脚本、菜单里都引用它。
/// </summary>
public static class ShellCommands
{
    // ----- 会话与标签
    public const string NewSession = "session.new";
    public const string OpenSession = "session.open";
    public const string SessionProperties = "session.properties";
    public const string Disconnect = "session.disconnect";
    public const string Reconnect = "session.reconnect";
    public const string DuplicateSession = "session.duplicate";
    public const string ExitToLocalPrompt = "session.exitToLocalPrompt";
    public const string SendBreak = "session.sendBreak";
    public const string CloseTab = "tab.close";
    public const string OpenNewTab = "tab.openNew";
    public const string FocusSessionTab = "tab.focus";
    public const string NextSessionTab = "tab.next";
    public const string PreviousSessionTab = "tab.previous";
    public const string RecentSessionTab = "tab.recent";
    public const string MoveSessionTab = "tab.moveTo";
    public const string OpenTabManager = "tab.manager";
    public const string NewWindow = "window.new";
    public const string WindowPrevious = "window.previous";
    public const string WindowNext = "window.next";
    public const string NewTerminal = "window.newTerminal";
    public const string NewLocalTerminal = "window.newLocalTerminal";
    public const string NewFileTransfer = "window.newFileTransfer";
    public const string DefaultSessionProperties = "session.defaultProperties";

    // ----- 编辑
    public const string Copy = "edit.copy";
    public const string Paste = "edit.paste";
    public const string PasteSelection = "edit.pasteSelection";
    public const string ClearScreen = "edit.clearScreen";
    public const string ClearScrollback = "edit.clearScrollback";
    public const string ClearScreenAndScrollback = "edit.clearScreenAndScrollback";
    public const string FocusSessionManager = "edit.focusSessionManager";
    public const string FocusComposeBar = "view.focusComposeBar";
    public const string FocusComposePane = "view.focusComposePane";
    public const string ToggleComposeBar = "view.composeBar";

    // ----- 查看
    public const string AlwaysOnTop = "view.alwaysOnTop";
    public const string Transparent = "view.transparent";
    public const string FullScreen = "view.fullScreen";
    public const string MultipaneFullScreen = "view.multipaneFullScreen";
    public const string SimpleLayout = "view.simpleLayout";
    public const string ChangeLayout = "view.changeLayout";
    public const string ChooseLayoutUp = "view.chooseLayoutUp";
    public const string DecreaseFontSize = "view.decreaseFontSize";
    public const string IncreaseFontSize = "view.increaseFontSize";
    public const string FocusAddressBar = "view.focusAddressBar";
    public const string Find = "edit.find";
    public const string FindNext = "edit.findNext";
    public const string FindPrevious = "edit.findPrevious";
    public const string ScrollUp = "view.scrollUp";
    public const string ScrollDown = "view.scrollDown";
    public const string ScrollToTop = "view.scrollToTop";
    public const string ScrollToEnd = "view.scrollToEnd";
    public const string PageUp = "view.pageUp";
    public const string PageDown = "view.pageDown";

    // ----- 工具
    public const string QuickCommand = "quickCommand.run";
    public const string OpenKeyMap = "tools.keyMap";
    public const string OpenQuickCommands = "tools.quickCommands";
    public const string OpenTunnels = "tools.tunnels";

    // ----- 脚本（xsh 对象模型）
    public const string RunScript = "script.run";
    public const string ScriptManager = "script.manager";

    // ----- 日志
    public const string StartLogging = "log.start";
    public const string StopLogging = "log.stop";
    public const string OpenLogFile = "log.openFile";
    public const string OpenLogFolder = "log.openFolder";
    public const string ToggleLogTerminalCode = "log.includeTerminalCode";

    const KeyModifiers None = KeyModifiers.None;
    const KeyModifiers Ctrl = KeyModifiers.Control;
    const KeyModifiers Alt = KeyModifiers.Alt;
    const KeyModifiers Shift = KeyModifiers.Shift;
    const KeyModifiers CtrlAlt = KeyModifiers.Control | KeyModifiers.Alt;
    const KeyModifiers CtrlShift = KeyModifiers.Control | KeyModifiers.Shift;
    const KeyModifiers ShiftAlt = KeyModifiers.Shift | KeyModifiers.Alt;
    const KeyModifiers CtrlShiftAlt = KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Alt;

    // ----- 文件传输（Xftp）
    public const string NavigateBack = "file.back";
    public const string Refresh = "file.refresh";
    public const string FileOpen = "file.open";
    public const string FileOpenLocalTab = "file.openLocalTab";
    public const string ReturnToTerminal = "file.returnToTerminal";
    public const string TransferRight = "file.transferRight";
    public const string TransferLeft = "file.transferLeft";
    public const string ToggleTransferQueue = "file.toggleTransferQueue";
    public const string ChangePermissions = "file.permissions";
    public const string NewFolder = "file.newFolder";
    public const string FileRename = "file.rename";
    public const string FileDelete = "file.delete";

    // ----- ZMODEM 文件传输（终端字节流里跑）
    public const string ZmodemReceive = "transfer.zmodemReceive";
    public const string ZmodemSend = "transfer.zmodemSend";

    // ----- 只在菜单里出现的动作（没有默认快捷键）
    public const string SelectAll = "edit.selectAll";
    public const string ImportSessions = "session.import";
    public const string ExitApp = "app.exit";
    public const string ManageUserKeys = "tools.userKeys";
    public const string ManageHostKeys = "tools.hostKeys";
    public const string OpenOptions = "tools.options";
    public const string OpenColorSchemes = "tools.colorSchemes";
    public const string OpenHighlightSets = "tools.highlightSets";
    public const string OpenHelp = "help.topics";
    public const string About = "help.about";
    public const string NavigateForward = "file.forward";
    public const string Search = "file.search";
    public const string EditWithNotepad = "file.editWithNotepad";
    public const string CopyFolderPath = "file.copyFolderPath";
    public const string CopyPath = "file.copyPath";
    public const string TransferModeAscii = "transfer.modeAscii";
    public const string TransferModeAuto = "transfer.modeAuto";
    public const string TransferModeBinary = "transfer.modeBinary";

    /// <summary>
    /// Xshell 的默认快捷键：手册 17.7 节的 47 项预定义快捷键（顺序与手册相同），加上程序资源的快捷键表里
    /// 读得到、手册没有列的 4 条。「Alt + 1~9」与「Ctrl + F1~F12」各算一项，这里展开成单个按键，
    /// 所以共 70 条。「发送中断信号」有两个键（暂停键、控制键 + 暂停键）。
    /// </summary>
    public static IReadOnlyList<Shortcut> XshellDefaults { get; } =
    [
        new(MoveSessionTab, "移动到第 1 个会话标签", PhysicalKey.Digit1, Alt, 1),
        new(MoveSessionTab, "移动到第 2 个会话标签", PhysicalKey.Digit2, Alt, 2),
        new(MoveSessionTab, "移动到第 3 个会话标签", PhysicalKey.Digit3, Alt, 3),
        new(MoveSessionTab, "移动到第 4 个会话标签", PhysicalKey.Digit4, Alt, 4),
        new(MoveSessionTab, "移动到第 5 个会话标签", PhysicalKey.Digit5, Alt, 5),
        new(MoveSessionTab, "移动到第 6 个会话标签", PhysicalKey.Digit6, Alt, 6),
        new(MoveSessionTab, "移动到第 7 个会话标签", PhysicalKey.Digit7, Alt, 7),
        new(MoveSessionTab, "移动到第 8 个会话标签", PhysicalKey.Digit8, Alt, 8),
        new(MoveSessionTab, "移动到第 9 个会话标签", PhysicalKey.Digit9, Alt, 9),
        // 下面 5 条手册 17.7 节没有列，但从程序资源的快捷键表里能读到（docs/baseline/xshell.json）
        new(MoveSessionTab, "移动到第 10 个会话标签", PhysicalKey.Digit0, Alt, 10),
        new(Copy, "复制", PhysicalKey.KeyC, CtrlShift),
        new(Paste, "粘贴", PhysicalKey.KeyV, CtrlShift),
        new(Find, "查找", PhysicalKey.KeyF, CtrlShift),
        new(AlwaysOnTop, "总在最前", PhysicalKey.KeyA, Alt),
        new(Disconnect, "断开连接", PhysicalKey.KeyC, Alt),
        new(FocusAddressBar, "焦点移到地址栏", PhysicalKey.KeyD, Alt),
        new(FullScreen, "切换全屏", PhysicalKey.Enter, Alt),
        new(FocusComposeBar, "焦点移到撰写栏", PhysicalKey.KeyI, Alt),
        new(PasteSelection, "粘贴选区", PhysicalKey.Insert, Alt),
        new(FocusComposePane, "焦点移到撰写窗格", PhysicalKey.KeyJ, Alt),
        new(ChangeLayout, "更改布局", PhysicalKey.KeyL, Alt),
        new(WindowPrevious, "上一个窗口", PhysicalKey.ArrowLeft, Alt),
        new(FocusSessionManager, "焦点移到会话管理器", PhysicalKey.KeyM, Alt),
        new(NewSession, "新建会话", PhysicalKey.KeyN, Alt),
        new(OpenSession, "打开会话", PhysicalKey.KeyO, Alt),
        new(SessionProperties, "会话属性", PhysicalKey.KeyP, Alt),
        new(Transparent, "透明", PhysicalKey.KeyR, Alt),
        new(SimpleLayout, "简洁布局模式", PhysicalKey.KeyS, Alt),
        new(WindowNext, "下一个窗口", PhysicalKey.ArrowRight, Alt),
        new(ExitToLocalPrompt, "退回到本地提示符", PhysicalKey.BracketRight, CtrlAlt),
        new(NewFileTransfer, "新建文件传输", PhysicalKey.KeyF, CtrlAlt),
        new(NewWindow, "新建窗口", PhysicalKey.KeyN, CtrlAlt),
        new(NewTerminal, "新建终端", PhysicalKey.KeyT, CtrlAlt),
        new(QuickCommand, "快速命令 01", PhysicalKey.F1, Ctrl, 1),
        new(QuickCommand, "快速命令 02", PhysicalKey.F2, Ctrl, 2),
        new(QuickCommand, "快速命令 03", PhysicalKey.F3, Ctrl, 3),
        new(QuickCommand, "快速命令 04", PhysicalKey.F4, Ctrl, 4),
        new(QuickCommand, "快速命令 05", PhysicalKey.F5, Ctrl, 5),
        new(QuickCommand, "快速命令 06", PhysicalKey.F6, Ctrl, 6),
        new(QuickCommand, "快速命令 07", PhysicalKey.F7, Ctrl, 7),
        new(QuickCommand, "快速命令 08", PhysicalKey.F8, Ctrl, 8),
        new(QuickCommand, "快速命令 09", PhysicalKey.F9, Ctrl, 9),
        new(QuickCommand, "快速命令 10", PhysicalKey.F10, Ctrl, 10),
        new(QuickCommand, "快速命令 11", PhysicalKey.F11, Ctrl, 11),
        new(QuickCommand, "快速命令 12", PhysicalKey.F12, Ctrl, 12),
        new(Copy, "复制", PhysicalKey.Insert, Ctrl),
        new(SendBreak, "发送中断信号", PhysicalKey.Pause, Ctrl),
        new(ClearScreenAndScrollback, "清除屏幕与回滚缓冲区", PhysicalKey.KeyA, CtrlShift),
        new(DecreaseFontSize, "减小字号", PhysicalKey.BracketLeft, CtrlShiftAlt),
        new(IncreaseFontSize, "增大字号", PhysicalKey.BracketRight, CtrlShiftAlt),
        new(ClearScrollback, "清除回滚缓冲区", PhysicalKey.KeyB, CtrlShift),
        new(CloseTab, "关闭标签", PhysicalKey.F4, CtrlShift),
        new(ClearScreen, "清除屏幕", PhysicalKey.KeyL, CtrlShift),
        new(Reconnect, "重新连接", PhysicalKey.KeyR, CtrlShift),
        new(FocusSessionTab, "焦点移到会话标签", PhysicalKey.KeyT, CtrlShift),
        new(PreviousSessionTab, "移动到上一个会话标签", PhysicalKey.Tab, CtrlShift),
        new(NextSessionTab, "移动到下一个会话标签", PhysicalKey.Tab, Ctrl),
        new(SendBreak, "发送中断信号", PhysicalKey.Pause, None),
        new(MultipaneFullScreen, "多窗格全屏", PhysicalKey.Enter, ShiftAlt),
        new(ChooseLayoutUp, "向上选择布局", PhysicalKey.KeyL, ShiftAlt),
        new(OpenNewTab, "打开新标签", PhysicalKey.KeyN, ShiftAlt),
        new(DuplicateSession, "复制当前会话", PhysicalKey.KeyT, ShiftAlt),
        new(ScrollDown, "向下滚动", PhysicalKey.ArrowDown, Shift),
        new(ScrollToEnd, "滚动到末尾", PhysicalKey.End, Shift),
        new(ScrollToTop, "滚动到开头", PhysicalKey.Home, Shift),
        new(Paste, "粘贴", PhysicalKey.Insert, Shift),
        new(PageDown, "向下翻页", PhysicalKey.PageDown, Shift),
        new(PageUp, "向上翻页", PhysicalKey.PageUp, Shift),
        new(RecentSessionTab, "移动到最近使用的会话标签", PhysicalKey.Tab, Shift),
        new(ScrollUp, "向上滚动", PhysicalKey.ArrowUp, Shift),
    ];

    /// <summary>
    /// Xftp 的默认快捷键，从程序资源的快捷键表读出（共 16 条，docs/baseline/xftp.json）。文件标签页有焦点时生效。
    /// </summary>
    public static IReadOnlyList<Shortcut> XftpDefaults { get; } =
    [
        new(NavigateBack, "后退", PhysicalKey.ArrowLeft, Alt),
        new(NavigateForward, "前进", PhysicalKey.ArrowRight, Alt),
        new(Copy, "复制", PhysicalKey.KeyC, Ctrl),
        new(Paste, "粘贴", PhysicalKey.KeyV, Ctrl),
        new(NewSession, "新建会话", PhysicalKey.KeyN, Ctrl),
        new(OpenSession, "打开会话", PhysicalKey.KeyO, Ctrl),
        new(Search, "搜索", PhysicalKey.KeyF, Ctrl),
        new(EditWithNotepad, "用记事本编辑", PhysicalKey.KeyE, Ctrl),
        new(CopyFolderPath, "复制文件夹路径", PhysicalKey.KeyR, CtrlShift),
        new(CopyPath, "复制路径", PhysicalKey.KeyF, CtrlShift),
        new(NewFileTransfer, "新建文件传输", PhysicalKey.KeyF, CtrlAlt),
        new(NewTerminal, "新建终端", PhysicalKey.KeyT, CtrlAlt),
        new(TransferModeAscii, "传输模式：ASCII", PhysicalKey.KeyI, CtrlShift),
        new(TransferModeAuto, "传输模式：自动", PhysicalKey.KeyU, CtrlShift),
        new(TransferModeBinary, "传输模式：二进制", PhysicalKey.KeyY, CtrlShift),
        new(Disconnect, "断开连接", PhysicalKey.KeyD, Ctrl),
    ];
}
