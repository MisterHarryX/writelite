using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using WriteLite.Services;
using WriteLite.Services.Translation;

namespace WriteLite.Views.Pages;

/// <summary>
/// The translator as a place of its own: two panes, the direction, the user's glossary, and the
/// translations made this session.
/// </summary>
/// <remarks>
/// Translation already ran from the pen in other applications; what was missing was somewhere to
/// translate a paragraph that is not in any field yet, keep terms consistent, and get a result
/// back into the editor. The page translates as the user types, after a short pause, because the
/// offline model answers a sentence in well under a tenth of a second — waiting for a button
/// would be the slow part. History lives in memory only: WriteLite keeps no copies of what people
/// write, and a translation history on disk would be exactly that.
/// </remarks>
public partial class TranslatorPage : System.Windows.Controls.UserControl
{
    private const int HistoryLimit = 20;

    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly ObservableCollection<HistoryItem> _history = [];
    private TranslationService? _service;
    private CancellationTokenSource? _pending;
    private string _from = "ru";
    private string _to = "en";
    private string _lastTranslatedSource = string.Empty;

    public TranslatorPage()
    {
        InitializeComponent();
        _debounce.Tick += async (_, _) =>
        {
            _debounce.Stop();
            await TranslateNowAsync(addToHistory: false);
        };
        HistoryList.ItemsSource = _history;
        _history.CollectionChanged += (_, _) =>
            HistoryEmptyText.Visibility = _history.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Loaded += (_, _) => Refresh();
        UpdateSourceChrome();
    }

    /// <summary>Raised with the translated text when the user sends it to the editor.</summary>
    public event Action<string>? InsertIntoEditorRequested;

    public void Bind(TranslationService service)
    {
        if (_service is not null) _service.Glossary.Changed -= Glossary_Changed;
        _service = service;
        _service.Glossary.Changed += Glossary_Changed;
        Refresh();
    }

    /// <summary>Opens the page on a piece of text — from the editor's selection, for instance.</summary>
    public void Prefill(string text)
    {
        SourceInput.Text = text;
        SourceInput.CaretIndex = SourceInput.Text.Length;
        _ = TranslateNowAsync(addToHistory: true);
    }

    public void Refresh()
    {
        ShowDirection();
        ShowGlossary();
        if (_service is null)
        {
            StatusText.Text = "Переводчик не подключён.";
        }
        else if (!_service.IsAvailable(_from, _to))
        {
            StatusText.Text = "Файлы модели перевода не найдены — перевод недоступен.";
        }
    }

    // ── translation ─────────────────────────────────────────────────────────

    private async Task TranslateNowAsync(bool addToHistory)
    {
        if (_service is null) return;
        var source = SourceInput.Text;
        if (string.IsNullOrWhiteSpace(source))
        {
            ResultOutput.Text = string.Empty;
            StatusText.Text = string.Empty;
            return;
        }

        if (AutoDirectionBox.IsChecked == true)
        {
            var latin = LanguageDetector.IsMostlyLatin(source);
            (_from, _to) = latin ? ("en", "ru") : ("ru", "en");
            ShowDirection();
        }

        if (!_service.IsAvailable(_from, _to))
        {
            StatusText.Text = "Файлы модели перевода не найдены — перевод недоступен.";
            return;
        }

        _pending?.Cancel();
        _pending = new CancellationTokenSource();
        var token = _pending.Token;
        StatusText.Text = "Перевожу…";

        try
        {
            var result = await _service.TranslateAsync(source, _from, _to, token);
            if (token.IsCancellationRequested) return;

            ResultOutput.Text = result.Text;
            _lastTranslatedSource = source;
            StatusText.Text = result.Protected > 0
                ? $"Готово за {result.ElapsedMs} мс · сохранено без перевода: {result.Protected}"
                : $"Готово за {result.ElapsedMs} мс";

            if (addToHistory) Remember(source, result.Text);
        }
        catch (OperationCanceledException)
        {
            // A newer request superseded this one.
        }
        catch (Exception ex)
        {
            CompatibilityLogger.Technical("translator-page-failed", ex);
            StatusText.Text = "Не удалось перевести: " + ex.Message;
        }
    }

    private void Remember(string source, string translation)
    {
        if (_history.Count > 0 && _history[0].Source == source) return;
        _history.Insert(0, new HistoryItem(source, translation, _from, _to));
        while (_history.Count > HistoryLimit) _history.RemoveAt(_history.Count - 1);
    }

    private void SourceInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateSourceChrome();
        if (LiveBox.IsChecked != true) return;
        _debounce.Stop();
        _debounce.Start();
    }

    private void SourceInput_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            e.Handled = true;
            _debounce.Stop();
            _ = TranslateNowAsync(addToHistory: true);
        }
        else if (e.Key == Key.S && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            e.Handled = true;
            Swap();
        }
    }

    private void UpdateSourceChrome()
    {
        var length = SourceInput.Text?.Length ?? 0;
        SourcePlaceholder.Visibility = length == 0 ? Visibility.Visible : Visibility.Collapsed;
        CharCountText.Text = length == 0
            ? "Ctrl+Shift+S — поменять языки"
            : $"{length} {WriteLite.Services.RussianPlural.Form(length, "знак", "знака", "знаков")}";
        AutoBadge.Visibility = AutoDirectionBox.IsChecked == true && length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ResultOutput_TextChanged(object sender, TextChangedEventArgs e) =>
        ResultPlaceholder.Visibility = string.IsNullOrEmpty(ResultOutput.Text) ? Visibility.Visible : Visibility.Collapsed;

    private void SwitchLabel_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: System.Windows.Controls.CheckBox box })
        {
            box.IsChecked = box.IsChecked != true;
        }
    }

    private void Translate_Click(object sender, RoutedEventArgs e)
    {
        _debounce.Stop();
        _ = TranslateNowAsync(addToHistory: true);
    }

    private void Swap_Click(object sender, RoutedEventArgs e) => Swap();

    /// <summary>
    /// Swaps the direction, and the texts with it: the translation becomes the source, which is
    /// how people check a translation — by translating it back.
    /// </summary>
    private void Swap()
    {
        SwapSpin.BeginAnimation(
            System.Windows.Media.RotateTransform.AngleProperty,
            new System.Windows.Media.Animation.DoubleAnimation(0, 180, TimeSpan.FromMilliseconds(260))
            {
                EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut }
            });
        AutoDirectionBox.IsChecked = false;
        (_from, _to) = (_to, _from);
        ShowDirection();
        if (!string.IsNullOrWhiteSpace(ResultOutput.Text))
        {
            SourceInput.Text = ResultOutput.Text;
            ResultOutput.Text = string.Empty;
        }

        _ = TranslateNowAsync(addToHistory: false);
    }

    private void Options_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        UpdateSourceChrome();
        if (sender == AutoDirectionBox && AutoDirectionBox.IsChecked == true) _ = TranslateNowAsync(addToHistory: false);
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        SourceInput.Clear();
        ResultOutput.Clear();
        StatusText.Text = string.Empty;
        SourceInput.Focus();
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(ResultOutput.Text)) return;
        try
        {
            System.Windows.Clipboard.SetText(ResultOutput.Text);
            StatusText.Text = "Перевод скопирован.";
            if (_lastTranslatedSource.Length > 0) Remember(_lastTranslatedSource, ResultOutput.Text);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or System.Runtime.InteropServices.ExternalException)
        {
            StatusText.Text = "Буфер обмена занят другой программой — попробуйте ещё раз.";
        }
    }

    private void Insert_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(ResultOutput.Text)) return;
        if (_lastTranslatedSource.Length > 0) Remember(_lastTranslatedSource, ResultOutput.Text);
        InsertIntoEditorRequested?.Invoke(ResultOutput.Text);
    }

    private void History_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: HistoryItem item }) return;
        AutoDirectionBox.IsChecked = false;
        (_from, _to) = (item.From, item.To);
        ShowDirection();
        _debounce.Stop();
        SourceInput.Text = item.Source;
        _debounce.Stop();
        ResultOutput.Text = item.Translation;
        _lastTranslatedSource = item.Source;
    }

    private void ShowDirection()
    {
        SourceLanguageText.Text = _from == "ru" ? "Русский" : "Английский";
        TargetLanguageText.Text = _to == "ru" ? "Русский" : "Английский";
        UpdateSourceChrome();
    }

    // ── glossary ────────────────────────────────────────────────────────────

    private void Glossary_Changed(object? sender, EventArgs e)
        => Dispatcher.BeginInvoke(ShowGlossary);

    private void ShowGlossary()
    {
        var entries = _service?.Glossary.Entries ?? [];
        GlossaryList.ItemsSource = entries.Select(e => new GlossaryRow(e)).ToList();
        GlossaryEmptyText.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddGlossary_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;
        var source = GlossarySourceInput.Text.Trim();
        if (source.Length == 0)
        {
            GlossarySourceInput.Focus();
            return;
        }

        var direction = (GlossaryDirectionBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "*";
        _service.Glossary.Upsert(new GlossaryEntry(source, GlossaryTargetInput.Text.Trim(), direction));
        GlossarySourceInput.Clear();
        GlossaryTargetInput.Clear();
        GlossarySourceInput.Focus();
        if (!string.IsNullOrWhiteSpace(SourceInput.Text)) _ = TranslateNowAsync(addToHistory: false);
    }

    private void RemoveGlossary_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: GlossaryEntry entry }) _service?.Glossary.Remove(entry);
    }

    private sealed record GlossaryRow(GlossaryEntry Entry)
    {
        public string Display
        {
            get
            {
                var direction = Entry.Direction switch
                {
                    "ru-en" => "  (рус → англ)",
                    "en-ru" => "  (англ → рус)",
                    _ => string.Empty,
                };
                return Entry.KeepAsIs
                    ? $"{Entry.Source} — не переводить{direction}"
                    : $"{Entry.Source} → {Entry.Target}{direction}";
            }
        }
    }

    private sealed record HistoryItem(string Source, string Translation, string From, string To)
    {
        public string DirectionLabel => From == "ru" ? "РУССКИЙ → АНГЛИЙСКИЙ" : "АНГЛИЙСКИЙ → РУССКИЙ";

        public string Display
        {
            get
            {
                var s = Source.ReplaceLineEndings(" ");
                var t = Translation.ReplaceLineEndings(" ");
                if (s.Length > 60) s = s[..60] + "…";
                if (t.Length > 60) t = t[..60] + "…";
                return $"{s}  →  {t}";
            }
        }
    }
}
