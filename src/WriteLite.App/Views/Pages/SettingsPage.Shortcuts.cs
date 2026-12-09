using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WriteLite.Resources;
using WriteLite.Services.Settings;
using AutomationProperties = System.Windows.Automation.AutomationProperties;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using FontFamily = System.Windows.Media.FontFamily;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using TextBlock = System.Windows.Controls.TextBlock;
using Orientation = System.Windows.Controls.Orientation;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Cursors = System.Windows.Input.Cursors;

namespace WriteLite.Views.Pages;

/// <summary>
/// The shortcuts section of the settings page.
/// </summary>
/// <remarks>
/// <para><b>Why capture rather than a text box.</b> The way anybody expects to change a
/// shortcut is to press it. Typing "Ctrl+Shift+K" into a field asks the user to know the
/// spelling this application happens to use, and it makes every rejected value a spelling
/// argument rather than a statement about the keyboard. The button here listens for one
/// keypress and shows what it heard.</para>
///
/// <para><b>Why the list is built in code.</b> It is one row per entry in
/// <see cref="ShortcutRegistry.Definitions"/>. Writing it in XAML would mean a second list of
/// the same shortcuts that has to be kept in step with the first, which is exactly the
/// arrangement the registry was created to end — a shortcut added to the registry appears
/// here without anyone remembering to add it.</para>
/// </remarks>
public partial class SettingsPage
{
    private ShortcutRegistry _shortcuts = new();

    /// <summary>The row currently listening for a keypress, if any.</summary>
    private Button? _capturing;

    /// <summary>Raised when a shortcut binding changes, so the shell can re-register.</summary>
    public event Action<ShortcutRegistry>? ShortcutsChanged;

    /// <summary>Gives the page the live registry to display and edit.</summary>
    public void BindShortcuts(ShortcutRegistry shortcuts)
    {
        _shortcuts = shortcuts;
        RenderShortcuts();
    }

    private void RenderShortcuts()
    {
        ShortcutList.Children.Clear();
        _capturing = null;

        string? section = null;
        foreach (var definition in ShortcutRegistry.Definitions)
        {
            if (!string.Equals(section, definition.Section, StringComparison.Ordinal))
            {
                section = definition.Section;
                var caption = new TextBlock
                {
                    Text = section.ToUpperInvariant(),
                    Margin = new Thickness(0, ShortcutList.Children.Count == 0 ? 16 : 22, 0, 8)
                };
                caption.SetResourceReference(StyleProperty, "WlSectionLabel");
                ShortcutList.Children.Add(caption);
            }

            ShortcutList.Children.Add(BuildShortcutRow(definition));
        }
    }

    private FrameworkElement BuildShortcutRow(ShortcutDefinition definition)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        label.Children.Add(new TextBlock
        {
            Text = definition.Name,
            Style = TryFindResource("WlBody") as Style,
            TextWrapping = TextWrapping.Wrap
        });

        // Global and local shortcuts behave differently enough that the difference has to be
        // on the row: one fires while another application is in front, the other does not.
        var scope = definition.Scope == ShortcutScope.Global
            ? Strings.Shortcut_ScopeGlobal
            : Strings.Shortcut_ScopeApp;

        if (!definition.IsRebindable)
        {
            scope += Strings.Shortcut_NotRebindable;
        }

        label.Children.Add(new TextBlock
        {
            Text = scope,
            Style = TryFindResource("WlCaption") as Style,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0)
        });

        row.Children.Add(label);

        // The combination drawn as keys. The button around it is invisible chrome: the keys are
        // what is clicked, and while it listens they give way to «Нажмите сочетание…».
        var gesture = new Button
        {
            Content = Keycaps(_shortcuts.GestureOf(definition.Id)),
            Style = TryFindResource("WlTextButton") as Style,
            Padding = new Thickness(6, 4, 6, 4),
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = definition.IsRebindable,
            Tag = definition.Id,
            Cursor = definition.IsRebindable ? Cursors.Hand : Cursors.Arrow,
            ToolTip = definition.IsRebindable ? Strings.Shortcut_ClickHint : null
        };

        AutomationProperties.SetName(
            gesture,
            string.Format(Strings.Shortcut_ClickToChange, definition.Name, _shortcuts.GestureOf(definition.Id)));

        gesture.Click += (_, _) => BeginCapture(gesture, definition);
        gesture.PreviewKeyDown += (_, args) => OnCaptureKey(gesture, definition, args);
        gesture.LostKeyboardFocus += (_, _) => EndCapture(gesture, definition);
        Grid.SetColumn(gesture, 1);
        row.Children.Add(gesture);

        var reset = new Button
        {
            Content = "↺",
            Style = TryFindResource("WlIconButton") as Style,
            Width = 28,
            Height = 28,
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = Strings.Shortcut_ResetTooltip,

            // Shown only where it does something: a shortcut still on its shipped binding has
            // nothing to be reset to, and an always-visible control that is usually inert
            // teaches people to ignore it.
            Visibility = _shortcuts.IsCustomised(definition.Id) ? Visibility.Visible : Visibility.Hidden
        };

        AutomationProperties.SetName(reset, string.Format(Strings.Shortcut_ResetName, definition.Name));
        reset.Click += (_, _) =>
        {
            _shortcuts.ResetToDefault(definition.Id);
            PersistShortcuts();
            RenderShortcuts();
            ShowShortcutHint(string.Format(Strings.Shortcut_Restored, definition.Name, _shortcuts.GestureOf(definition.Id)), isError: false);
        };

        Grid.SetColumn(reset, 2);
        row.Children.Add(reset);

        // A card that lights up under the pointer, so the list reads as things to press.
        var card = new Border
        {
            Child = row,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 10, 10, 10),
            Margin = new Thickness(0, 0, 0, 6),
            BorderThickness = new Thickness(1),
            Background = (Brush)FindResource("WlSurface"),
            BorderBrush = (Brush)FindResource("WlLine"),
        };
        card.MouseEnter += (_, _) =>
        {
            card.Background = (Brush)FindResource("WlSurfaceHi");
            card.BorderBrush = (Brush)FindResource("WlLineStrong");
        };
        card.MouseLeave += (_, _) =>
        {
            card.Background = (Brush)FindResource("WlSurface");
            card.BorderBrush = (Brush)FindResource("WlLine");
        };

        return card;
    }

    /// <summary>«Ctrl+Alt+W» as three keys.</summary>
    private FrameworkElement Keycaps(string gesture)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        var parts = string.IsNullOrWhiteSpace(gesture)
            ? [Strings.Shortcut_None]
            : gesture.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        for (var i = 0; i < parts.Length; i++)
        {
            if (i > 0)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = "+",
                    Margin = new Thickness(4, 0, 4, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = (Brush)FindResource("WlTextMuted")
                });
            }

            panel.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1, 1, 1, 2),
                BorderBrush = (Brush)FindResource("WlLineStrong"),
                Background = (Brush)FindResource("WlRaised"),
                Padding = new Thickness(8, 3, 8, 3),
                MinWidth = 28,
                Child = new TextBlock
                {
                    Text = parts[i],
                    FontFamily = (FontFamily)FindResource("WlFontMono"),
                    FontSize = 12,
                    Foreground = (Brush)FindResource("WlText"),
                    HorizontalAlignment = HorizontalAlignment.Center
                }
            });
        }

        return panel;
    }

    /// <summary>What a row shows while it listens for keys.</summary>
    private FrameworkElement ListeningCaption() => new Border
    {
        CornerRadius = new CornerRadius(6),
        BorderThickness = new Thickness(1),
        BorderBrush = (Brush)FindResource("WlBrand"),
        Background = (Brush)FindResource("WlRaised"),
        Padding = new Thickness(10, 4, 10, 4),
        Child = new TextBlock
        {
            Text = Strings.Shortcut_PressKeys,
            Foreground = (Brush)FindResource("WlBrand"),
            FontSize = 12
        }
    };

    private void BeginCapture(Button gesture, ShortcutDefinition definition)
    {
        if (!definition.IsRebindable) return;

        _capturing = gesture;
        gesture.Content = ListeningCaption();
        gesture.Focus();
        ShowShortcutHint(string.Empty, isError: false);
    }

    private void EndCapture(Button gesture, ShortcutDefinition definition)
    {
        if (!ReferenceEquals(_capturing, gesture)) return;

        _capturing = null;
        gesture.Content = Keycaps(_shortcuts.GestureOf(definition.Id));
    }

    /// <summary>
    /// Reads one keypress while a row is listening, and either binds it or says why not.
    /// </summary>
    /// <remarks>
    /// The modifier keys themselves are ignored rather than refused, because they arrive
    /// first: someone pressing Ctrl+Shift+K sends Ctrl, then Shift, then K, and rejecting
    /// each of the first two would flash two errors on the way to a perfectly good binding.
    /// </remarks>
    private void OnCaptureKey(Button gesture, ShortcutDefinition definition, KeyEventArgs args)
    {
        if (!ReferenceEquals(_capturing, gesture)) return;

        args.Handled = true;

        // WPF reports the key held with Alt as Key.System and puts the real one here.
        var key = args.Key == Key.System ? args.SystemKey : args.Key;

        if (key is Key.LeftCtrl or Key.RightCtrl
            or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin)
        {
            return;
        }

        if (key == Key.Escape)
        {
            EndCapture(gesture, definition);
            Keyboard.ClearFocus();
            return;
        }

        var result = _shortcuts.TryRebind(definition.Id, key, Keyboard.Modifiers);
        _capturing = null;

        if (!result.Succeeded)
        {
            gesture.Content = Keycaps(_shortcuts.GestureOf(definition.Id));
            ShowShortcutHint(result.Message, isError: true);
            return;
        }

        PersistShortcuts();
        RenderShortcuts();
        ShowShortcutHint(
            string.Format(Strings.Shortcut_Bound, definition.Name, _shortcuts.GestureOf(definition.Id)),
            isError: false);
    }

    private void ResetShortcuts_Click(object sender, RoutedEventArgs e)
    {
        _shortcuts.ResetAll();
        PersistShortcuts();
        RenderShortcuts();
        ShowShortcutHint(Strings.Shortcut_AllReset, isError: false);
    }

    /// <summary>
    /// Writes the changed bindings into settings and tells the shell to re-register.
    /// </summary>
    /// <remarks>
    /// Saved on every change rather than on leaving the page: a shortcut someone set and then
    /// closed the window on has to still be theirs, and there is no Apply button here to hang
    /// the write on.
    /// </remarks>
    private void PersistShortcuts()
    {
        _settings.Shortcuts = new Dictionary<string, string>(_shortcuts.Overrides, StringComparer.Ordinal);
        SettingsChanged?.Invoke(_settings);
        ShortcutsChanged?.Invoke(_shortcuts);
    }

    private void ShowShortcutHint(string message, bool isError)
    {
        ShortcutHint.Text = message;
        ShortcutHint.Foreground = isError
            ? (Brush)FindResource("WlWarning")
            : (Brush)FindResource("WlTextMuted");
    }
}
