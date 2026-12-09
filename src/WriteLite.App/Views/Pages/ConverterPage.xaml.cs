using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using WriteLite.Documents;
using WriteLite.Resources;
using WriteLite.Services;
using DragEventArgs = System.Windows.DragEventArgs;
using DragDropEffects = System.Windows.DragDropEffects;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;
using UserControl = System.Windows.Controls.UserControl;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;
using Orientation = System.Windows.Controls.Orientation;
using TextBlock = System.Windows.Controls.TextBlock;

namespace WriteLite.Views.Pages;

/// <summary>
/// Standalone file-to-file conversion.
/// </summary>
/// <remarks>
/// Separate from the editor on purpose: converting a folder of documents is a
/// different job from writing one, and forcing it through "open, then save as"
/// would mean rendering a document nobody wants to read.
///
/// Everything runs through <see cref="DocumentConversionService"/>, so the formats
/// this page offers are exactly the ones that actually work — the target list is
/// generated from the converter rather than written out by hand, and a combination
/// that is not supported cannot be selected.
/// </remarks>
public partial class ConverterPage : UserControl
{
    private readonly DocumentConversionService _converter = new();

    private CancellationTokenSource? _operation;
    private string? _inputPath;
    private string? _outputPath;
    private string? _resultPath;

    public ConverterPage()
    {
        InitializeComponent();
        BuildMatrix();
        TargetNoteText.Text = Strings.Converter_PickFileFirst;
    }

    /// <summary>
    /// One row per source format: what it can become. Asked of the converter, never
    /// written by hand, so the list cannot promise a conversion that does not exist.
    /// </summary>
    private void BuildMatrix()
    {
        MatrixHost.Children.Clear();
        foreach (var source in DocumentFormats.Importable)
        {
            var targets = DocumentFormats.Exportable
                .Where(target => target != source && _converter.CanConvert(source, target))
                .ToArray();
            if (targets.Length == 0) continue;

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Badge(source, 40, 22, 10.5));
            row.Children.Add(new TextBlock
            {
                Text = "→",
                Margin = new Thickness(10, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Brush)FindResource("WlTextMuted")
            });

            foreach (var target in targets)
            {
                var badge = Badge(target, 36, 20, 9.5);
                badge.Opacity = 0.85;
                badge.Margin = new Thickness(0, 0, 5, 0);
                row.Children.Add(badge);
            }

            MatrixHost.Children.Add(new Border
            {
                Child = row,
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 10, 10),
                CornerRadius = new CornerRadius(10),
                Background = (Brush)FindResource("WlSurface"),
                BorderBrush = (Brush)FindResource("WlLine"),
                BorderThickness = new Thickness(1)
            });
        }
    }

    /// <summary>The colour a format is known by, used on its badge everywhere on the page.</summary>
    private static Brush FormatBrush(DocumentFormat format)
    {
        var color = format switch
        {
            DocumentFormat.Pdf => Color.FromRgb(0xE0, 0x4F, 0x3A),
            DocumentFormat.Docx => Color.FromRgb(0x3B, 0x7D, 0xDD),
            DocumentFormat.Odt => Color.FromRgb(0x1F, 0xA3, 0x9A),
            _ => Color.FromRgb(0x7D, 0x83, 0x8C)
        };

        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static FrameworkElement Badge(DocumentFormat format, double width, double height, double size) => new Border
    {
        Width = width,
        Height = height,
        CornerRadius = new CornerRadius(5),
        Background = FormatBrush(format),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock
        {
            Text = DocumentFormats.DisplayName(format),
            FontSize = size,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        }
    };

    private static string Describe(DocumentFormat format) => format switch
    {
        DocumentFormat.Pdf => "Для печати и отправки — везде выглядит одинаково",
        DocumentFormat.Docx => "Для Word: текст и оформление можно править",
        DocumentFormat.Odt => "Для LibreOffice и OpenOffice",
        DocumentFormat.Txt => "Только текст, без оформления",
        _ => string.Empty
    };

    /// <summary>One card per format the converter can produce; the selected one is lit.</summary>
    private void RenderTargetTiles()
    {
        TargetTiles.Children.Clear();
        if (TargetBox.Tag is not DocumentFormat[] targets)
        {
            return;
        }

        for (var index = 0; index < targets.Length; index++)
        {
            var format = targets[index];
            var selected = index == TargetBox.SelectedIndex;
            var position = index;

            var body = new StackPanel();
            var badge = Badge(format, 52, 26, 11.5);
            badge.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            body.Children.Add(badge);
            body.Children.Add(new TextBlock
            {
                Text = Describe(format),
                Style = (Style)FindResource("WlCaption"),
                Foreground = (Brush)FindResource(selected ? "WlText" : "WlTextSecondary"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 12, 0, 0)
            });

            var tile = new Border
            {
                Child = body,
                Width = 180,
                MinHeight = 104,
                Padding = new Thickness(14),
                Margin = new Thickness(0, 0, 12, 12),
                CornerRadius = new CornerRadius(12),
                Cursor = System.Windows.Input.Cursors.Hand,
                Background = (Brush)FindResource(selected ? "WlBrandSoft" : "WlSurface"),
                BorderBrush = (Brush)FindResource(selected ? "WlBrand" : "WlLine"),
                BorderThickness = new Thickness(selected ? 1.6 : 1),
                Focusable = true
            };

            System.Windows.Automation.AutomationProperties.SetName(tile, $"{DocumentFormats.DisplayName(format)}. {Describe(format)}");
            tile.MouseLeftButtonUp += (_, _) => TargetBox.SelectedIndex = position;
            tile.KeyDown += (_, args) =>
            {
                if (args.Key is System.Windows.Input.Key.Enter or System.Windows.Input.Key.Space)
                {
                    args.Handled = true;
                    TargetBox.SelectedIndex = position;
                }
            };
            TargetTiles.Children.Add(tile);
        }
    }

    private void DropZone_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_inputPath is null)
        {
            ChooseInput_Click(sender, e);
        }
    }

    private void SetDropHighlight(bool on) =>
        DropZoneDash.Stroke = (Brush)FindResource(on ? "WlBrand" : "WlLineStrong");

    /// <summary>Raised when the user asks to open a converted file in the editor.</summary>
    public event Action<string>? OpenInEditorRequested;

    /// <summary>Called when the page comes into view.</summary>
    public void Reload()
    {
        // The chosen file and target survive a visit elsewhere: coming back to find
        // the form cleared would be worse than finding it as it was left.
        UpdateReadiness();
    }

    /// <summary>Pre-selects a file, used when the editor hands one over.</summary>
    public void PrepareFor(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
        {
            SetInput(path);
        }
    }

    // ── Input ────────────────────────────────────────────────────────────────

    private void ChooseInput_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = Strings.Converter_ChooseInputTitle,
            Filter = DocumentFormats.OpenFilter,
            CheckFileExists = true
        };

        if (dialog.ShowDialog() == true)
        {
            SetInput(dialog.FileName);
        }
    }

    private void SetInput(string path)
    {
        var format = DocumentFormats.FromPath(path);

        if (format == DocumentFormat.Unknown)
        {
            ShowError(Strings.Converter_UnsupportedFormat);
            return;
        }

        _inputPath = path;
        _resultPath = null;
        ResultPanel.Visibility = Visibility.Collapsed;
        ErrorPanel.Visibility = Visibility.Collapsed;

        InputNameText.Text = Path.GetFileName(path);
        DropEmpty.Visibility = Visibility.Collapsed;
        DropChosen.Visibility = Visibility.Visible;
        DropZoneDash.StrokeDashArray = null;
        DropZoneDash.Stroke = (Brush)FindResource("WlLine");
        DropZone.Cursor = null;
        InputBadge.Background = FormatBrush(format);
        InputBadgeText.Text = DocumentFormats.DisplayName(format);
        StepTwoDot.Background = (Brush)FindResource("WlBrand");
        StepTwoText.Foreground = (Brush)FindResource("WlOnBrand");
        Motion.Reveal(DropChosen, offset: 6);

        var info = new FileInfo(path);
        InputDetailText.Text =
            $"{DocumentFormats.DisplayName(format)} · {FormatSize(info.Length)} · {Path.GetDirectoryName(path)}";

        RebuildTargets(format);
        UpdateReadiness();
    }

    /// <summary>
    /// Offers every format the converter can actually produce from this source.
    /// </summary>
    /// <remarks>
    /// Generated from <see cref="IDocumentConverter.CanConvert"/> rather than
    /// hard-coded, so the page can never advertise a conversion the engine does not
    /// implement. The source's own format is excluded: converting DOCX to DOCX is a
    /// copy, not a conversion.
    /// </remarks>
    private void RebuildTargets(DocumentFormat source)
    {
        var targets = DocumentFormats.Exportable
            .Where(format => format != source && _converter.CanConvert(source, format))
            .ToArray();

        TargetBox.ItemsSource = targets.Select(DocumentFormats.DisplayName).ToArray();
        TargetBox.Tag = targets;
        TargetBox.IsEnabled = targets.Length > 0;
        if (TargetNoteText.Text == Strings.Converter_PickFileFirst)
        {
            TargetNoteText.Text = string.Empty;
        }

        if (targets.Length > 0)
        {
            TargetBox.SelectedIndex = 0;
        }

        RenderTargetTiles();
        Motion.RevealSequence(TargetTiles.Children.OfType<FrameworkElement>(), maxSteps: 4);
    }

    private DocumentFormat SelectedTarget
    {
        get
        {
            if (TargetBox.Tag is DocumentFormat[] targets
                && TargetBox.SelectedIndex >= 0
                && TargetBox.SelectedIndex < targets.Length)
            {
                return targets[TargetBox.SelectedIndex];
            }

            return DocumentFormat.Unknown;
        }
    }

    private void Target_Changed(object sender, SelectionChangedEventArgs e)
    {
        var target = SelectedTarget;
        RenderTargetTiles();
        StepThreeDot.Background = (Brush)FindResource(target == DocumentFormat.Unknown ? "WlRaised" : "WlBrand");
        StepThreeText.Foreground = (Brush)FindResource(target == DocumentFormat.Unknown ? "WlTextSecondary" : "WlOnBrand");
        ConvertButtonText.Text = target == DocumentFormat.Unknown
            ? Strings.Converter_Convert
            : $"Преобразовать в {DocumentFormats.DisplayName(target)}";

        TargetNoteText.Text = target switch
        {
            DocumentFormat.Txt => Strings.Converter_TargetHintTxt,
            DocumentFormat.Pdf => Strings.Converter_TargetHintPdf,
            DocumentFormat.Docx or DocumentFormat.Odt => Strings.Converter_TargetHintRich,
            _ => string.Empty
        };

        // A target chosen after the path was set has to update the extension, or the
        // user gets a PDF named .docx.
        if (_inputPath is not null)
        {
            _outputPath = SuggestOutputPath(_inputPath, target);
            OutputPathText.Text = _outputPath ?? "—";
        }

        UpdateReadiness();
    }

    private static string? SuggestOutputPath(string inputPath, DocumentFormat target)
    {
        if (target == DocumentFormat.Unknown)
        {
            return null;
        }

        var directory = Path.GetDirectoryName(inputPath) ?? string.Empty;
        var name = Path.GetFileNameWithoutExtension(inputPath);
        var candidate = Path.Combine(directory, name + DocumentFormats.Extension(target));

        // Never propose overwriting something already there.
        var attempt = 1;
        while (File.Exists(candidate) && attempt < 100)
        {
            candidate = Path.Combine(directory, $"{name} ({attempt}){DocumentFormats.Extension(target)}");
            attempt++;
        }

        return candidate;
    }

    private void ChooseOutput_Click(object sender, RoutedEventArgs e)
    {
        var target = SelectedTarget;
        if (target == DocumentFormat.Unknown)
        {
            return;
        }

        var extension = DocumentFormats.Extension(target);
        var dialog = new SaveFileDialog
        {
            Title = Strings.Converter_SaveResultTitle,
            Filter = $"{DocumentFormats.DisplayName(target)} (*{extension})|*{extension}",
            FileName = Path.GetFileName(_outputPath ?? "converted" + extension),
            InitialDirectory = Path.GetDirectoryName(_outputPath ?? _inputPath ?? string.Empty),
            AddExtension = true
        };

        if (dialog.ShowDialog() == true)
        {
            _outputPath = dialog.FileName;
            OutputPathText.Text = _outputPath;
            UpdateReadiness();
        }
    }

    private void UpdateReadiness() =>
        ConvertButton.IsEnabled = _inputPath is not null
                                  && _outputPath is not null
                                  && SelectedTarget != DocumentFormat.Unknown
                                  && _operation is null;

    // ── Conversion ───────────────────────────────────────────────────────────

    private async void Convert_Click(object sender, RoutedEventArgs e)
    {
        if (_inputPath is null || _outputPath is null)
        {
            return;
        }

        var target = SelectedTarget;
        if (target == DocumentFormat.Unknown)
        {
            return;
        }

        _operation?.Cancel();
        _operation?.Dispose();
        _operation = new CancellationTokenSource();
        var token = _operation.Token;

        ResultPanel.Visibility = Visibility.Collapsed;
        ErrorPanel.Visibility = Visibility.Collapsed;
        ProgressPanel.Visibility = Visibility.Visible;
        CancelButton.Visibility = Visibility.Visible;
        ConvertButton.IsEnabled = false;
        Motion.Reveal(ProgressPanel, offset: 4);

        try
        {
            var progress = new Progress<DocumentProgress>(ReportProgress);
            var result = await _converter.ConvertAsync(_inputPath, _outputPath, target, progress, token);

            token.ThrowIfCancellationRequested();
            ShowResult(result);
        }
        catch (OperationCanceledException)
        {
            ShowError(Strings.Converter_Cancelled);
        }
        catch (DocumentFormatException exception)
        {
            CompatibilityLogger.Technical("conversion-failed", $"reason={exception.Message}");
            ShowError(exception.UserMessage);
        }
        catch (UnauthorizedAccessException)
        {
            ShowError(Strings.Converter_NoWriteAccess);
        }
        catch (IOException)
        {
            ShowError(Strings.Converter_FileBusy);
        }
        catch (Exception exception)
        {
            CompatibilityLogger.Technical("conversion-failed", exception);
            ShowError(Strings.Converter_GenericError);
        }
        finally
        {
            ProgressPanel.Visibility = Visibility.Collapsed;
            CancelButton.Visibility = Visibility.Collapsed;
            _operation?.Dispose();
            _operation = null;
            UpdateReadiness();
        }
    }

    private void ReportProgress(DocumentProgress progress)
    {
        Controls.Type.SetTracked(ProgressStageText, progress.Stage.ToUpperInvariant());

        if (progress.Fraction is { } fraction)
        {
            ProgressIndicator.IsIndeterminate = false;
            ProgressIndicator.Value = Math.Clamp(fraction * 100, 0, 100);
        }
        else
        {
            ProgressIndicator.IsIndeterminate = true;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => _operation?.Cancel();

    private void ShowResult(DocumentConversionResult result)
    {
        _resultPath = result.OutputPath;

        var size = new FileInfo(result.OutputPath).Length;
        ResultDetailText.Text =
            string.Format(
                Strings.Converter_ResultDetail,
                DocumentFormats.DisplayName(result.From),
                DocumentFormats.DisplayName(result.To),
                Path.GetFileName(result.OutputPath),
                FormatSize(size),
                result.Duration.TotalSeconds);

        // Warnings are shown, not swallowed: a conversion that dropped tables is
        // still a success, and the user is entitled to know before they rely on it.
        if (result.Warnings.Count > 0)
        {
            ResultWarningsText.Text = string.Join("\n", result.Warnings.Select(warning => "• " + warning.Message));
            ResultWarningsText.Visibility = Visibility.Visible;
        }
        else
        {
            ResultWarningsText.Visibility = Visibility.Collapsed;
        }

        ResultPanel.Visibility = Visibility.Visible;
        Motion.Reveal(ResultPanel, offset: 6);
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorPanel.Visibility = Visibility.Visible;
        Motion.Reveal(ErrorPanel, offset: 4);
    }

    // ── Result actions ───────────────────────────────────────────────────────

    private void OpenResult_Click(object sender, RoutedEventArgs e)
    {
        if (_resultPath is null || !File.Exists(_resultPath))
        {
            return;
        }

        TryShellExecute(_resultPath);
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_resultPath is null || !File.Exists(_resultPath))
        {
            return;
        }

        try
        {
            // /select highlights the file rather than just opening its folder.
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_resultPath}\"")
            {
                UseShellExecute = true
            });
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ShowError(Strings.Converter_OpenFolderFailed);
        }
    }

    private void OpenInEditor_Click(object sender, RoutedEventArgs e)
    {
        if (_resultPath is not null && File.Exists(_resultPath))
        {
            OpenInEditorRequested?.Invoke(_resultPath);
        }
    }

    private void ConvertAnother_Click(object sender, RoutedEventArgs e)
    {
        ResultPanel.Visibility = Visibility.Collapsed;
        ErrorPanel.Visibility = Visibility.Collapsed;
        ChooseInput_Click(sender, e);
    }

    private static void TryShellExecute(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // No handler registered for the type; nothing here is worth a dialog.
            CompatibilityLogger.Technical("conversion-open-failed", exception);
        }
    }

    // ── Drag and drop ────────────────────────────────────────────────────────

    private void Page_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = DragDropEffects.None;

        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] { Length: > 0 } files
            && DocumentFormats.FromPath(files[0]) != DocumentFormat.Unknown)
        {
            e.Effects = DragDropEffects.Copy;
        }

        SetDropHighlight(e.Effects == DragDropEffects.Copy);
        e.Handled = true;
    }

    private void Page_DragLeave(object sender, DragEventArgs e) =>
        SetDropHighlight(false);

    private void Page_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        SetDropHighlight(false);

        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] { Length: > 0 } files)
        {
            SetInput(files[0]);
        }
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} Б",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} КБ",
        _ => $"{bytes / (1024.0 * 1024):0.#} МБ"
    };
}
