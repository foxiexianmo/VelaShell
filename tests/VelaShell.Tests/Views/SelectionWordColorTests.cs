using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NSubstitute;
using VelaShell.Core.Data;
using VelaShell.Core.Localization;
using VelaShell.Core.Models;
using VelaShell.Docking;
using VelaShell.Localization;
using VelaShell.Terminal.Rendering;
using VelaShell.Tests.TestSupport;
using VelaShell.ViewModels;
using VelaShell.Views;

namespace VelaShell.Tests.Views;

[TestClass]
public sealed class SelectionWordColorTests
{
    private static HeadlessUnitTestSession Session =>
        HeadlessUnitTestSession.GetOrStartForAssembly(typeof(SelectionWordColorTests).Assembly);

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public Task ShiftRightClickColorsLiteralWithoutPasting(bool saved) => Session.RunOnUiAsync(async () =>
    {
        var loc = new LocalizationService();
        LocalizedStrings.Instance.Attach(loc);
        loc.SetLanguage("zh-CN");
        var service = Substitute.For<ISettingsService>();
        var settings = new AppSettings();
        service.GetSettingsAsync().Returns(settings);
        service.GetStateAsync().Returns(new AppState());
        var sessions = Substitute.For<ISessionRepository>();
        var profile = new SessionProfile { Name = "build-linux" };
        sessions.GetSessionAsync(profile.Id).Returns(profile);
        var vm = new MainWindowViewModel(settingsService: service, sessionRepository: sessions);
        var term = new VelaTerminalControl { CursorBlink = false, CopyOnSelect = false, RightClickPaste = true };
        var tab = new TerminalTabViewModel(term)
        {
            Profile = saved ? profile : null, Title = profile.Name, ConnectionStatus = SessionStatus.Connected
        };
        vm.Layout.AddDocument(new TerminalDocument(tab));
        var window = new MainWindow { Width = 1100, Height = 640, DataContext = vm };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var view = window.GetVisualDescendants().OfType<TerminalTabView>().Single();
            term.Feed("log: a.b[1] abc a.b[1]"u8.ToArray());
            window.UpdateLayout();
            // 等终端完成首次合成，命中测试才能使用更新后的可视树。
            using var initial = window.CaptureRenderedFrame();
            Assert.IsNotNull(initial);
            var first = term.GetCursorRect(17);
            var at = term.TranslatePoint(new Point(first.X + first.Width / 3, first.Y + first.Height / 2), window)!.Value;
            var end = at + new Vector(6 * first.Width, 0);
            Assert.AreSame(term, window.InputHitTest(at), $"terminal {term.Bounds}, start {at}, cursor {first}");
            window.MouseMove(at);
            window.MouseDown(at, MouseButton.Left);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            window.MouseUp(end, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.AreEqual("a.b[1]", term.GetSelectedText());
            await window.Clipboard!.SetTextAsync("no-unintended-paste");
            var input = new List<byte>();
            term.TypedInput += data => input.AddRange(data);
            foreach (var (column, index) in new[] { (0, 2), (1, 15), (0, 0), (1, 11) })
            {
                window.MouseDown(at, MouseButton.Right, RawInputModifiers.Shift);
                window.MouseUp(at, MouseButton.Right, RawInputModifiers.Shift);
                Dispatcher.UIThread.RunJobs();
                Assert.IsEmpty(input);
                Assert.IsTrue(view.SelectionColors?.IsOpen == true);
                var content = (Control)view.SelectionColors!.Content!;
                var root = TopLevel.GetTopLevel(content)!;
                root.UpdateLayout();
                var pickers = content.GetVisualDescendants().OfType<ColorView>().ToArray();
                Assert.HasCount(2, pickers);
                var list = pickers[column].GetVisualDescendants().OfType<ListBox>().Single();
                Assert.AreEqual(16, list.ItemCount);
                using var frame = root.CaptureRenderedFrame();
                if (Environment.GetEnvironmentVariable("VELA_DOCK_FRAMES") is { } folder)
                    frame!.Save(Path.Combine(folder, saved ? "colors-saved.png" : "colors-local.png"), PngBitmapEncoderOptions.Default);
                var swatch = list.ContainerFromIndex(index)!;
                var point = swatch.TranslatePoint(new Point(swatch.Bounds.Width / 2, swatch.Bounds.Height / 2), root)!.Value;
                Assert.IsTrue(((Control)root.InputHitTest(point)!).GetSelfAndVisualAncestors().Contains(swatch));
                root.MouseMove(point);
                root.MouseDown(point, MouseButton.Left);
                root.MouseUp(point, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                Assert.IsTrue(view.SelectionColors.IsOpen);
                var editor = (TextColorEditor)content;
                Assert.AreEqual("a.b[1]", editor.PatternInput.Text);
                var apply = editor.ApplyButton;
                var center = apply.TranslatePoint(new Point(apply.Bounds.Width / 2, apply.Bounds.Height / 2), root)!.Value;
                root.MouseMove(center);
                root.MouseDown(center, MouseButton.Left);
                root.MouseUp(center, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                Assert.IsNull(view.SelectionColors);
                var style = term.OutputRules.Highlights.Single().Style;
                Assert.AreEqual((sbyte)index, column == 0 ? style.Foreground : style.Background);
            }
            var rule = term.OutputRules.Highlights.Single();
            Assert.AreEqual(2, rule.Regex.Matches("a.b[1] axb1 A.B[1] a.b[1]").Count);
            Assert.AreEqual((sbyte)0, rule.Style.Foreground);
            Assert.AreEqual((sbyte)11, rule.Style.Background);
            Assert.AreEqual(saved ? 1 : 0, settings.TerminalBehavior.OutputRules.Count);
            if (saved) Assert.AreEqual(profile.Id, settings.TerminalBehavior.OutputRules.Single().ScopeId);
            else _ = service.DidNotReceive().SaveSettingsAsync(Arg.Any<AppSettings>());
            window.MouseMove(end);
            window.MouseDown(end, MouseButton.Left);
            window.MouseUp(end, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            if (Environment.GetEnvironmentVariable("VELA_DOCK_FRAMES") is { } directory)
            {
                using var rendered = window.CaptureRenderedFrame();
                rendered!.Save(Path.Combine(directory, saved ? "result-saved.png" : "result-local.png"), PngBitmapEncoderOptions.Default);
            }
            window.MouseDown(at, MouseButton.Right);
            window.MouseUp(at, MouseButton.Right);
            Dispatcher.UIThread.RunJobs();
            Assert.IsNull(view.SelectionColors);
            Assert.AreEqual("no-unintended-paste", System.Text.Encoding.UTF8.GetString(input.ToArray()));
        }
        finally { window.ForceClose(); }
    });

    [TestMethod]
    public Task SelectionRespectsScopesAndRejectsStaleOrInvalidRules() => Session.RunOnUiAsync(async () =>
    {
        var settings = new AppSettings();
        var service = Substitute.For<ISettingsService>();
        service.GetSettingsAsync().Returns(settings);
        var sessions = Substitute.For<ISessionRepository>();
        var profile = new SessionProfile { Name = "profile" };
        sessions.GetSessionAsync(profile.Id).Returns(profile);
        var vm = new MainWindowViewModel(settingsService: service, sessionRepository: sessions);
        var colors = vm.CreateWordColors();
        var term = new VelaTerminalControl();
        var tab = new TerminalTabViewModel(term) { Profile = profile };
        var saved = settings.TerminalBehavior.OutputRules;
        saved.Add(new() { Pattern = "ok", Action = OutputRuleActions.Respond, Response = "yes" });
        saved.Add(new() { Pattern = "ok", Foreground = 4 });
        saved.Add(new() { Pattern = "ok", Scope = OutputRuleScopes.Profile, ScopeId = profile.Id, Enabled = false, Foreground = 9 });
        var draft = await colors.SelectionAsync(tab, "ok");
        var result = await colors.SaveAsync(draft with { Foreground = 3 });
        Assert.IsNull(result);
        Assert.HasCount(4, saved);
        Assert.AreEqual(3, saved[0].Foreground);
        Assert.AreEqual("yes", saved[1].Response);
        Assert.AreEqual(4, saved[2].Foreground);
        Assert.AreEqual(9, saved[3].Foreground);
        Assert.IsFalse(saved[3].Enabled);
        Assert.HasCount(1, term.OutputRules.Triggers);
        var existing = await colors.SelectionAsync(tab, "ok");
        Assert.AreEqual(saved[0].Id, existing.RuleId);
        sessions.GetSessionAsync(profile.Id).Returns((SessionProfile?)null);
        result = await colors.SaveAsync(existing with { Foreground = 7 });
        Assert.IsNotNull(result);
        Assert.AreEqual(3, saved[0].Foreground);
        foreach (var invalid in new[] { " ", "first\nsecond", new string('[', OutputRuleLimits.MaxPatternLength) })
        {
            result = await colors.SaveAsync(new(null, null, invalid, 6, null, tab));
            Assert.IsNotNull(result);
        }
        result = await colors.SaveAsync(new(null, null, "temporary", null, 6, tab));
        Assert.IsNull(result);
        Assert.HasCount(1, tab.TemporaryWordColors);
        var temporary = await colors.SelectionAsync(tab, "temporary");
        result = await colors.SaveAsync(temporary with { Background = null });
        Assert.IsNull(result);
        Assert.IsEmpty(tab.TemporaryWordColors);
        while (saved.Count < OutputRuleLimits.MaxRules) saved.Add(new() { Enabled = false });
        result = await colors.SaveAsync(new(null, null, "limit", null, 6, tab));
        Assert.IsNotNull(result);
        Assert.IsEmpty(tab.TemporaryWordColors);
        Assert.HasCount(1, term.OutputRules.Triggers);
        _ = service.Received(1).SaveSettingsAsync(settings);
    });
}
