using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using VelaShell.ViewModels;

namespace VelaShell.Views;

/// <summary>「远程 + 远程」双栏文件标签的视图:两栏各是一个完整的远程文件浏览器,中间可拖动分隔。</summary>
public partial class DualSftpDocumentView : UserControl
{
    /// <summary>初始化双栏远程文档视图;分栏比例与本地 + 远程的文件标签共用一份记忆(见 FilePaneLayoutMemory)。</summary>
    public DualSftpDocumentView()
    {
        InitializeComponent();
        FilePaneLayoutMemory.AttachSplit(PaneGrid, PaneSplitter);
        TrackActivity(LeftPane);
        TrackActivity(RightPane);
    }

    private void TrackActivity(FileBrowserView pane)
    {
        // 侧键可以落在没有焦点的一栏，普通悬停不改变状态栏。下一次键盘操作仍跟随焦点。
        pane.AddHandler(InputElement.PointerPressedEvent, Activate, RoutingStrategies.Tunnel, handledEventsToo: true);
        pane.AddHandler(InputElement.GotFocusEvent, Activate, RoutingStrategies.Bubble, handledEventsToo: true);
        pane.AddHandler(InputElement.KeyDownEvent, Activate, RoutingStrategies.Tunnel, handledEventsToo: true);

        void Activate(object? sender, RoutedEventArgs e)
        {
            if (DataContext is DualSftpDocumentViewModel document)
                document.IsRightPaneActive = pane == RightPane;
        }
    }
}
