using AwAUI.Platform;
using AwAUI.UI;
using MyShell.App.Shell;
using MyShell.Core.Security;
using MyShell.Core.Sessions;
using MyShell.TermCore;
using ButtonCtl = AwAUI.Controls.Button;
using CheckBoxCtl = AwAUI.Controls.CheckBox;
using ComboBoxCtl = AwAUI.Controls.ComboBox;
using NumericUpDownCtl = AwAUI.Controls.NumericUpDown;
using TextBoxCtl = AwAUI.Controls.TextBox;

namespace MyShell.App.Dialogs;

/// <summary>
/// 会话属性对话框：新建或编辑一个会话条目。表单里编辑的是条目的副本，
/// 确定时把副本作为结果交出去（由工作区写进会话库），取消时什么也不改。
/// </summary>
public sealed class SessionPropertiesDialog : DialogRequest<SessionEntry?>
{
    public SessionPropertiesDialog(SessionEntry? entry, string? folder = null)
    {
        EditedId = entry?.Id;
        Original = entry?.Clone() ?? new SessionEntry { Folder = folder ?? "" };
        IsNew = entry is null;
        Title = IsNew ? "新建会话属性" : "会话属性";
    }

    /// <summary>正在编辑的副本。</summary>
    public SessionEntry Original { get; }

    /// <summary>被编辑的会话在会话库里的编号；新建时为空。确定之后结果按这个编号写回原来的会话文件。</summary>
    public string? EditedId { get; }

    public bool IsNew { get; }

    protected override SessionEntry? CancelledResult => null;
}

/// <summary>
/// 会话属性的表单：左边是类别，右边是这一类的设置，最下面是确定和取消。
/// 文字类的字段直接写回条目的副本；选中哪个类别、认证方法、两个「记住」复选框是表单自己的状态。
/// </summary>
public sealed partial class PropertiesForm : Component
{
    const int ConnectionPage = 0, AuthenticationPage = 1, TerminalPage = 2, TunnelPage = 3;
    static readonly string[] PageNames = ["连接", "认证", "终端", "隧道"];

    public PropertiesForm()
    {
        _savedPassword = _savedPassphrase = Secret.Empty;
    }

    public PropertiesForm(SessionPropertiesDialog dialog)
    {
        Dialog = dialog;
        _protocol = dialog.Original.Protocol;
        _method = dialog.Original.AuthMethod;
        _rememberPassword = !dialog.Original.Password.IsEmpty;
        _rememberPassphrase = !dialog.Original.KeyPassphrase.IsEmpty;
        _savedPassword = dialog.Original.Password;
        _savedPassphrase = dialog.Original.KeyPassphrase;
    }

    public SessionPropertiesDialog Dialog { get; set; } = null!;

    // 打开对话框时保存着的密文：输入框被清空时恢复成它
    readonly Secret _savedPassword, _savedPassphrase;

    [State] private int _page;
    [State] private SessionProtocol _protocol;
    [State] private AuthMethod _method;
    [State] private int _serialRefresh;
    [State] private bool _rememberPassword;
    [State] private bool _rememberPassphrase;
    [State] private int _tunnelRevision;
    [State] private string? _tunnelError;
    readonly TunnelDraft _tunnelDraft = new();

    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        var entry = Dialog.Original;

        var nav = new Div { Class = "sh-props-nav" };
        for (int i = 0; i < PageNames.Length; i++)
        {
            int index = i;
            nav.Children.Add(new Div
            {
                Class = Cx("sh-props-navitem", ("is-active", index == Page)),
                OnClick = _ => Page = index,
                Children = { new Text(PageNames[i]) },
            });
        }

        var footer = new Div { Class = "sh-props-foot" };
        footer.Children.Add(new ButtonCtl { Children = [new Text("确定")], IsAccent = true, OnClick = _ => Submit(workspace) });
        footer.Children.Add(new ButtonCtl { Children = [new Text("取消")], OnClick = _ => Dialog.Cancel() });

        Node page = Page switch
        {
            AuthenticationPage => BuildAuthenticationPage(entry, workspace),
            TerminalPage => BuildTerminalPage(entry, workspace),
            TunnelPage => BuildTunnelPage(entry),
            _ => BuildConnectionPage(entry, workspace),
        };
        return new Div
        {
            Class = "sh-props",
            Children =
            {
                nav,
                new Div { Class = "sh-props-page", Children = { page, footer } },
            },
        };
    }

    // ------------------------------------------------------------ 连接

    Node BuildConnectionPage(SessionEntry entry, WorkspaceStore workspace)
    {
        var protocols = new Div { Class = "sh-dialog-row sh-choices" };
        foreach (var (protocol, label) in new[]
        {
            (SessionProtocol.Ssh, "SSH(S)"),
            (SessionProtocol.Telnet, "Telnet(T)"),
            (SessionProtocol.Rlogin, "Rlogin(R)"),
            (SessionProtocol.Serial, "串口(E)"),
            (SessionProtocol.LocalShell, "本地终端(L)"),
            (SessionProtocol.Ftp, "FTP(F)"),
            (SessionProtocol.Ftps, "FTPS(S)"),
            (SessionProtocol.Rdp, "RDP(D)"),
        })
        {
            var choice = protocol;
            protocols.Children.Add(new Div
            {
                Key = "protocol:" + choice,
                Class = Cx("sh-choice", ("is-active", choice == Protocol)),
                OnClick = _ =>
                {
                    // 从 SSH 的默认端口切到别的协议时顺手换成各自的默认端口
                    if (Protocol == SessionProtocol.Ssh && entry.Port == 22)
                    {
                        if (choice == SessionProtocol.Telnet) entry.Port = 23;
                        else if (choice == SessionProtocol.Rlogin) entry.Port = 513;
                        else if (choice == SessionProtocol.Ftp) entry.Port = 21;
                        else if (choice == SessionProtocol.Ftps) entry.Port = 990;
                        else if (choice == SessionProtocol.Rdp) entry.Port = 3389;
                    }
                    else if (Protocol == SessionProtocol.Rdp && entry.Port == 3389 && choice == SessionProtocol.Ssh)
                    {
                        entry.Port = 22;
                    }
                    Protocol = choice;
                },
                Children = { new Text(label) },
            });
        }

        bool local = Protocol == SessionProtocol.LocalShell;
        bool plain = Protocol is SessionProtocol.Telnet or SessionProtocol.Rlogin;
        bool fileTransfer = Protocol is SessionProtocol.Ftp or SessionProtocol.Ftps;
        bool rdp = Protocol == SessionProtocol.Rdp;
        var note = Group("说明",
            new TextBoxCtl { Key = "conn-note", DefaultText = entry.Note ?? "", AcceptsReturn = true, Watermark = local ? "这个本地终端是做什么的……" : "这台机器是做什么的、怎么登录……", TextChanged = value => entry.Note = value });
        if (Protocol == SessionProtocol.Serial)
        {
            // 端口列表在点「刷新」时重读一遍（_serialRefresh 是状态，读了它就会跟着重建这页）
            _ = SerialRefresh;
            var serial = entry.Serial;
            string currentPort = (serial.PortName ?? "").Trim();
            var portNames = SerialSettings.AvailablePorts().ToList();
            if (currentPort.Length > 0 && !portNames.Contains(currentPort, StringComparer.OrdinalIgnoreCase))
                portNames.Insert(0, currentPort);
            string[] ports = [.. portNames];
            Node portControl;
            if (ports.Length > 0)
            {
                portControl = ChoiceCombo(ports, name => name,
                    Array.FindIndex(ports, name => name.Equals(currentPort, StringComparison.OrdinalIgnoreCase)),
                    index => { if (index >= 0 && index < ports.Length) serial.PortName = ports[index]; }, "serial-port:combo");
            }
            else
            {
                portControl = Text(serial.PortName, value => serial.PortName = value, "没有找到串口，可以手动填写，例如 COM3", "serial-port:text");
            }
            var portField = DialogLayer.Field("串口(P):", portControl);
            portField.Children.Add(new ButtonCtl { Key = "serial-refresh", Children = [new Text("刷新")], OnClick = _ => SerialRefresh++ });

            int[] standardBaudRates = [300, 1200, 2400, 4800, 9600, 14400, 19200, 38400, 57600, 115200, 230400, 460800, 921600];
            var baudList = standardBaudRates.ToList();
            if (!baudList.Contains(serial.BaudRate)) baudList.Insert(0, serial.BaudRate);
            int[] baudRates = [.. baudList];
            int[] dataBitsValues = [5, 6, 7, 8];
            SerialParity[] parities = [SerialParity.None, SerialParity.Odd, SerialParity.Even, SerialParity.Mark, SerialParity.Space];
            string[] parityNames = ["无（None）", "奇校验（Odd）", "偶校验（Even）", "标记（Mark）", "空格（Space）"];
            SerialStopBits[] stopBitsValues = [SerialStopBits.One, SerialStopBits.OnePointFive, SerialStopBits.Two];
            string[] stopBitsNames = ["1 位", "1.5 位", "2 位"];
            SerialHandshake[] handshakes = [SerialHandshake.None, SerialHandshake.XOnXOff, SerialHandshake.RequestToSend, SerialHandshake.RequestToSendXOnXOff];
            string[] handshakeNames = ["无（None）", "软件流控（XOn/XOff）", "硬件流控（RTS/CTS）", "软件加硬件流控（RTS/CTS + XOn/XOff）"];

            var baud = ChoiceCombo(baudRates, number => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Array.IndexOf(baudRates, serial.BaudRate),
                index => { if (index >= 0 && index < baudRates.Length) serial.BaudRate = baudRates[index]; }, "serial-baud");
            var dataBits = ChoiceCombo(dataBitsValues, number => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Array.IndexOf(dataBitsValues, serial.DataBits),
                index => { if (index >= 0 && index < dataBitsValues.Length) serial.DataBits = dataBitsValues[index]; }, "serial-databits");
            var parity = ChoiceCombo(parityNames, label => label,
                Array.IndexOf(parities, serial.Parity),
                index => { if (index >= 0 && index < parities.Length) serial.Parity = parities[index]; }, "serial-parity");
            var stopBits = ChoiceCombo(stopBitsNames, label => label,
                Array.IndexOf(stopBitsValues, serial.StopBits),
                index => { if (index >= 0 && index < stopBitsValues.Length) serial.StopBits = stopBitsValues[index]; }, "serial-stopbits");
            var handshake = ChoiceCombo(handshakeNames, label => label,
                Array.IndexOf(handshakes, serial.Handshake),
                index => { if (index >= 0 && index < handshakes.Length) serial.Handshake = handshakes[index]; }, "serial-handshake");

            return Stack(
                PageCaption("设置会话的名称、串口参数和连接方式。"),
                Group("常规",
                    DialogLayer.Field("协议(O):", protocols),
                    DialogLayer.Field("名称(N):", Text(entry.Name, value => entry.Name = value, key: "conn-name")),
                    DialogLayer.Field("分组(G):", Text(entry.Folder, value => entry.Folder = value, "用斜线分层，例如 生产环境/华东", "conn-folder"))),
                Group("串口参数",
                    portField,
                    DialogLayer.Field("波特率(B):", baud),
                    DialogLayer.Field("数据位(D):", dataBits),
                    DialogLayer.Field("校验(Y):", parity),
                    DialogLayer.Field("停止位(S):", stopBits),
                    DialogLayer.Field("流控(F):", handshake)),
                Group("连接",
                    Row(
                        // 非受控：勾选状态由控件自己记着（条目不是状态，界面不会因为改了它而重建）
                        new CheckBoxCtl { Key = "conn-auto-reconnect", DefaultIsChecked = entry.AutoReconnect, IsCheckedChanged = value => entry.AutoReconnect = value == true, Children = [new Text("断了以后自动重新连接(R)")] },
                        DialogLayer.Field("最多试(次)(M):", Number(entry.ReconnectLimit, 0, 100, value => entry.ReconnectLimit = (int)(value ?? 5), "conn-reconnect-limit")))),
                note);
        }
        if (local)
        {
            return Stack(
                PageCaption("设置本地终端的名称、要启动的命令和工作目录。"),
                Group("常规",
                    DialogLayer.Field("协议(O):", protocols),
                    DialogLayer.Field("名称(N):", Text(entry.Name, value => entry.Name = value, key: "conn-name")),
                    DialogLayer.Field("分组(F):", Text(entry.Folder, value => entry.Folder = value, "用斜线分层，例如 生产环境/华东", "conn-folder"))),
                Group("本地终端",
                    DialogLayer.Field("命令(C):", Text(entry.LocalCommand, value => entry.LocalCommand = value, "cmd.exe（也可以是 powershell.exe、wsl.exe 等）", "local-command")),
                    DialogLayer.Field("工作目录(D):", Text(entry.LocalWorkingDirectory, value => entry.LocalWorkingDirectory = value, "留空时用当前用户的主目录", "local-workdir"))),
                note);
        }
        if (plain)
        {
            return Stack(
                PageCaption(Protocol == SessionProtocol.Rlogin ? "设置 Rlogin 会话的主机、端口和连接参数。" : "设置 Telnet 会话的主机、端口和连接参数。"),
                Group("常规",
                    DialogLayer.Field("协议(O):", protocols),
                    DialogLayer.Field("名称(N):", Text(entry.Name, value => entry.Name = value, key: "conn-name")),
                    DialogLayer.Field("主机(H):", Text(entry.Host, value => entry.Host = value, "主机名或 IP 地址", "conn-host")),
                    DialogLayer.Field("端口(P):", Number(entry.Port, 1, 65535, value => entry.Port = (int)(value ?? (Protocol == SessionProtocol.Rlogin ? 513 : 23)), "conn-port")),
                    DialogLayer.Field("用户名(U):", Text(entry.UserName, value => entry.UserName = value, Protocol == SessionProtocol.Rlogin ? "远端登录用户名（Rlogin 握手时发送）" : "登录用的用户名", "conn-username")),
                    DialogLayer.Field("分组(F):", Text(entry.Folder, value => entry.Folder = value, "用斜线分层，例如 生产环境/华东", "conn-folder"))),
                Group("连接",
                    DialogLayer.Field("超时(秒)(T):", Number(entry.ConnectTimeoutSeconds, 1, 600, value => entry.ConnectTimeoutSeconds = (int)(value ?? 20), "conn-timeout")),
                    DialogLayer.Field("保活(秒)(K):", Number(entry.KeepAliveSeconds, 0, 86400, value => entry.KeepAliveSeconds = (int)(value ?? 0), "conn-keepalive")),
                    Row(
                        // 非受控：勾选状态由控件自己记着（条目不是状态，界面不会因为改了它而重建）
                        new CheckBoxCtl { Key = "conn-auto-reconnect", DefaultIsChecked = entry.AutoReconnect, IsCheckedChanged = value => entry.AutoReconnect = value == true, Children = [new Text("断了以后自动重新连接(R)")] },
                        DialogLayer.Field("最多试(次)(M):", Number(entry.ReconnectLimit, 0, 100, value => entry.ReconnectLimit = (int)(value ?? 5), "conn-reconnect-limit")))),
                note);
        }
        if (rdp)
        {
            return Stack(
                PageCaption("设置远程桌面（RDP）会话的主机、端口和登录凭据；远程桌面在独立的窗口里打开。"),
                Group("常规",
                    DialogLayer.Field("协议(O):", protocols),
                    DialogLayer.Field("名称(N):", Text(entry.Name, value => entry.Name = value, key: "conn-name")),
                    DialogLayer.Field("主机(H):", Text(entry.Host, value => entry.Host = value, "主机名或 IP 地址", "conn-host")),
                    DialogLayer.Field("端口(P):", Number(entry.Port, 1, 65535, value => entry.Port = (int)(value ?? 3389), "conn-rdp-port")),
                    DialogLayer.Field("用户名(U):", Text(entry.UserName, value => entry.UserName = value, "登录远程桌面用的用户名", "conn-username")),
                    // RDP 没有连接时单独问密码的流程：填了就保存；已经保存的密码不回显
                    DialogLayer.Field("密码(P):", new TextBoxCtl
                    {
                        Key = "conn-rdp-password",
                        IsPassword = true,
                        Watermark = _savedPassword.IsEmpty ? "" : "已保存（输入新的可以替换）",
                        TextChanged = value => entry.Password = value.Length > 0 ? workspace.Protector.Protect(value) : _savedPassword,
                    }),
                    DialogLayer.Field("分组(F):", Text(entry.Folder, value => entry.Folder = value, "用斜线分层，例如 生产环境/华东", "conn-folder"))),
                note);
        }
        if (fileTransfer)
        {
            return Stack(
                PageCaption(Protocol == SessionProtocol.Ftps
                    ? "设置 FTPS（安全文件传输协议）会话的主机、端口和登录凭据。990 端口用隐式加密，其它端口用显式加密。"
                    : "设置 FTP（文件传输协议）会话的主机、端口和登录凭据。"),
                Group("常规",
                    DialogLayer.Field("协议(O):", protocols),
                    DialogLayer.Field("名称(N):", Text(entry.Name, value => entry.Name = value, key: "conn-name")),
                    DialogLayer.Field("主机(H):", Text(entry.Host, value => entry.Host = value, "主机名或 IP 地址", "conn-host")),
                    DialogLayer.Field("端口(P):", Number(entry.Port, 1, 65535, value => entry.Port = (int)(value ?? (Protocol == SessionProtocol.Ftps ? 990 : 21)), "conn-port")),
                    DialogLayer.Field("用户名(U):", Text(entry.UserName, value => entry.UserName = value, "登录用的用户名", "conn-username")),
                    // FTP / FTPS 没有连接时单独问密码的流程，填了就保存；已经保存的密码不回显
                    DialogLayer.Field("密码(P):", new TextBoxCtl
                    {
                        Key = "conn-ftp-password",
                        IsPassword = true,
                        Watermark = _savedPassword.IsEmpty ? "" : "已保存（输入新的可以替换）",
                        TextChanged = value => entry.Password = value.Length > 0 ? workspace.Protector.Protect(value) : _savedPassword,
                    }),
                    DialogLayer.Field("分组(F):", Text(entry.Folder, value => entry.Folder = value, "用斜线分层，例如 生产环境/华东", "conn-folder"))),
                note);
        }
        return Stack(
            PageCaption("设置 SSH 会话的主机、端口和连接参数；用户名和登录凭据在「认证」页里设置。"),
            Group("常规",
                DialogLayer.Field("协议(O):", protocols),
                DialogLayer.Field("名称(N):", Text(entry.Name, value => entry.Name = value, key: "conn-name")),
                DialogLayer.Field("主机(H):", Text(entry.Host, value => entry.Host = value, "主机名或 IP 地址", "conn-host")),
                DialogLayer.Field("端口(P):", Number(entry.Port, 1, 65535, value => entry.Port = (int)(value ?? 22), "conn-port")),
                DialogLayer.Field("分组(F):", Text(entry.Folder, value => entry.Folder = value, "用斜线分层，例如 生产环境/华东", "conn-folder"))),
            Group("连接",
                DialogLayer.Field("超时(秒)(T):", Number(entry.ConnectTimeoutSeconds, 1, 600, value => entry.ConnectTimeoutSeconds = (int)(value ?? 20), "conn-timeout")),
                DialogLayer.Field("保活(秒)(K):", Number(entry.KeepAliveSeconds, 0, 86400, value => entry.KeepAliveSeconds = (int)(value ?? 0), "conn-keepalive")),
                Row(
                    // 非受控：勾选状态由控件自己记着（条目不是状态，界面不会因为改了它而重建）
                    new CheckBoxCtl { Key = "conn-auto-reconnect", DefaultIsChecked = entry.AutoReconnect, IsCheckedChanged = value => entry.AutoReconnect = value == true, Children = [new Text("断了以后自动重新连接(R)")] },
                    DialogLayer.Field("最多试(次)(M):", Number(entry.ReconnectLimit, 0, 100, value => entry.ReconnectLimit = (int)(value ?? 5), "conn-reconnect-limit")))),
            note);
    }

    // ------------------------------------------------------------ 认证

    Node BuildAuthenticationPage(SessionEntry entry, WorkspaceStore workspace)
    {
        var methods = new Div { Class = "sh-dialog-row sh-choices" };
        foreach (var (method, label) in new[] { (AuthMethod.Password, "密码(W)"), (AuthMethod.PublicKey, "公钥(K)"), (AuthMethod.KeyboardInteractive, "键盘交互(I)") })
        {
            var choice = method;
            methods.Children.Add(new Div
            {
                Key = "auth-method:" + choice,
                Class = Cx("sh-choice", ("is-active", choice == Method)),
                OnClick = _ => Method = choice,
                Children = { new Text(label) },
            });
        }

        // 能当跳板机的是会话库里的其它连接类会话（不含正在编辑的这个：表单里的副本编号已经变了，按原来的编号比）
        var jumps = new Div { Class = "sh-checklist" };
        bool any = false;
        foreach (var candidate in workspace.Catalog.Value.Sessions.OrderBy(s => s.Name, StringComparer.CurrentCulture))
        {
            if (candidate.Id == Dialog.EditedId || candidate.Protocol is not (SessionProtocol.Ssh or SessionProtocol.Telnet)) continue;
            any = true;
            var jump = candidate;
            jumps.Children.Add(new CheckBoxCtl
            {
                Key = jump.Id,
                DefaultIsChecked = entry.JumpSessionIds.Contains(jump.Id),
                IsCheckedChanged = value =>
                {
                    var ids = entry.JumpSessionIds.ToHashSet();
                    if (value == true) ids.Add(jump.Id);
                    else ids.Remove(jump.Id);
                    entry.JumpSessionIds = ids.ToList();
                },
                Children = [new Text(jump.Name)],
            });
        }
        if (!any) jumps.Children.Add(new Div { Class = "sh-props-caption", Children = { new Text("会话库里还没有别的会话可以当跳板机。") } });

        var keyFile = DialogLayer.Field("私钥文件(K):", Text(entry.PrivateKeyPath, value => entry.PrivateKeyPath = value, key: "auth-keyfile"));
        keyFile.Children.Add(new ButtonCtl { Key = "auth-browse", Children = [new Text("浏览(B)…")], OnClick = _ => BrowseKey(entry, workspace) });

        string methodHint = Method switch
        {
            AuthMethod.PublicKey => "用私钥文件登录；私钥有口令时在下面填写口令。",
            AuthMethod.KeyboardInteractive => "按服务器的提问逐条回答（例如密码、验证码、动态口令）。",
            _ => "用用户名和密码登录；服务器要求时还会走键盘交互式认证。",
        };
        return Stack(
            PageCaption("设置登录这台主机时使用的身份验证方式。"),
            Group("登录方法",
                DialogLayer.Field("方法(M):", methods),
                PageCaption(methodHint)),
            Group("用户身份",
                DialogLayer.Field("用户名(U):", Text(entry.UserName, value => entry.UserName = value, key: "auth-username")),
                SecretField("密码(P):", _savedPassword, value => entry.Password = value is null ? _savedPassword : workspace.Protector.Protect(value),
                    RememberPassword, value => RememberPassword = value, "auth-password")),
            Group("公钥",
                keyFile,
                SecretField("口令(H):", _savedPassphrase, value => entry.KeyPassphrase = value is null ? _savedPassphrase : workspace.Protector.Protect(value),
                    RememberPassphrase, value => RememberPassphrase = value, "auth-passphrase")),
            Group("跳板机",
                PageCaption("通过会话库里的其它连接（跳板机）转发到这台主机，可以多选。"),
                jumps));
    }

    void BrowseKey(SessionEntry entry, WorkspaceStore workspace) => _ = BrowseKeyAsync(entry, workspace);

    async Task BrowseKeyAsync(SessionEntry entry, WorkspaceStore workspace)
    {
        var picked = await Platform.Files.PickFilesAsync(new FilePickerOptions { Title = "选择私钥文件" }, CancellationToken.None);
        if (picked.Status == PickerStatus.Ok && picked.Value is { Count: > 0 } files) entry.PrivateKeyPath = files[0].Path;
        // 条目不是状态，改了它界面不会自己动：回到界面线程上让表单重建一次，输入框里才显示选中的文件
        await workspace.ToUi();
        Invalidate();
    }

    // ------------------------------------------------------------ 终端

    Node BuildTerminalPage(SessionEntry entry, WorkspaceStore workspace)
    {
        var palettes = workspace.PalettesList;
        var scheme = new ComboBoxCtl
        {
            Key = "term-scheme",
            Placeholder = "跟随全局设置",
            ItemsSource = palettes,
            ItemText = item => item is TerminalPalette palette ? palette.Name : "",
            SelectedIndex = IndexOfScheme(palettes, entry.Terminal.ColorScheme),
            SelectedIndexChanged = index => entry.Terminal.ColorScheme = index >= 0 && index < palettes.Count ? palettes[index].Name : "",
        };
        var highlightNames = workspace.HighlightSetsList.Select(set => set.Name).ToList();
        var highlight = new ComboBoxCtl
        {
            Key = "term-highlight",
            Placeholder = "不使用",
            ItemsSource = highlightNames,
            SelectedIndex = highlightNames.FindIndex(name => name.Equals(entry.Terminal.HighlightSet, StringComparison.OrdinalIgnoreCase)),
            SelectedIndexChanged = index => entry.Terminal.HighlightSet = index >= 0 && index < highlightNames.Count ? highlightNames[index] : null,
        };
        return Stack(
            PageCaption("设置这个会话的终端外观和行为；留空的项跟随全局设置。"),
            Group("字体与配色",
                DialogLayer.Field("字体(Y):", Text(entry.Terminal.FontFamily, value => entry.Terminal.FontFamily = value.Length > 0 ? value : null, "跟随全局设置", "term-font")),
                DialogLayer.Field("双字体(W):", Text(entry.Terminal.WideFontFamily, value => entry.Terminal.WideFontFamily = value.Length > 0 ? value : null, "跟随全局设置（中日韩文字用的字体）", "term-widefont")),
                DialogLayer.Field("字号(S):", Number(entry.Terminal.FontSize ?? 0, 0, 72, value => entry.Terminal.FontSize = value is > 0 ? value : null, "term-fontsize")),
                DialogLayer.Field("配色方案(C):", scheme),
                DialogLayer.Field("突出显示集(G):", highlight)),
            Group("终端",
                DialogLayer.Field("终端类型(T):", Text(entry.Terminal.TerminalType, value => entry.Terminal.TerminalType = value.Length > 0 ? value : null, "xterm-256color", "term-type")),
                DialogLayer.Field("回滚行数(B):", Number(entry.Terminal.ScrollbackLines ?? 1024, 0, 1000000, value => entry.Terminal.ScrollbackLines = (int)(value ?? 1024), "term-scrollback"))));
    }

    static int IndexOfScheme(IReadOnlyList<TerminalPalette> palettes, string? name)
    {
        for (int i = 0; i < palettes.Count; i++)
            if (palettes[i].Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    // ------------------------------------------------------------ 隧道

    Node BuildTunnelPage(SessionEntry entry)
    {
        _ = TunnelRevision;
        var rules = new Div { Class = "sh-tunnel-rules" };
        if (entry.Tunnels.Count == 0)
            rules.Children.Add(new Div { Class = "sh-props-caption", Children = { new Text("还没有端口转发规则。") } });
        for (int i = 0; i < entry.Tunnels.Count; i++)
        {
            int index = i;
            TunnelRule rule = entry.Tunnels[i];
            var row = new Div { Key = rule, Class = "sh-tunnel-rule" };
            row.Children.Add(new Div { Class = "sh-tunnel-rule-text", Children = { new Text($"{index + 1}. {rule.Describe()}") } });
            row.Children.Add(new CheckBoxCtl
            {
                Key = "enabled",
                DefaultIsChecked = rule.Enabled,
                IsCheckedChanged = value => rule.Enabled = value == true,
                Children = [new Text("启用")],
            });
            row.Children.Add(new ButtonCtl
            {
                Key = "delete",
                Children = [new Text("删除")],
                OnClick = _ =>
                {
                    if (index >= 0 && index < entry.Tunnels.Count) entry.Tunnels.RemoveAt(index);
                    TunnelRevision = TunnelRevision + 1;
                },
            });
            rules.Children.Add(row);
        }

        var addButton = new ButtonCtl
        {
            Key = "tunnel-add",
            Children = [new Text("添加(A)")],
            IsAccent = true,
            OnClick = _ =>
            {
                TunnelRule rule = _tunnelDraft.ToRule();
                if (rule.Validate() is { } problem)
                {
                    TunnelError = problem;
                    TunnelRevision = TunnelRevision + 1;
                    return;
                }
                entry.Tunnels.Add(rule);
                TunnelError = null;
                TunnelRevision = TunnelRevision + 1;
            },
        };
        return Stack(
            PageCaption("设置打开这个会话时自动建立的端口转发规则。"),
            Group("已添加的规则", rules),
            Group("添加端口转发",
                PageCaption(TunnelEditor.Hint),
                TunnelEditor.Build(_tunnelDraft, () => TunnelRevision = TunnelRevision + 1),
                Row(addButton),
                TunnelError is { Length: > 0 } error
                    ? new Div { Class = "sh-props-caption", Style = "color: #b10e1e;", Children = { new Text(error) } }
                    : new Div { Style = "display: none;" }));
    }

    // ------------------------------------------------------------ 确定

    /// <summary>检查必填项；都填了就把副本交出去。</summary>
    void Submit(WorkspaceStore workspace)
    {
        var entry = Dialog.Original;
        entry.Protocol = Protocol;
        entry.Name = entry.Name.Trim();
        entry.Host = entry.Host.Trim();
        entry.UserName = entry.UserName.Trim();
        entry.AuthMethod = Method;
        if (entry.Name.Length == 0)
        {
            workspace.ShowNotice("会话需要一个名字", isError: true);
            return;
        }
        if (entry.Protocol == SessionProtocol.Serial)
        {
            entry.Serial.PortName = (entry.Serial.PortName ?? "").Trim();
            if (entry.Serial.Validate() is { } problem)
            {
                workspace.ShowNotice("串口设置：" + problem, isError: true);
                return;
            }
        }
        else if (entry.Protocol == SessionProtocol.LocalShell)
        {
            // 本地终端：命令与工作目录留空就用默认值（cmd.exe、用户主目录）
            entry.LocalCommand = string.IsNullOrWhiteSpace(entry.LocalCommand) ? null : entry.LocalCommand.Trim();
            entry.LocalWorkingDirectory = string.IsNullOrWhiteSpace(entry.LocalWorkingDirectory) ? null : entry.LocalWorkingDirectory.Trim();
        }
        else if (entry.Host.Length == 0)
        {
            workspace.ShowNotice("主机不能是空的", isError: true);
            return;
        }
        // 端口转发的规则也检查一遍（不管启用没启用，保存下来的内容都应该合法）
        for (int i = 0; i < entry.Tunnels.Count; i++)
        {
            TunnelRule rule = entry.Tunnels[i];
            rule.LocalHost = (rule.LocalHost ?? "").Trim();
            rule.RemoteHost = (rule.RemoteHost ?? "").Trim();
            if (rule.Validate() is { } problem)
            {
                workspace.ShowNotice($"第 {i + 1} 条隧道规则有问题：{problem}", isError: true);
                return;
            }
        }
        // 没勾「记住」的不保存：连接的时候再问（FTP / FTPS / RDP 没有单独的密码提问流程，填了就保存）
        if (!RememberPassword && entry.Protocol is not (SessionProtocol.Ftp or SessionProtocol.Ftps or SessionProtocol.Rdp)) entry.Password = Secret.Empty;
        if (!RememberPassphrase) entry.KeyPassphrase = Secret.Empty;
        Dialog.Submit(entry);
    }

    // ------------------------------------------------------------ 表单零件

    /// <summary>几组设置上下排开。</summary>
    static Div Stack(params Node[] groups)
    {
        var stack = new Div { Class = "sh-props-stack" };
        foreach (var group in groups) stack.Children.Add(group);
        return stack;
    }

    static Div PageCaption(string text) => new() { Class = "sh-props-caption", Children = { new Text(text) } };

    static Div Group(string caption, params Node[] rows)
    {
        var group = new Div { Class = "sh-props-group" };
        if (caption.Length > 0) group.Children.Add(new Div { Class = "sh-props-caption", Children = { new Text(caption) } });
        foreach (var row in rows) group.Children.Add(row);
        return group;
    }

    static Div Row(params Node[] cells)
    {
        var row = new Div { Class = "sh-dialog-row" };
        foreach (var cell in cells) row.Children.Add(cell);
        return row;
    }

    /// <summary>下拉选择；<paramref name="selectedIndex"/> 是当前选中项的下标（-1 表示没选中），换选时把新下标交给 <paramref name="set"/>。</summary>
    static ComboBoxCtl ChoiceCombo<T>(IReadOnlyList<T> items, Func<T, string> text, int selectedIndex, Action<int> set, string? key = null) => new()
    {
        Key = key,
        ItemsSource = items.ToArray(),
        ItemText = item => item is T value ? text(value) : "",
        SelectedIndex = selectedIndex,
        SelectedIndexChanged = set,
    };

    /// <summary>单行文字输入；初值是 <paramref name="current"/>，输入时写回 <paramref name="set"/>。</summary>
    static TextBoxCtl Text(string? current, Action<string> set, string? watermark = null, string? key = null) => new()
    {
        Key = key,
        DefaultText = current ?? "",
        Watermark = watermark,
        TextChanged = set,
    };

    /// <summary>整数输入；初值是 <paramref name="current"/>，可以留空（留空时交给 <paramref name="set"/> 的是 <c>null</c>）。</summary>
    static NumericUpDownCtl Number(double? current, double minimum, double maximum, Action<double?> set, string? key = null) => new()
    {
        Key = key,
        Class = "sh-number",
        DefaultValue = current,
        Minimum = minimum,
        Maximum = maximum,
        Increment = 1,
        ClipValueToMinMax = true,
        ValueChanged = set,
    };

    /// <summary>
    /// 一个密码项：输入框和旁边的「记住」复选框。已经保存的密文不能还原成明文放进输入框（这是有意的），
    /// 所以输入框一开始是空的，不动它就保持原来保存的值；输入了新的就替换，清空又回到原来的。
    /// <paramref name="setSecret"/> 收到的是新密码的明文；输入框被清空时是 <c>null</c>，表示恢复 <paramref name="saved"/>。
    /// </summary>
    static Div SecretField(string label, Secret saved, Action<string?> setSecret, bool remember, Action<bool> setRemember, string key)
    {
        var box = new TextBoxCtl
        {
            Key = key + ":box",
            IsPassword = true,
            Watermark = saved.IsEmpty ? "" : "已保存（输入新的可以替换）",
            TextChanged = value => setSecret(value.Length > 0 ? value : null),
        };
        var row = DialogLayer.Field(label, box);
        row.Children.Add(new CheckBoxCtl { Key = key + ":remember", IsChecked = remember, IsCheckedChanged = value => setRemember(value == true), Children = [new Text("记住(R)")] });
        return row;
    }
}
