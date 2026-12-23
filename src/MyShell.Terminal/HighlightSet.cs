using System.Collections.Generic;
using System.Linq;

namespace MyShell.TermCore;

/// <summary>
/// 一条关键字高亮规则：屏幕上匹配到的文字换成指定的颜色与字型。
/// 关键字可以是普通文字，也可以是正则表达式（<see cref="UseRegex"/>）。
/// </summary>
public sealed class HighlightRule
{
    public string Keyword { get; set; } = "";

    /// <summary>关键字按正则表达式解释。</summary>
    public bool UseRegex { get; set; }

    public bool CaseSensitive { get; set; }

    /// <summary>备注：这条规则是干什么的。</summary>
    public string? Description { get; set; }

    /// <summary>文字颜色（#rrggbb）；为空时不改。</summary>
    public string? TextColor { get; set; }

    /// <summary>背景颜色（#rrggbb）；为空时不改。</summary>
    public string? BackColor { get; set; }

    public bool Bold { get; set; }
    public bool Italic { get; set; }
    public bool Underline { get; set; }
    public bool Strikeout { get; set; }

    /// <summary>不启用的规则不参与匹配（留着以后再用）。</summary>
    public bool Enabled { get; set; } = true;

    public HighlightRule Clone() => (HighlightRule)MemberwiseClone();
}

/// <summary>高亮集：一组按顺序匹配的高亮规则；同一个格子有几条规则都匹配时，排在前面的算数。</summary>
public sealed class HighlightSet
{
    public string Name { get; set; } = "";

    public List<HighlightRule> Rules { get; set; } = [];

    public HighlightSet Clone() => new() { Name = Name, Rules = Rules.Select(rule => rule.Clone()).ToList() };
}