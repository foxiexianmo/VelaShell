using Avalonia.Controls;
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
                var draft = await colors.SelectionAsync(tab, text);
                bool IsCurrent() => version == _selectionRequest && _termControl == terminal && DataContext == tab &&
                    !main.IsLockScreenVisible && TopLevel.GetTopLevel(this)?.DataContext == main;
                if (!IsCurrent() || terminal.GetSelectedText() != text) return;
                string caption = draft.ProfileId is null ? Strings.Get("Workbench_TemporaryColors") : Strings.Get("Workbench_ConnectionColors");
                var flyout = TextColorEditor.Create(colors, draft, main.SelectionPalette(), caption, IsCurrent);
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
            VelaShellLog.LogWarning(ex, "Could not open the selected text color editor");
            main.Toasts.Error(Strings.Get("Workbench_ColorError"));
        }
    }
}
