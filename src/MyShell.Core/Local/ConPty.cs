using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MyShell.Core.Local;

/// <summary>
/// Windows 伪控制台（ConPTY，Windows 10 1809 起提供）：在本机启动一个命令行程序，
/// 它的输出从一根管道读出来，键盘输入从另一根管道写进去，窗口大小变化时通知伪控制台。
/// 调用顺序与微软官方 ConPTY 示例一致：CreatePipe → CreatePseudoConsole → InitializeProcThreadAttributeList /
/// UpdateProcThreadAttribute → CreateProcessW（带伪控制台属性）→ 关闭自己这边多留的管道端。
/// </summary>
public sealed class ConPty : IDisposable
{
    const uint StartfUseStdHandles = 0x00000100;
    const uint ExtendedStartupInfoPresent = 0x00080000;
    const int ProcThreadAttributePseudoConsole = 0x00020016;
    const uint Infinite = 0xFFFFFFFF;
    const uint WaitTimeout = 0x102;

    readonly object _gate = new();
    readonly object _writeGate = new();
    readonly Action<byte[], int>? _output;
    readonly IntPtr _processHandle;
    readonly IntPtr _threadHandle;
    readonly FileStream _input;    // 写入伪控制台（输入端）
    readonly FileStream _outputStream; // 读出伪控制台输出
    readonly Thread _reader;
    readonly Thread _exitThread;
    readonly TaskCompletionSource<int> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    IntPtr _pseudoConsole;
    int _disposed;

    ConPty(IntPtr pseudoConsole, ProcessInformation process, IntPtr inputWrite, IntPtr outputRead, Action<byte[], int>? output)
    {
        _pseudoConsole = pseudoConsole;
        _processHandle = process.hProcess;
        _threadHandle = process.hThread;
        ProcessId = process.dwProcessId;
        _output = output;
        _input = new FileStream(new SafeFileHandle(inputWrite, ownsHandle: true), FileAccess.Write, 4096, isAsync: false);
        _outputStream = new FileStream(new SafeFileHandle(outputRead, ownsHandle: true), FileAccess.Read, 4096, isAsync: false);
        _reader = new Thread(ReadLoop) { Name = "本地终端输出读取", IsBackground = true };
        _exitThread = new Thread(WaitForProcessExit) { Name = "本地终端进程等待", IsBackground = true };
        _reader.Start();
        _exitThread.Start();
    }

    /// <summary>子进程的编号。</summary>
    public int ProcessId { get; }

    /// <summary>子进程退出时完成，结果是退出码（拿不到时为 -1）。</summary>
    public Task<int> Completion => _completion.Task;

    /// <summary>
    /// 启动一个本地命令行程序。<paramref name="commandLine"/> 是完整命令行（例如 <c>cmd.exe</c>、<c>powershell.exe</c>）；
    /// <paramref name="workingDirectory"/> 为空时继承当前进程的工作目录。输出在读取线程上回调，缓冲区用完即回收。
    /// </summary>
    public static ConPty Start(string commandLine, string? workingDirectory, int columns, int rows, Action<byte[], int>? output = null)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) throw new ArgumentException("命令行不能为空", nameof(commandLine));
        columns = Math.Clamp(columns, 1, short.MaxValue);
        rows = Math.Clamp(rows, 1, short.MaxValue);

        IntPtr inputRead = IntPtr.Zero, inputWrite = IntPtr.Zero, outputRead = IntPtr.Zero, outputWrite = IntPtr.Zero;
        IntPtr pseudoConsole = IntPtr.Zero;
        ProcessInformation process = default;
        IntPtr attributes = IntPtr.Zero;
        bool attributesInitialized = false;
        try
        {
            if (!CreatePipe(out inputRead, out inputWrite, IntPtr.Zero, 0))
                throw Failure("创建输入管道失败", Marshal.GetLastWin32Error());
            if (!CreatePipe(out outputRead, out outputWrite, IntPtr.Zero, 0))
                throw Failure("创建输出管道失败", Marshal.GetLastWin32Error());

            var size = new Coord { X = (short)columns, Y = (short)rows };
            int hr = CreatePseudoConsole(size, inputRead, outputWrite, 0, out pseudoConsole);
            if (hr < 0) throw new IOException($"创建伪控制台失败（HRESULT 0x{hr:X8}）");

            // 伪控制台已经复制了输入和输出端：关掉自己这边多留的副本，否则输出管道永远等不到结束
            CloseHandle(inputRead);
            inputRead = IntPtr.Zero;
            CloseHandle(outputWrite);
            outputWrite = IntPtr.Zero;

            IntPtr attributeSize = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref attributeSize);
            attributes = Marshal.AllocHGlobal(attributeSize);
            if (!InitializeProcThreadAttributeList(attributes, 1, 0, ref attributeSize))
                throw Failure("初始化进程属性列表失败", Marshal.GetLastWin32Error());
            attributesInitialized = true;
            if (!UpdateProcThreadAttribute(attributes, 0, (IntPtr)ProcThreadAttributePseudoConsole, pseudoConsole, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                throw Failure("设置伪控制台属性失败", Marshal.GetLastWin32Error());

            var startup = new StartupInfoEx
            {
                StartupInfo = new StartupInfo { cb = Marshal.SizeOf<StartupInfoEx>(), dwFlags = (int)StartfUseStdHandles },
                lpAttributeList = attributes,
            };
            var command = new StringBuilder(commandLine);
            string? directory = string.IsNullOrWhiteSpace(workingDirectory) ? null : workingDirectory;
            if (!CreateProcessW(null, command, IntPtr.Zero, IntPtr.Zero, false, ExtendedStartupInfoPresent, IntPtr.Zero, directory, ref startup, out process))
                throw Failure("启动命令行程序失败", Marshal.GetLastWin32Error());

            // 句柄的所有权交给 ConPty：局部变量清零，免得后面的清理再关一次
            var result = new ConPty(pseudoConsole, process, inputWrite, outputRead, output);
            pseudoConsole = IntPtr.Zero;
            inputWrite = IntPtr.Zero;
            outputRead = IntPtr.Zero;
            process = default;
            return result;
        }
        catch
        {
            if (process.hThread != IntPtr.Zero) CloseHandle(process.hThread);
            if (process.hProcess != IntPtr.Zero) CloseHandle(process.hProcess);
            if (pseudoConsole != IntPtr.Zero) ClosePseudoConsole(pseudoConsole);
            if (inputRead != IntPtr.Zero) CloseHandle(inputRead);
            if (inputWrite != IntPtr.Zero) CloseHandle(inputWrite);
            if (outputRead != IntPtr.Zero) CloseHandle(outputRead);
            if (outputWrite != IntPtr.Zero) CloseHandle(outputWrite);
            throw;
        }
        finally
        {
            if (attributesInitialized) DeleteProcThreadAttributeList(attributes);
            if (attributes != IntPtr.Zero) Marshal.FreeHGlobal(attributes);
        }
    }

    /// <summary>把键盘输入（终端发出去的字节，UTF-8）写进伪控制台。任何线程都可调用。</summary>
    public void Write(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty || Volatile.Read(ref _disposed) != 0) return;
        byte[] copy = data.ToArray();
        lock (_writeGate)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            try
            {
                _input.Write(copy, 0, copy.Length);
                _input.Flush();
            }
            catch (Exception error) when (error is IOException or ObjectDisposedException or UnauthorizedAccessException or NotSupportedException)
            {
                // 子进程已经退出、管道断了：输入丢掉就行
            }
        }
    }

    /// <summary>窗口大小变了（列数、行数）。</summary>
    public void Resize(int columns, int rows)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        var size = new Coord
        {
            X = (short)Math.Clamp(columns, 1, short.MaxValue),
            Y = (short)Math.Clamp(rows, 1, short.MaxValue),
        };
        lock (_gate)
        {
            if (_pseudoConsole == IntPtr.Zero) return;
            ResizePseudoConsole(_pseudoConsole, size);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        // 先结束还活着的子进程，再关伪控制台和管道：读取线程随之读到结束
        if (_processHandle != IntPtr.Zero && WaitForSingleObject(_processHandle, 0) == WaitTimeout)
        {
            TerminateProcess(_processHandle, 1);
            WaitForSingleObject(_processHandle, 3000);
        }
        ClosePseudoConsoleOnce();
        lock (_writeGate)
        {
            try { _input.Dispose(); }
            catch (Exception error) when (error is IOException or ObjectDisposedException or UnauthorizedAccessException) { }
        }
        if (_reader != Thread.CurrentThread) _reader.Join(3000);
        if (_exitThread != Thread.CurrentThread) _exitThread.Join(3000);
        try { _outputStream.Dispose(); }
        catch (Exception error) when (error is IOException or ObjectDisposedException or UnauthorizedAccessException) { }
        if (_threadHandle != IntPtr.Zero) CloseHandle(_threadHandle);
        if (_processHandle != IntPtr.Zero) CloseHandle(_processHandle);
        _completion.TrySetResult(-1);
    }

    static IOException Failure(string what, int code) =>
        new($"{what}：{new Win32Exception(code).Message}（错误码 {code}）");

    // ------------------------------------------------------------ 后台线程

    void ReadLoop()
    {
        byte[] buffer = new byte[8192];
        try
        {
            while (true)
            {
                int read = _outputStream.Read(buffer, 0, buffer.Length);
                if (read <= 0) break;
                _output?.Invoke(buffer, read);
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or UnauthorizedAccessException or NotSupportedException)
        {
            // 管道关闭或句柄被收掉：读取结束
        }
    }

    void WaitForProcessExit()
    {
        int exitCode = -1;
        try
        {
            if (WaitForSingleObject(_processHandle, Infinite) == 0 && GetExitCodeProcess(_processHandle, out uint code))
                exitCode = unchecked((int)code);
        }
        catch (Exception error) when (error is not OutOfMemoryException) { }
        // 子进程退出了：关掉伪控制台，conhost 会把剩下的输出写完并退出，读取线程随之读到管道关闭
        ClosePseudoConsoleOnce();
        _completion.TrySetResult(exitCode);
    }

    void ClosePseudoConsoleOnce()
    {
        IntPtr pseudoConsole;
        lock (_gate)
        {
            pseudoConsole = _pseudoConsole;
            _pseudoConsole = IntPtr.Zero;
        }
        if (pseudoConsole != IntPtr.Zero) ClosePseudoConsole(pseudoConsole);
    }

    // ------------------------------------------------------------ Windows 接口声明

    [StructLayout(LayoutKind.Sequential)]
    struct Coord
    {
        public short X;
        public short Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct StartupInfo
    {
        public int cb;
        public IntPtr lpReserved;
        public IntPtr lpDesktop;
        public IntPtr lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct StartupInfoEx
    {
        public StartupInfo StartupInfo;
        public IntPtr lpAttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInformation
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CreatePipe(out IntPtr hReadPipe, out IntPtr hWritePipe, IntPtr lpPipeAttributes, uint nSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern int CreatePseudoConsole(Coord size, IntPtr hInput, IntPtr hOutput, uint dwFlags, out IntPtr phPC);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern int ResizePseudoConsole(IntPtr hPC, Coord size);

    [DllImport("kernel32.dll")]
    static extern void ClosePseudoConsole(IntPtr hPC);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool InitializeProcThreadAttributeList(IntPtr lpAttributeList, int dwAttributeCount, int dwFlags, ref IntPtr lpSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool UpdateProcThreadAttribute(IntPtr lpAttributeList, uint dwFlags, IntPtr attribute, IntPtr lpValue,
        IntPtr cbSize, IntPtr lpPreviousValue, IntPtr lpReturnSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeleteProcThreadAttributeList(IntPtr lpAttributeList);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcessW(string? lpApplicationName, StringBuilder lpCommandLine, IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes, bool bInheritHandles, uint dwCreationFlags, IntPtr lpEnvironment, string? lpCurrentDirectory,
        ref StartupInfoEx lpStartupInfo, out ProcessInformation lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);
}