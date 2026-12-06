using System.Windows;
using System.Windows.Controls;
using Vytrix.Controls;
using Vytrix.Core;
using Vytrix.Services;

namespace Vytrix.Views;

/// <summary>Tweak Doctor: leftovers from other optimizer tools that slow Windows down, break features or weaken security.</summary>
public sealed class TweakDoctorPage : PageBase
{
    public override string PageTitle => "Tweak Doctor";
    public override string PageSubtitle => "Other optimizer tools often leave settings behind that slow Windows down, break features or weaken security. VYTRIX finds the known ones and puts Windows' default back. Every fix can be undone in the Restore Center.";

    private readonly StackPanel _list = new();
    private Button _scan = null!;
    private List<DoctorFinding> _findings = [];
    private bool _scanned;

    protected override void Build()
    {
        _scan = Ui.IconButton("IcoRefresh", "Scan again", "Ghost");
        _scan.Click += async (_, _) => await ScanAsync();
        HeaderActions.Children.Add(_scan);
        Body.Children.Add(_list);
        Body.Children.Add(Kit.Section("What it checks"));
        Body.Children.Add(new TextBlock
        {
            Text = "CPU security protections (Spectre and Meltdown), services Windows features depend on (Windows Time, app installs, Microsoft account sign-in, Search), the server-only large system cache, the app prefetcher, TRIM, the weekly drive optimization, undocumented mouse throttle values, and, in administrator mode, boot timer tweaks and memory compression. It only flags settings with a known downside, never your own preferences, and never touches Defender, the firewall or Windows Update.",
            Style = Ui.Style("Muted"), TextWrapping = TextWrapping.Wrap,
        });
    }

    public override void OnShown()
    {
        if (!_scanned) _ = ScanAsync();
    }

    private async Task ScanAsync()
    {
        _scanned = true;
        _scan.IsEnabled = false;
        _list.Children.Clear();
        _list.Children.Add(Kit.Card(new TextBlock { Text = "Checking for leftovers from other tools…", Style = Ui.Style("Dim") }));
        try
        {
            var (findings, admin) = await TweakDoctor.ScanAsync();
            _findings = findings;
            Render(admin);
        }
        catch (Exception ex)
        {
            Log.Warn("doctor", $"Scan failed: {ex.Message}");
            _list.Children.Clear();
            _list.Children.Add(Kit.Notice($"The scan couldn't finish: {ex.Message}", "warn"));
        }
        finally { _scan.IsEnabled = true; }
    }

    private void Render(bool admin)
    {
        _list.Children.Clear();
        if (!admin)
            _list.Children.Add(Kit.Notice("Boot timer tweaks and memory compression can only be checked in administrator mode, and most fixes need it too. Click \"Run as admin\" at the bottom of the sidebar.", "info"));
        if (_findings.Count == 0)
        {
            _list.Children.Add(Kit.EmptyState("IcoCheck", "Nothing to fix", "VYTRIX found none of the known leftovers from other optimizer tools on this PC."));
            return;
        }
        var fixable = _findings.Where(f => admin || !f.NeedsAdmin).ToList();
        var all = new Button { Content = $"Fix all {fixable.Count}", Style = Ui.Style("Primary"), IsEnabled = fixable.Count > 0 };
        all.Click += async (_, _) =>
        {
            if (!await Shell.ConfirmAsync("Put Windows' defaults back?", $"VYTRIX will fix {fixable.Count} setting{(fixable.Count == 1 ? "" : "s")}:\n\n• {string.Join("\n• ", fixable.Select(f => f.Title))}\n\nEach one can be undone in the Restore Center.", "Fix all")) return;
            await Kit.RunAsync(all, async () =>
            {
                int ok = 0; var failed = new List<string>();
                foreach (var f in fixable) { var (s, m) = await TweakDoctor.FixAsync(f); if (s) ok++; else failed.Add(m); }
                return failed.Count == 0 ? (true, $"Fixed {ok} setting{(ok == 1 ? "" : "s")}. Some take effect after a restart.") : (false, $"Fixed {ok}; {failed.Count} failed: {failed[0]}");
            });
            await ScanAsync();
        };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(all, Dock.Right);
        head.Children.Add(all);
        head.Children.Add(new TextBlock { Text = $"Found {_findings.Count} setting{(_findings.Count == 1 ? "" : "s")} left by other tools", Style = Ui.Style("H3"), VerticalAlignment = VerticalAlignment.Center });
        _list.Children.Add(head);
        foreach (var f in _findings) _list.Children.Add(Card(f, admin));
    }

    private Border Card(DoctorFinding f, bool admin)
    {
        var sp = new StackPanel();
        var tags = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        tags.Children.Add(f.Level switch
        {
            DoctorLevel.Security => Ui.Badge("Security", "BadBrush", "BadSoftBrush"),
            DoctorLevel.Recommended => Ui.Badge("Recommended", "WarnBrush", "WarnSoftBrush"),
            _ => Ui.Badge("Optional", "TextDimBrush", "Surface3Brush"),
        });
        if (f.AppliesAfter != "Right away") { var b = Ui.Badge(f.AppliesAfter, "TextDimBrush", "Surface3Brush"); b.Margin = new Thickness(6, 0, 0, 0); tags.Children.Add(b); }
        sp.Children.Add(tags);
        sp.Children.Add(new TextBlock { Text = f.Title, Style = Ui.Style("H3"), FontSize = 14.5 });
        sp.Children.Add(new TextBlock { Text = f.Found, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        sp.Children.Add(new TextBlock { Text = f.Why, Style = Ui.Style("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        var fix = new Button { Content = "Restore Windows default", Style = Ui.Style("Primary"), Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        if (f.NeedsAdmin && !admin) { fix.IsEnabled = false; fix.ToolTip = "Needs administrator mode"; }
        fix.Click += async (_, _) => { if (await Kit.RunAsync(fix, () => TweakDoctor.FixAsync(f))) await ScanAsync(); };
        sp.Children.Add(fix);
        var card = Kit.Card(sp);
        card.Margin = new Thickness(0, 0, 0, 10);
        return card;
    }
}
