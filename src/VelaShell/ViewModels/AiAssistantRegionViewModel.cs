using Avalonia.Controls;
using ReactiveUI;

namespace VelaShell.ViewModels;

/// <summary>AI 工具窗口的内容和可见性。插件句柄管理内容的生命周期。</summary>
public sealed class AiAssistantRegionViewModel : ReactiveObject
{
    /// <summary>插件创建的原始控件,隐藏期间仍保留。</summary>
    public Control? Content { get; private set => this.RaiseAndSetIfChanged(ref field, value); }
    /// <summary>插件提供的本地化标题。</summary>
    public string Title { get; private set => this.RaiseAndSetIfChanged(ref field, value); } = "";
    /// <summary>是否打开工具窗口。</summary>
    public bool IsVisible { get; private set => this.RaiseAndSetIfChanged(ref field, value); }
    internal void Attach(Control content, string title)
    {
        if (Content is not null) throw new InvalidOperationException("The AI region already has content.");
        Content = content;
        Title = title;
        Activate();
    }

    internal void Detach(Control content)
    {
        if (!ReferenceEquals(Content, content)) return;
        Hide();
        Content = null;
        Title = "";
    }

    /// <summary>重新显示并展开已有助手,不改变文档焦点。</summary>
    public void Activate()
    {
        if (Content is null) return;
        if (IsVisible) Activated?.Invoke();
        else IsVisible = true;
    }

    internal event Action? Activated;

    /// <summary>关闭工具窗口时仍保留插件会话。</summary>
    public void Hide() => IsVisible = false;
}
