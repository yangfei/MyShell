using System;
using Buffer = XtermSharp.Net.Buffer;
using XtermSharp.Net;

namespace MyShell.TermCore;

/// <summary>
/// 绘制器读取终端屏幕的公开入口。引擎内部的缓冲区与单元格结构不对外公开，统一从这里取只读快照。
/// 行号一律是“视口行号”：0 是屏幕最上面一行，<see cref="ITerminalBuffer.Rows"/> - 1 是最下面一行。
/// </summary>
public static class TerminalScreen
{
    /// <summary>把视口第 <paramref name="viewRow"/> 行的内容复制到 <paramref name="destination"/>（长度应不小于列数）。</summary>
    public static void ReadRow(Terminal terminal, int viewRow, Span<CellView> destination)
    {
        var buffer = (Buffer)terminal.Buffer;        var line = buffer.Lines[buffer.YDisp + viewRow];
        int cols = Math.Min(destination.Length, line.Length);
        for (int col = 0; col < cols; col++)
        {
            var cell = line[col];
            destination[col] = new CellView(cell.Code, cell.Width, CellStyle.FromAttribute(cell.Attribute));
        }
    }

    /// <summary>把回滚历史里第 <paramref name="scrollbackRow"/> 行复制出来；0 是最早的一行。</summary>
    public static void ReadScrollbackRow(Terminal terminal, int scrollbackRow, Span<CellView> destination)
    {
        var buffer = (Buffer)terminal.Buffer;        var line = buffer.Lines[scrollbackRow];
        int cols = Math.Min(destination.Length, line.Length);
        for (int col = 0; col < cols; col++)
        {
            var cell = line[col];
            destination[col] = new CellView(cell.Code, cell.Width, CellStyle.FromAttribute(cell.Attribute));
        }
    }

    /// <summary>一个字符在终端里占几列：中文、全角符号占 2 列，组合用记号占 0 列，其余 1 列。</summary>
    public static int CellWidth(int codePoint) => ((uint)codePoint).ConsoleWidth();

    /// <summary>缓冲区里的行是否在最后换行时被折行（用于选区与复制时判断要不要插入换行）。</summary>
    public static bool IsLineWrapped(Terminal terminal, int scrollbackRow)
    {
        var buffer = (Buffer)terminal.Buffer;
        return buffer.Lines[scrollbackRow].IsWrapped;
    }

    /// <summary>
    /// 取出自上次调用以来内容变过的视口行范围（终端输出会弄脏这些行）。
    /// 没有变化时 <paramref name="endRow"/> 为 -1。
    /// </summary>
    public static void TakeDirtyRows(Terminal terminal, out int startRow, out int endRow)
    {
        terminal.GetUpdateRange(out startRow, out endRow);
        terminal.ClearUpdateRange();
    }
}
