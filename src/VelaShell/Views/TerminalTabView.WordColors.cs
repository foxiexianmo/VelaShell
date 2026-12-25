using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Microsoft.Extensions.Logging;
using VelaShell.Core.Resources;
using VelaShell.Services;
using VelaShell.ViewModels;

namespace VelaShell.Views;

public partial class TerminalTabView
{
    internal Flyout? SelectionColors { get; private set; }
    private int _selectionRequest;

    private void CloseSelectionColors()
    {
        _selectionRequest++;
        SelectionColors?.Hide();
        SelectionColors = null;
    }

    private void ShowSelectionColors(string text)
    {
        CloseSelectionColors();
        if (_termControl is not { } terminal || DataContext is not TerminalTabViewModel tab ||
            TopLevel.GetTopLevel(this)?.DataContext is not MainWindowViewModel main) return;
        if (string.IsNullOrWhiteSpace(text) || text.Contains('\n') || text.Contains('\r'))
        {
            main.Toasts.Info(Strings.Get("Workbench_SelectOneLine"));
            return;
        }
        var colors = main.CreateWordColors();
        var version = _selectionRequest;
        FireAndForget.Run(async () =>
        {
            try
            {
                Guid? profile = await colors.SavedProfileAsync(tab);
                if (version != _selectionRequest || _termControl != terminal || DataContext != tab ||
                    terminal.GetSelectedText() != text || main.IsLockScreenVisible) return;
                var palette = main.SelectionPalette();
                var flyout = new Flyout { Placement = PlacementMode.Pointer };
                var content = new StackPanel { Spacing = 6 };
                var title = new TextBlock { Text = profile is null
                    ? Strings.Get("Workbench_TemporaryColors") : Strings.Get("Workbench_ConnectionColors") };
                title.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("VelaTextSecondary"));
                content.Children.Add(title);
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
                content.Children.Add(row);
                AddColumn(true);
                AddColumn(false);
                void AddColumn(bool foreground)
                {
                    var column = new StackPanel { Spacing = 4 };
                    var label = new TextBlock { Text = foreground ? Strings.Get("OutRule_Foreground") : Strings.Get("OutRule_Background") };
                    label.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("VelaTextPrimary"));
                    column.Children.Add(label);
                    column.Children.Add(WordColorsView.PalettePicker(palette, choice => FireAndForget.Run(async () =>
                    {
                        flyout.Hide();
                        if (main.IsLockScreenVisible || DataContext != tab || _termControl != terminal) return;
                        try
                        {
                            var error = await colors.ColorSelectionAsync(tab, profile, text, foreground, choice.Index);
                            if (error is not null) main.Toasts.Warning(error);
                        }
                        catch (Exception ex) { ReportFailure(ex); }
                    })));
                    row.Children.Add(column);
                }
                flyout.Content = content;
                flyout.Closed += (_, _) =>
                {
                    if (SelectionColors == flyout) SelectionColors = null;
                };
                SelectionColors = flyout;
                flyout.ShowAt(terminal);
            }
            catch (Exception ex) { ReportFailure(ex); }
        });

        void ReportFailure(Exception ex)
        {
            VelaShellLog.LogWarning(ex, "Could not apply selected word color");
            main.Toasts.Error(Strings.Get("Workbench_ColorError"));
        }
    }
}
