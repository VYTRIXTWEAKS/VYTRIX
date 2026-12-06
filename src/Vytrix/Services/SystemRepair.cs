using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Vytrix.Core;

namespace Vytrix.Services;

public enum RepairOutcome { Healthy, Repaired, NotRepaired, Failed }

public sealed record RepairStepResult(string Step, RepairOutcome Outcome, string Message);

/// <summary>
/// Windows Repair: runs Microsoft's own repair tools, DISM (repairs the component store Windows repairs itself from)
/// and then System File Checker (replaces damaged system files), and explains the result in plain words.
/// </summary>
public static partial class SystemRepair
{
    public static bool CanRun => Elevation.IsAdmin;

    /// <summary>Runs DISM then SFC. Progress reports (step 1 or 2, percent 0–100).</summary>
    public static async Task<List<RepairStepResult>> RunAsync(IProgress<(int Step, double Percent)> progress, CancellationToken ct)
    {
        var results = new List<RepairStepResult>();
        var dism = await RunToolAsync(SysCmd.SystemExe("dism.exe"), ["/Online", "/Cleanup-Image", "/RestoreHealth"], Encoding.Default, p => progress.Report((1, p)), ct);
        results.Add(DismResult(dism.Code, dism.Output));
        Log.Info("repair", $"DISM exit {dism.Code}: {results[^1].Outcome}");
        progress.Report((1, 100));
        var sfc = await RunToolAsync(SysCmd.SystemExe("sfc.exe"), ["/scannow"], Encoding.Unicode, p => progress.Report((2, p)), ct);
        results.Add(SfcResult(sfc.Code, sfc.Output));
        Log.Info("repair", $"SFC exit {sfc.Code}: {results[^1].Outcome}");
        progress.Report((2, 100));
        Journal.Add(new ChangeRecord
        {
            Kind = ChangeKind.Cleanup, Target = "repair", Reversible = false,
            Title = "Windows Repair: " + string.Join("; ", results.Select(r => $"{r.Step} {r.Outcome}")),
            Detail = "Microsoft's repair tools only replace damaged Windows files with correct copies; nothing else is changed.",
        });
        return results;
    }

    public static RepairStepResult DismResult(int code, string output)
    {
        const string step = "Windows image (DISM)";
        if (code == 0)
            return output.Contains("repaired", StringComparison.OrdinalIgnoreCase)
                ? new(step, RepairOutcome.Repaired, "The store Windows repairs itself from was damaged, and DISM fixed it.")
                : new(step, RepairOutcome.Healthy, "The store Windows repairs itself from is healthy.");
        if (output.Contains("0x800f081f", StringComparison.OrdinalIgnoreCase) || output.Contains("0x800f0906", StringComparison.OrdinalIgnoreCase))
            return new(step, RepairOutcome.NotRepaired, "DISM couldn't download clean copies of the damaged files. Check your internet connection and try again.");
        return new(step, RepairOutcome.Failed, $"DISM stopped with error {code}. {LastLine(output)}");
    }

    public static RepairStepResult SfcResult(int code, string output)
    {
        const string step = "System files (SFC)";
        var o = Regex.Replace(output, @"\s+", " ");
        if (o.Contains("did not find any integrity violations", StringComparison.OrdinalIgnoreCase))
            return new(step, RepairOutcome.Healthy, "No damaged system files were found.");
        if (o.Contains("successfully repaired", StringComparison.OrdinalIgnoreCase))
            return new(step, RepairOutcome.Repaired, "Damaged system files were found and replaced. Restart your PC to finish.");
        if (o.Contains("unable to fix", StringComparison.OrdinalIgnoreCase))
            return new(step, RepairOutcome.NotRepaired, "Some damaged files couldn't be fixed. Restart and run the repair again; if it still fails, an in-place upgrade (reinstalling Windows over itself, keeping your files and apps) is the reliable fix.");
        if (o.Contains("could not perform", StringComparison.OrdinalIgnoreCase))
            return new(step, RepairOutcome.Failed, "Windows couldn't run the check. Restart and try again; a pending update may need to finish first.");
        return code == 0
            ? new(step, RepairOutcome.Healthy, "The check finished without reporting problems.")
            : new(step, RepairOutcome.Failed, $"The check stopped with code {code}. Details are in C:\\Windows\\Logs\\CBS\\CBS.log.");
    }

    private static string LastLine(string s) => s.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? "";

    /// <summary>Runs a console tool, reading its output as it arrives so percentages can be reported.</summary>
    private static async Task<(int Code, string Output)> RunToolAsync(string exe, string[] args, Encoding encoding, Action<double> percent, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = encoding };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = new Process { StartInfo = psi };
        p.Start();
        var err = p.StandardError.ReadToEndAsync(ct);
        var all = new StringBuilder();
        var buf = new char[512];
        int n;
        while ((n = await p.StandardOutput.ReadAsync(buf.AsMemory(), ct)) > 0)
        {
            all.Append(buf, 0, n);
            var tail = all.Length > 400 ? all.ToString(all.Length - 400, 400) : all.ToString();
            var matches = Percent().Matches(tail);
            if (matches.Count > 0 && double.TryParse(matches[^1].Groups[1].Value.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v))
                percent(Math.Clamp(v, 0, 100));
        }
        await p.WaitForExitAsync(ct);
        return (p.ExitCode, all + await err);
    }

    [GeneratedRegex(@"(\d{1,3}(?:[.,]\d)?)\s?%")]
    private static partial Regex Percent();
}
