using WriteLite.Models;
using WriteLite.Services;

namespace WriteLite;

public partial class App
{
    /// <summary>Teaches the personal style library from a correction accepted in another application.</summary>
    private void LearnFromCorrection(TextIssue issue)
    {
        _personalStyle?.RecordAcceptedCorrection(issue);
        WriteLite.Services.Personal.PersonalMistakeLog.Current?.Record(issue, _corrections?.LatestSnapshot?.Text);
    }

    /// <summary>
    /// Lets the cards speak from what WriteLite has learned of the user's own text: how often
    /// they have made this mistake, and how often they write a word the dictionary lacks.
    /// </summary>
    private void BindPersonalLearningToCards()
    {
        var log = WriteLite.Services.Personal.PersonalMistakeLog.Current ??=
            WriteLite.Services.Personal.PersonalMistakeLog.Load(WriteLite.Services.Personal.PersonalMistakeLog.DefaultPath);
        CorrectionCardText.MistakeCount = log.CountOf;
        CorrectionCardText.UnknownUsage = word => _personalStyle?.UnknownUsage(word) ?? (0, 0);
        _mainWindow?.BindMistakeLog(log);
        _mainWindow?.BindDictionaryHistory(_dictionaryHistory ??=
            WriteLite.Services.Lexical.DictionarySearchHistory.Load(WriteLite.Services.Lexical.DictionarySearchHistory.DefaultPath));
    }

    private WriteLite.Services.Lexical.DictionarySearchHistory? _dictionaryHistory;

    /// <summary>What the user does with remarks; drives the card's offer and the adaptive floor.</summary>
    private WriteLite.Services.Personal.IssueFeedbackService? _issueFeedback;

    /// <summary>
    /// On the first launch after this feature exists, opens the window on «Мой стиль» so the
    /// calibration is offered at the start rather than discovered later.
    /// </summary>
    /// <remarks>
    /// Once only. WriteLite normally starts in the tray, and opening a window on every launch
    /// would be the kind of interruption the tray exists to avoid; after the first time the
    /// offer stays on the home page until the user takes it or turns it down.
    /// </remarks>
    private void OfferStyleCalibrationOnce()
    {
        if (_settings.StyleCalibrationCompleted || _settings.StyleCalibrationDismissed || _settings.StyleCalibrationOffered)
        {
            return;
        }

        _settings.StyleCalibrationOffered = true;
        SaveSettingsQuietly(_settings);
        CompatibilityLogger.State("style-calibration-offered");

        OpenMainWindow();
        _mainWindow?.OpenPersonalStyle(startCalibration: false);
    }
}
