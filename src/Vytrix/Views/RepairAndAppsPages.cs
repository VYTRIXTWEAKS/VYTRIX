using System.Windows;
using System.Windows.Controls;
using Vytrix.Controls;
using Vytrix.Core;
using Vytrix.Services;

namespace Vytrix.Views;

/// <summary>Windows Repair: DISM and System File Checker with progress and a plain-words result.</summary>
public sealed class RepairPage : PageBase
{
    public override string PageTitle => "Windows Repair";
    public override string PageSubtitle => "Crashes, error messages and features that stopped working are sometimes damaged Windows files. VYTRIX runs Microsoft's own repair tools and tells you what they found.";

    private readonly StackPanel _result = new();
    private Button _run = null!;

    protected override void Build()
    {
        if (!SystemRepair.CanRun)
            Body.Children.Add(Kit.Notice("The repair tools need administrator mode. Click \"Run as admin\" at the bottom of the sidebar first.", "warn"));
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = "It takes 10–30 minutes and needs an internet connection for the first step. You can keep using your PC, but don't turn it off until it's done.", Style = Ui.Style("Dim"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        _run = Ui.IconButton("IcoPlay", "Check and repair Windows", "Primary");
        _run.HorizontalAlignment = HorizontalAlignment.Left;
        _run.IsEnabled = SystemRepair.CanRun;
        _run.Click += async (_, _) => await RunAsync();
        sp.Children.Add(_run);
        Body.Children.Add(Kit.Card(sp, "Repair Windows system files"));
        Body.Children.Add(_result);
        Body.Children.Add(Kit.Section("How it works"));
        Body.Children.Add(new TextBlock
        {
            Text = "Step 1 runs DISM /RestoreHealth, which checks the store of original files Windows repairs itself from, and downloads clean copies from Microsoft if any are damaged. Step 2 runs System File Checker (sfc /scannow), which compares every protected system file with that store and replaces damaged ones. Your files, apps and settings aren't touched.",
            Style = Ui.Style("Muted"), TextWrapping = TextWrapping.Wrap,
        });
    }

    private async Task RunAsync()
    {
        _run.IsEnabled = false;
        _result.Children.Clear();
        var label = new TextBlock { Text = "Step 1 of 2: checking the Windows image…", Style = Ui.Style("Dim") };
        var bar = new Meter { Height = 6, Fill = Ui.Res("AccentBrush"), Margin = new Thickness(0, 8, 0, 0) };
        var p = new StackPanel(); p.Children.Add(label); p.Children.Add(bar);
        var card = Kit.Card(p); card.Margin = new Thickness(0, 14, 0, 0);
        _result.Children.Add(card);
        try
        {
            var progress = new Progress<(int Step, double Percent)>(x =>
            {
                label.Text = x.Step == 1 ? $"Step 1 of 2: checking the Windows image… {x.Percent:0}%" : $"Step 2 of 2: checking system files… {x.Percent:0}%";
                bar.Value = (x.Step - 1) * 50 + x.Percent / 2;
            });
            var results = await SystemRepair.RunAsync(progress, CancellationToken.None);
            _result.Children.Clear();
            foreach (var r in results)
            {
                var kind = r.Outcome switch { RepairOutcome.Healthy => "good", RepairOutcome.Repaired => "good", RepairOutcome.NotRepaired => "warn", _ => "error" };
                _result.Children.Add(Kit.Notice($"{r.Step}: {r.Message}", kind));
            }
        }
        catch (Exception ex)
        {
            Log.Warn("repair", $"Repair failed: {ex.Message}");
            _result.Children.Clear();
            _result.Children.Add(Kit.Notice($"The repair couldn't run: {ex.Message}", "error"));
        }
        finally { _run.IsEnabled = true; }
    }
}

/// <summary>Built-in apps: remove preinstalled Store apps from a reviewed list, and reinstall them from the Store.</summary>
public sealed class BuiltInAppsPage : PageBase
{
    public override string PageTitle => "Built-in apps";
    public override string PageSubtitle => "Apps that came with Windows that many people never use. Removing one frees space and stops it updating or running in the background. Everything here can be reinstalled from the Microsoft Store.";

    private readonly StackPanel _list = new();
    private readonly List<(CheckBox Box, BuiltInApp App)> _boxes = [];
    private Button _remove = null!;
    private bool _loaded;

    protected override void Build()
    {
        _remove = new Button { Content = "Remove selected", Style = Ui.Style("Primary"), IsEnabled = false };
        _remove.Click += async (_, _) => await RemoveAsync();
        HeaderActions.Children.Add(_remove);
        Body.Children.Add(_list);
        Body.Children.Add(Kit.Section("What's never listed"));
        Body.Children.Add(new TextBlock
        {
            Text = "The Microsoft Store, App Installer, the Xbox apps and Game Bar (games and Game Pass need them), app frameworks, and everyday tools like Photos, Calculator, Notepad, Terminal, Paint and Snipping Tool. Apps are removed for your account only, using Windows' own Remove-AppxPackage.",
            Style = Ui.Style("Muted"), TextWrapping = TextWrapping.Wrap,
        });
    }

    public override void OnShown()
    {
        if (!_loaded) _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        _loaded = true;
        _list.Children.Clear();
        _list.Children.Add(Kit.Card(new TextBlock { Text = "Looking for preinstalled apps…", Style = Ui.Style("Dim") }));
        List<BuiltInApp> apps;
        try { apps = await BuiltInApps.ListAsync(); }
        catch (Exception ex)
        {
            _list.Children.Clear();
            _list.Children.Add(Kit.Notice($"Windows didn't list the installed apps: {ex.Message}", "warn"));
            return;
        }
        _list.Children.Clear();
        _boxes.Clear();
        if (apps.Count == 0) _list.Children.Add(Kit.EmptyState("IcoCheck", "Nothing to remove", "None of the preinstalled apps on VYTRIX's list are installed for you."));
        else
        {
            var sp = new StackPanel();
            foreach (var a in apps)
            {
                var box = new CheckBox { Margin = new Thickness(0, 6, 0, 6) };
                var t = new StackPanel();
                t.Children.Add(new TextBlock { Text = a.Label, FontWeight = FontWeights.SemiBold });
                t.Children.Add(new TextBlock { Text = a.Note, Style = Ui.Style("Muted"), TextWrapping = TextWrapping.Wrap });
                box.Content = t;
                box.Click += (_, _) => _remove.IsEnabled = _boxes.Any(b => b.Box.IsChecked == true);
                _boxes.Add((box, a));
                sp.Children.Add(box);
            }
            _list.Children.Add(Kit.Card(sp, $"{apps.Count} preinstalled app{(apps.Count == 1 ? "" : "s")} you can remove", "Tick the ones you don't use."));
        }
        var removed = BuiltInApps.Removed(apps);
        if (removed.Count > 0)
        {
            var sp = new StackPanel();
            foreach (var (label, family, when) in removed)
            {
                var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
                var get = new Button { Content = "Reinstall from Store", Style = Ui.Style("Ghost") };
                get.Click += (_, _) => SysCmd.Open(BuiltInApps.StoreLink(family));
                DockPanel.SetDock(get, Dock.Right);
                row.Children.Add(get);
                row.Children.Add(new TextBlock { Text = $"{label} · removed {when:d MMM}", VerticalAlignment = VerticalAlignment.Center });
                sp.Children.Add(row);
            }
            var c = Kit.Card(sp, "Removed by VYTRIX", "The Store page opens; click Get or Install to bring it back.");
            c.Margin = new Thickness(0, 14, 0, 0);
            _list.Children.Add(c);
        }
    }

    private async Task RemoveAsync()
    {
        var chosen = _boxes.Where(b => b.Box.IsChecked == true).Select(b => b.App).ToList();
        if (chosen.Count == 0) return;
        if (!await Shell.ConfirmAsync("Remove these apps?", $"• {string.Join("\n• ", chosen.Select(a => a.Label))}\n\nThey're removed for your account. You can reinstall any of them from the Microsoft Store.", "Remove")) return;
        await Kit.RunAsync(_remove, async () =>
        {
            int ok = 0; string? fail = null;
            foreach (var a in chosen) { var (s, m) = await BuiltInApps.RemoveAsync(a); if (s) ok++; else fail ??= m; }
            return fail is null ? (true, $"Removed {ok} app{(ok == 1 ? "" : "s")}.") : (false, $"Removed {ok} of {chosen.Count}. {fail}");
        });
        await LoadAsync();
    }
}
