using System.Diagnostics;
using System.Globalization;
using System.Text;
using AwAUI;
using AwAUI.Desktop;
using AwAUI.Graphics;
using AwAUI.Imaging;
using AwAUI.Rhi.D3D11;
using AwAUI.Text;
using MyShell.TermCore;
using AwAUI.UI;
using Color = AwAUI.Color;
using XtermSharp.Net;

namespace MyShell.App.TerminalUi;

/// <summary>
/// 技术验证实验 1：终端绘制性能。
/// 不开窗口，把一块画着中英混排终端网格的自绘表面渲染到离屏目标，量三个数：
/// “录制”是把绘制指令写进画布的时间；“显卡”是显卡光栅化的时间；
/// “整帧”是标脏、协调、提交、等显卡完成的全部时间（不含向屏幕呈现的等待）。
/// 加 --png 路径 可把首帧存成图片，用来人工检查画面。
/// 用法：MyShell --bench [--software] [--cols 200] [--rows 60] [--size 14] [--scale 1.5] [--frames 200] [--verbose]
/// </summary>
internal static class TerminalBench
{
    public static int Run(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        bool software = Has(args, "--software");
        bool verbose = Has(args, "--verbose");
        string? png = Value(args, "--png");
        int cols = Int(args, "--cols", 200);
        int rows = Int(args, "--rows", 60);
        int frames = Int(args, "--frames", 200);
        float size = Float(args, "--size", 14f);
        float scale = Float(args, "--scale", 1f);

        var platform = DesktopPlatform.Create();
        using var backend = DesktopPlatform.CreateRenderer(!software);
        backend.Degraded += message => Console.Error.WriteLine("[渲染后端降级] " + message);
        // 桌面端默认得到一个“显卡优先、失败回退软件”的包装后端
        var d3d = backend as D3D11RenderBackend;
        bool onGpu = d3d is { IsSoftwareFallback: false };

        var textEngine = new DefaultTextEngine(SystemFonts.CreateCollection());
        var metrics = TerminalMetrics.Create(textEngine.Fonts, "Consolas", size, 1.0f, scale);
        var renderer = new TerminalRenderer(metrics, textEngine.Fonts, "zh-CN");
        var terminal = new Terminal(new TerminalDelegate(), new TerminalOptions { Cols = cols, Rows = rows, Scrollback = 5000 });
        FeedSample(terminal, rows, 0);
        if (Has(args, "--dump"))
        {
            var cells = new CellView[64];
            for (int r = 0; r < Math.Min(rows, 8); r++)
            {
                TerminalScreen.ReadRow(terminal, r, cells);
                var text = new StringBuilder();
                var layout = new StringBuilder();
                for (int c = 0; c < cells.Length; c++)
                {
                    int code = cells[c].Code;
                    text.Append(code == 0 ? '·' : char.ConvertFromUtf32(code));
                    layout.Append(code == 0 ? '_' : code < 128 ? (char)code : '#').Append(cells[c].Width).Append(' ');
                }
                Console.WriteLine($"[第 {r} 行] {text}");
                Console.WriteLine($"[格宽]  {layout}");
            }
        }

        int deviceWidth = (int)MathF.Ceiling(cols * metrics.CellWidth * scale);
        int deviceHeight = (int)MathF.Ceiling(rows * metrics.CellHeight * scale);
        using var target = backend.CreateOffscreenTarget(new PixelSize(deviceWidth, deviceHeight), scale);

        var pipeline = new RenderPipeline(textEngine);
        pipeline.SetViewport(new Size(deviceWidth / scale, deviceHeight / scale), scale);
        var root = new UIRoot { Pipeline = pipeline };

        double recordMs = 0;
        var surfaceRef = new Ref<Element>();
        var surface = new DrawingSurface
        {
            Ref = surfaceRef,
            Style = $"width: {deviceWidth / scale}px; height: {deviceHeight / scale}px;",
            Draw = ctx =>
            {
                long started = Stopwatch.GetTimestamp();
                renderer.DrawRows(ctx.DrawingContext, terminal, 0, terminal.Rows - 1, ctx.ContentBox);
                recordMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            },
        };
        root.Mount(surface);
        var element = (DrawingSurfaceElement)surfaceRef.Current!;
        // 渲染目标的底色故意用窗口的浅灰而不是黑色：哪一格的背景没画到，哪里就会露出浅灰
        var options = new RenderOptions(Color.FromRgb(0xf3, 0xf3, 0xf3), visualSlots: pipeline.VisualSlots);

        Console.WriteLine($"渲染路径: {backend.Name}（{(onGpu ? "显卡" : "软件渲染")}）");
        Console.WriteLine($"网格 {cols}×{rows}  字号 {size}  缩放 {scale}  格宽 {metrics.CellWidth}px  行高 {metrics.CellHeight}px  基线 {metrics.Baseline}px  画布 {deviceWidth}×{deviceHeight} 设备像素");

        // 先确认画面里确实有字
        element.InvalidatePaint();
        root.RunFrame();
        target.Render(pipeline.Frame, options);
        d3d?.WaitForGpu();
        var firstFrame = ReadPixels(target, deviceWidth, deviceHeight);
        if (png is not null)
        {
            using var bitmap = Bitmap.FromRgbaUnpremultiplied(firstFrame, new PixelSize(deviceWidth, deviceHeight));
            PngCodec.Save(bitmap, png);
            Console.WriteLine($"首帧已存为图片: {png}");
        }
        Console.WriteLine($"有墨迹的像素占比: {CountInk(firstFrame):P1}");
        if (verbose) Console.Error.WriteLine("[实验] 首帧已渲染");

        Measure("整屏重绘（每帧全部行都变）", allRows: true);
        Measure("局部重绘（每帧只有 3 行变）", allRows: false);
        root.Unmount();
        (platform as IDisposable)?.Dispose();
        return 0;

        void Measure(string title, bool allRows)
        {
            const int warmup = 30;
            var record = new double[frames];
            var gpuTime = new double[frames];
            var frame = new double[frames];
            for (int i = -warmup; i < frames; i++)
            {
                if (allRows)
                {
                    terminal.Feed("\x1b[H\x1b[2J");
                    FeedSample(terminal, rows, i);
                    renderer.MarkAllDirty();
                }
                else
                {
                    int first = (Math.Abs(i) * 7) % Math.Max(1, rows - 3);
                    terminal.Feed($"\x1b[{first + 1};1H\x1b[33m局部更新第 {i} 帧：中文与 English 混排，数字 0123456789\x1b[0m\x1b[K");
                    terminal.Feed($"\x1b[{first + 2};1H\x1b[36m[root@web-01 ~]# \x1b[0m\x1b[K");
                    terminal.Feed($"\x1b[{first + 3};1H\x1b[1;31mERROR\x1b[0m upstream timeout after {Math.Abs(i) * 3} ms\x1b[K");
                    renderer.MarkRowsDirty(first, first + 2);
                }

                long started = Stopwatch.GetTimestamp();
                element.InvalidatePaint();
                root.RunFrame();
                target.Render(pipeline.Frame, options);
                d3d?.WaitForGpu();
                double ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                if (i < 0) continue;
                record[i] = recordMs;
                gpuTime[i] = d3d?.LastFrameStats?.GpuTime is { } g ? g.TotalMilliseconds : 0;
                frame[i] = ms;
            }
            Report(title, "录制", record);
            Report(title, "显卡", gpuTime);
            Report(title, "整帧", frame);
            if (verbose) Console.Error.WriteLine($"[实验] {title} 测完");
        }
    }

    static void Report(string title, string what, double[] samples)
    {
        var sorted = (double[])samples.Clone();
        Array.Sort(sorted);
        Console.WriteLine($"{title}  {what}: 平均 {samples.Average():F2} ms  中位 {sorted[sorted.Length / 2]:F2} ms  " +
                          $"P95 {sorted[Math.Min(sorted.Length - 1, (int)(sorted.Length * 0.95))]:F2} ms  最大 {sorted[^1]:F2} ms");
    }

    static byte[] ReadPixels(RenderTarget target, int width, int height)
    {
        var pixels = new byte[width * height * 4];
        target.ReadPixels(new PixelRect(0, 0, width, height), pixels, PixelFormat.Rgba8888);
        return pixels;
    }

    /// <summary>数一下画面里有多少像素不是背景色（背景是纯黑，所以只要红绿蓝有一个非零就算有墨迹）。</summary>
    static double CountInk(byte[] pixels)
    {
        int ink = 0;
        for (int i = 0; i < pixels.Length; i += 4)
            if ((pixels[i] | pixels[i + 1] | pixels[i + 2]) != 0) ink++;
        return ink / (double)(pixels.Length / 4);
    }

    /// <summary>往终端里灌一段有代表性的内容：命令提示符、带颜色的日志、中英文混排、状态表。seed 让每帧的文字略有不同。</summary>
    static void FeedSample(Terminal terminal, int rows, int seed)
    {
        var sb = new StringBuilder();
        string[] levels = ["\x1b[32mINFO \x1b[0m", "\x1b[33mWARN \x1b[0m", "\x1b[1;31mERROR\x1b[0m", "\x1b[36mDEBUG\x1b[0m"];
        string[] messages =
        [
            "数据库连接池已初始化，最大连接数 50",
            "Cache miss ratio is 3.2%, recalculating hot keys",
            "用户张三登录成功，来源 IP 192.168.1.23",
            "定时任务同步订单数据完成，共处理 12,384 条",
            "Garbage collection: gen0=18 gen1=2 gen2=0, pause 4ms",
            "文件上传完成：报告-2026年第四季度.pdf (2.3 MB)",
        ];
        for (int r = 0; r < rows; r++)
        {
            int n = (r + seed) & 0x7fffffff;
            switch (r % 5)
            {
                case 0:
                    sb.Append("\x1b[32mroot@web-01\x1b[0m:\x1b[34m/var/log/app\x1b[0m# tail -n ").Append(1000 + n).Append(" app.log | grep -E 'ERROR|WARN' | less\r\n");
                    break;
                case 1:
                case 4:
                    sb.Append(levels[n % levels.Length]).Append("2026-12-23 10:").Append((n % 60).ToString("00")).Append(":17  ").Append(messages[n % messages.Length]).Append("\x1b[K\r\n");
                    break;
                case 2:
                    sb.Append("\x1b[1m  服务        状态     CPU     内存      运行时间\x1b[0m\r\n");
                    break;
                case 3:
                    sb.Append("\x1b[33m├─\x1b[0m nginx      \x1b[32m● 运行中\x1b[0m   3.1%   128 MB   ").Append(n % 41).Append(" 天 07 小时\r\n");
                    break;
            }
        }
        terminal.Feed(Encoding.UTF8.GetBytes(sb.ToString()));
        terminal.Feed($"\x1b[{rows};1H\x1b[32mroot@web-01\x1b[0m:\x1b[34m~\x1b[0m# ");
    }

    static string? Value(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    static bool Has(string[] args, string name) => Array.IndexOf(args, name) >= 0;

    static int Int(string[] args, string name, int fallback) =>
        int.TryParse(Value(args, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : fallback;

    static float Float(string[] args, string name, float fallback) =>
        float.TryParse(Value(args, name), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : fallback;
}
