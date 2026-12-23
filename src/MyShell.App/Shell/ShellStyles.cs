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
        .sh-menubar .aw-menu-item { min-height: 20px; padding: 1px 8px; border-radius: 2px; }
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
          height: 30px; padding: 0 4px;
          display: flex; flex-direction: row; align-items: center; gap: 1px;
        }
        .sh-toolbar.is-docked { border-bottom: 1px solid var(--sh-border); }
        .sh-toolbutton {
          width: 27px; height: 25px; padding: 0;
          display: flex; align-items: center; justify-content: center;
          border: 0; border-radius: 2px;
          background: transparent; color: var(--aw-text);
        }
        .sh-toolbutton:hover { background: var(--sh-hover); }
        .sh-toolbutton:active { background: var(--sh-pressed); }
        .sh-toolbutton.is-on { background: var(--sh-accent-soft); color: var(--sh-accent); }
        .sh-toolbutton.is-disabled { color: #a0a0a0; background: transparent; }
        .sh-tool-separator { width: 1px; height: 18px; margin: 0 5px; background: #c9c9c9; }

        .sh-addressbar {
          height: 28px; padding: 0 6px;
          display: flex; flex-direction: row; align-items: center; gap: 3px;
          border-bottom: 1px solid var(--sh-border);
        }
        .sh-address-input { flex: 1 1 auto; min-width: 0; height: 22px; }

        .sh-tabbar {
          height: 29px; padding: 3px 6px 0;
          display: flex; flex-direction: row; align-items: stretch; gap: 0;
          background: var(--sh-bar);
        }
        .sh-tablist {
          flex: 1 1 auto; min-width: 0;
          display: flex; flex-direction: row; align-items: stretch;
          overflow-x: auto; overflow-y: hidden;
        }
        .sh-tab {
          position: relative;
          flex: 0 1 auto; min-width: 96px; max-width: 220px; height: 26px;
          padding: 0 6px 0 9px; margin-right: 1px;
          display: flex; flex-direction: row; align-items: center; gap: 6px;
          border: 1px solid #c9c9c9; border-bottom: 0;
          border-radius: 3px 3px 0 0;
          background: var(--sh-tab); color: var(--sh-tab-text);
        }
        .sh-tab:hover { background: #eaeaea; }
        .sh-tab.is-active {
          background: #ffffff; color: var(--aw-text);
          border-color: #b5b5b5;
        }
        .sh-tab.is-active::before {
          content: ""; position: absolute; left: -1px; right: -1px; top: -1px; height: 2px;
          background: var(--sh-accent);
        }
        .sh-tab-icon { flex: 0 0 auto; color: #4a6b8a; }
        .sh-tab-title {
          flex: 1 1 auto; min-width: 0;
          overflow: hidden; white-space: nowrap; text-overflow: ellipsis;
        }
        .sh-tab-state {
          flex: 0 0 auto; width: 8px; height: 8px; border-radius: 4px;
          background: transparent;
        }
        .sh-tab-state[data-state="connecting"] { background: var(--sh-warn); }
        .sh-tab-state[data-state="connected"] { background: var(--sh-ok); }
        .sh-tab-state[data-state="disconnected"], .sh-tab-state[data-state="failed"] { background: var(--sh-bad); }
        .sh-tab-close {
          flex: 0 0 auto; width: 17px; height: 17px; padding: 0;
          display: flex; align-items: center; justify-content: center;
          border: 0; border-radius: 2px;
          background: transparent; color: #5a5a5a;
          visibility: hidden;
        }
        .sh-tab:hover .sh-tab-close, .sh-tab.is-active .sh-tab-close { visibility: visible; }
        .sh-tab-close:hover { background: #d2d2d2; color: #000; }
        .sh-tabbar .sh-toolbutton { height: 23px; margin-top: 1px; }

        /* ---------- 内容区 */
        .sh-body {
          flex: 1 1 auto; min-height: 0;
          display: flex; flex-direction: row; align-items: stretch;
          border-top: 1px solid #b5b5b5;
          background: #ffffff;
        }
        .sh-panel-resizer {
          flex: 0 0 auto; width: 5px; margin: 0 -2px; z-index: 2;
          cursor: ew-resize;
        }
        .sh-panel-resizer:hover, .sh-panel-resizer.is-dragging { background: var(--sh-accent-soft); }
        .sh-content { position: relative; flex: 1 1 auto; min-width: 0; }

        .sh-statusbar {
          height: 24px; padding: 0 8px;
          display: flex; flex-direction: row; align-items: center; gap: 0;
          border-top: 1px solid var(--sh-border);
          color: #3c3c3c;
        }
        .sh-status-item {
          display: flex; flex-direction: row; align-items: center; gap: 4px;
          margin-right: 16px;
          white-space: nowrap;
        }
        .sh-status-spacer { flex: 1 1 auto; }
        .sh-status-item.is-muted { color: #8a8a8a; }
        .sh-status-item.is-bad { color: var(--sh-bad); }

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
        .sh-choices { flex: 1 1 auto; display: flex; flex-direction: row; gap: 4px; }
        .sh-choice {
          flex: 1 1 auto; height: 24px; padding: 0 6px;
          display: flex; align-items: center; justify-content: center;
          border: 1px solid #adadad; border-radius: 2px;
          background: #fbfbfb; color: #333;
        }
        .sh-choice:hover { background: #e9e9e9; }
        .sh-choice.is-active { background: #cce4f8; border-color: #0067c0; color: #0d3d6e; }
        .sh-checklist { display: flex; flex-direction: column; gap: 4px; max-height: 190px; overflow: auto; }

        /* ---------- 终端 */
        .sh-term { position: absolute; left: 0; right: 0; top: 0; bottom: 0; }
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

        .aw-button { min-height: 24px; }
        """;
}
