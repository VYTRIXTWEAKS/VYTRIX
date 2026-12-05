using System.Windows;

namespace Vytrix.Core;

/// <summary>
/// Test copies (VYTRIX_QA_OFFSCREEN=1, set by tools\qa-common.ps1) open outside every monitor, without taking
/// focus or appearing on the taskbar, so automated checks never cover the screen of the person using the PC.
/// UI Automation and PrintWindow screenshots still work on them.
/// </summary>
public static class QaWindow
{
    public static bool Offscreen => Environment.GetEnvironmentVariable("VYTRIX_QA_OFFSCREEN") == "1";

    public static void Apply(Window w)
    {
        if (!Offscreen) return;
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = SystemParameters.VirtualScreenLeft - 4000;
        w.Top = SystemParameters.VirtualScreenTop - 4000;
        w.ShowActivated = false;
        w.ShowInTaskbar = false;
    }
}
