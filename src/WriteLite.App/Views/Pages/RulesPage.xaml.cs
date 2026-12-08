using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using WriteLite.Resources;
using WriteLite.Services.Rules;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;
using Panel = System.Windows.Controls.Panel;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace WriteLite.Views.Pages;

/// <summary>
/// The rules reference: every rule WriteLite checks, with its reasoning, examples and source.
/// </summary>
/// <remarks>
/// Built from <see cref="RuleReference"/>, which is built from the shipped rule pack, so a
/// rule cannot be checked without being explained here. Correction cards link to an entry by
/// rule id through <see cref="ShowRule"/>.
/// </remarks>
public partial class RulesPage : UserControl
{
    private readonly RuleReference _reference;
    private readonly Dictionary<string, (FrameworkElement Entry, FrameworkElement Details)> _entries =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Border> _cases = new(StringComparer.OrdinalIgnoreCase);

    public RulesPage() : this(RuleReference.Default)
    {
    }

    public RulesPage(RuleReference reference)
    {
        _reference = reference ?? throw new ArgumentNullException(nameof(reference));
        InitializeComponent();
        Render(_reference.Sections);
    }

    /// <summary>Opens the entry for <paramref name="ruleId"/> and scrolls it into view.</summary>
    /// <returns>False when the reference has no such rule; the page then shows the full list.</returns>
    public bool ShowRule(string ruleId) => ShowRule(ruleId, null);

    /// <summary>
    /// Opens the entry and, when the card sent the user's own error along, puts «Ваш случай»
    /// at the top of it: what was written, how it is written, and why — then the rule.
    /// </summary>
    public bool ShowRule(string ruleId, ErrorCase? errorCase)
    {
        if (!string.IsNullOrEmpty(SearchBox.Text)) SearchBox.Text = string.Empty;

        if (!_entries.TryGetValue(ruleId, out var target)) return false;

        foreach (var other in _cases.Values) other.Visibility = Visibility.Collapsed;
        if (errorCase is not null && _cases.TryGetValue(ruleId, out var caseHost))
        {
            FillCase(caseHost, errorCase);
            caseHost.Visibility = Visibility.Visible;
        }

        target.Details.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Loaded,
            new Action(() =>
            {
                target.Entry.BringIntoView(new Rect(0, 0, target.Entry.ActualWidth, Math.Min(target.Entry.ActualHeight, 320)));
                (target.Entry as Panel)?.Children.OfType<Button>().FirstOrDefault()?.Focus();
            }));
        return true;
    }

    /// <summary>True when the entry for <paramref name="ruleId"/> is open. For tests.</summary>
    internal bool IsOpen(string ruleId)
        => _entries.TryGetValue(ruleId, out var target) && target.Details.Visibility == Visibility.Visible;

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        => Render(_reference.Search(((TextBox)sender).Text));

    private WriteLite.Services.Personal.PersonalMistakeLog? _mistakes;

    /// <summary>Shows «Мои частые ошибки» above the reference, kept current as the user writes.</summary>
    public void BindMistakeLog(WriteLite.Services.Personal.PersonalMistakeLog log)
    {
        if (ReferenceEquals(_mistakes, log)) return;
        _mistakes = log;
        log.Changed += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (string.IsNullOrEmpty(SearchBox.Text)) Render(_reference.Sections);
        });
        if (string.IsNullOrEmpty(SearchBox.Text)) Render(_reference.Sections);
    }

    /// <summary>
    /// The rules this person breaks most, from the corrections they accepted, each with their
    /// own words as examples. Learning starts where the mistakes are.
    /// </summary>
    private void RenderMistakes()
    {
        var top = _mistakes?.Top(6) ?? [];
        if (top.Count == 0) return;

        var heading = new TextBlock { Margin = new Thickness(0, 26, 0, 6) };
        heading.SetResourceReference(StyleProperty, "WlMonoLabel");
        heading.SetResourceReference(TextBlock.ForegroundProperty, "WlBrand");
        Controls.Type.SetTracked(heading, "МОИ ЧАСТЫЕ ОШИБКИ");
        SectionsHost.Children.Add(heading);

        var note = new TextBlock
        {
            Text = "По исправлениям, которые вы принимали в своих текстах. Откройте правило — в нём ваши примеры.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6),
        };
        note.SetResourceReference(StyleProperty, "WlCaption");
        SectionsHost.Children.Add(note);

        foreach (var mistake in top)
        {
            var title = new TextBlock { TextWrapping = TextWrapping.Wrap };
            title.SetResourceReference(StyleProperty, "WlCardTitle");
            title.SetResourceReference(TextBlock.ForegroundProperty, "WlText");
            title.Inlines.Add(new Run(mistake.Lesson.Title));
            var count = new Run($"   {mistake.Count} {WriteLite.Services.RussianPlural.Form(mistake.Count, "раз", "раза", "раз")}");
            count.SetResourceReference(TextElement.ForegroundProperty, "WlTextMuted");
            title.Inlines.Add(count);

            var examples = new TextBlock
            {
                Text = string.Join(",   ", mistake.Examples.Select(e => $"{e.Written} → {e.Correct}")),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 0),
            };
            examples.SetResourceReference(StyleProperty, "WlSecondary");
            examples.SetResourceReference(TextBlock.ForegroundProperty, "WlTextSecondary");

            var head = new StackPanel();
            head.Children.Add(title);
            head.Children.Add(examples);

            var row = new Button { Content = head, Style = (Style)FindResource("RuleRowButton") };
            System.Windows.Automation.AutomationProperties.SetName(row, mistake.Lesson.Title);
            var lessonId = mistake.Lesson.Id;
            var last = mistake.Examples.FirstOrDefault();
            row.Click += (_, _) => ShowRule(lessonId, last.Written is null
                ? null
                : new ErrorCase(mistake.Lesson, last.Written, last.Correct, mistake.Lesson.Summary));
            SectionsHost.Children.Add(row);

            var divider = new Border { Height = 1 };
            divider.SetResourceReference(Border.BackgroundProperty, "WlLineSoft");
            SectionsHost.Children.Add(divider);
        }
    }

    private void Render(IReadOnlyList<RuleReferenceSection> sections)
    {
        _entries.Clear();
        _cases.Clear();
        SectionsHost.Children.Clear();
        if (ReferenceEquals(sections, _reference.Sections)) RenderMistakes();

        foreach (var section in sections)
        {
            var heading = new TextBlock { Margin = new Thickness(0, 26, 0, 6) };
            heading.SetResourceReference(StyleProperty, "WlMonoLabel");
            Controls.Type.SetTracked(heading, section.Title.ToUpperInvariant());
            SectionsHost.Children.Add(heading);

            foreach (var entry in section.Entries)
            {
                SectionsHost.Children.Add(BuildEntry(entry));
            }
        }

        EmptyText.Visibility = sections.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private FrameworkElement BuildEntry(RuleReferenceEntry rule)
    {
        var title = new TextBlock { Text = rule.Title, TextWrapping = TextWrapping.Wrap };
        title.SetResourceReference(StyleProperty, "WlCardTitle");
        title.SetResourceReference(TextBlock.ForegroundProperty, "WlText");

        var summary = new TextBlock { Text = rule.Summary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
        summary.SetResourceReference(StyleProperty, "WlSecondary");
        summary.SetResourceReference(TextBlock.ForegroundProperty, "WlTextSecondary");

        var head = new StackPanel();
        head.Children.Add(title);
        if (!string.Equals(rule.Summary, rule.Title, StringComparison.CurrentCultureIgnoreCase)) head.Children.Add(summary);

        var toggle = new Button { Content = head, Style = (Style)FindResource("RuleRowButton") };
        System.Windows.Automation.AutomationProperties.SetName(toggle, rule.Title);

        var details = BuildDetails(rule);
        details.Visibility = Visibility.Collapsed;

        var caseHost = new Border
        {
            Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(0, 0, 0, 14),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            MaxWidth = 720,
            HorizontalAlignment = HorizontalAlignment.Left,
            Visibility = Visibility.Collapsed,
        };
        caseHost.SetResourceReference(Border.BackgroundProperty, "WlRaised");
        caseHost.SetResourceReference(Border.BorderBrushProperty, "WlBrand");
        ((Panel)details).Children.Insert(0, caseHost);
        _cases[rule.RuleId] = caseHost;
        toggle.Click += (_, _) =>
            details.Visibility = details.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

        var entry = new StackPanel();
        entry.Children.Add(toggle);
        entry.Children.Add(details);

        var divider = new Border { Height = 1, Margin = new Thickness(0, 0, 0, 0) };
        divider.SetResourceReference(Border.BackgroundProperty, "WlLineSoft");
        entry.Children.Add(divider);

        _entries[rule.RuleId] = (entry, details);
        return entry;
    }

    private static void FillCase(Border host, ErrorCase errorCase)
    {
        var body = new StackPanel();

        var label = new TextBlock();
        label.SetResourceReference(StyleProperty, "WlMonoLabel");
        label.SetResourceReference(TextBlock.ForegroundProperty, "WlBrand");
        Controls.Type.SetTracked(label, "ВАШ СЛУЧАЙ");
        body.Children.Add(label);

        var change = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), FontSize = 16 };
        var wrong = new Run(errorCase.Written) { TextDecorations = TextDecorations.Strikethrough };
        wrong.SetResourceReference(TextElement.ForegroundProperty, "WlTextMuted");
        var arrow = new Run("  →  ");
        arrow.SetResourceReference(TextElement.ForegroundProperty, "WlTextMuted");
        var right = new Run(errorCase.Correct) { FontWeight = FontWeights.SemiBold };
        right.SetResourceReference(TextElement.ForegroundProperty, "WlText");
        change.Inlines.Add(wrong);
        change.Inlines.Add(arrow);
        change.Inlines.Add(right);
        body.Children.Add(change);

        var reason = new TextBlock { Text = errorCase.Reason, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        reason.SetResourceReference(StyleProperty, "WlBody");
        reason.SetResourceReference(TextBlock.ForegroundProperty, "WlText");
        body.Children.Add(reason);

        var rule = new TextBlock { Text = "Правило: " + errorCase.Lesson.Summary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        rule.SetResourceReference(StyleProperty, "WlCaption");
        body.Children.Add(rule);

        host.Child = body;
    }

    private static FrameworkElement BuildDetails(RuleReferenceEntry rule)
    {
        var details = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };

        if (!string.Equals(rule.Explanation, rule.Summary, StringComparison.CurrentCulture))
        {
            var explanation = new TextBlock { Text = rule.Explanation, TextWrapping = TextWrapping.Wrap, MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Left };
            explanation.SetResourceReference(StyleProperty, "WlBody");
            explanation.SetResourceReference(TextBlock.ForegroundProperty, "WlText");
            details.Children.Add(explanation);
        }

        if (rule.Examples.Count > 0)
        {
            details.Children.Add(Label(Strings.Rules_ExamplesLabel));
            foreach (var (bad, good) in rule.Examples)
            {
                var line = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
                line.SetResourceReference(StyleProperty, "WlBody");

                var wrong = new Run(bad) { TextDecorations = TextDecorations.Strikethrough };
                wrong.SetResourceReference(TextElement.ForegroundProperty, "WlTextMuted");
                var arrow = new Run("  →  ");
                arrow.SetResourceReference(TextElement.ForegroundProperty, "WlTextMuted");
                var right = new Run(good);
                right.SetResourceReference(TextElement.ForegroundProperty, "WlText");

                line.Inlines.Add(wrong);
                line.Inlines.Add(arrow);
                line.Inlines.Add(right);
                details.Children.Add(line);
            }
        }

        if (!string.IsNullOrWhiteSpace(rule.Source))
        {
            details.Children.Add(Label(Strings.Rules_SourceLabel));
            var source = new TextBlock { Text = rule.Source, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
            source.SetResourceReference(StyleProperty, "WlCaption");
            details.Children.Add(source);
        }

        return details;

        static TextBlock Label(string text)
        {
            var label = new TextBlock { Margin = new Thickness(0, 14, 0, 2) };
            label.SetResourceReference(StyleProperty, "WlMonoLabel");
            Controls.Type.SetTracked(label, text.ToUpperInvariant());
            return label;
        }
    }
}
