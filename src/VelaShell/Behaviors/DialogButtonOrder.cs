using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;

namespace VelaShell.Behaviors;

/// <summary>
/// 动作组在 XAML 或代码中按 Windows 顺序创建，取消 / 拒绝放在最后。
/// macOS 顺序只将它移到最前，保留其余选项的相对顺序、命令和默认键。
/// </summary>
internal sealed class DialogButtonOrder : AvaloniaObject
{
    internal const string ResourceKey = "VelaUseMacOSButtonOrder";

    public static readonly AttachedProperty<bool> UseMacOSProperty =
        AvaloniaProperty.RegisterAttached<DialogButtonOrder, Panel, bool>("UseMacOS");

    static DialogButtonOrder()
    {
        UseMacOSProperty.Changed.AddClassHandler<Panel>((panel, _) =>
        {
            int last = panel.Children.Count - 1;
            if (last < 1) return;

            // 移动实际子项使 Tab 顺序与显示一致。插件授权栏用中间的弹性列隔开允许和拒绝。
            bool mac = GetUseMacOS(panel);
            panel.Children.Move(mac ? last : 0, mac ? 0 : last);
            if (panel is Grid grid && grid.ColumnDefinitions.Count > 1)
            {
                Grid.SetColumn(panel.Children[0], 0);
                Grid.SetColumn(panel.Children[last], grid.ColumnDefinitions.Count - 1);
            }
        });
    }

    public static bool GetUseMacOS(Panel panel) => panel.GetValue(UseMacOSProperty);
    public static void SetUseMacOS(Panel panel, bool value) => panel.SetValue(UseMacOSProperty, value);

    /// <summary>供以代码构造按钮组的插件使用，在所有选项添加完毕后绑定。</summary>
    internal static T Bind<T>(T panel) where T : Panel
    {
        panel[!UseMacOSProperty] = new DynamicResourceExtension(ResourceKey);
        return panel;
    }
}
