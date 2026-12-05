using System.Windows;
using System.Windows.Controls;
using Vytrix.Controls;
using Vytrix.Core;
using Vytrix.Services;

namespace Vytrix.Views;

/// <summary>Interrupt Tuner: how each device signals the CPU, with MSI mode for those still on shared line interrupts.</summary>
public sealed class InterruptsPage : PageBase
{
    public override string PageTitle => "Interrupt Tuner";
    public override string PageSubtitle => "How your graphics card, network adapters, USB and audio controllers get the CPU's attention, and MSI mode for any that still use old shared interrupt lines.";

    private readonly StackPanel _list = new();

    protected override void Build()
    {
        var refresh = Ui.IconButton("IcoRefresh", "Refresh", "Ghost");
        refresh.Click += (_, _) => Load();
        HeaderActions.Children.Add(refresh);
        Body.Children.Add(_list);
        Body.Children.Add(Kit.Section("What MSI mode is"));
        Body.Children.Add(new TextBlock
        {
            Text = "Older devices signal the CPU over interrupt lines that several devices can share, so the CPU has to ask each driver whether the interrupt was theirs. Message-signaled interrupts (MSI) give each device its own messages instead, which can lower driver latency and avoid shared-line slowdowns. Most modern drivers already use MSI, and then there is nothing to gain. VYTRIX sets the documented MSISupported value Windows reads at startup; if a device can't do MSI, Windows simply keeps the line interrupt. Each change is recorded and can be undone here or in the Restore Center.",
            Style = Ui.Style("Muted"), TextWrapping = TextWrapping.Wrap,
        });
    }

    public override void OnShown() => Load();

    private void Load()
    {
        _list.Children.Clear();
        var devices = InterruptTuner.List();
        if (devices.Count == 0)
        {
            _list.Children.Add(Kit.Card(Kit.EmptyState("IcoHardware", "No devices found", "Windows didn't report the interrupt resources of any PCI device.")));
            return;
        }
        int line = devices.Count(d => !d.UsesMsiNow && !d.Pending);
        int pending = devices.Count(d => d.Pending && d.ChangedByVytrix);
        if (pending > 0)
            _list.Children.Add(Kit.Notice($"Restart your PC to switch {pending} device(s) to MSI mode. If a device still shows line-based after the restart, it doesn't support MSI; undo the change for it.", "info"));
        else if (line == 0)
            _list.Children.Add(Kit.Notice("Every device already uses MSI mode. There's nothing to change here; your drivers are set up the modern way.", "good"));
        if (line > 0 && !Elevation.IsAdmin)
            _list.Children.Add(Kit.Notice("Switching a device to MSI mode needs administrator mode. Click \"Run as admin\" at the bottom of the sidebar.", "warn"));

        var rows = new StackPanel();
        foreach (var d in devices)
        {
            var row = new DockPanel { Margin = new Thickness(16, 12, 16, 12) };
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(actions, Dock.Right);
            var badge = d.UsesMsiNow ? Ui.Badge(d.ModeText, "GoodBrush", "GoodSoftBrush")
                      : d.Pending ? Ui.Badge("MSI after restart", "WarnBrush", "WarnSoftBrush")
                      : Ui.Badge(d.ModeText, "TextDimBrush", "Surface3Brush");
            badge.VerticalAlignment = VerticalAlignment.Center;
            actions.Children.Add(badge);
            if (d.ChangedByVytrix)
            {
                var undo = new Button { Content = "Undo", Style = Ui.Style("Ghost"), Margin = new Thickness(10, 0, 0, 0), IsEnabled = Elevation.IsAdmin };
                undo.Click += async (_, _) => { await Kit.RunAsync(undo, () => InterruptTuner.UndoAsync(d)); Load(); };
                actions.Children.Add(undo);
            }
            else if (!d.UsesMsiNow && !d.Pending && d.CanChange)
            {
                var on = new Button { Content = "Use MSI mode", Style = Ui.Style("Ghost"), Margin = new Thickness(10, 0, 0, 0), IsEnabled = Elevation.IsAdmin };
                on.Click += async (_, _) =>
                {
                    if (!await Shell.ConfirmAsync($"Use MSI mode for {d.Name}?",
                        $"VYTRIX will set MSISupported = 1 for this device:\n\nHKLM\\{InterruptTuner.KeyPath(d.InstanceId)}\n\nIt takes effect after a restart. The previous setting is recorded, so you can undo it here or in the Restore Center. A driver update may reset it.", "Use MSI mode")) return;
                    await Kit.RunAsync(on, () => InterruptTuner.EnableAsync(d));
                    Load();
                };
                actions.Children.Add(on);
            }
            row.Children.Add(actions);
            var t = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
            t.Children.Add(new TextBlock { Text = d.Name, FontSize = 13.5, TextWrapping = TextWrapping.Wrap });
            string sub = d.ClassText + (d.MsiSetting is { } s ? $" · MSISupported = {s}" : " · driver default");
            if (d.CantChange is not null && !d.UsesMsiNow) sub += " · " + d.CantChange;
            t.Children.Add(new TextBlock { Text = sub, Style = Ui.Style("Muted"), TextWrapping = TextWrapping.Wrap });
            row.Children.Add(t);
            rows.Children.Add(row);
            if (d != devices[^1]) rows.Children.Add(new Border { Height = 1, Background = Ui.Res("BorderBrush"), Margin = new Thickness(16, 0, 16, 0) });
        }
        _list.Children.Add(new Border { Style = Ui.Style("Card"), Padding = new Thickness(0, 4, 0, 4), Child = rows, Margin = new Thickness(0, 4, 0, 0) });
    }
}
