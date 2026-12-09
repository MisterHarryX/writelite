using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using WriteLite.Resources;
using WriteLite.Services;
using WriteLite.Services.LanguageEngine;
using WriteLite.Services.Lexical;
using WriteLite.Services.Rules;
using WriteLite.Services.Settings;
using WriteLite.Services.Spelling;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MessageBox = System.Windows.MessageBox;
using UserControl = System.Windows.Controls.UserControl;
using WpfOpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace WriteLite.Views.Pages;

/// <summary>One chip in «Слова»: a word from the dictionary, or one the user chose to skip.</summary>
public sealed record DictionaryWordEntry(string Word, bool Skipped)
{
    public string Badge => Skipped ? "пропуск" : string.Empty;

    public string Tooltip => Skipped
        ? "Вы нажали «Пропустить» в карточке: это слово не проверяется."
        : "В вашем словаре: не подчёркивается и подсказывается при наборе.";
}

/// <summary>
/// «Мой словарь»: the words WriteLite should take as written, and the checks it runs.
/// </summary>
/// <remarks>
/// December 2026 rework. There were four tabs — my words, ignored words, ignored rules,
/// dictionaries — and the rules tab was a list of «WL-…» ids that only grew when a card's
/// «hide» was pressed. Now: one word list (dictionary and skipped words together, as chips),
/// one list of every check WriteLite has with a switch each, and the user's dictionaries.
/// </remarks>
public partial class WordManagerPage : UserControl
{
    private readonly System.Windows.Controls.TextBlock _countText = new();
    private readonly LexicalPackCatalogService _packs = LexicalPackCatalogService.CreateDefault();
    private UserDictionaryService? _dictionary;
    private WriteLiteIgnoreService? _ignore;
    private WriteLiteAppSettings? _settings;
    private List<DictionaryWordEntry> _all = [];
    private bool _buildingChecks;

    public WordManagerPage()
    {
        InitializeComponent();
        _countText.SetResourceReference(StyleProperty, "WlMonoLabel");
        Header.Actions = _countText;
    }

    public event Action? DictionaryChanged;

    public event Action? ExceptionsChanged;

    public event Action<string>? NavigationRequested;

    /// <summary>Raised when a check is switched on or off.</summary>
    public event Action<WriteLiteAppSettings>? SettingsChanged;

    private enum Tab
    {
        Words,
        Checks,
        Dictionaries
    }

    private Tab Current =>
        TabRules.IsChecked == true ? Tab.Checks :
        TabDictionaries.IsChecked == true ? Tab.Dictionaries :
        Tab.Words;

    public void Bind(UserDictionaryService dictionary, WriteLiteIgnoreService ignore)
    {
        _dictionary = dictionary;
        _ignore = ignore;
        Reload();
    }

    /// <summary>Opens the «Проверки» tab — Settings links here.</summary>
    public void ShowChecks() => TabRules.IsChecked = true;

    public void BindSettings(WriteLiteAppSettings settings)
    {
        _settings = settings;
        if (Current == Tab.Checks) BuildChecks();
    }

    public void Reload()
    {
        switch (Current)
        {
            case Tab.Dictionaries:
                ReloadDictionaries();
                return;
            case Tab.Checks:
                BuildChecks();
                return;
        }

        var words = (_dictionary?.Snapshot() ?? []).Select(word => new DictionaryWordEntry(word, Skipped: false));
        var skipped = (_ignore?.GetIgnoredWords() ?? []).Select(word => new DictionaryWordEntry(word, Skipped: true));
        _all = words.Concat(skipped)
            .GroupBy(chip => chip.Word, StringComparer.CurrentCultureIgnoreCase)
            .Select(group => group.First())
            .OrderBy(chip => chip.Word, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        ApplyFilter();
        Controls.Type.SetTracked(_countText, RussianPlural.Words(_all.Count).ToUpperInvariant());
    }

    private void ApplyFilter()
    {
        var query = SearchBox.Text?.Trim() ?? string.Empty;
        var view = string.IsNullOrEmpty(query)
            ? _all
            : _all.Where(chip => chip.Word.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        WordsChips.ItemsSource = view;

        var empty = view.Count == 0;
        EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ClearButton.Visibility = _all.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (!empty)
        {
            return;
        }

        if (!string.IsNullOrEmpty(query))
        {
            EmptyTitle.Text = Strings.Words_EmptyNotFoundTitle;
            EmptyHint.Text = string.Format(Strings.Words_EmptyNotFoundHint, query);
            return;
        }

        EmptyTitle.Text = Strings.Words_EmptyDictionaryTitle;
        EmptyHint.Text = Strings.Words_EmptyListHint;
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (WordsView is null)
        {
            return;
        }

        WordsView.Visibility = Current == Tab.Words ? Visibility.Visible : Visibility.Collapsed;
        RulesView.Visibility = Current == Tab.Checks ? Visibility.Visible : Visibility.Collapsed;
        DictionariesView.Visibility = Current == Tab.Dictionaries ? Visibility.Visible : Visibility.Collapsed;
        Reload();
    }

    // ── Проверки ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Every kind of remark, grouped, each with a switch; above them, the single checks the
    /// user hid from a card, by name.
    /// </summary>
    private void BuildChecks()
    {
        _buildingChecks = true;
        try
        {
            BuildHiddenRules();
            BuildIssueKinds();
            ShowAdaptation();
        }
        finally
        {
            _buildingChecks = false;
        }
    }

    private void BuildIssueKinds()
    {
        IssueKindList.Children.Clear();
        var disabled = _settings?.DisabledIssueKinds ?? [];
        var off = 0;

        string? group = null;
        foreach (var kind in IssueKindCatalog.All)
        {
            if (!string.Equals(group, kind.Group, StringComparison.Ordinal))
            {
                group = kind.Group;
                var caption = new System.Windows.Controls.TextBlock
                {
                    Text = group.ToUpperInvariant(),
                    Margin = new Thickness(0, IssueKindList.Children.Count == 0 ? 18 : 26, 0, 4),
                };
                caption.SetResourceReference(StyleProperty, "WlSectionLabel");
                IssueKindList.Children.Add(caption);
            }

            var on = !disabled.Contains(kind.Id);
            if (!on) off++;

            var toggle = new CheckBox
            {
                IsChecked = on,
                Tag = kind.Id,
                IsEnabled = _settings is not null,
            };
            toggle.SetResourceReference(StyleProperty, "WlToggleSwitch");
            System.Windows.Automation.AutomationProperties.SetName(toggle, kind.Title);
            toggle.Checked += IssueKind_Changed;
            toggle.Unchecked += IssueKind_Changed;

            IssueKindList.Children.Add(new WriteLite.Controls.SettingRow
            {
                Label = kind.Title,
                Description = kind.Description,
                Control = toggle,
            });
        }

        Controls.Type.SetTracked(_countText, (off == 0 ? "ВСЕ ПРОВЕРКИ ВКЛЮЧЕНЫ" : $"ВЫКЛЮЧЕНО: {off}"));
    }

    private void IssueKind_Changed(object sender, RoutedEventArgs e)
    {
        if (_buildingChecks || _settings is null || sender is not CheckBox { Tag: string id } toggle) return;

        _settings.DisabledIssueKinds.RemoveAll(k => string.Equals(k, id, StringComparison.Ordinal));
        if (toggle.IsChecked != true)
        {
            _settings.DisabledIssueKinds.Add(id);
        }

        SettingsChanged?.Invoke(_settings);
        var off = _settings.DisabledIssueKinds.Count(k => IssueKindCatalog.Find(k) is not null);
        Controls.Type.SetTracked(_countText, (off == 0 ? "ВСЕ ПРОВЕРКИ ВКЛЮЧЕНЫ" : $"ВЫКЛЮЧЕНО: {off}"));
    }

    /// <summary>Single checks hidden with «Не показывать» on a card, named in words.</summary>
    private void BuildHiddenRules()
    {
        HiddenRulesList.Children.Clear();
        var rules = _ignore?.GetIgnoredRules() ?? [];
        HiddenRulesSection.Visibility = rules.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        foreach (var rule in rules)
        {
            var restore = new Button { Content = Strings.Words_Restore, Tag = rule };
            restore.SetResourceReference(StyleProperty, "WlSecondaryButton");
            restore.Click += RestoreRule_Click;

            HiddenRulesList.Children.Add(new WriteLite.Controls.SettingRow
            {
                Label = RuleName(rule),
                Description = Strings.Words_HiddenRuleDescription,
                Control = restore,
            });
        }
    }

    internal static string RuleName(string ruleId)
    {
        var entry = RuleReference.Default.Find(ruleId);
        if (entry is not null && !string.IsNullOrWhiteSpace(entry.Title)) return entry.Title;

        var kind = IssueKindCatalog.All.FirstOrDefault(k => k.RulePrefixes.Any(p =>
            p.EndsWith('*') ? ruleId.StartsWith(p[..^1], StringComparison.OrdinalIgnoreCase)
                            : string.Equals(p, ruleId, StringComparison.OrdinalIgnoreCase)));
        return kind?.Title ?? Strings.Words_UnnamedRule;
    }

    private void RestoreRule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string rule } || _ignore is null) return;
        _ignore.UnignoreRule(rule);
        BuildChecks();
        ExceptionsChanged?.Invoke();
    }

    private void ShowAdaptation()
    {
        var feedback = WriteLite.Services.Personal.IssueFeedbackService.Current;
        if (feedback is null)
        {
            AdaptationSummary.Text = Strings.Words_AdaptationNone;
            ResetAdaptationButton.IsEnabled = false;
            return;
        }

        var lines = new List<string>();
        foreach (var (kindId, stats) in feedback.All)
        {
            if (IssueKindCatalog.Find(kindId) is not { } kind) continue;
            if (WriteLite.Services.Personal.IssueFeedbackService.IsOffered(stats))
            {
                lines.Add($"• «{kind.Title}» — вы пропустили {stats.Ignored} раз; карточка предложит скрыть такие.");
            }
        }

        if (!feedback.ContinuationsWanted)
        {
            lines.Add("• Подсказки продолжения фразы в других программах приостановлены — вы их не принимали.");
        }

        AdaptationSummary.Text = lines.Count == 0 ? Strings.Words_AdaptationNone : string.Join(Environment.NewLine, lines);
        ResetAdaptationButton.IsEnabled = feedback.All.Count > 0;
    }

    private void ResetAdaptation_Click(object sender, RoutedEventArgs e)
    {
        WriteLite.Services.Personal.IssueFeedbackService.Current?.Reset();
        ShowAdaptation();
    }

    // ── Мои словари ──────────────────────────────────────────────────────────

    /// <summary>
    /// Rebuilds the list of the user's own dictionaries.
    /// </summary>
    /// <remarks>
    /// Reads only the user directory, so unlike the old catalogue it does not parse
    /// tens of megabytes of bundled packs to draw a list. It stays off the dispatcher
    /// anyway: the files are the user's and may be anything.
    /// </remarks>
    private async void ReloadDictionaries()
    {
        DictionaryRow[] rows;
        try
        {
            rows = await Task.Run(() => _packs.UserPacks().Select(DictionaryRow.From).ToArray());
        }
        catch (Exception exception)
        {
            CompatibilityLogger.Technical("user-dictionaries-failed", exception);
            rows = [];
        }

        if (Current != Tab.Dictionaries)
        {
            return;
        }

        DictionariesList.ItemsSource = rows;
        Controls.Type.SetTracked(_countText, RussianPlural.Dictionaries(rows.Length).ToUpperInvariant());

        DictionariesEmpty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void AddDictionary_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new WpfOpenFileDialog
        {
            Title = Strings.Words_AddDictionaryDialogTitle,
            Filter = "Словарь WriteLite (*.json)|*.json",
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            var imported = await _packs.ImportAsync(dialog.FileName);
            ReloadDictionaries();
            Notice.Show(this, string.Format(Strings.Words_DictionaryAdded, imported.Name), NoticeKind.Success);
        }
        catch (Exception exception)
        {
            CompatibilityLogger.Technical("user-dictionary-import-failed", exception);
            Notice.Show(this, Strings.Words_DictionaryAddFailed, NoticeKind.Warning);
        }
    }

    private void DictionaryEnabled_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: DictionaryRow row } toggle)
        {
            return;
        }

        var enabled = toggle.IsChecked == true;
        if (enabled == row.IsEnabled)
        {
            return;
        }

        try
        {
            _packs.SetEnabled(row.Pack, enabled);
            ReloadDictionaries();
            DictionaryChanged?.Invoke();
        }
        catch (Exception exception)
        {
            CompatibilityLogger.Technical("user-dictionary-toggle-failed", exception);
            toggle.IsChecked = row.IsEnabled;
        }
    }

    private void RemoveDictionary_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { CommandParameter: DictionaryRow row })
        {
            return;
        }

        if (!Notice.Confirm(this, Strings.Words_DictionariesDialogTitle, string.Format(Strings.Words_RemoveDictionaryConfirm, row.Name)))
        {
            return;
        }

        try
        {
            _packs.Remove(row.Pack);
            ReloadDictionaries();
            DictionaryChanged?.Invoke();
        }
        catch (Exception exception)
        {
            CompatibilityLogger.Technical("user-dictionary-remove-failed", exception);
            Notice.Show(this, Strings.Words_DictionaryRemoveFailed, NoticeKind.Warning);
        }
    }

    /// <summary>
    /// One row in «Мои словари»: what the dictionary is, not where its file lives.
    /// </summary>
    private sealed record DictionaryRow(LexicalPackDescriptor Pack, string Name, string Summary, bool IsEnabled)
    {
        public static DictionaryRow From(LexicalPackDescriptor pack)
        {
            var parts = new List<string> { pack.Language };
            if (pack.EntryCount is int count)
            {
                parts.Add(RussianPlural.Words(count));
            }

            if (!pack.IsValid)
            {
                parts.Add(Strings.Words_DictionaryStatusCorrupt);
            }
            else if (!pack.IsEnabled)
            {
                parts.Add(Strings.Words_DictionaryStatusDisabled);
            }

            return new DictionaryRow(pack, pack.Name, string.Join(" · ", parts), pack.IsEnabled);
        }
    }

    private void Search_Changed(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (_dictionary is null)
        {
            return;
        }

        var word = (WordInput.Text ?? string.Empty).Trim();
        if (word.Length < 1 || word.Length > 64 || word.Any(char.IsControl))
        {
            Notice.Show(this, Strings.Words_InvalidWordMessage, NoticeKind.Warning);
            return;
        }

        _dictionary.Add(word);
        WordInput.Text = string.Empty;
        Reload();
        DictionaryChanged?.Invoke();
    }

    private void WordInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (!e.SubmitPressed()) return;

        Add_Click(sender, e);
    }

    private void RemoveEntry_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { CommandParameter: DictionaryWordEntry chip })
        {
            return;
        }

        if (chip.Skipped)
        {
            _ignore?.UnignoreWord(chip.Word);
            Reload();
            ExceptionsChanged?.Invoke();
        }
        else
        {
            _dictionary?.Remove(chip.Word);
            Reload();
            DictionaryChanged?.Invoke();
        }
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (_all.Count == 0)
        {
            return;
        }

        if (!Notice.Confirm(this, Strings.Nav_WordsManager, Strings.Words_ClearDictionaryConfirm, "Очистить"))
        {
            return;
        }

        _dictionary?.Clear();
        foreach (var chip in _all.Where(chip => chip.Skipped))
        {
            _ignore?.UnignoreWord(chip.Word);
        }

        Reload();
        DictionaryChanged?.Invoke();
        ExceptionsChanged?.Invoke();
    }

    private void OpenDictionary_Click(object sender, RoutedEventArgs e) => NavigationRequested?.Invoke("dictionary");
}
