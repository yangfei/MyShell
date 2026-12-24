using AwAUI.Svg;
using MyShell.Core.Sessions;

namespace MyShell.App.Shell;

/// <summary>
/// 程序里用的线性图标。框架自带的图标包只有三十几个，没有终端、连接、粘贴这些，
/// 所以把需要的图标直接写在程序里：形状取自 Lucide（ISC 许可，允许内嵌），
/// 颜色跟随所在文字的颜色（<c>currentColor</c>）。
/// </summary>
public static class ShellIcons
{
    const string Head = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\">";

    static SvgDocument Parse(string body) => SvgDocument.Parse(Head + body + "</svg>");

    // ----- 会话类型
    public static readonly SvgDocument Terminal = Parse("""
        <path d="m7 11 2-2-2-2"/><path d="M11 13h4"/><rect width="18" height="18" x="3" y="3" rx="2"/>
        """);

    public static readonly SvgDocument LocalTerminal = Parse("""
        <rect width="20" height="14" x="2" y="3" rx="2"/><line x1="8" x2="16" y1="21" y2="21"/><line x1="12" x2="12" y1="17" y2="21"/>
        """);

    public static readonly SvgDocument FileTransfer = Parse("""
        <path d="m21 16-4 4-4-4"/><path d="M17 20V4"/><path d="m3 8 4-4 4 4"/><path d="M7 4v16"/>
        """);

    public static readonly SvgDocument Serial = Parse("""
        <path d="M17 10v4"/><path d="M19 14a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2"/><path d="M19 6a2 2 0 0 0-2-2H5a2 2 0 0 0-2 2"/><path d="M15 6v4"/><circle cx="17" cy="8" r="2"/><circle cx="7" cy="16" r="2"/>
        """);

    public static readonly SvgDocument Desktop = Parse("""
        <rect x="2" y="4" width="20" height="16" rx="2"/><path d="M10 4v4"/><path d="M2 8h20"/><path d="M6 4v4"/>
        """);

    // ----- 文件夹
    public static readonly SvgDocument Folder = Parse("""
        <path d="M20 20a2 2 0 0 0 2-2V8a2 2 0 0 0-2-2h-7.9a2 2 0 0 1-1.69-.9L9.6 3.9A2 2 0 0 0 7.93 3H4a2 2 0 0 0-2 2v13a2 2 0 0 0 2 2Z"/>
        """);

    public static readonly SvgDocument FolderOpen = Parse("""
        <path d="m6 14 1.45-2.9A2 2 0 0 1 9.24 10H20a2 2 0 0 1 1.94 2.5l-1.55 6a2 2 0 0 1-1.95 1.5H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h3.93a2 2 0 0 1 1.66.9l.82 1.2a2 2 0 0 0 1.66.9H18a2 2 0 0 1 2 2v2"/>
        """);

    public static readonly SvgDocument FolderPlus = Parse("""
        <path d="M20 20a2 2 0 0 0 2-2V8a2 2 0 0 0-2-2h-7.9a2 2 0 0 1-1.69-.9L9.6 3.9A2 2 0 0 0 7.93 3H4a2 2 0 0 0-2 2v13a2 2 0 0 0 2 2Z"/><path d="M12 10v6"/><path d="M9 13h6"/>
        """);

    // ----- 文件列表
    public static readonly SvgDocument File = Parse("""
        <path d="M15 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V7Z"/><path d="M14 2v4a2 2 0 0 0 2 2h4"/>
        """);

    public static readonly SvgDocument Link = Parse("""
        <path d="M10 13a5 5 0 0 0 7.54.54l3-3a5 5 0 0 0-7.07-7.07l-1.72 1.71"/><path d="M14 11a5 5 0 0 0-7.54-.54l-3 3a5 5 0 0 0 7.07 7.07l1.71-1.71"/>
        """);

    // ----- 通用动作
    public static readonly SvgDocument Star = Parse("""
        <path d="M11.525 2.295a.53.53 0 0 1 .95 0l2.31 4.679a2.123 2.123 0 0 0 1.595 1.16l5.166.756a.53.53 0 0 1 .294.904l-3.736 3.638a2.123 2.123 0 0 0-.611 1.878l.882 5.14a.53.53 0 0 1-.771.56l-4.618-2.428a2.122 2.122 0 0 0-1.973 0L6.396 21.01a.53.53 0 0 1-.77-.56l.881-5.139a2.122 2.122 0 0 0-.611-1.879L2.16 9.795a.53.53 0 0 1 .294-.906l5.165-.755a2.122 2.122 0 0 0 1.597-1.16z"/>
        """);

    public static readonly SvgDocument Plus = Parse("<path d=\"M5 12h14\"/><path d=\"M12 5v14\"/>");

    public static readonly SvgDocument Close = Parse("<path d=\"M18 6 6 18\"/><path d=\"m6 6 12 12\"/>");

    public static readonly SvgDocument Check = Parse("<path d=\"M20 6 9 17l-5-5\"/>");

    public static readonly SvgDocument Search = Parse("<circle cx=\"11\" cy=\"11\" r=\"8\"/><path d=\"m21 21-4.3-4.3\"/>");

    public static readonly SvgDocument Copy = Parse("""
        <rect width="14" height="14" x="8" y="8" rx="2" ry="2"/><path d="M4 16c-1.1 0-2-.9-2-2V4c0-1.1.9-2 2-2h10c1.1 0 2 .9 2 2"/>
        """);

    public static readonly SvgDocument Paste = Parse("""
        <rect width="8" height="4" x="8" y="2" rx="1" ry="1"/><path d="M16 4h2a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2h2"/><path d="M12 18v-6"/><path d="m9 15 3 3 3-3"/>
        """);

    public static readonly SvgDocument Cut = Parse("""
        <circle cx="6" cy="6" r="3"/><path d="M8.12 8.12 12 12"/><path d="M20 4 8.12 15.88"/><circle cx="6" cy="18" r="3"/><path d="M14.8 14.8 20 20"/>
        """);

    public static readonly SvgDocument Properties = Parse("""
        <line x1="21" x2="14" y1="4" y2="4"/><line x1="10" x2="3" y1="4" y2="4"/><line x1="21" x2="12" y1="12" y2="12"/><line x1="8" x2="3" y1="12" y2="12"/><line x1="21" x2="16" y1="20" y2="20"/><line x1="12" x2="3" y1="20" y2="20"/><line x1="14" x2="14" y1="2" y2="6"/><line x1="8" x2="8" y1="10" y2="14"/><line x1="16" x2="16" y1="18" y2="22"/>
        """);

    public static readonly SvgDocument Connect = Parse("""
        <path d="M12 22v-5"/><path d="M9 8V2"/><path d="M15 8V2"/><path d="M18 8v5a4 4 0 0 1-4 4h-4a4 4 0 0 1-4-4V8Z"/>
        """);

    public static readonly SvgDocument Disconnect = Parse("""
        <path d="m19 5 3-3"/><path d="m2 22 3-3"/><path d="M6.3 20.3a2.4 2.4 0 0 0 3.4 0L12 18l-6-6-2.3 2.3a2.4 2.4 0 0 0 0 3.4Z"/><path d="M7.5 13.5 10 11"/><path d="M10.5 16.5 13 14"/><path d="m12 6 6 6 2.3-2.3a2.4 2.4 0 0 0 0-3.4l-2.6-2.6a2.4 2.4 0 0 0-3.4 0Z"/>
        """);

    public static readonly SvgDocument Reconnect = Parse("""
        <path d="M3 12a9 9 0 0 1 9-9 9.75 9.75 0 0 1 6.74 2.74L21 8"/><path d="M21 3v5h-5"/><path d="M21 12a9 9 0 0 1-9 9 9.75 9.75 0 0 1-6.74-2.74L3 16"/><path d="M8 16H3v5"/>
        """);

    public static readonly SvgDocument Key = Parse("""
        <path d="M2.586 17.414A2 2 0 0 0 2 18.828V21a1 1 0 0 0 1 1h3a1 1 0 0 0 1-1v-1a1 1 0 0 1 1-1h1a1 1 0 0 0 1-1v-1a1 1 0 0 1 1-1h.172a2 2 0 0 0 1.414-.586l.814-.814a6.5 6.5 0 1 0-4-4z"/><circle cx="16.5" cy="7.5" r=".5" fill="currentColor"/>
        """);

    public static readonly SvgDocument Shield = Parse("""
        <path d="M20 13c0 5-3.5 7.5-7.66 8.95a1 1 0 0 1-.67-.01C7.5 20.5 4 18 4 13V6a1 1 0 0 1 1-1c2 0 4.5-1.2 6.24-2.72a1.17 1.17 0 0 1 1.52 0C14.51 3.81 17 5 19 5a1 1 0 0 1 1 1z"/><path d="m9 12 2 2 4-4"/>
        """);

    public static readonly SvgDocument ShieldAlert = Parse("""
        <path d="M20 13c0 5-3.5 7.5-7.66 8.95a1 1 0 0 1-.67-.01C7.5 20.5 4 18 4 13V6a1 1 0 0 1 1-1c2 0 4.5-1.2 6.24-2.72a1.17 1.17 0 0 1 1.52 0C14.51 3.81 17 5 19 5a1 1 0 0 1 1 1z"/><path d="M12 8v4"/><path d="M12 16h.01"/>
        """);

    public static readonly SvgDocument Options = Parse("""
        <path d="M12.22 2h-.44a2 2 0 0 0-2 2v.18a2 2 0 0 1-1 1.73l-.43.25a2 2 0 0 1-2 0l-.15-.08a2 2 0 0 0-2.73.73l-.22.38a2 2 0 0 0 .73 2.73l.15.1a2 2 0 0 1 1 1.72v.51a2 2 0 0 1-1 1.74l-.15.09a2 2 0 0 0-.73 2.73l.22.38a2 2 0 0 0 2.73.73l.15-.08a2 2 0 0 1 2 0l.43.25a2 2 0 0 1 1 1.73V20a2 2 0 0 0 2 2h.44a2 2 0 0 0 2-2v-.18a2 2 0 0 1 1-1.73l.43-.25a2 2 0 0 1 2 0l.15.08a2 2 0 0 0 2.73-.73l.22-.39a2 2 0 0 0-.73-2.73l-.15-.08a2 2 0 0 1-1-1.74v-.5a2 2 0 0 1 1-1.74l.15-.09a2 2 0 0 0 .73-2.73l-.22-.38a2 2 0 0 0-2.73-.73l-.15.08a2 2 0 0 1-2 0l-.43-.25a2 2 0 0 1-1-1.73V4a2 2 0 0 0-2-2z"/><circle cx="12" cy="12" r="3"/>
        """);

    public static readonly SvgDocument Log = Parse("""
        <path d="M15 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V7Z"/><path d="M14 2v4a2 2 0 0 0 2 2h4"/><path d="M10 9H8"/><path d="M16 13H8"/><path d="M16 17H8"/>
        """);

    public static readonly SvgDocument Import = Parse("""
        <path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/><path d="m7 10 5 5 5-5"/><path d="M12 15V3"/>
        """);

    public static readonly SvgDocument Export = Parse("""
        <path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/><path d="m7 8 5-5 5 5"/><path d="M12 3v12"/>
        """);

    public static readonly SvgDocument FullScreen = Parse("""
        <path d="M8 3H5a2 2 0 0 0-2 2v3"/><path d="M21 8V5a2 2 0 0 0-2-2h-3"/><path d="M3 16v3a2 2 0 0 0 2 2h3"/><path d="M16 21h3a2 2 0 0 0 2-2v-3"/>
        """);

    public static readonly SvgDocument Pin = Parse("""
        <path d="M12 17v5"/><path d="M9 10.76a2 2 0 0 1-1.11 1.79l-1.78.9A2 2 0 0 0 5 15.24V16a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1v-.76a2 2 0 0 0-1.11-1.79l-1.78-.9A2 2 0 0 1 15 10.76V7a1 1 0 0 1 1-1 2 2 0 0 0 0-4H8a2 2 0 0 0 0 4 1 1 0 0 1 1 1z"/>
        """);

    public static readonly SvgDocument PanelLeft = Parse("""
        <rect width="18" height="18" x="3" y="3" rx="2"/><path d="M9 3v18"/>
        """);

    public static readonly SvgDocument ChevronDown = Parse("<path d=\"m6 9 6 6 6-6\"/>");

    public static readonly SvgDocument ChevronRight = Parse("<path d=\"m9 18 6-6-6-6\"/>");

    public static readonly SvgDocument ChevronLeft = Parse("<path d=\"m15 18-6-6 6-6\"/>");

    public static readonly SvgDocument ChevronUp = Parse("<path d=\"m18 15-6-6-6 6\"/>");

    public static readonly SvgDocument Lock = Parse("""
        <rect width="18" height="11" x="3" y="11" rx="2" ry="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/>
        """);

    public static readonly SvgDocument LockOpen = Parse("""
        <rect width="18" height="11" x="3" y="11" rx="2" ry="2"/><path d="M7 11V7a5 5 0 0 1 9.9-1"/>
        """);

    public static readonly SvgDocument Help = Parse("""
        <circle cx="12" cy="12" r="10"/><path d="M9.09 9a3 3 0 0 1 5.83 1c0 2-3 3-3 3"/><path d="M12 17h.01"/>
        """);

    public static readonly SvgDocument Info = Parse("""
        <circle cx="12" cy="12" r="10"/><path d="M12 16v-4"/><path d="M12 8h.01"/>
        """);

    public static readonly SvgDocument Warning = Parse("""
        <path d="m21.73 18-8-14a2 2 0 0 0-3.48 0l-8 14A2 2 0 0 0 4 21h16a2 2 0 0 0 1.73-3"/><path d="M12 9v4"/><path d="M12 17h.01"/>
        """);

    public static readonly SvgDocument User = Parse("""
        <path d="M19 21v-2a4 4 0 0 0-4-4H9a4 4 0 0 0-4 4v2"/><circle cx="12" cy="7" r="4"/>
        """);

    public static readonly SvgDocument NewWindow = Parse("""
        <path d="M15 3h6v6"/><path d="M10 14 21 3"/><path d="M18 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h6"/>
        """);

    public static readonly SvgDocument Edit = Parse("""
        <path d="M12 3H5a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h14a2 2 0 0 0 2-2v-7"/><path d="M18.375 2.625a1 1 0 0 1 3 3l-9.013 9.014a2 2 0 0 1-.853.505l-2.873.84a.5.5 0 0 1-.62-.62l.84-2.873a2 2 0 0 1 .506-.852z"/>
        """);

    public static readonly SvgDocument Trash = Parse("""
        <path d="M3 6h18"/><path d="M19 6v14c0 1-1 2-2 2H7c-1 0-2-1-2-2V6"/><path d="M8 6V4c0-1 1-2 2-2h4c1 0 2 1 2 2v2"/><path d="M10 11v6"/><path d="M14 11v6"/>
        """);

    public static readonly SvgDocument ArrowUp = Parse("<path d=\"m5 12 7-7 7 7\"/><path d=\"M12 19V5\"/>");

    public static readonly SvgDocument ArrowLeft = Parse("<path d=\"m12 19-7-7 7-7\"/><path d=\"M19 12H5\"/>");

    public static readonly SvgDocument ArrowRight = Parse("<path d=\"M5 12h14\"/><path d=\"m12 5 7 7-7 7\"/>");

    public static readonly SvgDocument Home = Parse("""
        <path d="M15 21v-8a1 1 0 0 0-1-1h-4a1 1 0 0 0-1 1v8"/><path d="M3 10a2 2 0 0 1 .709-1.528l7-5.999a2 2 0 0 1 2.582 0l7 5.999A2 2 0 0 1 21 10v9a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/>
        """);

    public static readonly SvgDocument Palette = Parse("""
        <circle cx="13.5" cy="6.5" r=".5" fill="currentColor"/><circle cx="17.5" cy="10.5" r=".5" fill="currentColor"/><circle cx="8.5" cy="7.5" r=".5" fill="currentColor"/><circle cx="6.5" cy="12.5" r=".5" fill="currentColor"/><path d="M12 2C6.5 2 2 6.5 2 12s4.5 10 10 10c.926 0 1.648-.746 1.648-1.688 0-.437-.18-.835-.437-1.125-.29-.289-.438-.652-.438-1.125a1.64 1.64 0 0 1 1.668-1.668h1.996c3.051 0 5.555-2.503 5.555-5.554C21.965 6.012 17.461 2 12 2z"/>
        """);

    public static readonly SvgDocument BookOpen = Parse("""
        <path d="M12 7v14"/><path d="M3 18a1 1 0 0 1-1-1V4a1 1 0 0 1 1-1h5a4 4 0 0 1 4 4 4 4 0 0 1 4-4h5a1 1 0 0 1 1 1v13a1 1 0 0 1-1 1h-6a3 3 0 0 0-3 3 3 3 0 0 0-3-3z"/>
        """);

    public static readonly SvgDocument Script = Parse("""
        <path d="M10 12.5 8 15"/><path d="m14 12.5 2 2.5"/><path d="M14 2v4a2 2 0 0 0 2 2h4"/><path d="M15 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V7z"/>
        """);

    public static readonly SvgDocument Tunnel = Parse("""
        <circle cx="6" cy="12" r="3"/><circle cx="18" cy="6" r="3"/><circle cx="18" cy="18" r="3"/><path d="M15.41 6.51l-6.82 3.98"/><path d="M8.59 13.51l6.83 3.98"/>
        """);

    public static readonly SvgDocument Keyboard = Parse("""
        <path d="M10 8h.01"/><path d="M12 12h.01"/><path d="M14 8h.01"/><path d="M16 12h.01"/><path d="M18 8h.01"/><path d="M6 8h.01"/><path d="M7 16h10"/><path d="M8 12h.01"/><rect width="20" height="16" x="2" y="4" rx="2"/>
        """);

    public static readonly SvgDocument Layout = Parse("""
        <rect width="18" height="18" x="3" y="3" rx="2"/><path d="M12 3v18"/>
        """);

    public static readonly SvgDocument Transparent = Parse("""
        <path d="M12 22a7 7 0 0 0 7-7c0-2-1-3.9-3-5.5s-3.5-4-4-6.5c-.5 2.5-2 4.9-4 6.5C6 11.1 5 13 5 15a7 7 0 0 0 7 7z"/>
        """);

    public static readonly SvgDocument Break = Parse("""
        <path d="M4 14a1 1 0 0 1-.78-1.63l9.9-10.2a.5.5 0 0 1 .86.46l-1.92 6.02A1 1 0 0 0 13 10h7a1 1 0 0 1 .78 1.63l-9.9 10.2a.5.5 0 0 1-.86-.46l1.92-6.02A1 1 0 0 0 11 14z"/>
        """);

    public static readonly SvgDocument Clock = Parse("""
        <circle cx="12" cy="12" r="10"/><path d="M12 6v6l4 2"/>
        """);

    public static readonly SvgDocument Ellipsis = Parse("""
        <circle cx="12" cy="12" r="1"/><circle cx="19" cy="12" r="1"/><circle cx="5" cy="12" r="1"/>
        """);

    // ----- 工具栏（Xshell 8 的标准按钮）
    public static readonly SvgDocument WindowPlus = Parse("""
        <rect x="3" y="5" width="18" height="14" rx="2"/><path d="M3 9h18"/><path d="M9 16h6"/><path d="M12 13v6"/>
        """);

    public static readonly SvgDocument WindowGear = Parse("""
        <rect x="3" y="5" width="18" height="14" rx="2"/><path d="M3 9h18"/><circle cx="12" cy="14" r="2.6"/><path d="M12 9.6V11M12 17v1.4M8.6 14H10M14 14h1.4"/>
        """);

    public static readonly SvgDocument Globe = Parse("""
        <circle cx="12" cy="12" r="9"/><path d="M3 12h18"/><path d="M12 3a14.5 14.5 0 0 0 0 18 14.5 14.5 0 0 0 0-18"/>
        """);

    public static readonly SvgDocument LayoutGrid = Parse("""
        <rect width="18" height="18" x="3" y="3" rx="2"/><path d="M3 12h18"/><path d="M12 3v18"/>
        """);

    public static readonly SvgDocument Frame = Parse("""
        <rect x="4" y="6" width="16" height="12" rx="1"/><path d="M4 10V6h4"/><path d="M20 14v4h-4"/>
        """);

    public static readonly SvgDocument TextCursor = Parse("""
        <path d="M10 4h4"/><path d="M12 4v16"/><path d="M9 20h6"/>
        """);

    public static readonly SvgDocument DocumentArrow = Parse("""
        <path d="M15 2H6a2 0 0 0-2 2v16a2 0 0 0 2 2h12a2 0 0 0 2-2V7Z"/><path d="M14 2v4a2 2 0 0 0 2 2h4"/><path d="M8 13h8"/><path d="m13 10 3 3-3 3"/>
        """);

    public static readonly SvgDocument RunScriptDoc = Parse("""
        <path d="M15 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V7Z"/><path d="M14 2v4a2 2 0 0 0 2 2h4"/><path d="m10 11 5 3-5 3Z" fill="#2ea44f" stroke="#2ea44f"/>
        """);

    // 彩色图标（不用 currentColor，保持 Xshell 工具栏上的那点红和绿）
    static SvgDocument ParseColored(string body) =>
        SvgDocument.Parse("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\">" + body + "</svg>");

    // 这两个彩色图标是 MyShell 自己画的（配色方案：红橙圆环；高亮集：绿色标签加白色星芒），只借了 Xshell 工具栏上红、绿两个色点，形状不同
    public static readonly SvgDocument ColorSwirl = ParseColored("""
        <circle cx="12" cy="12" r="8.4" fill="none" stroke="#e64a35" stroke-width="2.2"/>
        <path d="M12 3.6a8.4 8.4 0 0 1 8.4 8.4" fill="none" stroke="#f5a623" stroke-width="2.6" stroke-linecap="round"/>
        <circle cx="12" cy="12" r="3.1" fill="#e64a35"/>
        """);

    public static readonly SvgDocument HighlightTag = ParseColored("""
        <path d="M5 3.5h14a2 2 0 0 1 2 2v7.2l-7.3 7.3H7a2 2 0 0 1-2-2Z" fill="#86be3e"/>
        <path d="M12 7.2v6.2M8.9 10.3h6.2" fill="none" stroke="#ffffff" stroke-width="2.1" stroke-linecap="round"/>
        """);


    // ----- 工具栏（Xshell 8 / Xftp 8 的标准按钮，以及默认没上栏的常用命令）
    public static readonly SvgDocument Refresh = Parse("""
        <path d="M21 12a9 9 0 1 1-2.64-6.36"/><path d="M21 3v6h-6"/>
        """);

    public static readonly SvgDocument TextHighlight = Parse("""
        <path d="M9 11l-6 6v3h9l3-3"/><path d="m22 12-4.6 4.6a2 2 0 0 1-2.8 0l-5.2-5.2a2 2 0 0 1 0-2.8L14 4"/>
        """);

    public static readonly SvgDocument PanePlus = Parse("""
        <rect x="3" y="4" width="18" height="16" rx="2"/><path d="M12 4v16"/><path d="M15.5 9v6"/><path d="M12.5 12h6"/>
        """);

    public static readonly SvgDocument ArrangeGrid = Parse("""
        <rect x="3" y="4" width="18" height="16" rx="2"/><path d="M3 12h18"/><path d="M12 4v16"/>
        """);

    public static readonly SvgDocument LocalTab = Parse("""
        <rect x="2" y="4" width="20" height="14" rx="2"/><path d="M8 20h8"/><path d="M12 18v2"/><path d="M6 9h5"/><path d="M6 13h8"/>
        """);

    public static readonly SvgDocument TransferLeftBox = Parse("""
        <rect x="3" y="4" width="18" height="16" rx="2"/><path d="M16 12H8"/><path d="m11 9-3 3 3 3"/>
        """);

    public static readonly SvgDocument TransferRightBox = Parse("""
        <rect x="3" y="4" width="18" height="16" rx="2"/><path d="M8 12h8"/><path d="m13 9 3 3-3 3"/>
        """);

    public static readonly SvgDocument ScriptScroll = Parse("""
        <path d="M19 17V5a2 2 0 0 0-2-2H4"/><path d="M8 21h12a2 2 0 0 0 2-2v-1a1 1 0 0 0-1-1H11a1 1 0 0 0-1 1v1a2 2 0 1 1-4 0V5a2 2 0 1 0-4 0v2a1 1 0 0 0 1 1h3"/><path d="m10 9 3 2.5L10 14Z" fill="#2ea44f" stroke="#2ea44f"/>
        """);

    // 彩色图标：红色旋涡（新建终端）、绿色文件夹带双向箭头（新建文件传输）、带播放 / 停止角标的日志文档
    public static readonly SvgDocument TerminalRed = ParseColored("""
        <circle cx="12" cy="12" r="9.2" fill="#e23b2e"/>
        <path d="M12 5.6a6.4 6.4 0 1 0 6.4 6.4" fill="none" stroke="#ffffff" stroke-width="2.2" stroke-linecap="round"/>
        <path d="M12 8.8a3.2 3.2 0 1 0 3.2 3.2" fill="none" stroke="#ffd6cc" stroke-width="1.8" stroke-linecap="round"/>
        <circle cx="12" cy="12" r="1.25" fill="#ffffff"/>
        """);

    public static readonly SvgDocument FileTransferGreen = ParseColored("""
        <path d="M2.5 7.2a1.8 1.8 0 0 1 1.8-1.8h4.4l1.7 1.8h9.3a1.8 1.8 0 0 1 1.8 1.8v8.8a1.8 1.8 0 0 1-1.8 1.8H4.3a1.8 1.8 0 0 1-1.8-1.8Z" fill="#3fa34d"/>
        <path d="M8.2 12.2h7.6" stroke="#ffffff" stroke-width="1.7" stroke-linecap="round"/>
        <path d="m13.2 10 2.4 2.2-2.4 2.2" fill="none" stroke="#ffffff" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round"/>
        <path d="M15.8 15.6H8.2" stroke="#ffffff" stroke-width="1.7" stroke-linecap="round"/>
        <path d="m10.8 17.8-2.4-2.2 2.4-2.2" fill="none" stroke="#ffffff" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round"/>
        """);

    public static readonly SvgDocument LogStart = ParseColored("""
        <path d="M15 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V7Z" fill="#ffffff" stroke="#4a5560" stroke-width="1.7" stroke-linejoin="round"/>
        <path d="M14 2v4a2 2 0 0 0 2 2h4" fill="none" stroke="#4a5560" stroke-width="1.7" stroke-linejoin="round"/>
        <path d="M8 12h5" stroke="#4a5560" stroke-width="1.5" stroke-linecap="round"/>
        <path d="M8 16h3" stroke="#4a5560" stroke-width="1.5" stroke-linecap="round"/>
        <circle cx="17" cy="16.5" r="4.2" fill="#2ea44f"/>
        <path d="m15.6 14.4 3.4 2.1-3.4 2.1Z" fill="#ffffff"/>
        """);

    public static readonly SvgDocument LogStop = ParseColored("""
        <path d="M15 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V7Z" fill="#ffffff" stroke="#4a5560" stroke-width="1.7" stroke-linejoin="round"/>
        <path d="M14 2v4a2 2 0 0 0 2 2h4" fill="none" stroke="#4a5560" stroke-width="1.7" stroke-linejoin="round"/>
        <path d="M8 12h5" stroke="#4a5560" stroke-width="1.5" stroke-linecap="round"/>
        <path d="M8 16h3" stroke="#4a5560" stroke-width="1.5" stroke-linecap="round"/>
        <circle cx="17" cy="16.5" r="4.2" fill="#d13438"/>
        <rect x="15.2" y="14.7" width="3.6" height="3.6" rx="0.6" fill="#ffffff"/>
        """);

    /// <summary>会话条目在会话管理器里和标签上用的图标：按协议取彩色的那一套（见 <see cref="ProtocolIcons"/>）。</summary>
    public static SvgDocument ForSession(SessionEntry entry) => ProtocolIcons.For(entry.Protocol);
}
