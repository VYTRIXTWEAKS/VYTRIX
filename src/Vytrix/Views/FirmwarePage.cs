using System.Windows;
using System.Windows.Controls;
using Vytrix.Controls;
using Vytrix.Core;
using Vytrix.Services;

namespace Vytrix.Views;

/// <summary>
/// BIOS &amp; firmware: what the motherboard firmware is set to (memory profile, channels, Resizable BAR,
/// boot mode, Secure Boot, virtualization, BIOS age), what to change and exactly where for this board,
/// and a button that restarts straight into the BIOS setup. VYTRIX never writes firmware settings itself.
/// </summary>
public sealed class FirmwarePage : PageBase
{
    public override string PageTitle => "BIOS & Firmware";
    public override string PageSubtitle => "How your motherboard's BIOS is set up, what's worth changing, and exactly where to find it for your board.";

    private readonly StackPanel _content = new();
    private FirmwareReport? _report;

    protected override void Build()
    {
        var restart = Ui.IconButton("IcoRefresh", "Restart to BIOS setup", "Primary");
        restart.Click += async (_, _) => await ConfirmRestartToBiosAsync(Shell, null);
        var rescan = new Button { Content = "Check again", Style = Ui.Style("Ghost"), Margin = new Thickness(8, 0, 0, 0) };
        rescan.Click += async (_, _) => await LoadAsync();
        HeaderActions.Children.Add(restart);
        HeaderActions.Children.Add(rescan);

        Body.Children.Add(Kit.Notice("VYTRIX reads your firmware settings but never changes them from Windows. BIOS settings are only safe to change in the BIOS setup itself, so this page tells you exactly what to change and takes you there.", "info"));
        Body.Children.Add(_content);
    }

    public override void OnShown() { if (_report is null) _ = LoadAsync(); }

    private async Task LoadAsync()
    {
        _content.Children.Clear();
        _content.Children.Add(new Spinner { Width = 24, Height = 24, Stroke = Ui.Res("AccentBrush"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 16, 0, 0) });
        FirmwareReport fw;
        try { fw = await Firmware.ReadAsync(); }
        catch (Exception ex)
        {
            Log.Warn("firmware", $"Firmware read failed: {ex.GetType().Name}");
            _content.Children.Clear();
            _content.Children.Add(Kit.Notice("Windows didn't report the firmware details.", "warn"));
            return;
        }
        _report = fw;
        _content.Children.Clear();

        var grid = Kit.Grid(380, 2, 14);
        grid.Margin = new Thickness(0, 14, 0, 0);
        grid.Children.Add(FirmwareCard(fw));
        grid.Children.Add(MemoryCard(fw));
        _content.Children.Add(grid);

        _content.Children.Add(Kit.Section("What to change in your BIOS"));
        var suggestions = Advisor.FirmwareChecks(fw);
        if (suggestions.Count == 0)
            _content.Children.Add(Kit.EmptyState("IcoCheck", "Your BIOS is set up well", "Memory runs at its rated speed in dual-channel, and nothing else VYTRIX checks needs changing."));
        else
        {
            var list = new StackPanel();
            foreach (var s in suggestions) { var v = new SuggestionView(s) { Margin = new Thickness(0, 0, 0, 10) }; list.Children.Add(v); }
            _content.Children.Add(list);
        }

        _content.Children.Add(Kit.Section("Checked"));
        _content.Children.Add(new TextBlock
        {
            Text = "Memory profile (XMP/EXPO/D.O.C.P.) against the rated speed in each module's part number, dual-channel slot layout, matched modules, Resizable BAR (NVIDIA cards, via NVIDIA's driver tool), UEFI or legacy boot, Secure Boot, CPU virtualization, and BIOS age.",
            Style = Ui.Style("Muted"), TextWrapping = TextWrapping.Wrap,
        });
    }

    private static Border FirmwareCard(FirmwareReport fw)
    {
        var sp = new StackPanel();
        string board = $"{fw.BoardMaker} {fw.BoardModel}".Trim();
        sp.Children.Add(Kit.KeyValue("Motherboard", board.Length > 0 ? board : "Not reported"));
        string date = fw.BiosDate is { } d ? $"{d:d MMM yyyy}" + (fw.BiosAgeDays is { } age ? age < 60 ? " (recent)" : $" ({age / 30} months old)" : "") : "date unknown";
        sp.Children.Add(Kit.KeyValue("BIOS", $"{fw.BiosVendor} {fw.BiosVersion}, {date}".Trim()));
        sp.Children.Add(Kit.KeyValue("Boot mode", fw.Uefi ? "UEFI" : "Legacy BIOS (CSM)"));
        sp.Children.Add(Kit.KeyValue("Secure Boot", fw.SecureBoot switch { true => "On", false => "Off", _ => "Unknown" }));
        sp.Children.Add(Kit.KeyValue("CPU virtualization", fw.VirtualizationOn switch { true => "On", false => fw.IsAmdCpu ? "Off (SVM Mode)" : "Off (VT-x)", _ => "Unknown" }));
        string rebar = fw.ResizableBar switch { true => "On", false => Firmware.GpuSupportsResizableBar(fw.GpuName) ? "Off (supported)" : "Off", _ => "Can't check" };
        sp.Children.Add(Kit.KeyValue("Resizable BAR", rebar, fw.ResizableBarNote));
        return Kit.Card(sp, "Firmware", fw.GpuName is { } g ? $"Graphics: {g}" : null);
    }

    private static Border MemoryCard(FirmwareReport fw)
    {
        var sp = new StackPanel();
        var mods = fw.Memory.Where(m => m.Bytes > 0).ToList();
        if (mods.Count == 0)
        {
            sp.Children.Add(new TextBlock { Text = "Windows didn't report the memory modules.", Style = Ui.Style("Muted") });
            return Kit.Card(sp, "Memory");
        }
        bool dual = mods.Count >= 2 && (mods.Any(m => m.Channel is null) || mods.Select(m => m.Channel).Distinct().Count() > 1);
        int speed = mods.Min(m => m.ConfiguredMts > 0 ? m.ConfiguredMts : m.RatedMts);
        sp.Children.Add(new TextBlock
        {
            Text = $"{fw.TotalMemory / (1024.0 * 1024 * 1024):0} GB {mods[0].TypeName} · {(mods.Count == 1 ? "single-channel" : dual ? "dual-channel" : "single-channel (same channel)")} · {speed} MT/s",
            FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10), TextWrapping = TextWrapping.Wrap,
        });
        foreach (var m in mods)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            int? rated = m.PartRatedMts ?? (m.RatedMts > 0 ? m.RatedMts : null);
            bool slow = rated is { } r && m.ConfiguredMts > 0 && r > m.ConfiguredMts * 1.04;
            var badge = slow ? Ui.Badge("Below rated speed", "WarnBrush", "WarnSoftBrush") : Ui.Badge("At rated speed", "GoodBrush", "GoodSoftBrush");
            if (rated is null) badge = Ui.Badge("Rating unknown", "TextDimBrush", "Surface3Brush");
            DockPanel.SetDock(badge, Dock.Right);
            row.Children.Add(badge);
            var t = new StackPanel();
            t.Children.Add(new TextBlock { Text = $"{(m.Slot.Length > 0 ? m.Slot : m.Bank)} · {m.Size}", FontSize = 13 });
            t.Children.Add(new TextBlock
            {
                Text = $"{m.Maker} {m.Part}".Trim() + $" · running {m.ConfiguredMts} MT/s" + (rated is { } rr ? $", rated {rr}" : ""),
                Style = Ui.Style("Muted"), FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis,
            });
            row.Children.Add(t);
            sp.Children.Add(row);
        }
        return Kit.Card(sp, "Memory");
    }

    /// <summary>Explains what's about to happen, then restarts into the BIOS setup (UEFI only).</summary>
    public static async Task ConfirmRestartToBiosAsync(MainWindow win, Suggestion? forSuggestion)
    {
        if (!(await Firmware.ReadAsync()).Uefi)
        {
            win.Toast("This PC boots in legacy BIOS mode, so Windows can't restart straight into the BIOS. Press Delete or F2 while it starts instead.", ToastKind.Info);
            return;
        }
        var body = new StackPanel { MaxWidth = 460 };
        body.Children.Add(new TextBlock { Text = "Save your work and close your apps first. Your PC restarts into the BIOS setup a few seconds after you confirm.", TextWrapping = TextWrapping.Wrap, Style = Ui.Style("Dim"), Margin = new Thickness(0, 0, 0, 10) });
        if (forSuggestion is not null)
        {
            body.Children.Add(new TextBlock { Text = "WHAT TO DO THERE", Style = Ui.Style("Label"), Margin = new Thickness(0, 0, 0, 6) });
            int n = 1;
            foreach (var step in forSuggestion.Steps.Skip(1))   // the first step is "restart into the BIOS", which this does
                body.Children.Add(new TextBlock { Text = $"{n++}. {step}", TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Margin = new Thickness(0, 0, 0, 4) });
            body.Children.Add(new TextBlock { Text = "Take a photo of these steps with your phone; VYTRIX can't show them once the PC restarts.", Style = Ui.Style("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
        }
        if (!Elevation.IsAdmin) body.Children.Add(Kit.Notice("Windows will ask for administrator permission to restart into the BIOS.", "info"));
        if (!await win.ConfirmAsync("Restart into the BIOS setup?", body, "Restart now", danger: true)) return;
        var (ok, msg) = Firmware.RestartToFirmware();
        win.Toast(msg, ok ? ToastKind.Info : ToastKind.Warning);
    }
}
