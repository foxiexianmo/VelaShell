using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VelaShell.Controls;
using VelaShell.Tests.TestSupport;
using VelaShell.ViewModels;
using VelaShell.Views;
using VelaShell.Views.Settings;

namespace VelaShell.Tests.Views;

[TestClass]
public sealed class ColumnTableUiTests
{
    private static HeadlessUnitTestSession Session =>
        HeadlessUnitTestSession.GetOrStartForAssembly(typeof(ColumnTableUiTests).Assembly);

    [TestMethod]
    public Task AllHostHeadersIncludeLastLabelAndKeepAuxiliaryCellsFixed() => Session.RunOnUiAsync(() =>
    {
        Check(new CommandHistoryWindow(), ("commandHistory", 5));
        Check(new ChannelManagerWindow(), ("channels", 9));
        Check(new ProcessManagerView(), ("processes", 9));
        Check(new TraceRouteWindow(), ("traceRoute", 6));
        Check(new ResourceMonitorWindow(), ("monitorCores", 3), ("monitorGpu", 4), ("monitorMemory", 7),
            ("monitorPartitions", 6), ("monitorConnections", 4));
        Check(new LocalFilePaneView(), ("localFiles", 3));
        Check(new LocalPathPickerDialog(new LocalFilePaneViewModel(new()), loadInitial: false), ("localPicker", 3));
        Check(new DirectorySyncWindow(), ("directorySync", 4));
        Check(new AuditLogView(), ("auditLog", 6));
        Check(new SessionHealthCheckWindow(), ("sessionHealth", 6));
        Check(new SshConnectionInfoWindow(), ("sshChannels", 6));
        Check(new KeyManagementPage(), ("sshKeys", 4));
        Check(new SharedCredentialsPage(), ("sharedCredentials", 5));
    });

    private static void Check(Control root, params (string Key, int Count)[] expected)
    {
        var window = root as Window ?? new Window { Content = root, Width = 1100, Height = 580 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var tables = root.GetVisualDescendants().OfType<ColumnTable>().ToDictionary(t => t.TableKey);
            Assert.HasCount(expected.Length, tables, root.GetType().Name);
            foreach (var (key, count) in expected)
            {
                var table = tables[key];
                var header = table.GetVisualDescendants().OfType<ColumnGrid>().Single(g => g.IsHeader);
                var grips = header.Children.OfType<ColumnGrip>().ToList();
                Assert.HasCount(count, grips, key);
                Assert.HasCount(count, grips.Select(g => g.Tag).Distinct().ToList(), key);
                var labels = header.Children.Where(c => c is TextBlock or Button and not CheckBox)
                    .Select(Grid.GetColumn).ToArray();
                Assert.AreSequenceEqual(labels, grips.Select(Grid.GetColumn).ToArray(), key);
            }
        }
        finally { window.Close(); }
    }

    [TestMethod]
    public Task SortableHeaderShrinksToMinimumWithoutSortingOrRedistributingSpace() => Session.RunOnUiAsync(() =>
    {
        var view = new LocalFilePaneView();
        var window = new Window { Content = view, Width = 680, Height = 340 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var header = view.GetVisualDescendants().OfType<ColumnGrid>().Single(g => g.IsHeader);
            var grip = header.Children.OfType<ColumnGrip>().First();
            int clicks = 0;
            foreach (Button button in header.Children.OfType<Button>()) button.Click += (_, _) => clicks++;
            var from = grip.TranslatePoint(new Point(3, grip.Bounds.Height / 2), window)!.Value;
            var to = new Point(10, from.Y);
            window.MouseDown(from, MouseButton.Left);
            window.MouseMove(to);
            window.MouseUp(to, MouseButton.Left);
            window.UpdateLayout();
            Assert.AreEqual(90d, header.ColumnDefinitions[0].ActualWidth);
            Assert.AreEqual(90d, header.ColumnDefinitions[1].ActualWidth);
            Assert.AreEqual(130d, header.ColumnDefinitions[2].ActualWidth);
            Assert.AreEqual(0, clicks);
        }
        finally { window.Close(); }
    });
}
