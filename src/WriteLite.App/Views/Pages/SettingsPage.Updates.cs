using System.Diagnostics;
using System.IO;
using System.Windows;
using WriteLite.Resources;
using WriteLite.Services;
using WriteLite.Services.Updates;

namespace WriteLite.Views.Pages;

/// <summary>
/// «Обновления» and the privacy section's folder link.
/// </summary>
/// <remarks>
/// The check runs only when the button is pressed: WriteLite works offline, and the privacy
/// section says the update check is the one thing that goes to the internet. Installing is
/// handed to the shell, which closes the app while the installer runs.
/// </remarks>
public partial class SettingsPage
{
    private UpdateInfo? _pendingUpdate;
    private CancellationTokenSource? _updateCts;

    /// <summary>Raised with the verified installer once the user chooses to install.</summary>
    public event Action<string>? UpdateInstallRequested;

    private void ShowCurrentVersion() =>
        UpdateVersionText.Text = string.Format(Strings.Update_Current, UpdateService.CurrentVersion.ToString(3));

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        _updateCts?.Cancel();
        _updateCts = new CancellationTokenSource();
        CheckUpdatesButton.IsEnabled = false;
        InstallUpdateButton.Visibility = Visibility.Collapsed;
        UpdateNotesText.Visibility = Visibility.Collapsed;
        UpdateStatusText.Text = Strings.Update_Checking;

        try
        {
            var result = await new UpdateService(feedUrl: _settings.UpdateFeedUrl).CheckAsync(_updateCts.Token);
            switch (result.Outcome)
            {
                case UpdateCheckOutcome.UpToDate:
                    UpdateStatusText.Text = Strings.Update_UpToDate;
                    break;

                case UpdateCheckOutcome.Available when result.Update is { } update:
                    _pendingUpdate = update;
                    var size = update.SizeBytes > 0 ? $" ({update.SizeBytes / 1024d / 1024d:N0} МБ)" : string.Empty;
                    UpdateStatusText.Text = string.Format(Strings.Update_Available, update.Version.ToString(3), size);
                    InstallUpdateButton.Visibility = Visibility.Visible;
                    if (!string.IsNullOrWhiteSpace(update.Notes))
                    {
                        UpdateNotesText.Text = update.Notes;
                        UpdateNotesText.Visibility = Visibility.Visible;
                    }

                    break;

                default:
                    UpdateStatusText.Text = result.Error ?? Strings.Update_NotChecked;
                    break;
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            CheckUpdatesButton.IsEnabled = true;
        }
    }

    private async void InstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingUpdate is not { } update) return;

        _updateCts?.Cancel();
        _updateCts = new CancellationTokenSource();
        InstallUpdateButton.IsEnabled = false;
        CheckUpdatesButton.IsEnabled = false;
        UpdateProgress.Visibility = Visibility.Visible;
        UpdateProgress.Value = 0;

        var progress = new Progress<double>(value =>
        {
            UpdateProgress.Value = value;
            UpdateStatusText.Text = string.Format(Strings.Update_Downloading, value);
        });

        try
        {
            var installer = await new UpdateService(feedUrl: _settings.UpdateFeedUrl).DownloadAsync(update, progress, _updateCts.Token);
            UpdateStatusText.Text = Strings.Update_Restarting;
            UpdateInstallRequested?.Invoke(installer);
        }
        catch (OperationCanceledException)
        {
            UpdateProgress.Visibility = Visibility.Collapsed;
        }
        catch (Exception exception) when (exception is InvalidDataException or System.Net.Http.HttpRequestException or IOException)
        {
            CompatibilityLogger.Technical("update-download-failed", exception);
            UpdateStatusText.Text = exception is InvalidDataException
                ? exception.Message
                : "Не удалось скачать обновление. Проверьте подключение и попробуйте ещё раз.";
            UpdateProgress.Visibility = Visibility.Collapsed;
            InstallUpdateButton.IsEnabled = true;
            CheckUpdatesButton.IsEnabled = true;
        }
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WriteLite");
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
    }
}
