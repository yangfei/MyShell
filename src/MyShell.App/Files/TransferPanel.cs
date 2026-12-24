using System.Globalization;
using AwAUI.UI;
using MyShell.App.Shell;
using MyShell.Core.Transfer;
using ButtonCtl = AwAUI.Controls.Button;

namespace MyShell.App.Files;

/// <summary>
/// 文件标签底部的传输队列面板：标题栏显示任务统计，点标题栏折叠或展开；
/// 列表里每个任务显示文件名、方向、进度条与文字、状态，以及取消 / 重试按钮；右边有「清空已完成」。
/// </summary>
public sealed partial class TransferPanel : Component
{
    public TransferQueueState Queue { get; set; } = null!;

    protected override Node Build()
    {
        TransferQueueState queue = Queue;
        IReadOnlyList<TransferTask> tasks = queue.Tasks.Value;
        bool expanded = queue.Expanded.Value;
        int active = tasks.Count(task => task.Status is TransferStatus.Queued or TransferStatus.Running);
        int done = tasks.Count(task => task.Status == TransferStatus.Done);
        int failed = tasks.Count(task => task.Status == TransferStatus.Failed);
        int cancelled = tasks.Count(task => task.Status == TransferStatus.Cancelled);
        bool hasFinished = done > 0;

        var root = new Div { Class = Cx("sh-transfer-panel", ("is-collapsed", !expanded)) };
        var head = new Div
        {
            Class = "sh-transfer-head",
            Role = Role.Button,
            TabIndex = 0,
            AriaLabel = expanded ? "折叠传输队列" : "展开传输队列",
        };
        head.OnClick = _ => queue.Expanded.Value = !queue.Expanded.Value;
        head.Children.Add(new Icon(expanded ? ShellIcons.ChevronDown : ShellIcons.ChevronRight) { Size = "13px", Class = "sh-transfer-twisty" });
        head.Children.Add(new Div { Class = "sh-transfer-title", Children = { new Text("传输队列") } });
        string summary = tasks.Count == 0
            ? "没有传输任务"
            : $"共 {tasks.Count} 项，进行中 {active} 项，已完成 {done} 项"
              + (failed > 0 ? $"，失败 {failed} 项" : "")
              + (cancelled > 0 ? $"，已取消 {cancelled} 项" : "");
        head.Children.Add(new Div { Class = Cx("sh-transfer-summary", ("is-bad", failed > 0)), Children = { new Text(summary) } });
        head.Children.Add(new Div { Style = "flex: 1 1 auto;" });
        head.Children.Add(new ButtonCtl
        {
            Class = "sh-transfer-clear",
            IsEnabled = hasFinished,
            Children = [new Text("清空已完成")],
            OnClick = e =>
            {
                e.StopPropagation();
                queue.ClearFinished();
            },
        });
        root.Children.Add(head);

        if (expanded)
        {
            var list = new Div { Class = "sh-transfer-list" };
            if (tasks.Count == 0)
            {
                list.Children.Add(new Div
                {
                    Class = "sh-transfer-empty",
                    Children = { new Text("还没有传输任务。选中文件后用工具栏的「向左传输」「向右传输」，或者双击文件直接传输。") },
                });
            }
            foreach (TransferTask task in tasks)
                list.Children.Add(Row(queue, task));
            root.Children.Add(list);
        }
        return root;
    }

    static Node Row(TransferQueueState queue, TransferTask task)
    {
        var row = new Div
        {
            Key = task.Id,
            Class = Cx("sh-transfer-row",
                ("is-running", task.Status == TransferStatus.Running),
                ("is-done", task.Status == TransferStatus.Done && !task.Skipped),
                ("is-failed", task.Status == TransferStatus.Failed),
                ("is-cancelled", task.Status == TransferStatus.Cancelled)),
        };
        var name = new Div { Class = "sh-transfer-name", Children = { new Text(task.FileName) } };
        name.Attributes["title"] = task.Direction == TransferDirection.Upload
            ? $"{task.LocalPath} → {task.RemotePath}"
            : $"{task.RemotePath} → {task.LocalPath}";
        row.Children.Add(name);
        row.Children.Add(new Div { Class = "sh-transfer-dir", Children = { new Text(task.Direction == TransferDirection.Upload ? "上传" : "下载") } });

        int percent = (int)Math.Round(task.Progress * 100);
        var progress = new Div { Class = "sh-transfer-progress" };
        var bar = new Div { Class = "sh-transfer-progressbar" };
        bar.Children.Add(new Div { Class = "sh-transfer-progressfill", Style = $"width: {percent.ToString(CultureInfo.InvariantCulture)}%;" });
        progress.Children.Add(bar);
        string progressText = task.Skipped ? "已跳过"
            : task.TotalBytes > 0 ? $"{FilePaneView.FormatSize(task.TransferredBytes)} / {FilePaneView.FormatSize(task.TotalBytes)}（{percent}%）"
            : task.Status == TransferStatus.Done ? "完成" : "—";
        progress.Children.Add(new Div { Class = "sh-transfer-progress-text", Children = { new Text(progressText) } });
        row.Children.Add(progress);

        string statusText = task.Status switch
        {
            TransferStatus.Queued => "排队中",
            TransferStatus.Running => "传输中",
            TransferStatus.Done when task.Skipped => "已跳过",
            TransferStatus.Done => "已完成",
            TransferStatus.Failed => "失败" + (string.IsNullOrEmpty(task.Error) ? "" : "：" + task.Error),
            TransferStatus.Cancelled => "已取消",
            _ => task.Status.ToString(),
        };
        var status = new Div { Class = "sh-transfer-status", Children = { new Text(statusText) } };
        status.Attributes["title"] = statusText;
        row.Children.Add(status);

        var actions = new Div { Class = "sh-transfer-actions" };
        if (task.Status is TransferStatus.Queued or TransferStatus.Running)
        {
            actions.Children.Add(new ButtonCtl
            {
                Class = "sh-transfer-action sh-transfer-cancel",
                Children = [new Text("取消")],
                OnClick = _ => queue.Cancel(task.Id),
            });
        }
        else if (task.Status is TransferStatus.Failed or TransferStatus.Cancelled)
        {
            actions.Children.Add(new ButtonCtl
            {
                Class = "sh-transfer-action sh-transfer-retry",
                Children = [new Text("重试")],
                OnClick = _ => queue.Retry(task.Id),
            });
        }
        row.Children.Add(actions);
        return row;
    }
}