using System.Windows;
using WriteLite.Services.Personal;
using WriteLite.Services.Shell;

namespace WriteLite.Tests.Shell;

/// <summary>
/// The 8 December 2026 crash: WriteLite died when its window was maximised, inside .NET's own
/// UI Automation focus tracker. And two smaller faults found on the way.
/// </summary>
[TestClass]
public sealed class FullScreenCrashFixTests
{
    /// <summary>
    /// <c>AddAutomationFocusChangedEventHandler</c> starts .NET's FocusTracker, whose system-menu
    /// proxy throws on a thread WriteLite cannot catch on, ending the process. Any managed UIA
    /// event subscription brings that thread back, so none may appear in the app.
    /// </summary>
    [TestMethod]
    public void The_app_does_not_subscribe_to_managed_UI_Automation_events()
    {
        var root = FindAppSource();
        var offenders = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                           && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .SelectMany(path => File.ReadLines(path)
                .Select((line, index) => (path, line, index))
                .Where(x => !x.line.TrimStart().StartsWith("//", StringComparison.Ordinal)
                            && !x.line.TrimStart().StartsWith("///", StringComparison.Ordinal)
                            && System.Text.RegularExpressions.Regex.IsMatch(
                                x.line, @"Automation\.Add\w*EventHandler\s*\(")))
            .Select(x => $"{Path.GetFileName(x.path)}:{x.index + 1}")
            .ToList();

        Assert.IsEmpty(offenders, "managed UIA event handlers: " + string.Join(", ", offenders));
    }

    [TestMethod]
    public void Restoring_a_fullscreen_window_by_another_route_leaves_fullscreen() => WpfTestHost.Run(() =>
    {
        var window = new Window
        {
            Width = 400,
            Height = 300,
            Left = -2000,
            Top = -2000,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            Opacity = 0
        };

        try
        {
            window.Show();
            var behavior = new ShellWindowBehavior(window);
            var changes = new List<bool>();
            behavior.FullScreenChanged += changes.Add;

            behavior.EnterFullScreen();
            Assert.IsTrue(behavior.IsFullScreen);
            Assert.AreEqual(WindowState.Maximized, window.WindowState);

            // Win+Down / Aero Snap: Windows restores the window without asking WriteLite.
            window.WindowState = WindowState.Normal;

            Assert.IsFalse(behavior.IsFullScreen, "a restored window is not fullscreen any more");
            CollectionAssert.AreEqual(new[] { true, false }, changes, "the shell is told, so it brings the title bar back");

            // And F11 works normally afterwards.
            behavior.ToggleFullScreen();
            Assert.IsTrue(behavior.IsFullScreen);
            behavior.Dispose();
        }
        finally
        {
            window.Close();
        }
    });

    [TestMethod]
    public void Entering_fullscreen_from_maximised_does_not_count_as_leaving_it() => WpfTestHost.Run(() =>
    {
        var window = new Window
        {
            Width = 400,
            Height = 300,
            Left = -2000,
            Top = -2000,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            Opacity = 0
        };

        try
        {
            window.Show();
            window.WindowState = WindowState.Maximized;
            var behavior = new ShellWindowBehavior(window);

            behavior.EnterFullScreen();

            Assert.IsTrue(behavior.IsFullScreen, "the Normal→Maximized bounce inside EnterFullScreen is not an exit");
            behavior.Dispose();
        }
        finally
        {
            window.Close();
        }
    });

    [TestMethod]
    [DataRow("Привет.")]
    [DataRow("Первая строка\n")]
    [DataRow("Что?")]
    [DataRow("…")]
    public void Prediction_right_after_a_sentence_end_is_nothing_rather_than_a_crash(string before)
    {
        var model = new PersonalStyleModel();
        model.Learn("Добрый день, коллеги. Добрый день, друзья. Добрый день, коллеги.", _ => true, day: 1, includeTrailingSentence: true);

        Assert.IsNull(model.Predict(before));
    }

    private static string FindAppSource()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "WriteLite.App");
            if (Directory.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }

        Assert.Fail("src/WriteLite.App not found above the test output folder");
        return string.Empty;
    }
}
