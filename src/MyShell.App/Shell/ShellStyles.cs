namespace MyShell.App.Shell;

/// <summary>
/// 全局样式：经典浅色外观，尽量还原 Xshell 8 的样子。
/// 上面一段覆盖界面主题的变量（颜色、字号、圆角、控件高度），所以框架自带的对话框、文本框、按钮也跟着变成紧凑的浅色样子。
/// </summary>
public static class ShellStyles
{
    public const string Css = """
        :root {
          --aw-font-family: "Microsoft YaHei UI", "Segoe UI", system-ui, sans-serif;
          --aw-font-size: 12px;
          --aw-line-height: 18px;
          --aw-radius: 2px;
          --aw-bg: #f0f0f0;
          --aw-text: #1b1b1b;
          --aw-text-muted: #616161;
          --aw-surface: #ffffff;
          --aw-border: #d1d1d1;
          --aw-accent: #0067c0;
          --aw-accent-text: #ffffff;
          --aw-accent-hover: #005da9;
          --aw-accent-pressed: #00528f;
          --aw-focus: #0067c0;
          --aw-danger: #b10e1e;
          --aw-success: #0f7b0f;
          --aw-warning: #9d5d00;
          --aw-control: #ffffff;
          --aw-control-hover: #e9e9e9;
          --aw-control-pressed: #dcdcdc;
          --aw-control-edge: #adadad;
          --aw-input-edge: #8a8a8a;
          --aw-control-height: 24px;
          --aw-control-padding-x: 10px;
          --aw-control-padding-y: 2px;
          --aw-control-gap: 6px;
          --aw-content-padding: 12px;
          --aw-dialog-scrim: #0004;

          --sh-bar: #f0f0f0;
          --sh-border: #d1d1d1;
          --sh-hover: #e4e4e4;
          --sh-pressed: #d6d6d6;
          --sh-accent: #0067c0;
          --sh-accent-soft: #e2eef9;
          --sh-tab: #e2e2e2;
          --sh-tab-text: #3a3a3a;
          --sh-ok: #128a2e;
          --sh-warn: #b36b00;
          --sh-bad: #b10e1e;
        }

        /* ---------- 窗口骨架 */
        .sh-window {
          width: 100%; height: 100%;
          display: flex; flex-direction: column;
          overflow: hidden;
          background: var(--sh-bar);
          color: var(--aw-text);
        }

        .sh-menubar {
          height: 22px; padding: 1px 4px;
          display: flex; flex-direction: row; align-items: center;
        }
        .sh-menubar .aw-menu { gap: 0; }
        .sh-menubar .aw-menu-item { min-height: 20px; padding: 1px 9px; border-radius: 2px; }
        .sh-menubar-item {
          height: 20px; padding: 0 9px;
          display: flex; flex-direction: row; align-items: center;
          border-radius: 2px; color: #1b1b1b; white-space: nowrap;
        }
        .sh-menubar-item:hover { background: #e5f3ff; }
        .sh-menubar-item.is-open { background: #cce8ff; box-shadow: inset 0 0 0 1px #99d1ff; }
        /* Xshell 的菜单栏标题后面没有小三角（只有下拉菜单里的子菜单才有） */
        .sh-menubar [part="indicator"][data-indicator="chevron"] { display: none; }
        /* 菜单栏上的标题：指到它是浅蓝，展开着的是深一点的蓝加一圈边（与 Xshell 一致） */
        .sh-menubar .aw-menu-item:enabled:hover { background: #e5f3ff; }
        .sh-menubar .aw-menu-item[data-state="open"] { background: #cce8ff; box-shadow: inset 0 0 0 1px #99d1ff; }

        .aw-menu-content { padding: 2px 1px; border-radius: 3px; box-shadow: 0 6px 20px #0004; }
        .aw-menu-content .aw-menu-item { min-height: 22px; padding: 2px 12px 2px 24px; border-radius: 0; }
        .aw-menu-content .aw-menu-item > [part="indicator"][data-indicator="check"] { margin-left: -16px; }
        .aw-menu-content .aw-menu-item > [part="indicator"][data-indicator="chevron"] { margin-left: 24px; }
        .aw-menu-content .aw-menu-item > [part="gesture"] { padding-left: 32px; }
        .aw-menu-content [role="separator"] { height: 1px; margin: 3px 2px; background: #d7d7d7; border: 0; min-height: 0; padding: 0; }

        .sh-toolbar {
          height: 29px; padding: 0 4px;
          display: flex; flex-direction: row; align-items: center; gap: 0;
        }
        .sh-toolbutton {
          width: 28px; height: 25px; padding: 0;
          display: flex; align-items: center; justify-content: center;
          border: 0; border-radius: 2px;
          background: transparent; color: #2b2b2b;
        }
        .sh-toolbutton:hover { background: #e2e2e2; }
        .sh-toolbutton:active { background: #d4d4d4; }
        .sh-toolbutton.is-on { background: var(--sh-accent-soft); color: var(--sh-accent); }
        .sh-toolbutton.is-disabled { color: #b0b0b0; background: transparent; }
        .sh-toolsplit { display: flex; flex-direction: row; align-items: center; }
        .sh-toolsplit.is-unified:hover .sh-toolbutton { background: #e2e2e2; }
        .sh-toolsplit.is-unified:hover .sh-toolbutton.is-disabled { background: transparent; }
        .sh-toolarrow { width: 13px; height: 25px; color: #333333; }
        .sh-toolglyph { font-size: 14px; line-height: 18px; font-weight: 400; letter-spacing: -0.4px; color: #222222; }
        .sh-tool-separator { width: 1px; height: 17px; margin: 0 4px; background: #c9c9c9; }

        /* 会话栏（Xshell 8 的地址栏）：白底一整行，左边图标、右边下拉箭头 */
        .sh-addressbar {
          height: 25px; padding: 0;
          display: flex; flex-direction: row; align-items: stretch;
          background: #ffffff;
        }
        .sh-addressbar .aw-textbox.sh-address-input {
          flex: 1 1 auto; min-width: 0; height: 25px;
          border: 0; border-radius: 0; background: #ffffff;
          padding: 0 0 0 8px;
        }
        .sh-addressbar .aw-textbox.sh-address-input:hover { background: #fafafa; }
        .sh-addressbar .aw-textbox.sh-address-input:focus-within { outline: none; border: 0; background: #ffffff; }
        .sh-addressbar .sh-address-input > [part="input"] {
          min-height: 23px; padding: 0 4px;
          font-size: 12px; color: #222222;
        }
        .sh-addressbar .sh-address-input > [part="input"]::placeholder { color: #909090; }
        .sh-addressbar .sh-address-input > [part="leading"],
        .sh-addressbar .sh-address-input > [part="trailing"] {
          display: flex; align-items: center; padding: 0;
        }
        .sh-address-icon { color: #8a8a8a; margin-right: 4px; }
        .sh-address-entry {
          flex: 0 0 auto; width: 24px; height: 25px;
          display: flex; align-items: center; justify-content: center;
          background: #ffffff; color: #555555;
        }
        .sh-address-entry:hover { background: #eeeeee; }
        .sh-address-drop {
          width: 24px; height: 25px;
          display: flex; align-items: center; justify-content: center;
          color: #555555;
        }
        .sh-address-drop:hover { background: #eeeeee; }

        /* 链接栏：地址栏下面的一行，左边加号添加入口，右边是已有链接 */
        .sh-linkbar {
          height: 25px; padding: 0 6px;
          display: flex; flex-direction: row; align-items: center; gap: 4px;
          background: #f7f9fc; border-bottom: 1px solid #e3e8ee;
        }
        .sh-link-add {
          flex: 0 0 auto; width: 20px; height: 20px;
          display: flex; align-items: center; justify-content: center;
          border: 1px solid #c4d3e2; border-radius: 10px;
          background: #ffffff; color: #2f5d8a; cursor: pointer;
        }
        .sh-link-add:hover { background: #e6f1fb; }
        .sh-link-chip {
          flex: 0 1 auto; min-width: 0; height: 20px; padding: 0 2px 0 6px;
          display: flex; flex-direction: row; align-items: center; gap: 3px;
          border: 1px solid #c9d6e2; border-radius: 10px;
          background: #ffffff; color: #1f3b57; font-size: 12px; cursor: pointer;
        }
        .sh-link-chip:hover { background: #eaf3fc; }
        .sh-link-name { min-width: 0; overflow: hidden; white-space: nowrap; text-overflow: ellipsis; }
        .sh-link-remove {
          width: 15px; height: 15px; border-radius: 8px;
          display: flex; align-items: center; justify-content: center; color: #6a7a8a;
        }
        .sh-link-remove:hover { background: #d6e6f4; color: #b10e1e; }

        /* 提示条：地址栏下面那行灰底文字 */
        .sh-hintbar {
          height: 26px; padding: 0 10px;
          display: flex; flex-direction: row; align-items: center; gap: 6px;
          background: var(--sh-bar); color: #4a4a4a; font-size: 12px;
        }
        .sh-hintbar svg, .sh-hintbar .aw-icon { color: #5a5a5a; }

        /* 顶部查找栏：白底一整行，「在终端中查找」 */
        .sh-findbar {
          height: 25px; padding: 0 4px 0 0;
          display: flex; flex-direction: row; align-items: stretch; gap: 1px;
          background: #ffffff; color: #333333;
        }
        .sh-findbar .aw-textbox.sh-findbar-input {
          flex: 1 1 auto; min-width: 60px; height: 25px;
          border: 0; border-radius: 0; background: #ffffff;
          padding: 0 0 0 10px;
        }
        .sh-findbar .aw-textbox.sh-findbar-input:hover { background: #ffffff; }
        .sh-findbar .aw-textbox.sh-findbar-input:focus-within { outline: none; border: 0; background: #ffffff; }
        .sh-findbar .sh-findbar-input > [part="input"] {
          min-height: 23px; padding: 0 4px;
          font-size: 12px; color: #222222;
        }
        .sh-findbar .sh-findbar-input > [part="input"]::placeholder { color: #909090; }
        .sh-findbar .sh-findbar-input > [part="leading"] {
          display: flex; align-items: center; padding: 0;
        }
        .sh-findbar-icon { color: #666666; margin-right: 4px; }
        .sh-findbar-toggle {
          flex: 0 0 auto; min-width: 22px; height: 25px; padding: 0 5px;
          display: flex; align-items: center; justify-content: center;
          color: #444444; font-size: 12px;
        }
        .sh-findbar-toggle:hover { background: #e9e9e9; }
        .sh-findbar-toggle.is-on { background: #d6e9fb; color: #10477a; }
        .sh-findbar-button {
          flex: 0 0 auto; width: 24px; height: 25px;
          display: flex; align-items: center; justify-content: center;
          color: #444444;
        }
        .sh-findbar-button:hover { background: #e9e9e9; }
        .sh-findbar-summary { min-width: 52px; padding: 0 4px; display: flex; align-items: center; justify-content: center; color: #666666; font-size: 12px; white-space: nowrap; }

        /* 标签栏：Xshell 8 的样式——灰底上活动标签是蓝色，底边一条蓝线 */
        .sh-tabbar {
          height: 27px; padding: 0 4px 0 2px;
          display: flex; flex-direction: row; align-items: stretch; gap: 0;
          background: var(--sh-bar);
          border-bottom: 2px solid #46a7ed;
        }
        .sh-tablist {
          flex: 0 1 auto; min-width: 0;
          display: flex; flex-direction: row; align-items: stretch;
          overflow-x: auto; overflow-y: hidden;
        }
        .sh-tabbar-spacer { flex: 1 1 auto; min-width: 4px; }
        .sh-tab {
          position: relative;
          flex: 0 1 auto; min-width: 96px; max-width: 230px; height: 27px;
          padding: 0 5px 0 8px; margin-right: 1px;
          display: flex; flex-direction: row; align-items: center; gap: 5px;
          border: 0; border-radius: 0;
          background: transparent; color: #2b2b2b;
        }
        .sh-tab:hover { background: #e3e3e3; }
        .sh-tab.is-active { background: #46a7ed; color: #ffffff; }
        .sh-tab-number { flex: 0 0 auto; opacity: 0.9; }
        .sh-tab-title {
          flex: 1 1 auto; min-width: 0;
          overflow: hidden; white-space: nowrap; text-overflow: ellipsis;
        }
        .sh-tab-state {
          flex: 0 0 auto; width: 8px; height: 8px; border-radius: 4px;
          background: #9e9e9e;
        }
        .sh-tab-state[data-state="connecting"] { background: #d79b00; }
        .sh-tab-state[data-state="connected"] { background: #2fa84f; }
        .sh-tab-state[data-state="disconnected"], .sh-tab-state[data-state="failed"] { background: #d13438; }
        .sh-tab.is-active .sh-tab-state { background: #ffffff; }
        .sh-tab-close {
          flex: 0 0 auto; width: 17px; height: 17px; padding: 0;
          display: flex; align-items: center; justify-content: center;
          border: 0; border-radius: 2px;
          background: transparent; color: #444444;
          visibility: hidden;
        }
        .sh-tab:hover .sh-tab-close, .sh-tab.is-active .sh-tab-close { visibility: visible; }
        .sh-tab.is-active .sh-tab-close { color: #10406b; }
        .sh-tab-close:hover { background: #ffffff66; color: #000000; }
        .sh-tabbar .sh-toolbutton { width: 24px; height: 23px; margin-top: 2px; color: #555555; }
        .sh-tabbar .sh-tab-add { margin-left: 4px; color: #2b2b2b; }
        .sh-tabbar .sh-toolbutton:hover { background: #e0e0e0; }

        /* 工具栏下拉菜单和字体面板 */
        .sh-popup-backdrop { position: fixed; left: 0; right: 0; top: 0; bottom: 0; z-index: 940; }
        .sh-dropdown {
          position: fixed; z-index: 941;
          display: flex; flex-direction: column;
          padding: 3px 1px;
          border: 1px solid #b5b5b5; border-radius: 2px;
          background: #fbfbfb;
          box-shadow: 2px 3px 8px #0003;
          color: #1b1b1b;
        }
        .sh-dropdown-row {
          position: relative;
          height: 24px; padding: 0 12px 0 28px;
          display: flex; flex-direction: row; align-items: center;
          white-space: nowrap;
        }
        .sh-dropdown-row:hover, .sh-dropdown-row.is-active { background: #cce8ff; }
        .sh-dropdown-row.is-disabled { color: #9d9d9d; }
        .sh-dropdown-row.is-disabled:hover { background: transparent; }
        .sh-dropdown-check { position: absolute; left: 8px; width: 13px; height: 13px; color: #1b1b1b; }
        .sh-dropdown-gesture { margin-left: auto; padding-left: 24px; color: #666666; }
        .sh-dropdown-arrow { margin-left: auto; padding-left: 12px; color: #333333; }
        .sh-dropdown-separator { height: 1px; margin: 3px 6px; background: #d7d7d7; }
        .sh-dropdown.sh-submenu { position: absolute; left: 100%; top: -4px; z-index: 942; }
        .sh-menu-surface { outline: none; }
        .sh-contextmenu.sh-menu-surface { position: fixed; }
        .sh-contextmenu .sh-dropdown-separator { height: 1px; margin: 3px 6px; background: #d7d7d7; }
        .sh-fontpopup {
          flex-direction: row; align-items: center; gap: 6px;
          padding: 7px 8px; background: #f0f0f0;
        }
        .sh-fontpopup .aw-combobox {
          height: 24px; min-height: 24px; font-size: 12px;
        }
        .sh-font-family { width: 178px; }
        .sh-font-style { width: 82px; }
        .sh-font-size { width: 62px; }

        /* ---------- 内容区 */
        .sh-body {
          flex: 1 1 auto; min-height: 0;
          display: flex; flex-direction: row; align-items: stretch;
          background: #ffffff;
        }
        .sh-panel-resizer {
          flex: 0 0 auto; width: 5px; margin: 0 -2px; z-index: 2;
          cursor: ew-resize;
        }
        .sh-panel-resizer:hover, .sh-panel-resizer.is-dragging { background: var(--sh-accent-soft); }
        .sh-content { position: relative; flex: 1 1 auto; min-width: 0; }

        .sh-statusbar {
          height: 22px; padding: 0 8px;
          display: flex; flex-direction: row; align-items: center; gap: 0;
          border-top: 1px solid #dcdcdc;
          background: var(--sh-bar);
          color: #333333; font-size: 12px;
        }
        .sh-status-item {
          display: flex; flex-direction: row; align-items: center; gap: 3px;
          margin-right: 14px;
          white-space: nowrap;
        }
        .sh-status-spacer { flex: 1 1 auto; }
        .sh-status-item.is-muted { color: #6a6a6a; }
        .sh-status-item.is-bad { color: var(--sh-bad); }
        .sh-status-item svg, .sh-status-item .aw-icon { color: #777777; }
        .sh-keycap { color: #8a8a8a; letter-spacing: 0.2px; }
        .sh-keycap.is-on { color: #1b1b1b; font-weight: 600; }

        .sh-infobar {
          height: 26px; padding: 0 8px;
          display: flex; flex-direction: row; align-items: center; gap: 8px;
          border-top: 1px solid var(--sh-border);
          background: var(--sh-accent-soft); color: #173a5c;
          font-size: 12px;
        }
        .sh-infobar.is-warning { background: #fff3d6; color: #5c3d00; }
        .sh-infobar.is-error { background: #fde8ea; color: #7a0a16; }
        .sh-infobar-text { flex: 1 1 auto; min-width: 0; overflow: hidden; white-space: nowrap; text-overflow: ellipsis; }

        /* ---------- 会话管理器 */
        .sh-session-panel {
          flex: 0 0 auto; min-width: 120px;
          height: 100%;
          display: flex; flex-direction: column;
          background: #ffffff;
        }
        .sh-panel-head {
          height: 27px; padding: 0 4px 0 8px; flex: 0 0 auto;
          display: flex; flex-direction: row; align-items: center; gap: 1px;
          border-bottom: 1px solid #e3e3e3;
          background: #fafafa;
        }
        .sh-panel-title { flex: 1 1 auto; font-weight: 600; }
        .sh-panel-head .sh-toolbutton { width: 24px; height: 21px; }
        .sh-panel-search { padding: 4px 6px; flex: 0 0 auto; }
        .sh-panel-search .aw-textbox { height: 22px; }
        .sh-tree {
          flex: 1 1 auto; min-height: 0;
          overflow: auto;
          padding: 2px 0 8px;
        }
        .sh-tree-row {
          height: 23px; padding-right: 6px;
          display: flex; flex-direction: row; align-items: center; gap: 5px;
          white-space: nowrap;
          color: var(--aw-text);
        }
        .sh-tree-row:hover { background: #eaf3fc; }
        .sh-tree-row.is-selected { background: #cce4f8; }
        .sh-tree-twisty { flex: 0 0 auto; width: 14px; height: 14px; display: flex; align-items: center; justify-content: center; color: #555; }
        .sh-tree-icon { flex: 0 0 auto; width: 16px; height: 16px; color: #5b7a99; }
        .sh-tree-name { flex: 1 1 auto; min-width: 0; overflow: hidden; text-overflow: ellipsis; }
        .sh-tree-row.is-folder .sh-tree-name { color: #1f3b57; }
        .sh-tree-row.is-running .sh-tree-name { font-weight: 600; }
        .sh-import-issues { max-height: 180px; overflow: auto; color: #7a4a00; }
        .aw-button.is-danger { background: var(--aw-danger); border-color: var(--aw-danger); color: #fff; }
        .aw-button.is-danger:hover { filter: brightness(1.12); }
        .sh-tree-empty { padding: 12px 10px; color: #8a8a8a; }

        /* ---------- 隧道窗格与端口转发 */
        .sh-tunnel-pane {
          flex: 0 0 auto; width: 252px; min-width: 180px;
          height: 100%;
          display: flex; flex-direction: column;
          background: #ffffff;
          border-left: 1px solid #b5b5b5;
        }
        .sh-tunnel-list {
          flex: 1 1 auto; min-height: 0;
          overflow: auto;
          padding: 4px 6px 8px;
          display: flex; flex-direction: column; gap: 4px;
        }
        .sh-tunnel-row {
          display: flex; flex-direction: column; gap: 2px;
          padding: 5px 6px;
          border: 1px solid #dcdcdc; border-radius: 2px;
          background: #fafafa;
        }
        .sh-tunnel-row-head { font-weight: 600; }
        .sh-tunnel-row-addr { color: #333333; word-break: break-all; }
        .sh-tunnel-row-status { color: var(--sh-ok); }
        .sh-tunnel-row.is-error .sh-tunnel-row-status { color: var(--sh-bad); }
        .sh-tunnel-stop { margin-top: 2px; align-self: flex-start; }
        .sh-tunnel-empty { padding: 12px 6px; color: #8a8a8a; }
        .sh-tunnel-editor { display: flex; flex-direction: column; }
        .sh-tunnel-rules { display: flex; flex-direction: column; gap: 4px; max-height: 170px; overflow: auto; }
        .sh-tunnel-rule { display: flex; flex-direction: row; align-items: center; gap: 8px; }
        .sh-tunnel-rule-text { flex: 1 1 auto; min-width: 0; }
        .sh-tunnels { width: 460px; max-width: calc(100vw - 64px); display: flex; flex-direction: column; gap: 8px; }

        /* ---------- 权限对话框 */
        .sh-permissions { width: 380px; }
        .sh-permissions-octal { width: 110px; }
        .sh-permissions-grid {
          display: grid; grid-template-columns: 64px repeat(3, 1fr);
          gap: 5px 8px; align-items: center;
        }
        .sh-permissions-head { color: #555555; }
        .sh-permissions-cell { display: flex; justify-content: center; }

        /* ---------- 分屏布局与标签管理器 */
        .sh-panes {
          position: absolute; left: 0; right: 0; top: 0; bottom: 0;
          display: grid; gap: 2px;
          background: #6b6b6b;
        }
        .sh-panes.is-two-columns { grid-template-columns: 1fr 1fr; grid-template-rows: 1fr; }
        .sh-panes.is-two-rows { grid-template-columns: 1fr; grid-template-rows: 1fr 1fr; }
        .sh-panes.is-four-grid { grid-template-columns: 1fr 1fr; grid-template-rows: 1fr 1fr; }
        .sh-pane { position: relative; min-width: 0; min-height: 0; overflow: hidden; background: #000000; }
        .sh-pane.is-active { box-shadow: inset 0 0 0 2px #0067c0; }
        .sh-pane-empty {
          position: absolute; left: 0; right: 0; top: 0; bottom: 0;
          display: flex; align-items: center; justify-content: center;
          background: #1f1f1f; color: #8a8a8a;
        }
        .sh-tabmanager { width: 540px; }
        .sh-tabmanager-list { display: flex; flex-direction: column; gap: 4px; max-height: 360px; overflow: auto; }
        .sh-tabmanager-row {
          display: flex; flex-direction: row; align-items: center; gap: 10px;
          padding: 5px 8px;
          border: 1px solid #dcdcdc; border-radius: 2px; background: #fafafa;
        }
        .sh-tabmanager-row.is-active { border-color: #0067c0; background: #e8f3fc; }
        .sh-tabmanager-title { flex: 0 1 170px; min-width: 60px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; font-weight: 600; }
        .sh-tabmanager-name { flex: 1 1 auto; min-width: 60px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; color: #555; }
        .sh-tabmanager-state { flex: 0 0 auto; color: #128a2e; white-space: nowrap; }
        .sh-tabmanager-row.is-active .sh-tabmanager-state { color: #0d3d6e; }

                /* ---------- 会话选择对话框 */
        .sh-chooser { width: 560px; max-width: calc(100vw - 64px); }
        .sh-chooser-search { width: 100%; }
        .sh-chooser-list {
          display: flex; flex-direction: column;
          max-height: 360px; overflow: auto;
          border: 1px solid #d0d0d0; border-radius: 2px; background: #ffffff;
        }
        .sh-chooser-row {
          display: flex; flex-direction: row; align-items: center; gap: 8px;
          padding: 5px 8px; cursor: pointer;
        }
        .sh-chooser-row:hover { background: #eef6fd; }
        .sh-chooser-row.is-selected { background: #cce8ff; }
        .sh-chooser-icon { flex: 0 0 auto; color: #5b7a99; }
        .sh-chooser-name { flex: 0 1 220px; min-width: 80px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
        .sh-chooser-detail { flex: 1 1 auto; min-width: 0; color: #666666; font-size: 12px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
        .sh-chooser-empty { padding: 12px 10px; color: #8a8a8a; }

        /* ---------- 对话框 */
        .aw-dialog-content {
          width: max-content;
          padding: 14px 16px 12px;
          border-radius: 3px;
          box-shadow: 0 10px 34px #0006;
        }
        .aw-dialog-title { font-size: 13px; padding-bottom: 2px; }
        .aw-dialog-description { color: #444; white-space: pre-wrap; }
        .sh-dialog-body { width: 440px; max-width: calc(100vw - 64px); display: flex; flex-direction: column; gap: 8px; }
        .sh-dialog-text { color: #222; white-space: pre-wrap; user-select: text; }
        .sh-dialog-row { display: flex; flex-direction: row; align-items: center; gap: 8px; }
        .sh-dialog-label { flex: 0 0 auto; width: 96px; text-align: right; color: #333; white-space: nowrap; }
        .sh-dialog-row .aw-textbox { flex: 1 1 auto; min-width: 0; }
        .sh-dialog-value { flex: 1 1 auto; min-width: 0; overflow-wrap: anywhere; }
        .sh-dialog-code {
          padding: 5px 8px;
          border: 1px solid #dedede; border-radius: 2px;
          background: #f5f5f5;
          font-family: Consolas, "Cascadia Mono", monospace;
          user-select: text;
          white-space: pre-wrap;
        }
        .sh-dialog-warn {
          padding: 6px 8px;
          border: 1px solid #e9b9bd; border-radius: 2px;
          background: #fdecee; color: #7a0a16;
          white-space: pre-wrap;
        }
        .sh-dialog-buttons {
          display: flex; flex-direction: row; justify-content: flex-end; gap: 7px;
          margin-top: 6px;
        }

        /* ---------- 会话属性 */
        .sh-props { width: 660px; max-width: calc(100vw - 64px); display: flex; flex-direction: row; gap: 12px; }
        .sh-props-nav {
          flex: 0 0 auto; width: 104px; align-self: flex-start;
          display: flex; flex-direction: column; gap: 1px;
          padding: 3px;
          border: 1px solid #dcdcdc; border-radius: 2px;
          background: #f6f6f6;
        }
        .sh-props-navitem { height: 24px; padding: 0 8px; display: flex; align-items: center; border-radius: 2px; }
        .sh-props-navitem:hover { background: #e6e6e6; }
        .sh-props-navitem.is-active { background: #cce4f8; }
        .sh-props-page { flex: 1 1 auto; min-width: 0; display: flex; flex-direction: column; }
        .sh-props-stack { flex: 1 1 auto; min-height: 0; display: flex; flex-direction: column; gap: 8px; }
        .sh-props-group {
          display: flex; flex-direction: column; gap: 7px;
          padding: 8px 10px;
          border: 1px solid #e1e1e1; border-radius: 2px;
        }
        .sh-props-caption { color: #666; }
        .sh-props-foot { display: flex; flex-direction: row; justify-content: flex-end; gap: 7px; margin-top: 10px; }
        .sh-choices { flex: 1 1 auto; display: flex; flex-direction: row; flex-wrap: wrap; gap: 4px; }
        .sh-choice {
          flex: 1 1 auto; height: 24px; padding: 0 6px;
          display: flex; align-items: center; justify-content: center;
          border: 1px solid #adadad; border-radius: 2px;
          background: #fbfbfb; color: #333;
        }
        .sh-choice:hover { background: #e9e9e9; }
        .sh-choice.is-active { background: #cce4f8; border-color: #0067c0; color: #0d3d6e; }
        .sh-checklist { display: flex; flex-direction: column; gap: 4px; max-height: 190px; overflow: auto; }
        .sh-number { width: 110px; }

        /* 配色方案对话框 */
        .sh-schemes { display: flex; flex-direction: row; gap: 12px; width: 780px; }
        .sh-scheme-list {
          width: 170px; max-height: 430px; overflow: auto; flex: none;
          display: flex; flex-direction: column; gap: 1px;
          padding: 2px; border: 1px solid #d0d0d0; border-radius: 2px; background: #ffffff;
        }
        .sh-scheme-item { padding: 3px 8px; border-radius: 2px; cursor: pointer; white-space: nowrap; }
        .sh-scheme-item.is-active { background: #cce8ff; }
        .sh-scheme-main { flex: 1 1 auto; min-width: 0; display: flex; flex-direction: column; gap: 6px; }
        .sh-scheme-grid { display: flex; flex-wrap: wrap; flex-direction: row; }
        .sh-color-field { width: 50%; box-sizing: border-box; padding-right: 10px; display: flex; flex-direction: row; align-items: center; gap: 6px; margin-bottom: 4px; }
        .sh-color-label { width: 54px; white-space: nowrap; }
        .sh-color-swatch { width: 22px; height: 22px; border: 1px solid #999999; border-radius: 2px; flex: none; }
        .sh-color-field .aw-textbox { width: 100px; }
        .sh-scheme-preview { padding: 8px 10px; border: 1px solid #b0b0b0; border-radius: 2px; display: flex; flex-direction: column; gap: 4px; }
        .sh-scheme-preview-colors { display: flex; flex-direction: row; }
        .sh-scheme-preview-colors > div { width: 22px; height: 14px; }
        .sh-scheme-buttons { display: flex; flex-direction: row; align-items: center; gap: 6px; margin-top: 4px; }
        .sh-scheme-left { display: flex; flex-direction: column; gap: 6px; width: 170px; flex: none; }
        .sh-scheme-left .sh-scheme-list { width: 100%; max-height: 360px; }
        .sh-rule-list { max-height: 130px; }
        .sh-rule-color { width: 96px; }
        .sh-rule-checks { display: flex; flex-wrap: wrap; flex-direction: row; gap: 4px 14px; }

        /* 用户密钥 / 主机密钥管理器 */
        .sh-keymanager { display: flex; flex-direction: column; gap: 8px; width: 780px; max-width: calc(100vw - 64px); }
        .sh-key-table {
          max-height: 240px; overflow: auto;
          display: flex; flex-direction: column;
          border: 1px solid #d0d0d0; border-radius: 2px; background: #ffffff;
        }
        .sh-key-row { display: flex; flex-direction: row; align-items: center; gap: 10px; padding: 4px 8px; cursor: pointer; }
        .sh-key-row:hover { background: #eef6fd; }
        .sh-key-row.is-active { background: #cce8ff; }
        .sh-key-head { background: #f3f3f3; color: #444444; font-weight: 600; cursor: default; }
        .sh-key-head:hover { background: #f3f3f3; }
        .sh-key-col { min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
        .sh-key-col-name { flex: 1.2 1 0; }
        .sh-key-col-alg { flex: 0 0 130px; }
        .sh-key-col-pass { flex: 0 0 44px; }
        .sh-key-col-pub { flex: 0 0 66px; }
        .sh-key-col-fp { flex: 1.6 1 0; font-family: Consolas, "Cascadia Mono", monospace; font-size: 12px; }
        .sh-key-col-host { flex: 0 0 230px; }
        .sh-key-col-hostalg { flex: 0 0 150px; }
        .sh-key-col-hostfp { flex: 1 1 0; font-family: Consolas, "Cascadia Mono", monospace; font-size: 12px; }
        .sh-key-empty { padding: 8px; color: #777777; }
        .sh-key-details {
          padding: 8px 10px;
          display: flex; flex-direction: column; gap: 5px;
          border: 1px solid #e1e1e1; border-radius: 2px; background: #fafafa;
        }
        .sh-key-details .sh-dialog-label { width: 68px; }
        .sh-key-public { flex: 1 1 auto; min-width: 0; overflow-wrap: anywhere; white-space: pre-wrap; }
        .sh-key-confirm {
          padding: 6px 8px;
          display: flex; flex-direction: column; gap: 6px;
          border: 1px solid #e9b9bd; border-radius: 2px; background: #fdecee; color: #7a0a16;
        }
        .sh-key-confirm-text { white-space: pre-wrap; }
        .sh-key-confirm-buttons { display: flex; flex-direction: row; justify-content: flex-end; gap: 6px; }
        .sh-key-message { white-space: pre-wrap; }

        /* 脚本管理器 */
        .sh-scripts .sh-key-table { max-height: 320px; }
        .sh-script-col-lang { flex: 0 0 110px; }
        .sh-script-col-time { flex: 0 0 160px; }

        /* 按键映射对话框 */
        .sh-keymap { display: flex; flex-direction: row; gap: 12px; width: 780px; max-width: calc(100vw - 64px); }
        .sh-keymap-list { width: 390px; max-height: 430px; flex: none; }
        .sh-keymap-item {
          display: flex; flex-direction: row; align-items: center; gap: 10px;
          padding: 3px 8px; border-radius: 2px; cursor: pointer; white-space: nowrap;
        }
        .sh-keymap-item.is-active { background: #cce8ff; }
        .sh-keymap-name { flex: 1 1 auto; min-width: 0; overflow: hidden; text-overflow: ellipsis; }
        .sh-keymap-keys { flex: 0 0 auto; color: #555555; font-family: Consolas, "Cascadia Mono", monospace; font-size: 12px; }
        .sh-keymap-keys.is-custom { color: #0d3d6e; font-weight: 600; }
        .sh-keymap-main { min-height: 340px; }
        .sh-keymap-title { font-weight: 600; color: #1b1b1b; padding: 2px 0; }
        .sh-keymap-current { display: flex; flex-direction: row; align-items: center; gap: 4px; color: #444; }
        .sh-keymap-current-keys { font-family: Consolas, "Cascadia Mono", monospace; color: #1b1b1b; }
        .sh-keymap-current-keys.is-custom { color: #0067c0; font-weight: 600; }
        .sh-keymap-capture {
          min-height: 44px; padding: 10px 12px;
          display: flex; align-items: center; justify-content: center;
          border: 1px dashed #8a8a8a; border-radius: 2px;
          background: #fafafa; color: #333;
          outline: none;
        }
        .sh-keymap-capture:focus { border-color: var(--sh-accent); background: #eef6fd; box-shadow: inset 0 0 0 1px var(--sh-accent); }

        /* 快速命令编辑对话框 */
        .sh-quickcommands .sh-quick-list { width: 190px; max-height: 360px; }

        /* ---------- 终端 */
        .sh-term {
          position: absolute; left: 0; right: 0; top: 0; bottom: 0;
          display: flex; flex-direction: column; min-height: 0;
        }
        .sh-term-pane { position: relative; flex: 1 1 auto; min-height: 0; min-width: 0; }
        .sh-term-overlay {
          position: absolute; left: 0; right: 0; top: 0; bottom: 0;
          display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 8px;
          padding: 24px;
          background: #000000; color: #d8d8d8;
        }
        .sh-term-overlay-title { font-size: 15px; color: #ffffff; }
        .sh-term-overlay-text { color: #aaaaaa; text-align: center; white-space: pre-wrap; max-width: 520px; }
        .sh-term-overlay-text.is-error { color: #ff7b84; }
        .sh-term-overlay-text.is-reconnect { color: #ffc46b; }
        .sh-term-overlay-actions { display: flex; flex-direction: row; gap: 8px; margin-top: 6px; }
        .sh-term-banner {
          position: absolute; left: 0; right: 0; top: 0; z-index: 1;
          height: 26px; padding: 0 8px;
          display: flex; flex-direction: row; align-items: center; gap: 6px;
          border-bottom: 1px solid #d9c28a;
          background: #fff3d6; color: #5c3d00;
          font-size: 12px;
        }
        .sh-term-banner .aw-button { min-height: 20px; height: 20px; padding: 0 9px; font-size: 12px; }
        .sh-term-banner.is-error { border-bottom-color: #e4a6ad; background: #fde8ea; color: #7a0a16; }
        .sh-term-banner.is-muted { border-bottom-color: #cfcfcf; background: #ececec; color: #444; }

        /* 查找栏已经移到窗口顶部（见上方的 .sh-findbar），这里不再有压在终端上的小面板 */

        /* 撰写栏：终端底部的多行输入区 */
        .sh-compose {
          flex: 0 0 auto;
          display: flex; flex-direction: row; align-items: stretch; gap: 6px;
          padding: 4px 6px;
          border-top: 1px solid #b9b9b9;
          background: #f0f0f0; color: var(--aw-text);
        }
        .sh-compose-label {
          flex: 0 0 auto; padding: 2px 4px;
          display: flex; align-items: flex-start;
          color: #555555; font-size: 12px; white-space: nowrap;
        }
        .sh-compose-inputwrap { flex: 1 1 auto; min-width: 0; display: flex; }
        .sh-compose-input { flex: 1 1 auto; min-width: 0; }
        .sh-compose .aw-textbox { flex: 1 1 auto; min-width: 0; }
        .sh-compose .aw-textbox input, .sh-compose .aw-textbox textarea {
          min-height: 54px; max-height: 140px; resize: none;
          font-family: inherit; font-size: 12px; line-height: 1.45;
          white-space: pre-wrap; overflow: auto;
        }
        .sh-compose .aw-button { align-self: flex-start; }
        .sh-compose-send { min-width: 66px; }
        .sh-compose-close { min-width: 52px; }

        /* 快速命令栏：终端标签底部一排编号按钮 */
        .sh-quickbar {
          flex: 0 0 auto; height: 25px; padding: 0 4px;
          display: flex; flex-direction: row; align-items: center; gap: 2px;
          border-top: 1px solid var(--sh-border);
          background: var(--sh-bar); color: var(--aw-text);
          overflow-x: auto; overflow-y: hidden;
        }
        .sh-quick-button {
          flex: 0 0 auto; height: 20px; padding: 0 7px;
          display: flex; flex-direction: row; align-items: center; gap: 4px;
          border: 1px solid #c4c4c4; border-radius: 2px;
          background: #ffffff; color: #1b1b1b;
          font-size: 12px; white-space: nowrap;
          cursor: pointer;
        }
        .sh-quick-button:hover { background: #e9f3fc; border-color: #7fb8ea; }
        .sh-quick-button:active { background: #cce4f8; }
        .sh-quick-button.is-empty { min-width: 24px; justify-content: center; color: #8a8a8a; }
        .sh-quick-button.is-disabled { color: #9d9d9d; background: #f2f2f2; }

        /* ---------- 文件标签（Xftp 风格双栏） */
        .sh-files {
          position: absolute; left: 0; right: 0; top: 0; bottom: 0;
          display: flex; flex-direction: column; min-height: 0;
          background: #ffffff; color: var(--aw-text);
        }
        .sh-files-panes {
          flex: 1 1 auto; min-height: 0; min-width: 0;
          display: flex; flex-direction: row; align-items: stretch;
          gap: 1px; background: #c9c9c9;
        }
        .sh-files-pane {
          flex: 1 1 0; min-width: 0; min-height: 0;
          display: flex; flex-direction: column;
          background: #ffffff;
        }
        .sh-files-pane.is-active { box-shadow: inset 0 0 0 1px #9cc8ee; }
        .sh-files-pane-head.is-active { background: #dcebf8; }
        .sh-files-pathhost { flex: 1 1 auto; min-width: 0; display: flex; }
        .sh-files-list:focus { outline: none; }
        .sh-files-row.is-selected { background: #cce4f8; }
        .sh-files-pane-head {
          flex: 0 0 auto; height: 26px; padding: 0 8px;
          display: flex; flex-direction: row; align-items: center; gap: 5px;
          background: #eef4fa; border-bottom: 1px solid #d5e2ef;
          color: #1f3b57; font-weight: 600;
        }
        .sh-files-pane-icon { flex: 0 0 auto; color: #3f6a93; }
        .sh-files-pane-title { flex: 1 1 auto; min-width: 0; overflow: hidden; white-space: nowrap; text-overflow: ellipsis; }
        .sh-files-pane-count { flex: 0 0 auto; color: #5b7288; font-weight: 400; font-size: 12px; }
        .sh-files-toolbar {
          flex: 0 0 auto; height: 28px; padding: 0 4px;
          display: flex; flex-direction: row; align-items: center; gap: 2px;
          border-bottom: 1px solid var(--sh-border); background: #f7f7f7;
        }
        .sh-files-toolbar .sh-toolbutton { width: 25px; height: 22px; }
        .sh-files-toolbar .sh-toolbutton.sh-files-transfer-button {
          width: auto; flex: 0 0 auto; padding: 0 7px;
          white-space: nowrap; font-size: 12px; color: #1f3b57;
        }
        .sh-files-toolbar .sh-files-pathhost .aw-textbox { width: 100%; }
        .sh-files-toolbar .sh-toolbutton.sh-files-bookmark-add { color: #b07d00; }
        .sh-files-path { flex: 1 1 auto; min-width: 0; height: 22px; margin-left: 2px; }
        .sh-files-bookmarks {
          flex: 0 0 auto; min-height: 24px; padding: 2px 6px;
          display: flex; flex-direction: row; align-items: center; gap: 4px; flex-wrap: wrap;
          border-bottom: 1px solid #e3e8ee; background: #fafcff;
        }
        .sh-files-bookmarks-label { flex: 0 0 auto; color: #6a7a8a; font-size: 12px; }
        .sh-bookmark {
          flex: 0 0 auto; height: 20px; padding: 0 2px 0 7px;
          display: flex; flex-direction: row; align-items: center; gap: 2px;
          border: 1px solid #c9d6e2; border-radius: 10px;
          background: #ffffff; color: #1f3b57; font-size: 12px;
          cursor: pointer; white-space: nowrap;
        }
        .sh-bookmark:hover { background: #eaf3fc; border-color: #9fc4e6; }
        .sh-bookmark.is-active { background: #cce4f8; border-color: #7fb8ea; }
        .sh-bookmark-remove {
          width: 16px; height: 16px; border-radius: 8px;
          display: flex; align-items: center; justify-content: center;
          color: #6a7a8a; font-size: 12px; line-height: 16px;
        }
        .sh-bookmark-remove:hover { background: #d6e6f4; color: #b10e1e; }
        .sh-files-listhead, .sh-files-row {
          display: flex; flex-direction: row; align-items: center;
        }
        .sh-files-listhead {
          flex: 0 0 auto; height: 22px; padding: 0 6px 0 4px;
          border-bottom: 1px solid #e0e0e0; background: #fafafa; color: #555555;
          font-size: 12px;
        }
        .sh-files-list {
          flex: 1 1 auto; min-height: 0; min-width: 0;
          overflow: auto; background: #ffffff;
        }
        .sh-files-row {
          height: 23px; padding: 0 6px 0 4px;
          white-space: nowrap; color: #1b1b1b;
        }
        .sh-files-row:hover { background: #eef6fd; }
        .sh-files-row.is-selected { background: #cce4f8; }
        .sh-files-row.is-dir .sh-files-cell-text { color: #1f3b57; }
        .sh-files-col-name {
          flex: 1 1 auto; min-width: 0;
          display: flex; flex-direction: row; align-items: center; gap: 5px;
          padding-right: 6px;
        }
        .sh-files-col-size {
          flex: 0 0 84px; min-width: 0;
          text-align: right; padding-right: 10px;
          overflow: hidden; white-space: nowrap; text-overflow: ellipsis;
          color: #444444;
        }
        .sh-files-col-time {
          flex: 0 0 118px; min-width: 0;
          overflow: hidden; white-space: nowrap; text-overflow: ellipsis;
          color: #555555;
        }
        .sh-files-row-icon { flex: 0 0 auto; color: #6b7c8f; }
        .sh-files-row.is-dir .sh-files-row-icon { color: #d39b00; }
        .sh-files-row.is-link .sh-files-row-icon { color: #4a7ba8; }
        .sh-files-cell-text { flex: 1 1 auto; min-width: 0; overflow: hidden; white-space: nowrap; text-overflow: ellipsis; }
        .sh-files-empty, .sh-files-error { padding: 12px 10px; color: #8a8a8a; white-space: pre-wrap; }
        .sh-files-error { color: var(--sh-bad); }
        .sh-files-footer {
          flex: 0 0 auto; height: 22px; padding: 0 8px;
          display: flex; flex-direction: row; align-items: center;
          border-top: 1px solid #e3e3e3; background: #fafafa; color: #444444;
          overflow: hidden; white-space: nowrap;
        }
        .sh-files-footer-text { flex: 1 1 auto; min-width: 0; overflow: hidden; white-space: nowrap; text-overflow: ellipsis; }
        .sh-files-footer-text.is-error { color: var(--sh-bad); }
        .sh-files-statusbar {
          flex: 0 0 auto; height: 23px; padding: 0 8px;
          display: flex; flex-direction: row; align-items: center; gap: 16px;
          border-top: 1px solid var(--sh-border); background: var(--sh-bar); color: #3c3c3c;
          font-size: 12px;
        }
        .sh-files-status-item { min-width: 0; overflow: hidden; white-space: nowrap; text-overflow: ellipsis; }
        .sh-files-status-local { flex: 1 1 50%; }
        .sh-files-status-remote { flex: 1 1 50%; }

        /* ---------- 传输队列面板（文件标签底部，可折叠） */
        .sh-transfer-panel {
          flex: 0 0 auto;
          display: flex; flex-direction: column;
          border-top: 1px solid var(--sh-border);
          background: #f6f6f6; color: var(--aw-text);
        }
        .sh-transfer-head {
          flex: 0 0 auto; height: 26px; padding: 0 6px 0 8px;
          display: flex; flex-direction: row; align-items: center; gap: 6px;
          background: #eef2f6; color: #1f3b57;
          border-bottom: 1px solid #dce3ea;
          cursor: pointer; user-select: none;
        }
        .sh-transfer-panel.is-collapsed .sh-transfer-head { border-bottom: 0; }
        .sh-transfer-twisty { flex: 0 0 auto; color: #4a6b8a; }
        .sh-transfer-title { flex: 0 0 auto; font-weight: 600; }
        .sh-transfer-summary {
          flex: 0 1 auto; min-width: 0;
          color: #5b6b7b; overflow: hidden; white-space: nowrap; text-overflow: ellipsis;
        }
        .sh-transfer-summary.is-bad { color: var(--sh-bad); }
        .sh-transfer-clear { min-height: 20px; height: 20px; padding: 0 8px; font-size: 12px; }
        .sh-transfer-list {
          flex: 0 0 auto; max-height: 150px; overflow: auto;
          display: flex; flex-direction: column;
          background: #ffffff;
        }
        .sh-transfer-empty { padding: 8px 10px; color: #8a8a8a; }
        .sh-transfer-row {
          flex: 0 0 auto; height: 28px; padding: 0 8px;
          display: flex; flex-direction: row; align-items: center; gap: 8px;
          border-bottom: 1px solid #eeeeee;
          white-space: nowrap;
        }
        .sh-transfer-row:hover { background: #f4f9fe; }
        .sh-transfer-name { flex: 1.1 1 0; min-width: 60px; overflow: hidden; text-overflow: ellipsis; }
        .sh-transfer-dir { flex: 0 0 34px; color: #4a6b8a; }
        .sh-transfer-progress { flex: 1.4 1 0; min-width: 120px; display: flex; flex-direction: row; align-items: center; gap: 6px; }
        .sh-transfer-progressbar {
          flex: 1 1 auto; min-width: 50px; height: 8px;
          border: 1px solid #c4cdd6; border-radius: 4px;
          background: #eef1f4; overflow: hidden;
        }
        .sh-transfer-progressfill { height: 100%; background: #2d8ad6; }
        .sh-transfer-row.is-done .sh-transfer-progressfill { background: var(--sh-ok); }
        .sh-transfer-row.is-failed .sh-transfer-progressfill { background: var(--sh-bad); }
        .sh-transfer-row.is-cancelled .sh-transfer-progressfill { background: #9a9a9a; }
        .sh-transfer-progress-text { flex: 0 0 auto; min-width: 132px; color: #555555; font-size: 12px; }
        .sh-transfer-status { flex: 1 1 0; min-width: 50px; overflow: hidden; text-overflow: ellipsis; color: #444444; }
        .sh-transfer-row.is-failed .sh-transfer-status { color: var(--sh-bad); }
        .sh-transfer-row.is-done .sh-transfer-status { color: var(--sh-ok); }
        .sh-transfer-actions { flex: 0 0 54px; display: flex; flex-direction: row; justify-content: flex-end; gap: 4px; }
        .sh-transfer-action { min-height: 20px; height: 20px; padding: 0 7px; font-size: 12px; }

        /* ---------- 右键菜单（自绘：框架的上下文菜单不能挂在自绘表面这类自定义元素上） */
        .sh-context-backdrop { position: fixed; left: 0; right: 0; top: 0; bottom: 0; z-index: 900; }
        .sh-contextmenu {
          position: fixed; z-index: 901;
          min-width: 168px;
          display: flex; flex-direction: column;
          padding: 2px 1px;
          border: 1px solid #c4c4c4; border-radius: 3px;
          background: #fbfbfb;
          box-shadow: 3px 3px 8px #0004;
        }
        .sh-contextmenu-row {
          position: relative;
          height: 22px; padding: 0 12px 0 28px;
          display: flex; flex-direction: row; align-items: center; gap: 24px;
          white-space: nowrap;
          color: #1b1b1b;
        }
        .sh-contextmenu-row:hover { background: #91c9f7; }
        .sh-contextmenu-row.is-disabled { color: #9d9d9d; }
        .sh-contextmenu-row.is-disabled:hover { background: transparent; }
        .sh-contextmenu-gesture { margin-left: auto; color: #666; }
        .sh-contextmenu-check { position: absolute; left: 9px; width: 13px; height: 13px; color: #1b1b1b; }
        .sh-contextmenu-separator { height: 1px; margin: 3px 6px; background: #d7d7d7; }

        /* ---------- 没有标签时的内容区 */
        .sh-welcome {
          position: absolute; left: 0; right: 0; top: 0; bottom: 0;
          display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 8px;
          background: #ffffff; color: #6a6a6a;
        }
        .sh-welcome-title { font-size: 22px; font-weight: 600; color: #1f3b57; letter-spacing: 1px; }

        /* ---------- 远程桌面（RDP）标签：连上以后画面（另一个进程的子窗口）盖满内容区；没连上时显示状态与连接 / 取消 / 关闭按钮 */
        .sh-rdp {
          position: absolute; left: 0; right: 0; top: 0; bottom: 0;
          background: #141414; color: #dddddd;
        }
        .sh-rdp-surface { position: absolute; left: 0; right: 0; top: 0; bottom: 0; }
        .sh-rdp-card {
          position: absolute; left: 0; right: 0; top: 0; bottom: 0;
          display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 8px;
          padding: 24px;
        }
        .sh-rdp-icon { color: #9ec7ee; }
        .sh-rdp-title { font-size: 15px; font-weight: 600; color: #ffffff; }
        .sh-rdp-target { color: #aaaaaa; font-size: 13px; }
        .sh-rdp-status { font-size: 13px; color: #bbbbbb; text-align: center; white-space: pre-wrap; max-width: 560px; }
        .sh-rdp-status.is-error { color: #ff7b84; }
        .sh-rdp-actions { display: flex; flex-direction: row; gap: 8px; margin-top: 6px; }
        .sh-rdp-note { color: #888888; font-size: 12px; text-align: center; max-width: 560px; margin-top: 2px; }

        .aw-button { min-height: 24px; }
        """;
}
