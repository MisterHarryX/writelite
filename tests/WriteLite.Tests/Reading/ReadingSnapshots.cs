using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WriteLite.Services.Reading;
using WriteLite.Views.Pages;

namespace WriteLite.Tests.Reading;

/// <summary>
/// Renders the library and an open book to PNG files for a person to look at.
/// </summary>
/// <remarks>
/// Not a check: it asserts nothing about pixels. It runs only when <c>WL_SNAPSHOT=1</c>, writes to
/// <c>%TEMP%\wl-snapshots</c>, and exists so the look of the reading section can be reviewed
/// without launching the application.
/// </remarks>
[TestClass]
[DoNotParallelize]
public sealed class ReadingSnapshots
{
    private static string OutputDirectory => Path.Combine(Path.GetTempPath(), "wl-snapshots");

    private static bool Enabled => Environment.GetEnvironmentVariable("WL_SNAPSHOT") == "1";

    [TestMethod]
    public void Library_and_reader_snapshots()
    {
        if (!Enabled)
        {
            Assert.Inconclusive("Set WL_SNAPSHOT=1 to render the reading snapshots.");
        }

        Directory.CreateDirectory(OutputDirectory);
        var root = Path.Combine(Path.GetTempPath(), "wl-snap-" + Guid.NewGuid().ToString("N"));
        var books = Path.Combine(AppContext.BaseDirectory, "resources", "books");

        WpfTestHost.RunAsync(async () =>
        {
            WpfTestHost.EnsureThemeApplied();
            BookLoader.CacheRoot = Path.Combine(root, "cache");

            var library = new ReadingLibraryService(Path.Combine(root, "library.json"), Path.Combine(root, "projects"));
            var seeded = library.SeedBundled(books);
            Assert.IsTrue(seeded > 20, $"seeded {seeded}");

            var started = library.Projects.First(project => project.BundledId == "pushkin-kapitanskaya-dochka");
            var project = library.Load(started.Id)!;
            project.Progress = 0.18;
            library.Save(project);

            var page = new ReadingPage();
            page.Bind(library, new StudyCardDraftService(null));
            var window = Host(page);
            await WpfTestHost.PumpAsync(600);
            Save(page, "library.png");

            ((TextBox)page.FindName("LibrarySearchBox")!).Text = "толст";
            await WpfTestHost.PumpAsync(400);
            Save(page, "library-search.png");

            window.Close();

            var reader = new ReaderView();
            reader.Bind(library, new StudyCardDraftService(null));
            var readerWindow = Host(reader);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            await reader.OpenAsync(library.Load(started.Id)!);
            File.WriteAllText(Path.Combine(OutputDirectory, "open-ms.txt"), timer.ElapsedMilliseconds.ToString());
            await WpfTestHost.PumpAsync(700);
            Save(reader, "reader-first.png");

            reader.GoToNextPage();
            reader.GoToNextPage();
            reader.GoToNextPage();
            await WpfTestHost.PumpAsync(500);
            Save(reader, "reader-page4.png");

            var tolstoy = library.Projects.First(item => item.BundledId == "tolstoy-voyna-i-mir");
            var war = library.Load(tolstoy.Id)!;
            war.Typography.Theme = "sepia";
            war.Typography.Serif = true;
            war.Position = 50_000;
            timer.Restart();
            await reader.OpenAsync(war);
            var first = timer.ElapsedMilliseconds;
            await reader.OpenAsync(library.Load(tolstoy.Id)!);
            File.AppendAllText(Path.Combine(OutputDirectory, "open-ms.txt"), $"\nwar first={first} second={timer.ElapsedMilliseconds - first}");
            await WpfTestHost.PumpAsync(700);
            Save(reader, "reader-sepia.png");
            readerWindow.Close();
        }, timeoutMilliseconds: 120_000);

        try { Directory.Delete(root, recursive: true); } catch (IOException) { }
    }

    [TestMethod]
    public void Notes_and_converter_snapshots()
    {
        if (!Enabled)
        {
            Assert.Inconclusive("Set WL_SNAPSHOT=1 to render the snapshots.");
        }

        Directory.CreateDirectory(OutputDirectory);
        var root = Path.Combine(Path.GetTempPath(), "wl-snap-notes-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        WpfTestHost.RunAsync(async () =>
        {
            WpfTestHost.EnsureThemeApplied();

            var notes = new WriteLite.Services.Notes.NotesService(Path.Combine(root, "notes.json"));
            var list = notes.Create(WriteLite.Services.Notes.NoteKind.Checklist, "Купить к празднику");
            list.Items.Add(new WriteLite.Services.Notes.NoteChecklistItem { Text = "Мандарины", IsDone = true });
            list.Items.Add(new WriteLite.Services.Notes.NoteChecklistItem { Text = "Гирлянда на окно" });
            list.Items.Add(new WriteLite.Services.Notes.NoteChecklistItem { Text = "Подарок маме" });
            list.Category = "дом";
            list.DueDate = DateTimeOffset.Now.Date.AddDays(3);
            notes.Update(list);
            notes.Create(WriteLite.Services.Notes.NoteKind.Note, "Идеи для обложек");

            var page = new NotesPage();
            page.Bind(notes);
            var window = Host(page);
            await WpfTestHost.PumpAsync(400);
            page.Open(notes.Find(list.Id)!);
            await WpfTestHost.PumpAsync(500);
            ((System.Windows.Controls.TextBox)page.FindName("CaptureBox")!).Text = "позвонить маме завтра в 18 #семья";
            await WpfTestHost.PumpAsync(300);
            Save(page, "notes.png");
            window.Close();

            var sample = Path.Combine(root, "Отчёт за квартал.docx");
            File.WriteAllBytes(sample, []);
            var converter = new ConverterPage();
            var converterWindow = Host(converter);
            await WpfTestHost.PumpAsync(300);
            Save(converter, "converter-empty.png");
            var text = Path.Combine(root, "Отчёт за квартал.txt");
            File.WriteAllText(text, "Текст отчёта.");
            converter.PrepareFor(text);
            await WpfTestHost.PumpAsync(400);
            Save(converter, "converter-chosen.png");
            converterWindow.Close();
            notes.Dispose();
        }, timeoutMilliseconds: 60_000);

        try { Directory.Delete(root, recursive: true); } catch (IOException) { }
    }

    [TestMethod]
    public void Translator_and_rules_snapshots()
    {
        if (!Enabled)
        {
            Assert.Inconclusive("Set WL_SNAPSHOT=1 to render the snapshots.");
        }

        Directory.CreateDirectory(OutputDirectory);
        WpfTestHost.RunAsync(async () =>
        {
            WpfTestHost.EnsureThemeApplied();

            var translator = new TranslatorPage();
            var window = Host(translator);
            await WpfTestHost.PumpAsync(300);
            Save(translator, "translator-empty.png");
            ((System.Windows.Controls.TextBox)translator.FindName("SourceInput")!).Text = "Привет! Как дела?";
            ((System.Windows.Controls.TextBox)translator.FindName("ResultOutput")!).Text = "Hi! How are you?";
            await WpfTestHost.PumpAsync(200);
            Save(translator, "translator.png");
            window.Close();

            var rules = new RulesPage();
            var rulesWindow = Host(rules);
            await WpfTestHost.PumpAsync(300);
            var lesson = WriteLite.Services.Rules.RuleReference.Default.Sections.SelectMany(section => section.Entries).Last();
            rules.ShowRule(lesson.RuleId);
            await WpfTestHost.PumpAsync(500);
            Save(rules, "rules.png");
            rulesWindow.Close();
        }, timeoutMilliseconds: 60_000);
    }

    private static Window Host(FrameworkElement content)
    {
        var window = new Window
        {
            Width = 1400,
            Height = 900,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Opacity = 0,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -4000,
            Top = -4000,
            Content = content
        };

        window.Show();
        window.UpdateLayout();
        return window;
    }

    private static void Save(FrameworkElement element, string name)
    {
        element.UpdateLayout();
        var width = (int)Math.Max(1, element.ActualWidth);
        var height = (int)Math.Max(1, element.ActualHeight);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);

        var background = new DrawingVisual();
        using (var context = background.RenderOpen())
        {
            context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x0B, 0x0B, 0x0B)), null, new Rect(0, 0, width, height));
        }

        bitmap.Render(background);
        bitmap.Render(element);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(OutputDirectory, name));
        encoder.Save(stream);
    }
}
