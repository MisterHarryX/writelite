using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WriteLite.Services;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Panel = System.Windows.Controls.Panel;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using TextBlock = System.Windows.Controls.TextBlock;

namespace WriteLite.Views;

public enum NoticeKind
{
    Info,
    Success,
    Warning
}

/// <summary>
/// In-app messages and confirmations that replace the system message box.
/// </summary>
/// <remarks>
/// <para>A Windows message box is a separate window in the operating system's colours: it
/// takes focus away from the page, has nothing to do with the theme, and has to be dismissed
/// before anything else can happen. Most of what the application used it for was information
/// ("there is no text here") that needs no answer at all.</para>
///
/// <para>So there are two shapes. <see cref="Show"/> is a toast at the bottom of the main
/// window that goes away by itself. <see cref="ConfirmAsync"/> is for the few questions that
/// really need an answer — deleting something — and dims the window behind a card instead of
/// opening a new one. When the main window is not on screen (the application lives in the tray)
/// both fall back to a small themed window of their own, never to the system dialog.</para>
/// </remarks>
public static class Notice
{
    private static readonly TimeSpan ToastLifetime = TimeSpan.FromSeconds(3.6);

    /// <summary>Shows a message that disappears by itself.</summary>
    public static void Show(DependencyObject? anchor, string message, NoticeKind kind = NoticeKind.Info)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            return;
        }

        if (!dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(new Action(() => Show(anchor, message, kind)));
            return;
        }

        if (HostFor(anchor) is { } host)
        {
            ShowToast(host, message, kind);
            return;
        }

        ShowToastWindow(message, kind);
    }

    /// <summary>
    /// Asks a yes-or-no question over the window and returns the answer.
    /// </summary>
    public static Task<bool> ConfirmAsync(
        DependencyObject? anchor,
        string title,
        string message,
        string confirmText = "Удалить",
        string cancelText = "Отмена",
        bool danger = true)
    {
        var completion = new TaskCompletionSource<bool>();

        if (HostFor(anchor) is { } host)
        {
            ShowConfirmOverlay(host, title, message, confirmText, cancelText, danger, completion);
        }
        else
        {
            completion.SetResult(ShowConfirmWindow(title, message, confirmText, cancelText, danger));
        }

        return completion.Task;
    }

    /// <summary>
    /// The same question for a caller that cannot await: the page stays live behind the card
    /// while a nested dispatcher frame waits, exactly as a modal dialog would.
    /// </summary>
    public static bool Confirm(
        DependencyObject? anchor,
        string title,
        string message,
        string confirmText = "Удалить",
        string cancelText = "Отмена",
        bool danger = true)
    {
        var task = ConfirmAsync(anchor, title, message, confirmText, cancelText, danger);
        if (!task.IsCompleted)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            task.ContinueWith(_ => frame.Continue = false, TaskContinuationOptions.ExecuteSynchronously);
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }

        return task.Result;
    }

    // ── Host ─────────────────────────────────────────────────────────────────

    private static Grid? HostFor(DependencyObject? anchor)
    {
        var window = anchor is null ? null : Window.GetWindow(anchor);
        window ??= System.Windows.Application.Current?.MainWindow;

        if (window is MainWindow main && main.IsVisible && main.WindowState != WindowState.Minimized)
        {
            return main.NoticeHost;
        }

        return null;
    }

    private static T? Resource<T>(string key) where T : class =>
        System.Windows.Application.Current?.TryFindResource(key) as T;

    private static Brush KindBrush(NoticeKind kind) => kind switch
    {
        NoticeKind.Success => Resource<Brush>("WlSuccess") ?? Brushes.SeaGreen,
        NoticeKind.Warning => Resource<Brush>("WlWarning") ?? Brushes.Orange,
        _ => Resource<Brush>("WlBrand") ?? Brushes.DarkOrange
    };

    // ── Toast ────────────────────────────────────────────────────────────────

    private static Border BuildToast(string message, NoticeKind kind)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var dot = new Border
        {
            Width = 8,
            Height = 8,
            CornerRadius = new CornerRadius(4),
            Background = KindBrush(kind),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0)
        };

        var text = new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 460,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center
        };

        text.SetResourceReference(TextBlock.ForegroundProperty, "WlText");
        Grid.SetColumn(text, 1);
        row.Children.Add(dot);
        row.Children.Add(text);

        var toast = new Border
        {
            Child = row,
            Padding = new Thickness(16, 12, 18, 12),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            Cursor = System.Windows.Input.Cursors.Hand,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 24,
                ShadowDepth = 6,
                Opacity = 0.35,
                Color = Colors.Black,
                Direction = 270
            }
        };

        toast.SetResourceReference(Border.BackgroundProperty, "WlSurfaceHi");
        toast.SetResourceReference(Border.BorderBrushProperty, "WlLineStrong");
        System.Windows.Automation.AutomationProperties.SetName(toast, message);
        System.Windows.Automation.AutomationProperties.SetLiveSetting(toast, System.Windows.Automation.AutomationLiveSetting.Polite);
        return toast;
    }

    private static void ShowToast(Grid host, string message, NoticeKind kind)
    {
        var stack = host.Children.OfType<StackPanel>().FirstOrDefault(panel => Equals(panel.Tag, "toasts"));
        if (stack is null)
        {
            stack = new StackPanel
            {
                Tag = "toasts",
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 56)
            };
            Panel.SetZIndex(stack, 10);
            host.Children.Add(stack);
        }

        // The same message twice in a row is one toast that stays a little longer.
        if (stack.Children.OfType<Border>().LastOrDefault() is { } last
            && Equals(last.Tag, message))
        {
            return;
        }

        while (stack.Children.Count >= 3)
        {
            stack.Children.RemoveAt(0);
        }

        var toast = BuildToast(message, kind);
        toast.Tag = message;
        var shift = new TranslateTransform(0, 14);
        toast.RenderTransform = shift;
        toast.Opacity = 0;
        stack.Children.Add(toast);

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        toast.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(180)));
        shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });

        void Dismiss()
        {
            if (!stack.Children.Contains(toast))
            {
                return;
            }

            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(160));
            fade.Completed += (_, _) => stack.Children.Remove(toast);
            toast.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        toast.MouseLeftButtonUp += (_, _) => Dismiss();

        var timer = new System.Windows.Threading.DispatcherTimer { Interval = ToastLifetime };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (toast.IsMouseOver)
            {
                // Someone reading it with the pointer on it keeps it.
                timer.Interval = TimeSpan.FromSeconds(1.5);
                timer.Start();
                return;
            }

            Dismiss();
        };
        timer.Start();
    }

    private static void ShowToastWindow(string message, NoticeKind kind)
    {
        var toast = BuildToast(message, kind);
        toast.Margin = new Thickness(12);

        var window = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            Topmost = true,
            ShowActivated = false,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight,
            Content = toast
        };

        window.Loaded += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            window.Left = area.Right - window.ActualWidth - 16;
            window.Top = area.Bottom - window.ActualHeight - 16;
        };

        toast.MouseLeftButtonUp += (_, _) => window.Close();
        window.Show();

        var timer = new System.Windows.Threading.DispatcherTimer { Interval = ToastLifetime + TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            window.Close();
        };
        timer.Start();
    }

    // ── Confirmation ─────────────────────────────────────────────────────────

    private static Border BuildConfirmCard(
        string title,
        string message,
        string confirmText,
        string cancelText,
        bool danger,
        out Button confirm,
        out Button cancel)
    {
        var stack = new StackPanel { Margin = new Thickness(24, 22, 24, 20) };

        stack.Children.Add(new TextBlock
        {
            Text = title,
            Style = Resource<Style>("WlCardTitle"),
            FontSize = 16,
            TextWrapping = TextWrapping.Wrap
        });

        if (!string.IsNullOrWhiteSpace(message))
        {
            stack.Children.Add(new TextBlock
            {
                Text = message,
                Style = Resource<Style>("WlSecondary"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0)
            });
        }

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 22, 0, 0)
        };

        cancel = new Button
        {
            Content = cancelText,
            Style = Resource<Style>("WlSecondaryButton"),
            MinWidth = 96,
            IsCancel = true
        };

        confirm = new Button
        {
            Content = confirmText,
            Style = Resource<Style>(danger ? "WlDangerButton" : "WlPrimaryButton") ?? Resource<Style>("WlPrimaryButton"),
            MinWidth = 110,
            Margin = new Thickness(10, 0, 0, 0),
            IsDefault = true
        };

        buttons.Children.Add(cancel);
        buttons.Children.Add(confirm);
        stack.Children.Add(buttons);

        var card = new Border
        {
            Child = stack,
            Width = 440,
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 40,
                ShadowDepth = 10,
                Opacity = 0.45,
                Color = Colors.Black,
                Direction = 270
            }
        };

        card.SetResourceReference(Border.BackgroundProperty, "WlSurfaceHi");
        card.SetResourceReference(Border.BorderBrushProperty, "WlLineStrong");
        System.Windows.Automation.AutomationProperties.SetName(card, title);
        return card;
    }

    private static void ShowConfirmOverlay(
        Grid host,
        string title,
        string message,
        string confirmText,
        string cancelText,
        bool danger,
        TaskCompletionSource<bool> completion)
    {
        var card = BuildConfirmCard(title, message, confirmText, cancelText, danger, out var confirm, out var cancel);

        var scrim = new Grid
        {
            Background = new SolidColorBrush(Color.FromArgb(0x8C, 0, 0, 0)),
            Opacity = 0,
            Focusable = true
        };

        Panel.SetZIndex(scrim, 20);
        scrim.Children.Add(card);

        var previousFocus = Keyboard.FocusedElement as IInputElement;
        var finished = false;

        void Finish(bool answer)
        {
            if (finished)
            {
                return;
            }

            finished = true;
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(120));
            fade.Completed += (_, _) =>
            {
                host.Children.Remove(scrim);
                previousFocus?.Focus();
            };
            scrim.BeginAnimation(UIElement.OpacityProperty, fade);
            completion.TrySetResult(answer);
        }

        confirm.Click += (_, _) => Finish(true);
        cancel.Click += (_, _) => Finish(false);
        scrim.MouseLeftButtonDown += (_, args) =>
        {
            if (ReferenceEquals(args.OriginalSource, scrim))
            {
                Finish(false);
            }
        };
        scrim.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.Escape)
            {
                args.Handled = true;
                Finish(false);
            }
            else if (args.Key == Key.Enter)
            {
                args.Handled = true;
                Finish(true);
            }
        };

        host.Children.Add(scrim);

        var lift = new TranslateTransform(0, 10);
        card.RenderTransform = lift;
        scrim.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(140)));
        lift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(200))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });

        scrim.Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Input,
            new Action(() => (danger ? cancel : confirm).Focus()));
    }

    private static bool ShowConfirmWindow(string title, string message, string confirmText, string cancelText, bool danger)
    {
        var card = BuildConfirmCard(title, message, confirmText, cancelText, danger, out var confirm, out _);
        card.Margin = new Thickness(16);

        var window = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            Topmost = true,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = card
        };

        confirm.Click += (_, _) => window.DialogResult = true;
        window.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Escape)
            {
                window.DialogResult = false;
            }
        };

        return window.ShowDialog() == true;
    }
}
