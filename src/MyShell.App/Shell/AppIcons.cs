using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Imaging;

namespace MyShell.App.Shell;

/// <summary>
/// 程序图标（MyShell 的标志：蓝青渐变的圆角方块，白色提示符「&gt;」加一对上下箭头）。
/// <para>图标文件（assets/myshell.ico，16 到 256 共 9 个尺寸）编译时嵌进程序，窗口标题栏、任务栏和托盘都从这里取。
/// 给窗口设置时按它现在的显示缩放挑一个尺寸正好的位图直接用，不做缩放，标题栏和任务栏上都是清晰的。</para>
/// </summary>
public static class AppIcons
{
    const string ResourceName = "MyShell.Icon.ico";
    const int SmallIconAt96 = 16, BigIconAt96 = 32;
    const uint SetIconMessage = 0x0080, IconBig = 1, IconSmall = 0;
    static byte[]? _data;
    static readonly object Gate = new();

    /// <summary>图标文件的内容；第一次用时从程序集里读出来。读不到时为空。</summary>
    public static byte[]? Data
    {
        get
        {
            lock (Gate)
            {
                if (_data is not null) return _data;
                try
                {
                    using var stream = typeof(AppIcons).Assembly.GetManifestResourceStream(ResourceName);
                    if (stream is null) return null;
                    using var buffer = new MemoryStream();
                    stream.CopyTo(buffer);
                    _data = buffer.ToArray();
                    return _data;
                }
                catch (Exception error) when (error is IOException or OutOfMemoryException) { return null; }
            }
        }
    }

    /// <summary>
    /// 按窗口的显示缩放算出图标的像素尺寸：<paramref name="small"/> 为真是标题栏左上角的小图标（100% 时 16），否则是任务栏的大图标（100% 时 32）。
    /// 用这两个标准值乘以缩放算：系统的不分缩放的度量在这台或那台 Windows 上会把小图标也报成大图标的尺寸，不能信。
    /// </summary>
    public static int IconSize(IntPtr window, bool small)
    {
        uint dpi = window != IntPtr.Zero ? GetDpiForWindow(window) : 0;
        if (dpi == 0) dpi = 96;
        return Math.Max(1, (int)Math.Round((small ? SmallIconAt96 : BigIconAt96) * dpi / 96.0));
    }

    /// <summary>解码出不小于 <paramref name="preferredSize"/> 的最小一项（都比它小时取最大的一项）；图标文件读不了或者坏了时为空。</summary>
    public static Bitmap? Decode(int preferredSize)
    {
        byte[]? data = Data;
        if (data is null) return null;
        try { return IcoCodec.Decode(data, preferredSize); }
        catch (Exception error) when (error is InvalidDataException or NotSupportedException or ArgumentException or OutOfMemoryException) { return null; }
    }

    /// <summary>
    /// 给窗口设置标题栏和任务栏的图标：分别按大、小图标的像素尺寸从图标文件里挑正好的那一项。
    /// 窗口换到缩放不同的显示器上以后再调一次。图标文件读不了时什么都不做。
    /// </summary>
    public static void ApplyToWindow(IntPtr window)
    {
        if (window == IntPtr.Zero || Data is not { } data) return;
        SetOne(window, IconBig, IconSize(window, small: false));
        SetOne(window, IconSmall, IconSize(window, small: true));

        void SetOne(IntPtr hwnd, uint kind, int pixels)
        {
            if (PickIconBits(data, pixels) is not { } bits) return;
            IntPtr icon = CreateIconFromResourceEx(bits, (nuint)bits.Length, true, 0x00030000, 0, 0, 0);
            if (icon == IntPtr.Zero) return;
            SendMessage(hwnd, SetIconMessage, new IntPtr(kind), icon);
        }
    }

    /// <summary>图标文件里各项的尺寸（升序）；不是图标文件时为空。</summary>
    public static IReadOnlyList<int> Sizes(byte[] data)
    {
        var sizes = new List<int>();
        foreach ((int size, _, _) in Entries(data)) sizes.Add(size);
        sizes.Sort();
        return sizes;
    }

    /// <summary>
    /// 挑出最接近 <paramref name="pixels"/> 的那一项的尺寸：优先尺寸正好的，其次是不小于它的最小一项，都没有就取最大的。
    /// 不是图标文件时返回 -1。
    /// </summary>
    public static int PickSize(byte[] data, int pixels)
    {
        int best = -1;
        foreach ((int size, _, _) in Entries(data))
        {
            if (best < 0 || size == pixels && best != pixels
                || (best < pixels ? size > best : size >= pixels && size < best))
                best = size;
        }
        return best;
    }

    /// <summary>挑出最接近 <paramref name="pixels"/> 的那一项的数据（规则同 <see cref="PickSize"/>）；挑不出来时为空。</summary>
    public static byte[]? PickIconBits(byte[] data, int pixels)
    {
        int wanted = PickSize(data, pixels);
        if (wanted < 0) return null;
        foreach ((int size, int offset, int length) in Entries(data))
        {
            if (size != wanted) continue;
            var bits = new byte[length];
            Array.Copy(data, offset, bits, 0, length);
            return bits;
        }
        return null;
    }

    /// <summary>图标文件目录里数据范围有效的各项：(尺寸, 起始位置, 长度)。只认图标文件（不是光标文件）。</summary>
    static IEnumerable<(int Size, int Offset, int Length)> Entries(byte[] data)
    {
        if (data.Length < 6 || data[0] != 0 || data[1] != 0 || data[2] != 1) yield break;
        int count = data[4] | data[5] << 8;
        for (int i = 0; i < count; i++)
        {
            int entry = 6 + i * 16;
            if (entry + 16 > data.Length) yield break;
            int size = data[entry] == 0 ? 256 : data[entry];
            int offset = BitConverter.ToInt32(data, entry + 12), length = BitConverter.ToInt32(data, entry + 8);
            if (length <= 0 || offset < 0 || offset + length > data.Length) continue;
            yield return (size, offset, length);
        }
    }

    [DllImport("user32.dll")]
    static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    static extern IntPtr SendMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    static extern IntPtr CreateIconFromResourceEx(byte[] bits, nuint size, [MarshalAs(UnmanagedType.Bool)] bool icon, uint version, int width, int height, uint flags);
}
