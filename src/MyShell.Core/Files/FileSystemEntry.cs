namespace MyShell.Core.Files;

/// <summary>文件列表里一项的类型。</summary>
public enum FileEntryKind
{
    /// <summary>普通文件。</summary>
    File,
    /// <summary>文件夹。</summary>
    Directory,
    /// <summary>符号链接（快捷方式）。</summary>
    SymbolicLink,
}

/// <summary>文件浏览器里列出的一项（名称、完整路径、类型、大小、修改时间）。</summary>
public sealed record FileSystemEntry(string Name, string FullPath, bool IsDirectory, bool IsSymbolicLink, long Size, DateTime? ModifiedUtc)
{
    /// <summary>显示用的类型：符号链接、文件夹或普通文件。</summary>
    public FileEntryKind Kind => IsSymbolicLink ? FileEntryKind.SymbolicLink : IsDirectory ? FileEntryKind.Directory : FileEntryKind.File;
}