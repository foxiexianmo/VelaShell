using VelaShell.Core.Ssh;
using VelaShell.ViewModels;
using VelaShell.Views;

namespace VelaShell.Controls;

public sealed partial class ColumnTable
{
    // 顺序与 AXAML 表头一致。键不随界面语言和排序改变；null 表示不带标题的辅助单元格。
    partial void ConfigureHost()
    {
        switch (TableKey)
        {
            case "commandHistory":
                MinimumEm = 34;
                GetItems = () => (DataContext as CommandHistoryViewModel)?.Rows;
                Define<CommandHistoryRowViewModel>(28, new("command", 88, r => r.Command, 22),
                    new("time", 64, r => r.Time), new("directory", 64, r => r.Directory),
                    new("exit", 40, r => r.ExitCode), new("duration", 44, r => r.Duration));
                break;
            case "channels":
                MinimumTableWidth = 532;
                Define<ChannelManagerRow>(0, new("selection", 38), new("terminal", 88, r => r.Label, 18, r => r.Indent.Left),
                    new("a", 32), new("b", 32), new("c", 32), new("d", 32), new("e", 32), new("f", 32),
                    new("status", 52, r => r.Status));
                break;
            case "processes":
                MinimumTableWidth = 880;
                Define<ProcessRowViewModel>(32, new("name", 80, r => r.Name, 24, r => r.IndentWidth),
                    new("pid", 44, r => r.PidText, 12), new("user", 48, r => r.User),
                    new("cpu", 44, r => r.CpuText, 12), new("memory", 48, r => r.MemoryText, 12),
                    new("threads", 40, r => r.Threads.ToString(), 12), new("state", 32, r => r.State),
                    new("elapsed", 48, r => r.ElapsedText, 12), new("command", 72, r => r.CommandLine));
                break;
            case "traceRoute":
                Define<TraceHopViewModel>(32, new("ttl", 24, r => r.Ttl.ToString()),
                    new("host", 64, r => r.Host + r.ExtraAddresses, 12), new("location", 54, r => r.LocationText),
                    new("loss", 36, r => r.Loss), new("average", 36, r => r.Average), new("last", 36, r => r.Last));
                break;
            case "monitorCores":
                Define<CoreRow>(20, new("core", 48, r => r.Label), new("load", 80), new("percent", 42, r => r.PercentText));
                break;
            case "monitorGpu":
                Define<GpuProcessRow>(20, new("name", 72, r => r.Name), new("gpu", 40, r => r.GpuText),
                    new("pid", 44, r => r.Pid.ToString()), new("memory", 60, r => r.MemoryText));
                break;
            case "monitorMemory":
                Define<ProcessRow>(20, new("command", 72, r => r.Command), new("pid", 44, r => r.Pid.ToString()),
                    new("memory", 52, r => r.MemoryText), new("percent", 42, r => r.PercentText),
                    new("shared", 52, r => r.SharedText), new("swap", 52, r => r.SwapText), new("cpu", 42, r => r.CpuText));
                break;
            case "monitorPartitions":
                Define<PartitionRow>(20, new("mount", 60, r => r.MountPoint), new("source", 60, r => r.Source),
                    new("type", 44, r => r.FsType), new("usage", 80), new("percent", 32, r => r.PercentText),
                    new("capacity", 72, r => r.UsedText));
                break;
            case "monitorConnections":
                Define<ConnectionRow>(20, new("peer", 80, r => r.Peer), new("process", 64, r => r.Process),
                    new("rx", 52, r => r.RxText), new("tx", 52, r => r.TxText));
                break;
            case "localFiles":
            case "localPicker":
                Column<LocalFileEntry>[] files = [new("name", 90, r => r.DisplayName, 24),
                    new("size", 48, r => r.FormattedSize), new("modified", 76, r => r.FormattedModifiedTime)];
                if (TableKey == "localPicker") Define<LocalFileEntry>(32, [null, .. files]);
                else Define(34, files);
                break;
            case "directorySync":
                Define<SyncActionItemViewModel>(28, null, new("kind", 64, r => r.KindText, 22),
                    new("path", 80, r => r.Path), new("local", 64, r => r.LocalDetail), new("remote", 64, r => r.RemoteDetail));
                break;
            case "auditLog":
                Define<AuditLogRow>(40, new("time", 72, r => r.TimeText), new("category", 44, r => r.CategoryLabel),
                    new("action", 56, r => r.ActionLabel), new("source", 44, r => r.SourceLabel),
                    new("session", 64, r => r.SessionName), new("detail", 64, r => r.Detail), null);
                break;
            case "sessionHealth":
                Define<SessionHealthRowViewModel>(34, new("status", 60, r => r.StatusText, 16), new("name", 64, r => r.Name),
                    new("target", 64, r => r.Target), new("step", 48, r => r.Step), new("detail", 64, r => r.Detail),
                    new("elapsed", 44, r => r.ElapsedText), null);
                break;
            case "sshChannels":
                Define<ConnectionInfoChannelRow>(0, new("id", 28, r => r.Id), new("type", 56, r => r.Type),
                    new("phase", 44, r => r.Phase), new("age", 40, r => r.Age), new("sent", 40, r => r.Sent),
                    new("received", 40, r => r.Received));
                break;
            case "sshKeys":
                Define<SshKeyInfo>(24, new("name", 64, r => r.Name, 20), new("type", 48, r => r.Type),
                    new("fingerprint", 80, r => r.Fingerprint), new("actions", 88));
                break;
            case "sharedCredentials":
                Define<SharedCredentialRow>(24, new("name", 64, r => r.Name, 20), new("username", 52, r => r.UsernameText),
                    new("auth", 48, r => r.AuthText), new("usage", 48, r => r.UsageText), new("actions", 60));
                break;
        }

        if (FilePaneLayoutMemory.StoreResolver() is { } store)
            Remember(() => store.LoadColumnsAsync(TableKey), widths => store.SaveColumnsAsync(TableKey, widths));
    }
}
