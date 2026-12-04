using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Vytrix.Controls;
using Vytrix.Core;
using Vytrix.Services;

namespace Vytrix.Views;

/// <summary>A card for one advisor finding: what was measured, why it matters, the steps, and one action.</summary>
public sealed class SuggestionView : Border
{
    public SuggestionView(Suggestion s)
    {
        Style = Ui.Style("Card");
        Padding = new Thickness(18, 16, 18, 16);
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel();
        var tags = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        var (fg, bg, label) = s.Level switch
        {
            SuggestionLevel.Important => ("BadBrush", "BadSoftBrush", "Important"),
            SuggestionLevel.Recommended => ("WarnBrush", "WarnSoftBrush", "Recommended"),
            _ => ("TextDimBrush", "Surface3Brush", "Optional"),
        };
        var lvl = Ui.Badge(label, fg, bg); lvl.Margin = new Thickness(0, 0, 6, 0); tags.Children.Add(lvl);
        tags.Children.Add(Ui.Badge(s.Area, "TextDimBrush", "Surface3Brush"));
        left.Children.Add(tags);
        left.Children.Add(new TextBlock { Text = s.Title, Style = Ui.Style("H3"), FontSize = 14.5, TextWrapping = TextWrapping.Wrap });
        left.Children.Add(new TextBlock { Text = s.Finding, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        left.Children.Add(new TextBlock { Text = s.Why, Style = Ui.Style("Muted"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });

        if (s.Steps.Count > 0)
        {
            var steps = new StackPanel();
            int n = 1;
            foreach (var step in s.Steps)
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                var num = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(10), Background = Ui.Res("AccentSoftBrush"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 10, 0),
                    Child = new TextBlock { Text = (n++).ToString(), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Ui.Res("AccentHoverBrush"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
                DockPanel.SetDock(num, Dock.Left);
                row.Children.Add(num);
                row.Children.Add(new TextBlock { Text = step, FontSize = 12.5, TextWrapping = TextWrapping.Wrap });
                steps.Children.Add(row);
            }
            var host = new Border { Style = Ui.Style("Inset"), Margin = new Thickness(0, 8, 0, 0), Child = steps, Visibility = Visibility.Collapsed };
            var toggle = new TextBlock { Text = "How to fix it", Foreground = Ui.Res("AccentHoverBrush"), FontSize = 12, Cursor = Cursors.Hand, Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            toggle.MouseLeftButtonUp += (_, _) =>
            {
                bool show = host.Visibility != Visibility.Visible;
                host.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                toggle.Text = show ? "Hide steps" : "How to fix it";
                if (show) Kit.FadeIn(host);
            };
            left.Children.Add(toggle);
            left.Children.Add(host);
        }
        g.Children.Add(left);

        if (s.Action != SuggestionAction.None && s.ActionLabel is not null)
        {
            var b = new Button { Content = s.ActionLabel, Style = Ui.Style(s.Level == SuggestionLevel.Important ? "Primary" : "Ghost"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(16, 0, 0, 0) };
            b.Click += async (_, _) => await ActAsync(s);
            Grid.SetColumn(b, 1);
            g.Children.Add(b);
        }
        Child = g;
    }

    public static async Task ActAsync(Suggestion s)
    {
        var win = (MainWindow)Application.Current.MainWindow;
        switch (s.Action)
        {
            case SuggestionAction.Tweak when s.Target is not null:
                win.Navigate("tweaks", p => (p as TweaksPage)?.Focus(s.Target));
                break;
            case SuggestionAction.Page when s.Target is not null:
                win.Navigate(s.Target);
                break;
            case SuggestionAction.Uri when s.Target is not null:
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(s.Target) { UseShellExecute = true }); }
                catch (Exception ex) { win.Toast($"Windows couldn't open that: {ex.Message}", ToastKind.Warning); }
                break;
            case SuggestionAction.Firmware:
                await FirmwarePage.ConfirmRestartToBiosAsync(win, s);
                break;
        }
    }
}
