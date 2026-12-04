using System.Windows;
using System.Windows.Controls;
using Vytrix.Controls;
using Vytrix.Core;
using Vytrix.Services;

namespace Vytrix.Views;

/// <summary>Time Machine: pick a day your PC felt fast and see everything that changed since then.</summary>
public sealed class TimeMachinePage : PageBase
{
    public override string PageTitle => "Time Machine";
    public override string PageSubtitle => "VYTRIX quietly saves your PC's setup once a day. Pick a day it felt fast and see exactly what changed since.";

    private readonly ComboBox _dates = new() { Width = 320, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly StackPanel _results = new();
    private readonly TextBlock _info = new() { Style = Ui.Style("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private MachineSnapshot? _now;
    private bool _busy;

    private static readonly string[] Order = ["Windows", "Firmware", "Drivers", "Apps", "Startup", "Services", "Settings", "Power"];
    private static readonly Dictionary<string, (string Icon, string Title)> Groups = new()
    {
        ["Windows"] = ("IcoRefresh", "Windows updates"), ["Firmware"] = ("IcoBolt", "Firmware"), ["Drivers"] = ("IcoHardware", "Drivers"),
        ["Apps"] = ("IcoApps", "Apps"), ["Startup"] = ("IcoStartup", "Startup apps"), ["Services"] = ("IcoServices", "Services"),
        ["Settings"] = ("IcoTweaks", "Settings"), ["Power"] = ("IcoBolt", "Power plan"),
    };

    protected override void Build()
    {
        var snap = Ui.IconButton("IcoPlus", "Save a snapshot now", "Ghost");
        snap.Click += async (_, _) => { snap.IsEnabled = false; _now = await TimeMachine.SnapshotAsync(); snap.IsEnabled = true; LoadDates(); Shell.Toast("Snapshot saved.", ToastKind.Success); };
        HeaderActions.Children.Add(snap);

        var pick = new StackPanel();
        pick.Children.Add(new TextBlock { Text = "COMPARE TODAY WITH", Style = Ui.Style("Label"), Margin = new Thickness(0, 0, 0, 6) });
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(_dates);
        var go = new Button { Content = "Show changes", Style = Ui.Style("Primary"), Margin = new Thickness(10, 0, 0, 0) };
        go.Click += async (_, _) => await CompareAsync();
        row.Children.Add(go);
        pick.Children.Add(row);
        pick.Children.Add(_info);
        var toggle = Kit.Switch(Settings.Current.TimeMachine, "Daily snapshots");
        toggle.Click += (_, _) => { Settings.Current.TimeMachine = toggle.IsChecked == true; Settings.Save(); };
        var t = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        DockPanel.SetDock(toggle, Dock.Right);
        t.Children.Add(toggle);
        t.Children.Add(new TextBlock { Text = $"Save a snapshot every day (kept for {TimeMachine.KeepDays} days, stored only on this PC)", VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        pick.Children.Add(t);
        Body.Children.Add(Kit.Card(pick));
        Body.Children.Add(_results);
    }

    public override void OnShown() => LoadDates();

    private void LoadDates()
    {
        var dates = TimeMachine.Dates();
        _dates.Items.Clear();
        foreach (var d in dates.Where(d => d < DateTime.Today))
            _dates.Items.Add(new ComboBoxItem { Content = d.ToString("dddd d MMMM yyyy") + $"  ({(int)(DateTime.Today - d).TotalDays} day{((DateTime.Today - d).TotalDays == 1 ? "" : "s")} ago)", Tag = d });
        if (_dates.Items.Count > 0) _dates.SelectedIndex = Math.Min(6, _dates.Items.Count - 1);
        _info.Text = dates.Count == 0
            ? "No snapshots yet. The first one is saved a minute after VYTRIX starts; from tomorrow you can compare."
            : _dates.Items.Count == 0
                ? "Only today's snapshot exists so far. Come back tomorrow, or after something changes, to compare."
                : $"{dates.Count} snapshot{(dates.Count == 1 ? "" : "s")} saved, the oldest from {dates[^1]:d MMM}.";
    }

    private async Task CompareAsync()
    {
        if (_busy || _dates.SelectedItem is not ComboBoxItem { Tag: DateTime day }) return;
        _busy = true;
        _results.Children.Clear();
        _results.Children.Add(new Spinner { Width = 24, Height = 24, Stroke = Ui.Res("AccentBrush"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 16, 0, 0) });
        try
        {
            var then = TimeMachine.Load(day);
            _now ??= await TimeMachine.SnapshotAsync();
            _results.Children.Clear();
            if (then is null) { _results.Children.Add(Kit.Notice("That snapshot couldn't be read.", "warn")); return; }
            var changes = TimeMachine.Compare(then, _now);
            if (changes.Count == 0)
            {
                _results.Children.Add(Kit.EmptyState("IcoCheck", "Nothing changed", $"Drivers, updates, apps, services, startup apps, settings and the power plan are the same as on {day:d MMMM}."));
                return;
            }
            static string Noun(string g, int n) => g switch
            {
                "Windows" => n == 1 ? "Windows update" : "Windows updates", "Firmware" => "BIOS update", "Drivers" => n == 1 ? "driver" : "drivers",
                "Apps" => n == 1 ? "app" : "apps", "Startup" => n == 1 ? "startup app" : "startup apps", "Services" => n == 1 ? "service" : "services",
                "Settings" => n == 1 ? "setting" : "settings", _ => "power plan",
            };
            var summary = string.Join(" · ", Order.Where(g => changes.Any(c => c.Group == g)).Select(g => { int n = changes.Count(c => c.Group == g); return $"{n} {Noun(g, n)}"; }));
            _results.Children.Add(new TextBlock { Text = $"{changes.Count} change{(changes.Count == 1 ? "" : "s")} since {day:dddd d MMMM}: {summary}", FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 18, 0, 10), TextWrapping = TextWrapping.Wrap });
            foreach (var g in Order)
            {
                var items = changes.Where(c => c.Group == g).ToList();
                if (items.Count == 0) continue;
                var sp = new StackPanel();
                foreach (var c in items) sp.Children.Add(Row(c));
                var card = Kit.Card(sp, Groups[g].Title, $"{items.Count} change{(items.Count == 1 ? "" : "s")}");
                card.Margin = new Thickness(0, 0, 0, 10);
                _results.Children.Add(card);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("timemachine", $"Compare failed: {ex.GetType().Name}");
            _results.Children.Clear();
            _results.Children.Add(Kit.Notice("Couldn't compare the snapshots.", "warn"));
        }
        finally { _busy = false; }
    }

    private FrameworkElement Row(MachineChange c)
    {
        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 6) };
        if (c.UndoLabel is not null && c.Undo != UndoKind.None)
        {
            var b = new Button { Content = c.UndoLabel, Style = Ui.Style("Ghost"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            b.Click += async (_, _) =>
            {
                switch (c.Undo)
                {
                    case UndoKind.OpenUri:
                        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(c.Target!) { UseShellExecute = true }); }
                        catch (Exception ex) { Shell.Toast($"Windows couldn't open that: {ex.Message}", ToastKind.Warning); }
                        break;
                    case UndoKind.OpenPage: Shell.Navigate(c.Target!); break;
                    default:
                        if (!await Shell.ConfirmAsync("Undo this change?", $"{c.Text}\n\nVYTRIX records the current value first, so you can change it again later.", c.UndoLabel)) return;
                        await Kit.RunAsync(b, () => TimeMachine.UndoAsync(c));
                        break;
                }
            };
            DockPanel.SetDock(b, Dock.Right);
            row.Children.Add(b);
        }
        var t = new StackPanel();
        t.Children.Add(new TextBlock { Text = c.Text, FontSize = 13, TextWrapping = TextWrapping.Wrap });
        if (c.Detail.Length > 0) t.Children.Add(new TextBlock { Text = c.Detail, Style = Ui.Style("Muted"), TextWrapping = TextWrapping.Wrap });
        row.Children.Add(t);
        return row;
    }
}
