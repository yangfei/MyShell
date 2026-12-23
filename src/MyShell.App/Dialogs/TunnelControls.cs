using AwAUI.UI;
using MyShell.Core.Sessions;
using ComboBoxCtl = AwAUI.Controls.ComboBox;
using NumericUpDownCtl = AwAUI.Controls.NumericUpDown;
using TextBoxCtl = AwAUI.Controls.TextBox;

namespace MyShell.App.Dialogs;

/// <summary>录入一条隧道规则的草稿字段（会话属性的「隧道」页与「隧道」对话框共用）。</summary>
sealed class TunnelDraft
{
    public TunnelKind Kind { get; set; } = TunnelKind.Local;
    public string LocalHost { get; set; } = "127.0.0.1";
    public int LocalPort { get; set; }
    public string RemoteHost { get; set; } = "127.0.0.1";
    public int RemotePort { get; set; }

    public TunnelRule ToRule() => new()
    {
        Kind = Kind,
        Enabled = true,
        LocalHost = (LocalHost ?? "").Trim(),
        LocalPort = LocalPort,
        RemoteHost = (RemoteHost ?? "").Trim(),
        RemotePort = RemotePort,
    };
}

/// <summary>隧道规则录入控件的公共部分：类型下拉、本地地址/端口、远端地址/端口。</summary>
static class TunnelEditor
{
    static readonly string[] KindNames = ["本地转发（-L）", "远程转发（-R）", "动态转发（-D）"];

    public const string Hint = "本地转发：监听本机，经连接转到远端；远程转发：在远端监听，经连接转到本机；动态转发：在本机开 SOCKS 代理。";

    /// <summary>
    /// 生成录入控件；类型切换时调用 <paramref name="onLayoutChanged"/> 让表单重建一次，
    /// 这样动态转发时能把远端地址/端口隐藏起来。
    /// </summary>
    public static Node Build(TunnelDraft draft, Action onLayoutChanged)
    {
        var kind = new ComboBoxCtl
        {
            Key = "tunnel-kind",
            ItemsSource = KindNames,
            ItemText = item => item as string ?? "",
            SelectedIndex = draft.Kind switch { TunnelKind.Remote => 1, TunnelKind.Dynamic => 2, _ => 0 },
            SelectedIndexChanged = index =>
            {
                TunnelKind next = index switch { 1 => TunnelKind.Remote, 2 => TunnelKind.Dynamic, _ => TunnelKind.Local };
                if (next == draft.Kind) return;
                draft.Kind = next;
                onLayoutChanged();
            },
        };
        var editor = new Div { Class = "sh-tunnel-editor" };
        editor.Children.Add(DialogLayer.Field("类型(T):", kind));
        editor.Children.Add(DialogLayer.Field("本地地址(L):", new TextBoxCtl
        {
            Key = "tunnel-local-host",
            DefaultText = draft.LocalHost,
            Watermark = draft.Kind == TunnelKind.Remote ? "本机目标地址，例如 127.0.0.1" : "本机监听地址，默认 127.0.0.1",
            TextChanged = value => draft.LocalHost = value,
        }));
        editor.Children.Add(DialogLayer.Field("本地端口(P):", PortBox(draft.LocalPort, value => draft.LocalPort = value, "tunnel-local-port")));
        if (draft.Kind != TunnelKind.Dynamic)
        {
            editor.Children.Add(DialogLayer.Field(draft.Kind == TunnelKind.Remote ? "远端监听地址(R):" : "远端目标地址(R):", new TextBoxCtl
            {
                Key = "tunnel-remote-host",
                DefaultText = draft.RemoteHost,
                Watermark = "远端主机名或 IP 地址",
                TextChanged = value => draft.RemoteHost = value,
            }));
            editor.Children.Add(DialogLayer.Field(draft.Kind == TunnelKind.Remote ? "远端监听端口(Q):" : "远端目标端口(Q):",
                PortBox(draft.RemotePort, value => draft.RemotePort = value, "tunnel-remote-port")));
        }
        return editor;
    }

    static NumericUpDownCtl PortBox(int current, Action<int> set, string key) => new()
    {
        Key = key,
        Class = "sh-number",
        DefaultValue = current,
        Minimum = 0,
        Maximum = 65535,
        Increment = 1,
        ClipValueToMinMax = true,
        ValueChanged = value => set((int)(value ?? 0)),
    };
}