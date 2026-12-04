using System.Text;

namespace Vytrix.Services;

/// <summary>Builds docs/OPTIMIZATIONS.md straight from the catalogue, so the reference can't drift from the app.</summary>
public static class TweakDocs
{
    public static string Markdown()
    {
        var sb = new StringBuilder();
        sb.AppendLine("# VYTRIX optimization reference");
        sb.AppendLine();
        sb.AppendLine($"The Tweak Library has {TweakCatalog.All.Count} tweaks, organised by the part of your PC they act on. Every tweak is a documented Windows setting: a Settings app toggle, a Group Policy, a documented registry value or a power-plan setting. Each entry lists the exact change, its real effect and its risk. All of them can be reversed: turning a tweak off restores the value recorded before VYTRIX changed it.");
        sb.AppendLine();
        sb.AppendLine("This file is generated from the app's catalogue (`VYTRIX.exe --dump-tweak-docs docs\\OPTIMIZATIONS.md`). Tweaks marked *(new in 2.x)* were added in version 2.0.");
        sb.AppendLine();
        sb.AppendLine("**Risk levels:**");
        sb.AppendLine("- **Low:** a user preference; no effect on stability.");
        sb.AppendLine("- **Moderate:** a system behaviour change with trade-offs (power, heat, compatibility, privacy features).");
        sb.AppendLine("- **Advanced:** changes low-level system behaviour; useful in specific situations, explained in full before it's applied.");
        sb.AppendLine();
        sb.AppendLine("**Never touched:** Microsoft Defender, Windows Firewall and Windows Update. A test enforces this.");

        foreach (var c in Components.All)
        {
            sb.AppendLine();
            sb.AppendLine($"## {c.Label}");
            var tweaks = TweakCatalog.All.Where(t => t.Component == c.Id).OrderBy(t => t.Risk).ThenBy(t => t.Name).ToList();
            if (tweaks.Count == 0)
            {
                sb.AppendLine("No tweaks, by design. Windows already uses spare RAM as a cache and frees it instantly; \"RAM cleaners\" and similar tricks make things slower. The Memory page shows what is really using your RAM.");
                continue;
            }
            sb.AppendLine("| Tweak | Change | Real effect | Risk |");
            sb.AppendLine("|---|---|---|---|");
            foreach (var t in tweaks)
            {
                var name = Cell(t.Name) + (TweakCatalog.IsNew(t) ? " *(new in 2.x)*" : "");
                var notes = new List<string>();
                if (t.RequiresAdmin) notes.Add("admin");
                if (t.AppliesAfter is not null) notes.Add(t.AppliesAfter.ToLowerInvariant());
                if (t.MinBuild > 0) notes.Add(t.Compatibility.TrimEnd('.'));
                var change = Cell(t.ChangesSummary.Replace("\n", "; ")) + (notes.Count > 0 ? $" ({Cell(string.Join(", ", notes))})" : "");
                sb.AppendLine($"| {name} | `{change.Replace("`", "'")}` | {Cell(t.ExpectedEffect)} | {t.Risk} |");
            }
        }

        sb.AppendLine();
        sb.AppendLine("## Profiles");
        sb.AppendLine("| Profile | Tweaks | Power plan |");
        sb.AppendLine("|---|---|---|");
        foreach (var p in Profiles.All)
        {
            var names = p.TweakIds.Select(id => TweakCatalog.ById(id)?.Name ?? id);
            string plan = p.PowerPlan switch { "performance" => "High performance (if present)", "balanced" => "Balanced", _ => "Unchanged" };
            sb.AppendLine($"| **{p.Name}** | {Cell(string.Join(", ", names))} | {plan} |");
        }
        sb.AppendLine("| **Custom** | Exactly the tweaks you tick on the Optimization page | Your choice: unchanged, Balanced or High performance |");
        sb.AppendLine();
        sb.AppendLine("Before a profile is applied, a review dialog lists each tweak as **Will apply**, **Already set** or **Skipped** (with the reason), along with the power plan change. In administrator mode a restore point is created first. *Revert* restores every setting the profile changed, plus the previous power plan.");
        sb.AppendLine();
        sb.AppendLine("In the Tweak Library you can also click **Select**, tick several tweaks and turn them on or off together after one review. Turning off only undoes changes VYTRIX made; settings you chose in Windows are left alone.");
        return sb.ToString();
    }

    private static string Cell(string s) => s.Replace("|", "\\|").Replace("\r", "").Replace("\n", " ");
}
