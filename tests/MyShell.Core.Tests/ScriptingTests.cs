using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using MyShell.Core.Scripting;
using MyShell.TermCore;
using XtermSharp.Net;

namespace MyShell.Core.Tests;

/// <summary>脚本引擎：Jint 跑 JavaScript（xsh 对象模型）、Python 桥接的 JSON 行协议与端到端运行。</summary>
public sealed class ScriptingTests
{
    sealed class CaptureSender : ITerminalSender
    {
        readonly List<byte> _sent = [];

        public string Text
        {
            get { lock (_sent) return Encoding.UTF8.GetString(_sent.ToArray()); }
        }

        public void Send(ReadOnlySpan<byte> data)
        {
            lock (_sent) _sent.AddRange(data.ToArray());
        }

        public void Resize(int columns, int rows, int widthPixels, int heightPixels) { }
    }

    /// <summary>假的脚本宿主：一个真实终端会话、记录对话框调用、按队列回答输入框。</summary>
    sealed class TestHost : IScriptHost
    {
        public TerminalSession? Session { get; set; }
        public string SessionName { get; set; } = "测试会话";
        public List<(string Text, string Title)> Messages { get; } = [];
        public Queue<string?> Prompts { get; } = new();
        public List<(string Text, string Title)> PromptRequests { get; } = [];
        public int DisconnectCount { get; private set; }

        public TerminalSession? CurrentSession => Session;
        public string CurrentSessionName => SessionName;

        public Task ShowMessageAsync(string text, string title)
        {
            Messages.Add((text, title));
            return Task.CompletedTask;
        }

        public Task<string?> PromptAsync(string text, string title)
        {
            PromptRequests.Add((text, title));
            return Task.FromResult(Prompts.Count > 0 ? Prompts.Dequeue() : null);
        }

        public void Disconnect() => DisconnectCount++;
    }

    static TerminalSession NewSession(int rows = 4, int cols = 50) =>
        new(new TerminalOptions { Cols = cols, Rows = rows, Scrollback = 100 });

    static void Feed(TerminalSession session, string text) => session.Feed(Encoding.UTF8.GetBytes(text));

    // ------------------------------------------------------------ JavaScript（Jint）

    [Fact]
    public void JavaScript_Send经真实终端会话发送并读屏幕()
    {
        var session = NewSession();
        var sender = new CaptureSender();
        session.Sender = sender;
        Feed(session, "第一行\r\n第二行");
        var host = new TestHost { Session = session };

        var result = JavaScriptRunner.Run("""
            xsh.Session.Send("echo 你好\r");
            xsh.Screen.Send("tail");
            var lines = xsh.Screen.GetLines();
            lines[0] + "|" + lines[1]
            """, host);

        Assert.True(result.Success, result.Error);
        Assert.Equal("echo 你好\rtail", sender.Text);
        Assert.Equal("第一行|第二行", result.Output);
        Assert.Contains("第一行", JavaScriptRunner.Run("xsh.Screen.Get()", host).Output);
    }

    [Fact]
    public void JavaScript_SendLine补回车并支持Sleep()
    {
        var session = NewSession();
        var sender = new CaptureSender();
        session.Sender = sender;
        var host = new TestHost { Session = session };

        var result = JavaScriptRunner.Run("xsh.Session.SendLine('ls'); xsh.Session.Sleep(1); 'ok'", host);

        Assert.True(result.Success, result.Error);
        Assert.Equal("ls\r", sender.Text);
        Assert.Equal("ok", result.Output);
    }

    [Fact]
    public void JavaScript_WaitForString等到屏幕出现文字返回真()
    {
        var session = NewSession();
        var host = new TestHost { Session = session };
        _ = Task.Run(async () =>
        {
            await Task.Delay(120, TestContext.Current.CancellationToken);
            Feed(session, "准备完成\r\n");
        }, TestContext.Current.CancellationToken);

        var result = JavaScriptRunner.Run("xsh.Session.WaitForString('准备完成', 3000)", host);

        Assert.True(result.Success, result.Error);
        Assert.Equal("true", result.Output);
    }

    [Fact]
    public void JavaScript_WaitForString超时返回假不抛异常()
    {
        var session = NewSession();
        var host = new TestHost { Session = session };

        var result = JavaScriptRunner.Run("""
            var sessionResult = xsh.Session.WaitForString("永远不出现", 120);
            var screenResult = xsh.Screen.WaitForString("永远不出现", 0);
            sessionResult + "," + screenResult
            """, host);

        Assert.True(result.Success, result.Error);
        Assert.Equal("false,false", result.Output);
    }

    [Fact]
    public void JavaScript_ScreenWaitForString与Session语义相同()
    {
        var session = NewSession();
        var host = new TestHost { Session = session };
        _ = Task.Run(async () =>
        {
            await Task.Delay(100, TestContext.Current.CancellationToken);
            Feed(session, "屏幕-就绪");
        }, TestContext.Current.CancellationToken);

        var result = JavaScriptRunner.Run("xsh.Screen.WaitForString('屏幕-就绪', 3000)", host);

        Assert.True(result.Success, result.Error);
        Assert.Equal("true", result.Output);
    }

    [Fact]
    public void JavaScript_Dialog消息框与输入框()
    {
        var host = new TestHost();
        host.Prompts.Enqueue("输入的回答");

        var result = JavaScriptRunner.Run("""
            xsh.Dialog.MsgBox("一段提示", "脚本标题");
            xsh.Dialog.MsgBox("默认标题");
            var answer = xsh.Dialog.Prompt("请输入名字");
            var cancelled = xsh.Dialog.Prompt("会取消的问题", "标题二");
            answer + "|" + (cancelled === null)
            """, host);

        Assert.True(result.Success, result.Error);
        Assert.Equal("输入的回答|true", result.Output);
        Assert.Equal(2, host.Messages.Count);
        Assert.Equal(("一段提示", "脚本标题"), host.Messages[0]);
        Assert.Equal(("默认标题", "MyShell 脚本"), host.Messages[1]);
        Assert.Equal(2, host.PromptRequests.Count);
        Assert.Equal(("请输入名字", "MyShell 脚本"), host.PromptRequests[0]);
        Assert.Equal(("会取消的问题", "标题二"), host.PromptRequests[1]);
    }

    [Fact]
    public void JavaScript_没有活动会话时报错()
    {
        var host = new TestHost { Session = null };

        var send = JavaScriptRunner.Run("xsh.Session.Send('x')", host);
        var wait = JavaScriptRunner.Run("xsh.Screen.WaitForString('x', 10)", host);

        Assert.False(send.Success);
        Assert.Contains("当前没有打开的终端会话", send.Error);
        Assert.False(wait.Success);
        Assert.Contains("当前没有打开的终端会话", wait.Error);
    }

    [Fact]
    public void JavaScript_脚本抛错返回失败与说明()
    {
        var result = JavaScriptRunner.Run("throw new Error('故意出错')", new TestHost());

        Assert.False(result.Success);
        Assert.Contains("故意出错", result.Error);
    }

    [Fact]
    public void JavaScript_断开调用宿主断开()
    {
        var host = new TestHost { Session = NewSession() };

        var result = JavaScriptRunner.Run("xsh.Session.Disconnect()", host);

        Assert.True(result.Success, result.Error);
        Assert.Equal(1, host.DisconnectCount);
    }

    [Fact]
    public void JavaScript_脚本不能拿到CLR类型()
    {
        var result = JavaScriptRunner.Run("'' + xsh.Session.GetType()", new TestHost { Session = NewSession() });

        Assert.False(result.Success);
    }

    // ------------------------------------------------------------ Python 桥接

    static async Task<JsonDocument> CallAsync(StreamWriter writer, StreamReader reader, string json)
    {
        await writer.WriteLineAsync(json.AsMemory(), TestContext.Current.CancellationToken);
        string? line = await reader.ReadLineAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(line);
        return JsonDocument.Parse(line);
    }

    static string Request(string token, string method, string parameters = "{}") =>
        "{\"token\":\"" + token + "\",\"method\":\"" + method + "\",\"params\":" + parameters + "}";

    [Fact]
    public async Task Python桥接_令牌不对回错误并断开连接()
    {
        var host = new TestHost { Session = NewSession() };
        using var bridge = new PythonBridge(host);
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, bridge.Port, TestContext.Current.CancellationToken);
        using var reader = new StreamReader(client.GetStream(), new UTF8Encoding(false));
        using var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };

        using (var reply = await CallAsync(writer, reader, Request("错的令牌", "screen.get")))
        {
            Assert.False(reply.RootElement.GetProperty("ok").GetBoolean());
            Assert.Contains("令牌", reply.RootElement.GetProperty("error").GetString());
        }
        // 令牌不对的连接被关掉：再读就是文件结尾
        Assert.Null(await reader.ReadLineAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Python桥接_JSON行协议发送等待读屏幕与对话框()
    {
        var session = NewSession();
        var sender = new CaptureSender();
        session.Sender = sender;
        Feed(session, "桥接屏幕\r\n第二行");
        var host = new TestHost { Session = session };
        host.Prompts.Enqueue("桥接回答");
        using var bridge = new PythonBridge(host);
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, bridge.Port, TestContext.Current.CancellationToken);
        using var reader = new StreamReader(client.GetStream(), new UTF8Encoding(false));
        using var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };

        using (var reply = await CallAsync(writer, reader, Request(bridge.Token, "send", "{\"text\":\"echo 桥接\\r\"}")))
            Assert.True(reply.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("echo 桥接\r", sender.Text);

        using (var reply = await CallAsync(writer, reader, Request(bridge.Token, "screen.get")))
            Assert.Contains("桥接屏幕", reply.RootElement.GetProperty("result").GetString());

        using (var reply = await CallAsync(writer, reader, Request(bridge.Token, "screen.getLines")))
            Assert.Equal("桥接屏幕", reply.RootElement.GetProperty("result")[0].GetString());

        _ = Task.Run(async () =>
        {
            await Task.Delay(100, TestContext.Current.CancellationToken);
            Feed(session, "\r\n桥接完成");
        }, TestContext.Current.CancellationToken);
        using (var reply = await CallAsync(writer, reader, Request(bridge.Token, "waitForString", "{\"text\":\"桥接完成\",\"timeoutMs\":3000}")))
            Assert.True(reply.RootElement.GetProperty("result").GetBoolean());

        using (var reply = await CallAsync(writer, reader, Request(bridge.Token, "dialog.msgBox", "{\"text\":\"桥接提示\",\"title\":\"桥接标题\"}")))
            Assert.True(reply.RootElement.GetProperty("ok").GetBoolean());
        using (var reply = await CallAsync(writer, reader, Request(bridge.Token, "dialog.prompt", "{\"text\":\"桥接问题\"}")))
            Assert.Equal("桥接回答", reply.RootElement.GetProperty("result").GetString());
        Assert.Equal(("桥接提示", "桥接标题"), host.Messages[0]);
        Assert.Equal(("桥接问题", "MyShell 脚本"), host.PromptRequests[0]);
    }

    [Fact]
    public async Task Python桥接_没有会话时回错误()
    {
        var host = new TestHost { Session = null };
        using var bridge = new PythonBridge(host);
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, bridge.Port, TestContext.Current.CancellationToken);
        using var reader = new StreamReader(client.GetStream(), new UTF8Encoding(false));
        using var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };

        using var reply = await CallAsync(writer, reader, Request(bridge.Token, "send", "{\"text\":\"x\"}"));
        Assert.False(reply.RootElement.GetProperty("ok").GetBoolean());
        Assert.Contains("当前没有打开的终端会话", reply.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public void Python桥接_写出xsh模块文件且脚本库不把它当脚本()
    {
        string root = Path.Combine(Path.GetTempPath(), "myshell-script-" + Guid.NewGuid().ToString("N"));
        try
        {
            string module = PythonBridge.WriteClientModule(root);
            Assert.Equal(Path.Combine(root, "xsh.py"), module);
            string source = File.ReadAllText(module);
            Assert.Contains("class XshError", source);
            Assert.Contains("Session = _Session()", source);

            File.WriteAllText(Path.Combine(root, "b.js"), "1");
            File.WriteAllText(Path.Combine(root, "a.py"), "print(1)");
            File.WriteAllText(Path.Combine(root, "readme.txt"), "x");
            var scripts = ScriptLibrary.List(root);
            Assert.Equal(["a.py", "b.js"], scripts.Select(script => script.Name));
            Assert.Equal(["Python", "JavaScript"], scripts.Select(script => script.Language));
            Assert.False(ScriptLibrary.IsScriptFile(module));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task Python脚本_端到端通过桥接发送等待与输入框()
    {
        string? python = PythonInterpreter.Find();
        Assert.SkipWhen(python is null, "这台机器上没有找到 Python 解释器");
        string root = Path.Combine(Path.GetTempPath(), "myshell-script-run-" + Guid.NewGuid().ToString("N"));
        string scripts = Path.Combine(root, "Scripts");
        Directory.CreateDirectory(scripts);
        string script = Path.Combine(root, "探针脚本.py");
        File.WriteAllText(script, """
import xsh

xsh.Session.Send("echo Python脚本\r")
print("脚本开始")
answer = xsh.Dialog.Prompt("脚本提问")
assert answer == "脚本回答", answer
assert xsh.Session.WaitForString("Python完成", 3000)
print("脚本结束")
""", new UTF8Encoding(false));
        var session = NewSession();
        var sender = new CaptureSender();
        session.Sender = sender;
        var host = new TestHost { Session = session };
        host.Prompts.Enqueue("脚本回答");
        _ = Task.Run(async () =>
        {
            await Task.Delay(200, TestContext.Current.CancellationToken);
            Feed(session, "\r\nPython完成");
        }, TestContext.Current.CancellationToken);

        var result = await Task.Run(() => new ScriptRunner(host).RunFile(script, scripts));

        Assert.True(result.Success, result.Error);
        Assert.Equal("echo Python脚本\r", sender.Text);
        Assert.Contains("脚本开始", result.Output);
        Assert.Contains("脚本结束", result.Output);
        Assert.Equal(("脚本提问", "MyShell 脚本"), host.PromptRequests[0]);
        Assert.True(File.Exists(Path.Combine(scripts, "xsh.py")));
        try { Directory.Delete(root, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}