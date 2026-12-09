using System.Windows;
using WriteLite.Resources;
using WriteLite.Services.Personal;
using WriteLite.Services.Rules;
using UserControl = System.Windows.Controls.UserControl;

namespace WriteLite.Views.Pages;

public partial class HomePage : UserControl
{
    private PersonalMistakeLog? _mistakes;
    private Func<int>? _wordCount;
    private Func<string?>? _continueTitle;
    private ErrorLesson? _ruleOfDay;

    public HomePage()
    {
        InitializeComponent();
        Refresh();
    }

    /// <summary>Raised when the page wants the shell to select another rail section.</summary>
    public event Action<string>? NavigationRequested;

    /// <summary>Raised with a lesson id when «Подробнее» under the rule of the day is pressed.</summary>
    public event Action<string>? RuleRequested;

    /// <summary>Raised when «Продолжить чтение» is pressed.</summary>
    public event Action? ContinueReadingRequested;

    public void SetMonitorActive(bool active)
    {
        MonitorStatusText.Text = active ? Strings.Home_ChipOn : Strings.Home_ChipPaused;
        StatusDot.Fill = (System.Windows.Media.Brush)FindResource(active ? "WlSuccess" : "WlTextMuted");
    }

    public void SetEngineStatus(string status) => EngineStatusText.Text = status;

    /// <summary>Raised when the user takes up the offer to calibrate «Мой стиль».</summary>
    public event Action? StyleCalibrationRequested;

    /// <summary>Raised when the user turns the calibration offer down for good.</summary>
    public event Action? StyleOfferDismissed;

    /// <summary>Shows or hides the calibration offer at the top of the page.</summary>
    public void SetStyleOffer(bool visible) => StyleOfferCard.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Where the page's own numbers come from. Any of them may be missing.</summary>
    public void BindProgress(PersonalMistakeLog? mistakes, Func<int>? wordCount, Func<string?>? continueTitle)
    {
        _mistakes = mistakes;
        _wordCount = wordCount;
        _continueTitle = continueTitle;
        Refresh();
    }

    /// <summary>Re-reads the greeting, the rule of the day and the numbers. Called on every visit.</summary>
    public void Refresh()
    {
        GreetingText.Text = GreetingFor(DateTime.Now.Hour);

        var lessons = ErrorLessons.All;
        if (lessons.Count > 0)
        {
            _ruleOfDay = lessons[DateTime.Today.DayOfYear % lessons.Count];
            RuleTitleText.Text = _ruleOfDay.Title;
            RuleSummaryText.Text = _ruleOfDay.Summary;
            if (_ruleOfDay.Examples.Count > 0)
            {
                RuleBadText.Text = _ruleOfDay.Examples[0].Bad;
                RuleGoodText.Text = _ruleOfDay.Examples[0].Good;
                RuleExample.Visibility = Visibility.Visible;
            }
            else
            {
                RuleExample.Visibility = Visibility.Collapsed;
            }
        }

        var top = _mistakes?.Top(50) ?? [];
        var fixedCount = top.Sum(mistake => mistake.Count);
        FixedCountText.Text = fixedCount.ToString("N0", System.Globalization.CultureInfo.CurrentCulture);
        FixedCountLabel.Text = Strings.Home_FixedLabel;

        var words = _wordCount?.Invoke() ?? 0;
        WordsText.Text = words > 0 ? string.Format(Strings.Home_WordsKnown, words.ToString("N0", System.Globalization.CultureInfo.CurrentCulture)) : Strings.Home_WordsNone;
        TopMistakeText.Text = top.Count > 0 ? string.Format(Strings.Home_TopMistake, top[0].Lesson.Title) : Strings.Home_TopMistakeNone;

        var continueTitle = _continueTitle?.Invoke();
        if (string.IsNullOrWhiteSpace(continueTitle))
        {
            ContinueReadingButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            ContinueReadingButton.Content = Strings.Home_ContinueReading;
            ContinueReadingButton.ToolTip = continueTitle;
            ContinueReadingButton.Visibility = Visibility.Visible;
        }
    }

    internal static string GreetingFor(int hour) => hour switch
    {
        >= 5 and < 12 => Strings.Home_GreetingMorning,
        >= 12 and < 18 => Strings.Home_GreetingDay,
        >= 18 and < 23 => Strings.Home_GreetingEvening,
        _ => Strings.Home_GreetingNight
    };

    private void StartStyleCalibration_Click(object sender, RoutedEventArgs e) => StyleCalibrationRequested?.Invoke();

    private void DismissStyleOffer_Click(object sender, RoutedEventArgs e) => StyleOfferDismissed?.Invoke();

    private void OpenEditor_Click(object sender, RoutedEventArgs e) => NavigationRequested?.Invoke("editor");

    private void ContinueReading_Click(object sender, RoutedEventArgs e) => ContinueReadingRequested?.Invoke();

    private void Tile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string section })
        {
            NavigationRequested?.Invoke(section);
        }
    }

    private void RuleMore_Click(object sender, RoutedEventArgs e)
    {
        if (_ruleOfDay is not null) RuleRequested?.Invoke(_ruleOfDay.Id);
    }
}
