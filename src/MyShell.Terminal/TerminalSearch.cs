namespace MyShell.TermCore;

/// <summary>查找的一个命中：缓冲区绝对行号（含回滚区），以及起止列（从含到不含）。</summary>
public readonly record struct SearchMatch(int Line, int StartColumn, int EndColumn);

/// <summary>某一行上被查找命中的一段格子，以及它是不是当前匹配（当前匹配用另一个颜色高亮）。</summary>
public readonly record struct SearchRange(int Start, int End, bool IsCurrent);