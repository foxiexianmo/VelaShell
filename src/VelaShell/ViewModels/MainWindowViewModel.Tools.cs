using ReactiveUI.Primitives;
using VelaShell.Core.Resources;

namespace VelaShell.ViewModels;

public partial class MainWindowViewModel
{
    private void RegisterToolCommands()
    {
        void Tool(string id, string title, string tool) =>
            Commands.Register(new(id, title, Strings.Get("CmdCat_Tools"), () => ToolRequested?.Invoke(tool)));

        Tool("tools.words", Strings.Get("Workbench_Words"), "words");
        Tool("view.quick", Strings.QuickCommands, "quick");
        Tool("view.recent", Strings.RecentConnections, "recent");
        Tool("view.notifications", Strings.Get("SetGeneral_MessagesSection"), "notifications");
        Tool("tools.channels", Strings.Get("ChannelManager_Title"), "channels");
        Tool("tools.plugins", Strings.Get("PluginManager_Title"), "plugins");
        Tool("layout.save", Strings.Get("Workbench_Save"), "save");
        Tool("layout.reset", Strings.Get("Workbench_Reset"), "reset");
        Tool("session.group", Strings.Get("Tree_NewRootGroup"), "group");
        Tool("session.import", Strings.Get("XImport_MenuItemAll"), "import");
        Commands.Register(new("tools.transfers", Strings.Get("Transfer_Title"), Strings.Get("CmdCat_Tools"),
            () => { FileTransfer.ShowPanel(); ToolRequested?.Invoke("transfers"); }));
        Commands.Register(new("tools.trace", Strings.Get("Trace_Title"), Strings.Get("CmdCat_Tools"),
            () => OpenTraceRouteCommand.Execute().Subscribe(), () => CanToggleFileBrowser));
        Commands.Register(new("tools.monitor", Strings.Get("Monitor_Title"), Strings.Get("CmdCat_Tools"),
            () => OpenResourceMonitorCommand.Execute().Subscribe(), () => CanOpenProcessManager));
    }
}
