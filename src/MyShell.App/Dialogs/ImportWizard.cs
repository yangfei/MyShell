using AwAUI.UI;
using MyShell.App.Shell;
using MyShell.Core.Sessions.Import;
using CheckBoxCtl = AwAUI.Controls.CheckBox;
using TextBoxCtl = AwAUI.Controls.TextBox;

namespace MyShell.App.Dialogs;

/// <summary>一个可以导入的来源：某个版本的 Xshell 或 Xftp 的会话目录。</summary>
/// <param name="UserKeysDirectory">这个版本的 Xshell 用户密钥目录；没有密钥时为空。</param>
public sealed record ImportSource(string Product, string Version, string SessionsDirectory, int FileCount, string? UserKeysDirectory)
{
    /// <summary>Xshell 的配色方案目录（Xftp 没有单独的）。</summary>
    public string? ColorSchemeDirectory { get; init; }

    public string Label => $"{Product} {Version}";

    /// <summary>
    /// 在「文档\NetSarang Computer」下面找装过的版本：数字目录下的 Xshell\Sessions 与 Xftp\Sessions，
    /// 用户密钥在同版本的 SECSH\UserKeys 里。版本新的排在前面。
    /// </summary>
    public static IReadOnlyList<ImportSource> Find(string? documentsDirectory = null)
    {
        string documents = documentsDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        string root = Path.Combine(documents, "NetSarang Computer");
        var found = new List<ImportSource>();
        if (!Directory.Exists(root)) return found;
        foreach (string versionDirectory in Directory.EnumerateDirectories(root))
        {
            if (!int.TryParse(Path.GetFileName(versionDirectory), out int version)) continue;
            string keys = Path.Combine(versionDirectory, "SECSH", "UserKeys");
            bool hasKeys = Directory.Exists(keys) && Directory.EnumerateFileSystemEntries(keys).Any();
            Add(found, "Xshell", version, versionDirectory, ".xsh", hasKeys ? keys : null);
            Add(found, "Xftp", version, versionDirectory, ".xfp", hasKeys ? keys : null);
        }
        // 版本号是数字：按数值排，不然「10」会排在「8」后面
        static int Number(ImportSource source) => int.TryParse(source.Version, out int version) ? version : 0;
        return found.OrderByDescending(Number).ThenBy(s => s.Product, StringComparer.Ordinal).ToList();

        static void Add(List<ImportSource> found, string product, int version, string versionDirectory, string extension, string? keys)
        {
            string sessions = Path.Combine(versionDirectory, product, "Sessions");
            if (!Directory.Exists(sessions)) return;
            int count = Directory.EnumerateFiles(sessions, "*" + extension, SearchOption.AllDirectories).Count();
            if (count == 0) return;
            string colors = Path.Combine(versionDirectory, product, "ColorScheme Files");
            found.Add(new ImportSource(product, version.ToString(), sessions, count, keys)
            {
                ColorSchemeDirectory = product == "Xshell" && Directory.Exists(colors) ? colors : null,
            });
        }
    }
}

/// <summary>导入做完后的结果。</summary>
public sealed record ImportOutcome(int Sessions, int PasswordsMigrated, int PasswordsUnresolved, int ColorSchemes, IReadOnlyList<string> Issues);

/// <summary>导入 Xshell / Xftp 会话的向导：选来源，然后导入并显示结果。</summary>
public sealed class ImportWizardDialog : DialogRequest<ImportOutcome?>
{
    public ImportWizardDialog(IReadOnlyList<ImportSource>? sources = null, string? documentsDirectory = null)
    {
        Sources = sources ?? ImportSource.Find(documentsDirectory);
        Title = "导入 Xshell / Xftp 会话";
    }

    public IReadOnlyList<ImportSource> Sources { get; }

    protected override ImportOutcome? CancelledResult => null;
}

/// <summary>导入向导的表单：先选要导入的来源，导入后换成结果。</summary>
public sealed partial class ImportWizardForm : Component
{
    public ImportWizardDialog Dialog { get; set; } = null!;


    [State] private ImportOutcome? _outcome;

    readonly HashSet<ImportSource> _chosen;
    string _targetFolder = "";   // 导入到哪个分组
    bool _importColors = true;

    public ImportWizardForm() => _chosen = [];

    public ImportWizardForm(ImportWizardDialog dialog)
    {
        Dialog = dialog;
        _chosen = [.. dialog.Sources];
    }

    protected override Node Build()
    {
        var workspace = Use<WorkspaceStore>();
        var body = new Div { Class = "sh-dialog-body" };

        if (Outcome is { } done)
        {
            body.Children.Add(new Div
            {
                Class = "sh-dialog-text",
                Children =
                {
                    new Text($"导入完成：{done.Sessions} 个会话，{done.ColorSchemes} 套配色。\n" +
                             $"保存过的密码 {done.PasswordsMigrated} 个已经迁移，{done.PasswordsUnresolved} 个解不开（连接的时候再输）。"),
                },
            });
            if (done.Issues.Count > 0)
            {
                var list = new Div { Class = "sh-dialog-text sh-import-issues" };
                foreach (string issue in done.Issues) list.Children.Add(new Text("• " + issue + "\n"));
                body.Children.Add(list);
            }
            body.Children.Add(DialogLayer.Buttons(("完成", () => Dialog.Submit(done), true)));
            return body;
        }

        if (Dialog.Sources.Count == 0)
        {
            body.Children.Add(new Div
            {
                Class = "sh-dialog-text",
                Children = { new Text("没有找到 Xshell 或 Xftp 的会话目录（在「文档\\NetSarang Computer\\版本号」下面）。") },
            });
            body.Children.Add(DialogLayer.Buttons(("关闭", Dialog.Cancel, true)));
            return body;
        }

        body.Children.Add(new Div { Class = "sh-dialog-text", Children = { new Text("找到了下面这些会话，勾选要导入的：") } });
        foreach (var source in Dialog.Sources)
        {
            var picked = source;
            body.Children.Add(new Div
            {
                Class = "sh-dialog-row",
                Children =
                {
                    new CheckBoxCtl
                    {
                        Key = picked.Label,
                        DefaultIsChecked = true,
                        IsCheckedChanged = value =>
                        {
                            if (value == true) _chosen.Add(picked);
                            else _chosen.Remove(picked);
                        },
                    },
                    new Text($"{picked.Label}　{picked.FileCount} 个会话"),
                },
            });
        }
        body.Children.Add(new Div
        {
            Class = "sh-dialog-text",
            Children = { new Text("分组结构原样保留；保存过的密码迁移后用 Windows 账户加密保存。Xftp 的会话放进「Xftp」分组。") },
        });
        body.Children.Add(DialogLayer.Field("导入到分组(F):", new TextBoxCtl
        {
            DefaultText = _targetFolder,
            Watermark = "留空放在最外层",
            TextChanged = value => _targetFolder = value.Trim().Trim('/'),
        }));
        body.Children.Add(new CheckBoxCtl
        {
            Key = "colors",
            DefaultIsChecked = true,
            IsCheckedChanged = value => _importColors = value == true,
            Children = [new Text("同时导入配色方案(C)")],
        });
        body.Children.Add(DialogLayer.Buttons(("导入(I)", () => Outcome = RunImport(workspace), true), ("取消", Dialog.Cancel, false)));
        return body;
    }

    ImportOutcome RunImport(WorkspaceStore workspace)
    {
        var issues = new List<string>();
        int sessions = 0, migrated = 0, unresolved = 0, colors = 0;

        // 目标分组先建出来（带分组标记），免得一个会话都没导进去时它不存在
        string folder = _targetFolder;
        if (folder.Length > 0)
        {
            try { workspace.Sessions.CreateFolder(folder); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                issues.Add($"分组「{folder}」建不了：{error.Message}");
            }
        }

        // 勾选的是个集合，顺序不定：按版本从新到旧处理，几个版本都带的同名配色就留下新的那份
        foreach (var source in _chosen.OrderByDescending(s => int.TryParse(s.Version, out int version) ? version : 0))
        {
            ImportReport report;
            try
            {
                var importer = new NetsarangImporter(NetsarangImportOptions.ForCurrentUser(workspace.Protector, source.UserKeysDirectory));
                report = importer.ImportDirectory(source.SessionsDirectory,
                    JoinFolder(folder, source.Product == "Xftp" ? "Xftp" : ""),
                    $"{source.Product}/{source.Version}/Sessions");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException)
            {
                issues.Add($"{source.Label}：读不了会话目录（{error.Message}）");
                continue;
            }
            foreach (var entry in report.Entries)
            {
                try
                {
                    workspace.Sessions.Save(entry);
                    sessions++;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    issues.Add($"「{entry.Name}」没有存上：{error.Message}");
                }
            }
            migrated += report.PasswordsMigrated;
            unresolved += report.PasswordsUnresolved;
            issues.AddRange(report.Issues.Select(issue => $"{source.Label}：{issue.Message}"));

            if (_importColors && source.ColorSchemeDirectory is { } colorDirectory)
            {
                // 已经有同名的（上次导入的、或者用户改过的）不动，也不算进数里
                foreach (string file in Directory.EnumerateFiles(colorDirectory, "*.scs"))
                {
                    try { if (workspace.Palettes.ImportScs(file) is not null) colors++; }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { issues.Add($"配色「{Path.GetFileName(file)}」没有导入：{error.Message}"); }
                }
            }
        }
        workspace.ReloadCatalog();
        workspace.ReloadPalettes();
        return new ImportOutcome(sessions, migrated, unresolved, colors, issues);

        static string JoinFolder(string parent, string child) =>
            child.Length == 0 ? parent : parent.Length == 0 ? child : parent + "/" + child;
    }
}
