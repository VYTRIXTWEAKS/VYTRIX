using System.Windows;
using System.Windows.Controls;
using Vytrix.Controls;
using Vytrix.Core;
using Vytrix.Services;

namespace Vytrix.Views;

/// <summary>Drift Guard: settings VYTRIX applied that something changed back, what happened around then, and one click to put them back.</summary>
public sealed class DriftGuardPage : PageBase
{
    public override string PageTitle => "Drift Guard";
    public override string PageSubtitle => "Windows updates and driver installs sometimes quietly undo settings. VYTRIX re-checks what it applied every 15 minutes and tells you when something changed.";

    private readonly StackPanel _list = new();
    private readonly TextBlock _status = new() { Style = Ui.Style("Muted"), Margin = new Thickness(2, 0, 0, 10) };
    private CheckBox _toggle = null!;

    protected override void Build()
    {
        var check = Ui.IconButton("IcoRefresh", "Check now", "Ghost");
        check.Click += async (_, _) => { check.IsEnabled = false; await DriftGuard.CheckAsync(); check.IsEnabled = true; Render(); };
        HeaderActions.Children.Add(check);

        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        _toggle = Kit.Switch(Settings.Current.DriftGuard, "Drift Guard");
        DockPanel.SetDock(_toggle, Dock.Right);
        _toggle.Click += (_, _) => { Settings.Current.DriftGuard = _toggle.IsChecked == true; Settings.Save(); Render(); };
        row.Children.Add(_toggle);
        var t = new StackPanel();
        t.Children.Add(new TextBlock { Text = "Watch my settings", FontWeight = FontWeights.SemiBold });
        t.Children.Add(new TextBlock { Text = "Checks the tweaks VYTRIX turned on and the power plan your profile chose. Nothing is changed back without your click.", Style = Ui.Style("Muted"), TextWrapping = TextWrapping.Wrap });
        row.Children.Add(t);
        Body.Children.Add(Kit.Card(row));
        Body.Children.Add(_status);
        Body.Children.Add(_list);
        DriftGuard.Checked += _ => Dispatcher.BeginInvoke(Render);
    }

    public override void OnShown()
    {
        Render();
        if (DriftGuard.LastCheck is null || DateTime.Now - DriftGuard.LastCheck > TimeSpan.FromMinutes(2)) _ = DriftGuard.CheckAsync();
    }

    private void Render()
    {
        _list.Children.Clear();
        int guarded = TweakCatalog.All.Count(t => t.AppliedByVytrix) + (Profiles.ById(Settings.Current.ActiveProfile) is not null ? 1 : 0);
        _status.Text = !Settings.Current.DriftGuard ? "Drift Guard is off."
            : DriftGuard.LastCheck is { } at ? $"Watching {guarded} setting{(guarded == 1 ? "" : "s")} · last checked {at:HH:mm}" : "Checking…";
        var drifts = DriftGuard.Current;
        if (guarded == 0)
        {
            _list.Children.Add(Kit.EmptyState("IcoShield", "Nothing to watch yet", "When you turn on tweaks or apply a profile, Drift Guard keeps an eye on them."));
            return;
        }
        if (drifts.Count == 0)
        {
            _list.Children.Add(Kit.EmptyState("IcoCheck", "Everything is as you left it", "Every setting VYTRIX applied is still in place."));
            return;
        }
        foreach (var d in drifts) _list.Children.Add(Card(d));
    }

    private Border Card(Drift d)
    {
        var sp = new StackPanel();
        var tags = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        tags.Children.Add(Ui.Badge("Changed back", "WarnBrush", "WarnSoftBrush"));
        sp.Children.Add(tags);
        sp.Children.Add(new TextBlock { Text = d.Title, Style = Ui.Style("H3"), FontSize = 14.5 });
        sp.Children.Add(new TextBlock { Text = d.Detail, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        sp.Children.Add(new TextBlock
        {
            Text = (d.LastOkAt is { } ok ? $"Last seen as you set it: {ok:ddd d MMM, HH:mm}. " : "") + $"Noticed: {d.NoticedAt:ddd d MMM, HH:mm}.",
            Style = Ui.Style("Muted"), Margin = new Thickness(0, 4, 0, 0),
        });
        if (d.LikelyCauses.Count > 0)
        {
            sp.Children.Add(new TextBlock { Text = "AROUND THE SAME TIME", Style = Ui.Style("Label"), Margin = new Thickness(0, 12, 0, 4) });
            foreach (var c in d.LikelyCauses) sp.Children.Add(new TextBlock { Text = "• " + c, FontSize = 12.5, TextWrapping = TextWrapping.Wrap });
            sp.Children.Add(new TextBlock { Text = "These are the Windows updates and driver installs in that window, the usual reasons settings change. Another app could also have done it.", Style = Ui.Style("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        }
        else sp.Children.Add(new TextBlock { Text = "No Windows update or driver install happened in that window, so another app or a manual change is more likely.", Style = Ui.Style("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) });

        var put = new Button { Content = "Put it back", Style = Ui.Style("Primary") };
        put.Click += async (_, _) => await Kit.RunAsync(put, () => DriftGuard.PutBackAsync(d));
        var keep = new Button { Content = "Keep the change", Style = Ui.Style("Ghost"), Margin = new Thickness(8, 0, 0, 0), ToolTip = "VYTRIX stops watching this setting and leaves it as it is now" };
        keep.Click += async (_, _) =>
        {
            if (!await Shell.ConfirmAsync("Keep the change?", "VYTRIX stops watching this setting and leaves it as it is now. You can turn it on again from the Tweak Library at any time.", "Keep it")) return;
            await DriftGuard.AcceptAsync(d);
        };
        var buttons = Kit.Row(put, keep);
        buttons.Margin = new Thickness(0, 14, 0, 0);
        sp.Children.Add(buttons);
        var card = Kit.Card(sp);
        card.Margin = new Thickness(0, 0, 0, 10);
        return card;
    }
}
