using System.Windows;
using System.Windows.Controls;
using Vytrix.Controls;
using Vytrix.Services;

namespace Vytrix.Views;

/// <summary>The banner on Pro tools: "free until launch" before the membership is on sale, otherwise an offer to subscribe.</summary>
public static class ProGate
{
    /// <summary>Adds the banner at the top of a page and returns whether the tool may be used now.</summary>
    public static bool Banner(StackPanel body, MainWindow shell, string tool)
    {
        if (!ProConfig.Live)
        {
            var b = Kit.Notice($"{tool} is part of VYTRIX Pro, and free for everyone until the membership launches. All tweaks stay free either way.", "info");
            body.Children.Insert(0, b);
            return true;
        }
        if (Pro.Allowed) return true;

        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = $"{tool} is a VYTRIX Pro tool", Style = Ui.Style("H2"), FontSize = 17 });
        sp.Children.Add(new TextBlock { Text = $"VYTRIX Pro is {ProConfig.Price} and unlocks {string.Join(", ", Pro.Tools)}. All {TweakCatalog.All.Count} tweaks stay free. Cancel any time.", Style = Ui.Style("Dim"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 12) });
        var get = new Button { Content = $"Get VYTRIX Pro · {ProConfig.Price}", Style = Ui.Style("Primary"), HorizontalAlignment = HorizontalAlignment.Left };
        get.Click += (_, _) => shell.Navigate("account");
        sp.Children.Add(get);
        var card = Kit.Card(sp);
        card.BorderBrush = Ui.Res("AccentBrush");
        card.Margin = new Thickness(0, 0, 0, 14);
        body.Children.Insert(0, card);
        return false;
    }
}
