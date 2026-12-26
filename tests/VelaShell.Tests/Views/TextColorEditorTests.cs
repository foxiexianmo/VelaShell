using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NSubstitute;
using VelaShell.Core.Data;
using VelaShell.Core.Models;
using VelaShell.Core.Resources;
using VelaShell.Services;
using VelaShell.Tests.TestSupport;
using VelaShell.ViewModels;
using VelaShell.Views;

namespace VelaShell.Tests.Views;

[TestClass]
public sealed class TextColorEditorTests
{
    private static HeadlessUnitTestSession Session =>
        HeadlessUnitTestSession.GetOrStartForAssembly(typeof(TextColorEditorTests).Assembly);

    private sealed class Fixture
    {
        public SessionProfile Profile { get; } = new() { Name = "suteng@10.0.0.10" };
        public SessionProfile Empty { get; } = new() { Name = "linaro@192.168.3.221" };
        public AppSettings Settings { get; } = new();
        public ISettingsService Service { get; } = Substitute.For<ISettingsService>();
        public ISessionRepository Sessions { get; } = Substitute.For<ISessionRepository>();
        public WordColorsViewModel Model { get; }
        public UiTheme Theme { get; set; } = UiThemeCatalog.DefaultLight;
        public List<OutputRule> Rules => Settings.TerminalBehavior.OutputRules;
        public Fixture()
        {
            Sessions.GetAllSessionsAsync().Returns(new List<SessionProfile> { Profile, Empty });
            Sessions.GetSessionAsync(Profile.Id).Returns(Profile);
            Sessions.GetSessionAsync(Empty.Id).Returns(Empty);
            Service.GetSettingsAsync().Returns(Settings);
            Model = new(Sessions, Service, _ => Task.FromResult(true), () => Theme.Terminal);
            Rules.Add(new() { Scope = OutputRuleScopes.Profile, ScopeId = Profile.Id, Name = "ker_c",
                Pattern = "ker_c", CaseSensitive = true, Foreground = 9 });
            Rules.Add(new() { Scope = OutputRuleScopes.Profile, ScopeId = Profile.Id, Name = "进程名",
                Pattern = "进程名", CaseSensitive = true, Foreground = 2, Background = 4 });
        }
    }

    [TestMethod]
    public async Task EditValidatesTextAndRegexWithoutChangingScopeOrOverwritingOtherRules()
    {
        var f = new Fixture();
        var id = f.Profile.Id;
        var first = f.Rules[0];
        var second = f.Rules[1];
        var regex = new OutputRule { Scope = OutputRuleScopes.Profile, ScopeId = id, Name = "warnings",
            Pattern = @"WARN\d+", Enabled = false, Bold = true, Foreground = 3 };
        f.Rules.Add(regex);
        f.Rules.Add(new() { Scope = OutputRuleScopes.Profile, ScopeId = id, Action = OutputRuleActions.Respond, Pattern = "ok", Response = "yes" });
        f.Rules.Add(new() { Scope = OutputRuleScopes.Group, ScopeId = id, Pattern = "group", Foreground = 5 });
        f.Rules.Add(new() { Pattern = "global", Foreground = 6 });
        var other = new TextColorDraft(f.Empty.Id, null, first.Name, null, 0);
        var error = await f.Model.SaveAsync(other);
        Assert.IsNull(error);
        var duplicate = await f.Model.SaveAsync(new(id, null, first.Name, 10, 1));
        Assert.AreEqual(Strings.Get("TextColor_Duplicate"), duplicate);
        duplicate = await f.Model.SaveAsync(TextColorDraft.Edit(id, second) with { Text = first.Name });
        Assert.AreEqual(Strings.Get("TextColor_Duplicate"), duplicate);
        error = await f.Model.SaveAsync(new(id, null, "unused", null, null));
        Assert.IsNotNull(error);
        var edit = TextColorDraft.Edit(id, regex);
        Assert.IsTrue(edit.IsRegex);
        error = await f.Model.SaveAsync(edit with { Text = "[" });
        Assert.IsNotNull(error);
        Assert.AreSame(regex, f.Rules[3]);
        error = await f.Model.SaveAsync(edit with { Text = @"ERR\d+", Background = 8 });
        Assert.IsNull(error);
        var applied = f.Rules[3];
        Assert.AreEqual(regex.Id, applied.Id);
        Assert.AreEqual("warnings", applied.Name);
        Assert.AreEqual(@"ERR\d+", applied.Pattern);
        Assert.IsFalse(applied.Enabled || applied.CaseSensitive);
        Assert.IsTrue(applied.Bold);
        Assert.AreEqual(8, applied.Background);
        error = await f.Model.SaveAsync(edit with { Text = "stale" });
        Assert.IsNotNull(error);
        var groups = await f.Model.LoadAsync();
        var row = groups.Single(g => g.Id == id);
        f.Rules[1].Background = 5;
        error = await f.Model.DeleteAsync(row, null);
        Assert.IsNotNull(error);
        groups = await f.Model.LoadAsync();
        error = await f.Model.DeleteAsync(groups.Single(g => g.Id == id), null);
        Assert.IsNull(error);
        CollectionAssert.AreEqual(new[] { "ker_c", "ok", "group", "global" }, f.Rules.Select(r => r.Pattern).ToArray());
        Assert.AreEqual(f.Empty.Id, f.Rules[0].ScopeId);
    }

    [TestMethod]
    public Task ContextMenusEditCancelDeleteAndRecreateTheLastNode() => Session.RunOnUiAsync(() =>
    {
        var f = new Fixture();
        var view = new WordColorsView(f.Model);
        var window = new Window { Width = 430, Height = 380, Content = view };
        window.Show();
        try
        {
            Pump(window);
            var tree = view.Connections;
            Assert.AreEqual(1, tree.Items.Count);
            TreeViewItem Group() => (TreeViewItem)tree.Items[0]!;
            TreeViewItem Leaf(int i) => (TreeViewItem)Group().Items[i]!;
            var expander = Group().GetVisualDescendants().OfType<ToggleButton>().First();
            Click(window, expander);
            Assert.IsTrue(Group().IsExpanded);
            PickMenu(window, view, Leaf(0), Strings.Get("TextColor_Edit"));
            var editor = (TextColorEditor)view.Editor!.Content!;
            Assert.AreEqual("ker_c", editor.PatternInput.Text);
            editor.PatternInput.Text = "discard";
            Choose(editor, 1, 13);
            Press(editor.CancelButton);
            Assert.AreEqual("ker_c", f.Rules[0].Name);
            Assert.IsNull(f.Rules[0].Background);
            _ = f.Service.DidNotReceive().SaveSettingsAsync(Arg.Any<AppSettings>());

            PickMenu(window, view, Leaf(0), Strings.Get("TextColor_Edit"));
            editor = (TextColorEditor)view.Editor!.Content!;
            editor.PatternInput.Text = "进程名";
            Press(editor.ApplyButton);
            Assert.IsTrue(view.Editor.IsOpen);
            Assert.AreEqual(Strings.Get("TextColor_Duplicate"), editor.Notice.Text);
            editor.PatternInput.Text = "[app].exe";
            Choose(editor, 0, 3);
            Choose(editor, 1, 10);
            var firstId = f.Rules[0].Id;
            Press(editor.ApplyButton);
            Pump(window);
            Assert.AreEqual(firstId, f.Rules[0].Id);
            Assert.AreEqual(@"\[app]\.exe", f.Rules[0].Pattern);
            Assert.AreEqual(3, f.Rules[0].Foreground);
            Assert.AreEqual(10, f.Rules[0].Background);
            Assert.IsTrue(Group().IsExpanded);
            Assert.AreSame(Leaf(0), tree.SelectedItem);

            PickMenu(window, view, Leaf(1), Strings.Get("TextColor_Add"));
            editor = (TextColorEditor)view.Editor!.Content!;
            Assert.AreEqual(string.Empty, editor.PatternInput.Text);
            editor.PatternInput.Text = "fresh";
            Choose(editor, 1, 15);
            Press(editor.ApplyButton);
            Pump(window);
            Assert.AreEqual(3, f.Rules.Count);
            Assert.AreSame(Leaf(0), tree.SelectedItem);
            PickMenu(window, view, Leaf(1), Strings.Delete);
            Assert.AreEqual(2, f.Rules.Count);
            Assert.IsFalse(f.Rules.Any(r => r.Id == firstId));
            Assert.IsEmpty(window.OwnedWindows);
            PickMenu(window, view, Group(), Strings.Delete);
            var confirm = window.OwnedWindows.OfType<MessageDialog>().Single();
            Assert.Contains(t => t.Text?.Contains(f.Profile.Name, StringComparison.Ordinal) == true &&
                t.Text.Contains('2'), confirm.GetVisualDescendants().OfType<TextBlock>());
            confirm.Close(false);
            Pump(window);
            Assert.AreEqual(2, f.Rules.Count);
            PickMenu(window, view, Group(), Strings.Delete);
            window.OwnedWindows.OfType<MessageDialog>().Single().Close(true);
            Pump(window);
            Assert.IsEmpty(f.Rules);
            Assert.AreEqual(0, tree.Items.Count);

            PickMenu(window, view, null, Strings.Get("TextColor_Add"));
            editor = (TextColorEditor)view.Editor!.Content!;
            Assert.AreEqual(2, editor.Connections.ItemCount);
            editor.Connections.SelectedItem = editor.Connections.Items.OfType<WordColorConnection>().Single(c => c.Id == f.Empty.Id);
            editor.PatternInput.Text = "manual";
            Choose(editor, 0, 9);
            Press(editor.ApplyButton);
            Pump(window);
            Assert.AreEqual(f.Empty.Id, f.Rules.Single().ScopeId);
            Assert.AreEqual("manual", f.Rules.Single().Name);
            Assert.IsTrue(Group().IsExpanded);
            PickMenu(window, view, Leaf(0), Strings.Delete);
            Assert.AreEqual(0, tree.Items.Count);
            Assert.IsEmpty(f.Rules);
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task SettingsRefreshKeepsNewRuleSelectedWhenProfileLoadsFinishOutOfOrder() => Session.RunOnUiAsync(async () =>
    {
        var f = new Fixture();
        var view = new WordColorsView(f.Model);
        var window = new Window { Width = 430, Height = 380, Content = view };
        window.Show();
        try
        {
            Pump(window);
            var slow = new TaskCompletionSource<List<SessionProfile>>();
            f.Sessions.GetAllSessionsAsync().Returns(slow.Task, Task.FromResult(new List<SessionProfile> { f.Profile, f.Empty }));
            var result = await f.Model.SaveAsync(new(f.Empty.Id, null, "fresh", 1, null));
            Assert.IsNull(result);
            view.Refresh();
            Pump(window);
            var tree = view.Connections;
            var group = tree.Items.OfType<TreeViewItem>().Single(i => ((TextBlock)i.Header!).Text == f.Empty.Name);
            Assert.IsTrue(group.IsExpanded);
            Assert.AreSame(group.Items[0], tree.SelectedItem);
            slow.SetResult([f.Profile]);
            Pump(window);
            Assert.AreSame(group.Items[0], tree.SelectedItem);
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task EscapeAndFailedSavePreserveTheStoredRuleAndAllowRetry() => Session.RunOnUiAsync(() =>
    {
        var f = new Fixture();
        var view = new WordColorsView(f.Model);
        var window = new Window { Width = 450, Height = 540, Content = view };
        window.Show();
        try
        {
            Pump(window);
            var group = (TreeViewItem)view.Connections.Items[0]!;
            group.IsExpanded = true;
            Pump(window);
            var item = (TreeViewItem)group.Items[0]!;
            PickMenu(window, view, group, Strings.Get("TextColor_Add"));
            var editor = (TextColorEditor)view.Editor!.Content!;
            Assert.IsFalse(editor.Connections.IsVisible);
            editor.PatternInput.Text = "discard";
            Choose(editor, 0, 2);
            var popup = TopLevel.GetTopLevel(editor)!;
            popup.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            popup.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Pump(window);
            Assert.IsNull(view.Editor);
            Assert.AreEqual(2, f.Rules.Count);
            PickMenu(window, view, item, Strings.Get("TextColor_Edit"));
            editor = (TextColorEditor)view.Editor!.Content!;
            editor.PatternInput.Text = "retry";
            Choose(editor, 1, 6);
            f.Service.GetSettingsAsync().Returns(_ =>
            {
                var copy = new AppSettings();
                copy.TerminalBehavior.OutputRules = [.. f.Rules.Select(r => r.Clone())];
                return copy;
            });
            bool fail = true;
            f.Service.SaveSettingsAsync(Arg.Any<AppSettings>()).Returns(call =>
            {
                if (fail) return Task.FromException(new IOException("save failed"));
                f.Settings.TerminalBehavior.OutputRules = call.Arg<AppSettings>().TerminalBehavior.OutputRules;
                return Task.CompletedTask;
            });
            Press(editor.ApplyButton);
            Assert.IsTrue(view.Editor!.IsOpen && editor.IsEnabled && editor.Notice.IsVisible);
            Assert.AreEqual("ker_c", f.Rules[0].Name);
            Assert.AreEqual("retry", editor.PatternInput.Text);
            fail = false;
            Press(editor.ApplyButton);
            Pump(window);
            Assert.IsNull(view.Editor);
            Assert.AreEqual("retry", f.Rules[0].Name);
            Assert.AreEqual(6, f.Rules[0].Background);
            PickMenu(window, view, (TreeViewItem)view.Connections.SelectedItem!, Strings.Get("TextColor_Edit"));
            editor = (TextColorEditor)view.Editor!.Content!;
            Press(editor.ClearBackground);
            Assert.IsFalse(editor.Notice.IsVisible);
            Press(editor.ClearForeground);
            Assert.IsTrue(editor.Notice.IsVisible);
            Assert.AreEqual(Strings.Get("TextColor_ClearLast"), editor.Notice.Text);
            Assert.AreEqual(2, f.Rules.Count);
            Press(editor.ApplyButton);
            Assert.AreEqual("进程名", f.Rules.Single().Name);
        }
        finally { window.Close(); }
    });

    [TestMethod]
    [DataRow(1.0)]
    [DataRow(1.5)]
    [DataRow(2.0)]
    public Task ThemeAndScaleKeepRowsPaletteAndActionsConsistent(double scale) => Session.RunOnUiAsync(() =>
    {
        var app = Application.Current!;
        var previous = app.RequestedThemeVariant;
        app.Resources.ThemeDictionaries.TryGetValue(ThemeVariant.Dark, out var dark);
        app.Resources.ThemeDictionaries.TryGetValue(ThemeVariant.Light, out var light);
        var f = new Fixture();
        f.Rules.Add(new() { Scope = OutputRuleScopes.Profile, ScopeId = f.Profile.Id, Name = new string('W', 80),
            Pattern = "WARN", Foreground = 9, Enabled = false });
        var view = new WordColorsView(f.Model);
        var window = new Window { Content = view, Width = 450, Height = 540 };
        var folder = Environment.GetEnvironmentVariable("VELASHELL_UI_ARTIFACTS");
        if (folder is not null) Directory.CreateDirectory(folder);
        try
        {
            window.Show();
            window.SetRenderScaling(scale);
            foreach (var theme in UiThemeCatalog.All)
            {
                f.Theme = theme;
                ThemeTokenApplier.Apply(app, theme);
                app.RequestedThemeVariant = theme.IsDark ? ThemeVariant.Dark : ThemeVariant.Light;
                window.Background = new SolidColorBrush(Color.Parse(theme.Palette.BgSidebar));
                view.Refresh();
                Pump(window);
                var group = (TreeViewItem)view.Connections.Items[0]!;
                group.IsExpanded = true;
                Pump(window);
                var item = (TreeViewItem)group.Items[1]!;
                var row = item.GetVisualDescendants().OfType<Grid>().First(g => g.Name == "ColorRow");
                Click(window, row);
                window.MouseMove(new Point(100, 158));
                Pump(window);
                Assert.AreSame(item, view.Connections.SelectedItem);
                var expected = Color.Parse(theme.Palette.BgHover);
                var title = (TextBlock)group.Header!;
                Assert.AreEqual(app.FindResource(app.RequestedThemeVariant, "VelaUiMonoFont"), title.FontFamily);
                Assert.AreEqual(app.FindResource(app.RequestedThemeVariant, "VelaFontSize11"), title.FontSize);
                foreach (var line in group.GetVisualDescendants().OfType<Grid>().Where(g => g.Name == "ColorRow"))
                {
                    Assert.AreEqual(28d, line.Bounds.Height, 0.01);
                    Assert.AreEqual(view.Bounds.Width, line.Bounds.Width, 2);
                }
                foreach (var leaf in group.Items.OfType<TreeViewItem>())
                {
                    var label = ((DockPanel)leaf.Header!).Children.OfType<TextBlock>().Single();
                    Assert.AreEqual(title.FontSize, label.FontSize);
                    Assert.AreEqual(title.FontFamily, label.FontFamily);
                    Assert.AreEqual(label.Text!.Length == 80, label.TextLayout.TextLines.Single().HasCollapsed);
                    foreach (var button in leaf.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("toolbar-btn")))
                        Assert.AreEqual(new Size(26, 24), button.Bounds.Size);
                }
                var name = $"{theme.Id}-{scale * 100:0}";
                using var image = Capture(window, "tree");
                var pixel = DialogTitleBarAssert.Pixel(image, row.TranslatePoint(new Point(224, 13), window)!.Value * scale);
                Assert.AreEqual(expected, Color.FromArgb(pixel.A, pixel.R, pixel.G, pixel.B), name);
                Click(window, row, MouseButton.Right);
                var menu = view.RowMenu!;
                Assert.HasCount(3, menu.Items.OfType<MenuItem>().ToList());
                var popup = TopLevel.GetTopLevel(menu.Items.OfType<MenuItem>().First())!;
                using var menuImage = Capture(popup, "menu");
                menu.Close();
                Pump(window);
                PickMenu(window, view, item, Strings.Get("TextColor_Edit"));
                var editor = (TextColorEditor)view.Editor!.Content!;
                var root = TopLevel.GetTopLevel(editor)!;
                Pump(root);
                Assert.AreEqual("进程名", editor.PatternInput.Text);
                Assert.AreEqual(editor.PatternInput.FontSize, editor.Caption.FontSize);
                Assert.AreEqual(editor.PatternInput.FontSize, editor.ApplyButton.FontSize);
                Assert.AreEqual(editor.PatternInput.FontSize, editor.CancelButton.FontSize);
                Assert.AreEqual(editor.PatternInput.FontSize, editor.ClearForeground.FontSize);
                Assert.IsTrue(editor.ApplyButton.Bounds.Width > 0 && editor.CancelButton.Bounds.Width > 0);
                var lists = editor.GetVisualDescendants().OfType<ColorView>()
                    .Select(p => p.GetVisualDescendants().OfType<ListBox>().Single()).ToArray();
                Assert.HasCount(2, lists);
                Assert.AreEqual(2, lists[0].SelectedIndex);
                Assert.AreEqual(4, lists[1].SelectedIndex);
                using var editorImage = Capture(root, "editor");
                foreach (var button in new[] { editor.ApplyButton, editor.CancelButton, editor.ClearForeground, editor.ClearBackground })
                {
                    var at = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), root)!.Value;
                    Assert.IsTrue(root.InputHitTest(at) is Control hit && hit.GetSelfAndVisualAncestors().Contains(button), name);
                }
                Press(editor.CancelButton);
                Assert.IsNull(view.Editor);

                WriteableBitmap Capture(TopLevel target, string kind)
                {
                    target.SetRenderScaling(scale);
                    Pump(target);
                    var bitmap = target.CaptureRenderedFrame()!;
                    Assert.IsNotNull(bitmap);
                    if (folder is not null)
                        bitmap.Save(Path.Combine(folder, $"{name}-{kind}.png"), PngBitmapEncoderOptions.Default);
                    return bitmap;
                }
            }
        }
        finally
        {
            window.Close();
            if (dark is not null) app.Resources.ThemeDictionaries[ThemeVariant.Dark] = dark;
            else app.Resources.ThemeDictionaries.Remove(ThemeVariant.Dark);
            if (light is not null) app.Resources.ThemeDictionaries[ThemeVariant.Light] = light;
            else app.Resources.ThemeDictionaries.Remove(ThemeVariant.Light);
            app.RequestedThemeVariant = previous;
        }
    });

    private static void Press(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static void Choose(TextColorEditor editor, int channel, int index)
    {
        var picker = editor.GetVisualDescendants().OfType<ColorView>().ElementAt(channel);
        picker.GetVisualDescendants().OfType<ListBox>().Single().SelectedIndex = index;
        Dispatcher.UIThread.RunJobs();
    }

    private static void PickMenu(Window window, WordColorsView view, TreeViewItem? item, string header)
    {
        var target = item?.GetVisualDescendants().OfType<Grid>().First(c => c.Name == "ColorRow");
        if (target is null) Mouse(window, new Point(100, 240), MouseButton.Right);
        else Click(window, target, MouseButton.Right);
        var menu = view.RowMenu!;
        Assert.IsTrue(menu.IsOpen);
        Assert.AreSame(item, view.Connections.SelectedItem);
        var action = menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, header));
        Assert.IsTrue(action.IsEnabled);
        action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
        Pump(window);
    }

    private static void Click(TopLevel root, Control control, MouseButton button = MouseButton.Left)
    {
        var center = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
        Mouse(root, center, button);
    }

    private static void Mouse(TopLevel root, Point point, MouseButton button)
    {
        root.MouseMove(point);
        root.MouseDown(point, button);
        root.MouseUp(point, button);
        Pump(root);
    }

    private static void Pump(TopLevel root)
    {
        Dispatcher.UIThread.RunJobs();
        root.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }
}
