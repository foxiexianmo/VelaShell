using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Microsoft.Extensions.Logging;
using VelaShell.Core.Logging;
using VelaShell.Core.Resources;
using VelaShell.Services;
using VelaShell.ViewModels;

namespace VelaShell.Views;

internal sealed partial class TextColorEditor : UserControl
{
    private static readonly ILogger Log = AppLog.For("TextColorEditor");

    public TextColorEditor() => InitializeComponent();

    internal static Flyout Create(WordColorsViewModel model, TextColorDraft draft,
        IReadOnlyList<OutputRulePaletteChoice> palette, string caption, Func<bool> isCurrent,
        IReadOnlyList<WordColorConnection>? profiles = null)
    {
        var editor = new TextColorEditor();
        var flyout = new Flyout { Content = editor, Placement = PlacementMode.Pointer };
        editor.Caption.Text = caption;
        ToolTip.SetTip(editor.Caption, caption);
        editor.InputLabel.Text = draft.IsRegex ? Strings.Get("TextColor_Regex") : Strings.Get("TextColor_Text");
        AutomationProperties.SetName(editor.PatternInput, editor.InputLabel.Text);
        editor.PatternInput.Text = draft.Text;
        if (profiles is not null)
        {
            editor.Connections.ItemsSource = profiles;
            editor.Connections.IsVisible = true;
            if (profiles.Count == 1) editor.Connections.SelectedIndex = 0;
        }

        int? foreground = draft.Foreground, background = draft.Background;
        AddPicker(editor.ForegroundPalette, editor.ForegroundChoice, editor.ClearForeground,
            palette, foreground, Strings.Get("OutRule_Foreground"), index => { foreground = index; UpdateNotice(); });
        AddPicker(editor.BackgroundPalette, editor.BackgroundChoice, editor.ClearBackground,
            palette, background, Strings.Get("OutRule_Background"), index => { background = index; UpdateNotice(); });
        void UpdateNotice()
        {
            editor.Notice.IsVisible = draft.Original is { Bold: false } && !draft.IsRegex &&
                foreground is null && background is null;
            editor.Notice.Text = Strings.Get("TextColor_ClearLast");
        }
        flyout.Opened += (_, _) =>
        {
            editor.PatternInput.Focus();
            editor.PatternInput.SelectAll();
        };
        editor.CancelButton.Click += (_, _) => flyout.Hide();
        editor.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || editor.Connections.IsDropDownOpen) return;
            e.Handled = true;
            flyout.Hide();
        };
        editor.ApplyButton.Click += (_, _) => FireAndForget.Run(async () =>
        {
            if (!editor.IsEnabled || !flyout.IsOpen) return;
            if (!isCurrent()) { flyout.Hide(); return; }
            if (profiles is not null && editor.Connections.SelectedItem is null)
            {
                editor.Connections.Focus();
                editor.Connections.IsDropDownOpen = true;
                return;
            }
            var edit = draft with
            {
                Text = editor.PatternInput.Text ?? string.Empty, Foreground = foreground, Background = background,
                ProfileId = (editor.Connections.SelectedItem as WordColorConnection)?.Id ?? draft.ProfileId
            };
            editor.IsEnabled = false;
            string? error;
            try { error = await model.SaveAsync(edit); }
            catch (Exception ex)
            {
                Log.LogWarning(ex, "Could not save a text color rule");
                error = Strings.Get("Workbench_ColorError");
            }
            finally { editor.IsEnabled = true; }
            if (error is null)
            {
                flyout.Hide();
            }
            else
            {
                editor.Notice.Text = error;
                editor.Notice.IsVisible = true;
                editor.PatternInput.Focus();
            }
        });
        return flyout;
    }

    private static void AddPicker(Viewbox host, TextBlock choice, Button clear, IReadOnlyList<OutputRulePaletteChoice> palette,
        int? index, string label, Action<int?> change)
    {
        var slots = palette.Where(p => p.Index.HasValue && p.Swatch is ISolidColorBrush).ToArray();
        var picker = new ColorView
        {
            Palette = null, Color = default, PaletteColumnCount = 4,
            PaletteColors = slots.Select(p => ((ISolidColorBrush)p.Swatch!).Color).ToArray(),
            SelectedIndex = (int)ColorViewTab.Palette,
            IsColorPaletteVisible = true, IsColorSpectrumVisible = false, IsColorComponentsVisible = false,
            IsColorPreviewVisible = false, IsHexInputVisible = false, IsAlphaVisible = false
        };
        AutomationProperties.SetName(picker, label);
        host.Child = picker;
        // 相同 RGB 可以对应多个 ANSI 色位，读写选中下标，不从颜色值反推。
        picker.Loaded += (_, _) =>
        {
            var list = picker.GetVisualDescendants().OfType<ListBox>().Single();
            list.SelectedIndex = Array.FindIndex(slots, p => p.Index == index);
            void ShowChoice()
            {
                var selected = list.SelectedIndex >= 0 ? slots[list.SelectedIndex] : palette[0];
                index = selected.Index;
                choice.Text = selected.Name;
                clear.IsEnabled = index.HasValue;
                change(index);
            }
            ShowChoice();
            list.SelectionChanged += (_, _) => ShowChoice();
            clear.Click += (_, _) => list.SelectedIndex = -1;
        };
    }
}
