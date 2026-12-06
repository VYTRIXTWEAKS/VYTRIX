using System.IO;
using Vytrix.Core;
using Vytrix.Native;

namespace Vytrix.Services;

/// <summary>
/// The 2.0 expansion of the tweak library. Same rules as the rest: every entry is a documented
/// Windows setting (most are exactly what a Settings toggle writes), it states its real effect,
/// and it is fully reversible. Nothing here touches Defender, the firewall or Windows Update.
/// </summary>
public static partial class TweakCatalog
{
    private const string Desktop = @"Control Panel\Desktop";
    private const string ConsentStore = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore";
    private const string PerfEpp = "36687f9e-e3a5-4dbf-b1dc-15eb381c6863";      // Processor energy performance preference
    private const string CoreParkingMin = "0cc5b647-c1df-4637-891a-dec35c318583"; // Processor performance core parking min cores

    private static TweakComponent? MoreComponentOf(string id) => id switch
    {
        "cpu.coreparking" or "cpu.epp" or "cpu.timerres" or "cpu.fullspeed" => TweakComponent.Cpu,
        "win.widgets" or "perf.fth" => TweakComponent.System,
        "gpu.tdrdelay" or "gpu.autohdr" => TweakComponent.Gpu,
        "net.llmnr" or "net.mapsupdate" => TweakComponent.Network,
        "input.numlock" or "input.hovertime" or "input.narratorkey" or "input.altshift"
            or "input.pointer1to1" or "input.mousekeys" or "input.touchpadoff" => TweakComponent.Input,
        "vfx.darkmode" or "vfx.wallpaper" or "vfx.scrollbars" or "vfx.signinblur" or "win.snapassist" or "win.snapflyout" or "win.snapbar" => TweakComponent.Display,
        "privacy.location" or "privacy.appdiag" or "privacy.lockscreen" or "privacy.recall" or "privacy.sharedevices" or "privacy.wer"
            or "privacy.typinginsights" or "privacy.voiceactivation" or "privacy.searchhighlights"
            or "privacy.apptelemetry" or "privacy.pwshtelemetry" => TweakComponent.Privacy,
        "win.taskbarleft" or "win.hidesearch" or "win.clockseconds" or "win.recentfiles" or "win.quickaccess" or "win.fullpath" or "win.compactview"
            or "win.syncads" or "win.welcome" or "win.finishsetup" or "win.accountnotif" or "win.verbosestatus" or "win.autoendtasks"
            or "win.badges" or "win.flashing" or "win.clipboard" or "win.copydetails" or "win.startpins" or "win.suggestednotif"
            or "startup.edgeboost" or "win.taskbarcombine" or "win.navexpand" or "win.separateprocess" or "win.restorefolders"
            or "win.folderdiscovery" or "startup.chromebg" or "win.edgeextras" or "win.bsoddetails" or "win.batterypercent" => TweakComponent.System,
        _ when id.StartsWith("net.", StringComparison.Ordinal) => TweakComponent.Network,
        _ => null,
    };

    private static List<Tweak> BuildMore() =>
    [
        // ───────────────────────────── CPU and scheduling
        new()
        {
            Id = "cpu.coreparking", Name = "Keep all CPU cores unparked when plugged in", Category = TweakCategory.Power,
            Description = "Stops Windows parking (sleeping) CPU cores on the active power plan while on AC power.",
            ExpectedEffect = "Threads don't wait for a parked core to wake, which can smooth out stutter in some games. Slightly higher idle power and heat.",
            Explanation = "Sets the hidden \"Processor performance core parking min cores\" power setting (CPMINCORES, documented in powercfg) to 100% for the active plan while plugged in. Battery behaviour is unchanged, and turning this off restores the exact previous value.",
            Risk = Risk.Moderate, Compatibility = "Windows 10 and 11. Most effective on Intel CPUs; many AMD systems already keep cores unparked.",
            ChangesText = "Active power plan → Processor power management → Core parking min cores (plugged in) = 100%",
            CustomState = () => ReadAc(SubProcessor, CoreParkingMin) is { } v ? v >= 100 : null,
            CustomApply = () => SetAcPower("cpu.coreparking", SubProcessor, CoreParkingMin, 100, true, 10, "Core parking min cores (plugged in) set to 100%"),
            CustomRevert = () => SetAcPower("cpu.coreparking", SubProcessor, CoreParkingMin, 100, false, 10, "Core parking min cores (plugged in) restored"),
        },
        new()
        {
            Id = "cpu.epp", Name = "Prefer CPU performance over energy saving (plugged in)", Category = TweakCategory.Power,
            Description = "Tells the processor to favour speed over power saving on the active plan while on AC power.",
            ExpectedEffect = "The CPU ramps up to full clocks faster when a game or app needs it. Higher power use and temperatures.",
            Explanation = "Sets \"Processor energy performance preference policy\" (PERFEPP) to 0 (maximum performance) for the active plan while plugged in. CPUs with hardware P-states (Intel Speed Shift, AMD CPPC) use this hint to pick clock speeds. Turning this off restores the exact previous value.",
            Risk = Risk.Moderate, Compatibility = "Windows 10 and 11 on CPUs with hardware P-states (most Intel 6th gen+ and AMD Ryzen).",
            ChangesText = "Active power plan → Processor power management → Energy performance preference (plugged in) = 0%",
            CustomState = () => ReadAc(SubProcessor, PerfEpp) is { } v ? v == 0 : null,
            CustomApply = () => SetAcPower("cpu.epp", SubProcessor, PerfEpp, 0, true, 25, "Energy performance preference (plugged in) set to 0%"),
            CustomRevert = () => SetAcPower("cpu.epp", SubProcessor, PerfEpp, 0, false, 25, "Energy performance preference (plugged in) restored"),
        },
        new()
        {
            Id = "cpu.timerres", Name = "Honour high timer resolution for every app", Category = TweakCategory.Performance,
            Description = "Restores the older behaviour where one app's request for a precise system timer applies system-wide.",
            ExpectedEffect = "Can make frame pacing more even in games that rely on another process (like a frame limiter) to raise timer resolution. Slightly higher power use.",
            Explanation = "Windows 11 changed timer resolution so it only applies to the process that asked for it, and not at all while that window is minimized. GlobalTimerResolutionRequests=1, documented by Microsoft, brings back the system-wide behaviour.",
            Risk = Risk.Advanced, RequiresAdmin = true, AppliesAfter = "Restart", MinBuild = 22000, Compatibility = "Windows 11 only.",
            Ops = [RegOp.DWord(Hive.HKLM, @"SYSTEM\CurrentControlSet\Control\Session Manager\kernel", "GlobalTimerResolutionRequests", 1, null)],
        },

        // ───────────────────────────── GPU
        new()
        {
            Id = "gpu.tdrdelay", Name = "Give the GPU longer before Windows resets it", Category = TweakCategory.Performance,
            Description = "Raises the GPU timeout detection delay from 2 to 8 seconds.",
            ExpectedEffect = "Heavy renders, AI tools and shader compiles are less likely to crash with \"display driver stopped responding and has recovered\". A truly hung GPU takes longer to recover.",
            Explanation = "Sets TdrDelay, Microsoft's documented Timeout Detection and Recovery setting, to 8 seconds. Windows resets the graphics driver if the GPU doesn't respond within this time.",
            Risk = Risk.Advanced, RequiresAdmin = true, AppliesAfter = "Restart",
            Ops = [RegOp.DWord(Hive.HKLM, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "TdrDelay", 8, null)],
        },

        // ───────────────────────────── Network
        new()
        {
            Id = "net.llmnr", Name = "Turn off LLMNR name lookups", Category = TweakCategory.Network,
            Description = "Stops Windows asking every device on the local network to resolve names DNS can't.",
            ExpectedEffect = "Less local broadcast chatter, and it closes a common way attackers on public Wi-Fi capture sign-in hashes. Local names that only LLMNR could resolve stop working.",
            Explanation = "Sets the documented Group Policy \"Turn off multicast name resolution\" (EnableMulticast=0). Normal DNS and mDNS keep working. Windows shows \"Some settings are managed by your organization\" while a policy is set.",
            Risk = Risk.Moderate, RequiresAdmin = true,
            Ops = [RegOp.DWord(Hive.HKLM, @"SOFTWARE\Policies\Microsoft\Windows NT\DNSClient", "EnableMulticast", 0, null)],
        },

        // ───────────────────────────── Input
        new()
        {
            Id = "input.numlock", Name = "Num Lock on when you sign in", Category = TweakCategory.Windows,
            Description = "Turns Num Lock on automatically at sign-in.",
            ExpectedEffect = "The number pad types numbers straight away, without pressing Num Lock first.",
            Explanation = "Sets InitialKeyboardIndicators to 2 for your account, the documented value for \"Num Lock on\".",
            AppliesAfter = "Sign out",
            Ops = [RegOp.Str(Hive.HKCU, @"Control Panel\Keyboard", "InitialKeyboardIndicators", "2", null)],
        },
        new()
        {
            Id = "input.hovertime", Name = "Faster hover pop-ups", Category = TweakCategory.Windows,
            Description = "Shortens how long the pointer has to rest before hover pop-ups appear.",
            ExpectedEffect = "Tooltips and other hover pop-ups appear after 150 ms instead of 400 ms.",
            Explanation = "Sets MouseHoverTime, the documented hover delay used by SystemParametersInfo (SPI_SETMOUSEHOVERTIME), from 400 to 150 milliseconds.",
            AppliesAfter = "Sign out",
            Ops = [RegOp.Str(Hive.HKCU, @"Control Panel\Mouse", "MouseHoverTime", "150", "400")],
        },
        new()
        {
            Id = "input.narratorkey", Name = "Turn off the Narrator shortcut", Category = TweakCategory.Gaming,
            Description = "Win+Ctrl+Enter no longer starts Narrator.",
            ExpectedEffect = "No surprise screen reader talking over your game after an accidental key combo. Narrator still starts from Settings.",
            Explanation = "Same as Settings → Accessibility → Narrator → \"Keyboard shortcut for Narrator\" off.",
            Ops = [RegOp.DWord(Hive.HKCU, @"Software\Microsoft\Narrator\NoRoam", "WinEnterLaunchEnabled", 0, 1)],
        },
        new()
        {
            Id = "input.altshift", Name = "Turn off Alt+Shift language switching", Category = TweakCategory.Gaming,
            Description = "Alt+Shift and Ctrl+Shift no longer switch keyboard language or layout.",
            ExpectedEffect = "Holding Shift and Alt in games doesn't flip your keyboard to another layout. Win+Space still switches.",
            Explanation = "Same as Settings → Time & language → Typing → Advanced keyboard settings → Input language hot keys, with both hot keys set to \"(None)\". Only matters if you have more than one keyboard layout.",
            AppliesAfter = "Sign out",
            Ops =
            [
                RegOp.Str(Hive.HKCU, @"Keyboard Layout\Toggle", "Hotkey", "3", "1"),
                RegOp.Str(Hive.HKCU, @"Keyboard Layout\Toggle", "Language Hotkey", "3", "1"),
                RegOp.Str(Hive.HKCU, @"Keyboard Layout\Toggle", "Layout Hotkey", "3", "2"),
            ],
        },

        // ───────────────────────────── Display and windows
        new()
        {
            Id = "vfx.darkmode", Name = "Dark mode for Windows and apps", Category = TweakCategory.VisualEffects,
            Description = "Switches Windows and apps that follow it to the dark theme.",
            ExpectedEffect = "Darker taskbar, Start, Settings, File Explorer and supported apps. Easier on the eyes at night.",
            Explanation = "Same as Settings → Personalization → Colors → Choose your mode → Dark.",
            Ops =
            [
                RegOp.DWord(Hive.HKCU, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0, 1),
                RegOp.DWord(Hive.HKCU, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0, 1),
            ],
            AfterChange = _ => Win32.BroadcastSettingChange("ImmersiveColorSet"),
        },
        new()
        {
            Id = "vfx.wallpaper", Name = "Full-quality desktop wallpaper", Category = TweakCategory.VisualEffects,
            Description = "Stops Windows re-compressing JPEG wallpapers.",
            ExpectedEffect = "Sharper wallpaper without compression blocks, especially on large or high-resolution screens.",
            Explanation = "Sets JPEGImportQuality to 100. By default Windows re-encodes JPEG wallpapers at about 85% quality. Set your wallpaper again afterwards to see the difference.",
            AppliesAfter = "Set the wallpaper again",
            Ops = [RegOp.DWord(Hive.HKCU, Desktop, "JPEGImportQuality", 100, null)],
        },
        new()
        {
            Id = "vfx.scrollbars", Name = "Always show scrollbars", Category = TweakCategory.VisualEffects,
            Description = "Scrollbars stay visible instead of shrinking away.",
            ExpectedEffect = "You can always see where you are in a page and grab the scrollbar straight away.",
            Explanation = "Same as Settings → Accessibility → Visual effects → \"Always show scrollbars\".",
            Ops = [RegOp.DWord(Hive.HKCU, @"Control Panel\Accessibility", "DynamicScrollbars", 0, 1)],
            AfterChange = _ => Win32.BroadcastSettingChange("WindowMetrics"),
        },
        new()
        {
            Id = "win.snapassist", Name = "Don't suggest windows after snapping", Category = TweakCategory.Windows,
            Description = "Snapping a window no longer shows thumbnails of other windows to fill the rest of the screen.",
            ExpectedEffect = "Snapping is instant and doesn't take over the screen. Snap itself keeps working.",
            Explanation = "Same as Settings → System → Multitasking → Snap windows → \"When I snap a window, suggest what I can snap next to it\".",
            Ops = [RegOp.DWord(Hive.HKCU, ExplorerAdv, "SnapAssist", 0, 1)],
        },
        new()
        {
            Id = "win.snapflyout", Name = "No snap layouts on the maximize button", Category = TweakCategory.Windows,
            Description = "Hovering over a window's maximize button no longer pops up the snap layout grid.",
            ExpectedEffect = "No pop-up when you aim for maximize. Win+Z still opens snap layouts.",
            Explanation = "Same as Settings → System → Multitasking → Snap windows → \"Show snap layouts when I hover over a window's maximize button\".",
            MinBuild = 22000, Compatibility = "Windows 11 only.",
            Ops = [RegOp.DWord(Hive.HKCU, ExplorerAdv, "EnableSnapAssistFlyout", 0, 1)],
        },
        new()
        {
            Id = "win.snapbar", Name = "No snap bar when dragging windows to the top", Category = TweakCategory.Windows,
            Description = "Dragging a window to the top of the screen no longer drops down the snap layouts bar.",
            ExpectedEffect = "Moving windows around doesn't trigger the snap bar by accident.",
            Explanation = "Same as Settings → System → Multitasking → Snap windows → \"Show snap layouts when I drag a window to the top of my screen\".",
            MinBuild = 22621, Compatibility = "Windows 11 22H2 and newer.",
            Ops = [RegOp.DWord(Hive.HKCU, ExplorerAdv, "EnableSnapBar", 0, 1)],
        },

        // ───────────────────────────── Taskbar, Start and Explorer
        new()
        {
            Id = "win.taskbarleft", Name = "Align the taskbar to the left", Category = TweakCategory.Windows,
            Description = "Puts Start and the taskbar icons on the left, like Windows 10.",
            ExpectedEffect = "Start is always in the bottom-left corner, where muscle memory expects it.",
            Explanation = "Same as Settings → Personalization → Taskbar → Taskbar behaviors → Taskbar alignment → Left.",
            MinBuild = 22000, Compatibility = "Windows 11 only.",
            Ops = [RegOp.DWord(Hive.HKCU, ExplorerAdv, "TaskbarAl", 0, 1)],
        },
        new()
        {
            Id = "win.hidesearch", Name = "Hide the taskbar search box", Category = TweakCategory.Windows,
            Description = "Removes the search box or icon from the taskbar.",
            ExpectedEffect = "More room on the taskbar. Press the Windows key and start typing to search, exactly as before.",
            Explanation = "Same as Settings → Personalization → Taskbar → Search → Hide.",
            Ops = [RegOp.DWord(Hive.HKCU, @"Software\Microsoft\Windows\CurrentVersion\Search", "SearchboxTaskbarMode", 0, null)],
        },
        new()
        {
            Id = "win.clockseconds", Name = "Show seconds in the taskbar clock", Category = TweakCategory.Windows,
            Description = "The taskbar clock shows seconds.",
            ExpectedEffect = "Handy for timing things. Uses slightly more power because the clock redraws every second.",
            Explanation = "Same as Settings → Personalization → Taskbar → Taskbar behaviors → \"Show seconds in system tray clock\".",
            Compatibility = "Windows 10, and Windows 11 22H2 and newer.",
            Ops = [RegOp.DWord(Hive.HKCU, ExplorerAdv, "ShowSecondsInSystemClock", 1, 0)],
        },
        new()
        {
            Id = "win.recentfiles", Name = "Don't show recent files in Start and Jump Lists", Category = TweakCategory.Privacy,
            Description = "Start, Jump Lists and File Explorer stop listing files you opened recently.",
            ExpectedEffect = "Someone glancing at your screen doesn't see what you've been working on. Recent-file shortcuts go away.",
            Explanation = "Same as Settings → Personalization → Start → \"Show recommended files in Start, recent files in File Explorer, and items in Jump Lists\".",
            Ops = [RegOp.DWord(Hive.HKCU, ExplorerAdv, "Start_TrackDocs", 0, 1)],
        },
        new()
        {
            Id = "win.quickaccess", Name = "Don't show recent and frequent items in Quick Access", Category = TweakCategory.Privacy,
            Description = "File Explorer's Home/Quick Access stops listing recently used files and frequently used folders.",
            ExpectedEffect = "A cleaner File Explorer home, and your recent activity isn't on display. Pinned folders stay.",
            Explanation = "Same as File Explorer → Options → Privacy → \"Show recently used files\" and \"Show frequently used folders\".",
            Ops =
            [
                RegOp.DWord(Hive.HKCU, Explorer, "ShowRecent", 0, 1),
                RegOp.DWord(Hive.HKCU, Explorer, "ShowFrequent", 0, 1),
            ],
        },
        new()
        {
            Id = "win.fullpath", Name = "Show the full path in File Explorer's title", Category = TweakCategory.Windows,
            Description = "File Explorer windows show the full folder path, not just the folder name.",
            ExpectedEffect = "You always know exactly which folder you're in, for example two \"Downloads\" folders on different drives.",
            Explanation = "Same as File Explorer → Options → View → \"Display the full path in the title bar\".",
            AppliesAfter = "Reopen File Explorer windows",
            Ops = [RegOp.DWord(Hive.HKCU, Explorer + @"\CabinetState", "FullPath", 1, 0)],
        },
        new()
        {
            Id = "win.compactview", Name = "Compact view in File Explorer", Category = TweakCategory.Windows,
            Description = "Less space between items in File Explorer.",
            ExpectedEffect = "More files fit on screen without scrolling.",
            Explanation = "Same as File Explorer → View → Compact view.",
            MinBuild = 22000, Compatibility = "Windows 11 only.", AppliesAfter = "Reopen File Explorer windows",
            Ops = [RegOp.DWord(Hive.HKCU, ExplorerAdv, "UseCompactMode", 1, 0)],
        },
        new()
        {
            Id = "win.syncads", Name = "No OneDrive and Microsoft 365 notices in File Explorer", Category = TweakCategory.Windows,
            Description = "File Explorer stops showing sync-provider banners and promotions.",
            ExpectedEffect = "No \"Back up your files\" or Microsoft 365 banners at the top of File Explorer.",
            Explanation = "Same as File Explorer → Options → View → \"Show sync provider notifications\".",
            Ops = [RegOp.DWord(Hive.HKCU, ExplorerAdv, "ShowSyncProviderNotifications", 0, 1)],
        },
        new()
        {
            Id = "win.copydetails", Name = "Always show copy details", Category = TweakCategory.Windows,
            Description = "The copy/move dialog always opens with More details: speed graph, item names and time left.",
            ExpectedEffect = "See transfer speed and what's being copied without clicking More details each time.",
            Explanation = "Sets EnthusiastMode=1, which is what Windows remembers when you expand the copy dialog's details.",
            Ops = [RegOp.DWord(Hive.HKCU, Explorer + @"\OperationStatusManager", "EnthusiastMode", 1, 0)],
        },
        new()
        {
            Id = "win.startpins", Name = "Start menu: more pins", Category = TweakCategory.Windows,
            Description = "The Start menu shows more pinned apps and fewer recommendations.",
            ExpectedEffect = "An extra row of pinned apps in Start.",
            Explanation = "Same as Settings → Personalization → Start → Layout → More pins.",
            MinBuild = 22621, Compatibility = "Windows 11 22H2 and newer.",
            Ops = [RegOp.DWord(Hive.HKCU, ExplorerAdv, "Start_Layout", 1, 0)],
        },
        new()
        {
            Id = "win.accountnotif", Name = "No account notifications in Start", Category = TweakCategory.Windows,
            Description = "Start stops showing Microsoft account prompts, such as backup and sign-in reminders.",
            ExpectedEffect = "No account badge or reminders on your Start profile picture.",
            Explanation = "Same as Settings → Personalization → Start → \"Show account-related notifications\".",
            MinBuild = 22621, Compatibility = "Windows 11 22H2 and newer.",
            Ops = [RegOp.DWord(Hive.HKCU, ExplorerAdv, "Start_AccountNotifications", 0, 1)],
        },
        new()
        {
            Id = "win.badges", Name = "Hide taskbar badges", Category = TweakCategory.Windows,
            Description = "Taskbar app icons stop showing unread counters and other badges.",
            ExpectedEffect = "A calmer taskbar without red counters on chat and mail apps.",
            Explanation = "Same as Settings → Personalization → Taskbar → Taskbar behaviors → \"Show badges on taskbar apps\".",
            MinBuild = 22000, Compatibility = "Windows 11 only.",
            Ops = [RegOp.DWord(Hive.HKCU, ExplorerAdv, "TaskbarBadges", 0, 1)],
        },
        new()
        {
            Id = "win.flashing", Name = "Stop taskbar icons flashing", Category = TweakCategory.Gaming,
            Description = "Apps can no longer flash their taskbar button to get your attention.",
            ExpectedEffect = "No orange flashing on the taskbar while you're in a game or watching something.",
            Explanation = "Same as Settings → Personalization → Taskbar → Taskbar behaviors → \"Show flashing on taskbar apps\".",
            MinBuild = 22621, Compatibility = "Windows 11 22H2 and newer.",
            Ops = [RegOp.DWord(Hive.HKCU, ExplorerAdv, "TaskbarFlashing", 0, 1)],
        },
        new()
        {
            Id = "win.clipboard", Name = "Turn on clipboard history (Win+V)", Category = TweakCategory.Windows,
            Description = "Windows keeps a list of things you've copied, available with Win+V.",
            ExpectedEffect = "Paste something you copied a few minutes ago. History stays on this PC unless you also turn on cloud sync.",
            Explanation = "Same as Settings → System → Clipboard → Clipboard history.",
            Ops = [RegOp.DWord(Hive.HKCU, @"Software\Microsoft\Clipboard", "EnableClipboardHistory", 1, 0)],
        },
        new()
        {
            Id = "win.autoendtasks", Name = "Close frozen apps automatically at shutdown", Category = TweakCategory.Windows,
            Description = "When you shut down or restart, apps that don't respond are closed instead of blocking with \"This app is preventing shutdown\".",
            ExpectedEffect = "Shutdown and restart don't get stuck. Unsaved work in an app that's still open is lost, so save first.",
            Explanation = "Sets AutoEndTasks=1 for your account, the documented value that ends hung tasks at shutdown without asking.",
            Risk = Risk.Moderate, AppliesAfter = "Sign out",
            Ops = [RegOp.Str(Hive.HKCU, Desktop, "AutoEndTasks", "1", "0")],
        },
        new()
        {
            Id = "win.verbosestatus", Name = "Detailed status messages at startup and shutdown", Category = TweakCategory.Startup,
            Description = "Windows says what it's doing (\"Applying settings\", \"Stopping services\") instead of just \"Please wait\".",
            ExpectedEffect = "When startup or shutdown is slow, you can see what it's waiting for.",
            Explanation = "Sets the documented policy \"Display highly detailed status messages\" (VerboseStatus=1).",
            RequiresAdmin = true,
            Ops = [RegOp.DWord(Hive.HKLM, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "VerboseStatus", 1, null)],
        },
        new()
        {
            Id = "startup.edgeboost", Name = "Stop Microsoft Edge running in the background", Category = TweakCategory.Startup,
            Description = "Edge no longer starts at sign-in to preload itself, and closes fully when you close its last window.",
            ExpectedEffect = "Frees memory and a little startup time when you don't use Edge. Edge opens a moment slower the first time.",
            Explanation = "Sets Microsoft's documented Edge policies StartupBoostEnabled=0 and BackgroundModeEnabled=0. Edge shows \"Your browser is managed by your organization\" while these policies are set.",
            RequiresAdmin = true, AppliesAfter = "Restart",
            Ops =
            [
                RegOp.DWord(Hive.HKLM, @"SOFTWARE\Policies\Microsoft\Edge", "StartupBoostEnabled", 0, null),
                RegOp.DWord(Hive.HKLM, @"SOFTWARE\Policies\Microsoft\Edge", "BackgroundModeEnabled", 0, null),
            ],
        },
        new()
        {
            Id = "win.welcome", Name = "No welcome screen after updates", Category = TweakCategory.Windows,
            Description = "Windows stops showing the full-screen \"what's new\" welcome after updates and sometimes at sign-in.",
            ExpectedEffect = "You go straight to your desktop after an update.",
            Explanation = "Same as Settings → System → Notifications → Additional settings → \"Show the Windows welcome experience after updates and when signed in\".",
            Ops = [RegOp.DWord(Hive.HKCU, Cdm, "SubscribedContent-310093Enabled", 0, 1)],
        },
        new()
        {
            Id = "win.finishsetup", Name = "No \"finish setting up your device\" reminders", Category = TweakCategory.Windows,
            Description = "Windows stops showing the full-screen prompts to set up Microsoft account features.",
            ExpectedEffect = "No more \"Let's finish setting up your device\" screens offering OneDrive, Microsoft 365 or Phone Link.",
            Explanation = "Same as Settings → System → Notifications → Additional settings → \"Suggest ways to get the most out of Windows and finish setting up this device\".",
            Ops = [RegOp.DWord(Hive.HKCU, @"Software\Microsoft\Windows\CurrentVersion\UserProfileEngagement", "ScoobeSystemSettingEnabled", 0, 1)],
        },
        new()
        {
            Id = "win.suggestednotif", Name = "No suggestion notifications", Category = TweakCategory.Windows,
            Description = "Turns off notifications Windows sends to suggest features and apps.",
            ExpectedEffect = "Fewer pop-ups that aren't from apps you use.",
            Explanation = "Same as Settings → System → Notifications → Suggested → off.",
            Ops = [RegOp.DWord(Hive.HKCU, @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings\Windows.SystemToast.Suggested", "Enabled", 0, 1)],
        },

        // ───────────────────────────── Privacy
        new()
        {
            Id = "privacy.location", Name = "Don't let apps use your location", Category = TweakCategory.Privacy,
            Description = "Apps on your account can no longer use your location.",
            ExpectedEffect = "Weather, Maps and other apps stop using your location; you can type a place instead. Find my device isn't affected.",
            Explanation = "Same as Settings → Privacy & security → Location → \"Let apps access your location\" off, for your account.",
            Ops = [RegOp.Str(Hive.HKCU, ConsentStore + @"\location", "Value", "Deny", "Allow")],
        },
        new()
        {
            Id = "privacy.appdiag", Name = "Don't let apps read other apps' diagnostics", Category = TweakCategory.Privacy,
            Description = "Apps can no longer see diagnostic information about other running apps.",
            ExpectedEffect = "Store apps can't list what else you have running.",
            Explanation = "Same as Settings → Privacy & security → App diagnostics → \"Let apps access diagnostic info about your other apps\" off, for your account.",
            Ops = [RegOp.Str(Hive.HKCU, ConsentStore + @"\appDiagnostics", "Value", "Deny", "Allow")],
        },
        new()
        {
            Id = "privacy.lockscreen", Name = "Hide notifications on the lock screen", Category = TweakCategory.Privacy,
            Description = "Notifications no longer appear on the lock screen.",
            ExpectedEffect = "Message previews aren't visible to anyone walking past your locked PC.",
            Explanation = "Same as Settings → System → Notifications → \"Show notifications on the lock screen\" off.",
            Ops =
            [
                RegOp.DWord(Hive.HKCU, @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings", "NOC_GLOBAL_SETTING_ALLOW_TOASTS_ABOVE_LOCK", 0, 1),
                RegOp.DWord(Hive.HKCU, @"Software\Microsoft\Windows\CurrentVersion\PushNotifications", "LockScreenToastEnabled", 0, 1),
            ],
        },
        new()
        {
            Id = "privacy.recall", Name = "Turn off Recall snapshots", Category = TweakCategory.Privacy,
            Description = "Windows won't save snapshots of your screen for Recall.",
            ExpectedEffect = "Nothing you do on screen is captured or analysed by Recall. Only Copilot+ PCs have Recall; elsewhere this changes nothing.",
            Explanation = "Sets Microsoft's documented policy \"Turn off saving snapshots for use with Recall\" (DisableAIDataAnalysis=1) for the whole PC.",
            RequiresAdmin = true, MinBuild = 26100, Compatibility = "Windows 11 24H2 and newer. Recall itself only exists on Copilot+ PCs.",
            Ops = [RegOp.DWord(Hive.HKLM, @"SOFTWARE\Policies\Microsoft\Windows\WindowsAI", "DisableAIDataAnalysis", 1, null)],
        },
        new()
        {
            Id = "privacy.sharedevices", Name = "Turn off sharing across devices", Category = TweakCategory.Privacy,
            Description = "Apps can't continue experiences or share data with your other signed-in devices or nearby PCs.",
            ExpectedEffect = "Less background activity linking this PC to your phone and other PCs. Nearby sharing and Continue on PC stop working.",
            Explanation = "Same as Settings → Apps → Advanced app settings → \"Share across devices\" off.",
            Ops =
            [
                RegOp.DWord(Hive.HKCU, @"Software\Microsoft\Windows\CurrentVersion\CDP", "RomeSdkChannelUserAuthzPolicy", 0, 1),
                RegOp.DWord(Hive.HKCU, @"Software\Microsoft\Windows\CurrentVersion\CDP", "CdpSessionUserAuthzPolicy", 0, 1),
            ],
        },
        new()
        {
            Id = "privacy.wer", Name = "Don't send crash reports to Microsoft", Category = TweakCategory.Privacy,
            Description = "Windows Error Reporting stops collecting and sending reports when apps crash.",
            ExpectedEffect = "No crash data leaves your PC. Microsoft and app makers can't use your crashes to find fixes, and Problem Reports stays empty.",
            Explanation = "Sets the documented policy \"Disable Windows Error Reporting\" (Disabled=1). This is a diagnostics service, not a security feature.",
            Risk = Risk.Moderate, RequiresAdmin = true,
            Ops = [RegOp.DWord(Hive.HKLM, @"SOFTWARE\Policies\Microsoft\Windows\Windows Error Reporting", "Disabled", 1, null)],
        },
        new()
        {
            Id = "privacy.typinginsights", Name = "Turn off typing insights", Category = TweakCategory.Privacy,
            Description = "Windows stops collecting statistics about your typing, such as words per minute and autocorrections.",
            ExpectedEffect = "No typing statistics kept on this PC.",
            Explanation = "Same as Settings → Time & language → Typing → \"Typing insights\" off.",
            MinBuild = 22000, Compatibility = "Windows 11 only.",
            Ops = [RegOp.DWord(Hive.HKCU, @"Software\Microsoft\input\Settings", "InsightsEnabled", 0, 1)],
        },
        new()
        {
            Id = "privacy.voiceactivation", Name = "Don't let apps listen for voice keywords", Category = TweakCategory.Privacy,
            Description = "Apps can no longer listen for wake words like \"Hey Cortana\" in the background.",
            ExpectedEffect = "No app keeps your microphone open for voice activation. Push-to-talk and normal mic use are unaffected.",
            Explanation = "Same as Settings → Privacy & security → Voice activation → \"Let apps access voice activation services\" off.",
            Ops = [RegOp.DWord(Hive.HKCU, @"Software\Microsoft\Speech_OneCore\Settings\VoiceActivation\UserPreferenceForAllApps", "AgentActivationEnabled", 0, 1)],
        },
        new()
        {
            Id = "privacy.searchhighlights", Name = "Turn off search highlights", Category = TweakCategory.Privacy,
            Description = "The search box and search home stop showing trending topics and daily illustrations.",
            ExpectedEffect = "Search shows only your own stuff, without web trends or Bing content.",
            Explanation = "Same as Settings → Privacy & security → Search permissions → More settings → \"Show search highlights\" off.",
            Ops = [RegOp.DWord(Hive.HKCU, @"Software\Microsoft\Windows\CurrentVersion\SearchSettings", "IsDynamicSearchBoxEnabled", 0, 1)],
        },

        // ───────────────────────────── Batch 2
        new()
        {
            Id = "gpu.autohdr", Name = "Auto HDR for games", Category = TweakCategory.Gaming,
            Description = "Windows adds HDR to DirectX 11 and 12 games that only support standard range.",
            ExpectedEffect = "Brighter highlights and richer colour in older games on an HDR display. No effect without an HDR display with HDR turned on.",
            Explanation = "Same switch as Settings → System → Display → Graphics → Auto HDR. Windows applies it per game and you can still turn it off for a single game in the Game Bar.",
            MinBuild = 22000, Compatibility = "Windows 11 with an HDR-capable display and HDR on.",
            CustomState = () => ((Reg.Read(Hive.HKCU, @"Software\Microsoft\DirectX\UserGpuPreferences", "DirectXUserGlobalSettings") as string) ?? "")
                .Contains("AutoHDREnable=1", StringComparison.OrdinalIgnoreCase),
            ChangesText = @"AutoHDREnable=1 in HKCU\Software\Microsoft\DirectX\UserGpuPreferences\DirectXUserGlobalSettings (other entries kept)",
            CustomApply = () => DirectXGlobal.SetAsync("AutoHDREnable", "1", "gpu.autohdr"),
            CustomRevert = () => DirectXGlobal.SetAsync("AutoHDREnable", "0", "gpu.autohdr"),
        },
        new()
        {
            Id = "win.taskbarcombine", Name = "Never combine taskbar buttons", Category = TweakCategory.Windows,
            Description = "Each open window gets its own taskbar button with its title.",
            ExpectedEffect = "Switch between several windows of the same app in one click, and read their titles at a glance.",
            Explanation = "Same as Settings → Personalization → Taskbar → Taskbar behaviors → \"Combine taskbar buttons and hide labels\" → Never.",
            MinBuild = 22631, Compatibility = "Windows 11 23H2 and newer.",
            Ops = [RegOp.DWord(Hive.HKCU, ExplorerAdv, "TaskbarGlomLevel", 2, 0)],
        },
        new()
        {
            Id = "win.navexpand", Name = "Navigation pane follows the open folder", Category = TweakCategory.Windows,
            Description = "File Explorer's left pane expands to show the folder you're in.",
            ExpectedEffect = "You can see where the current folder sits in the folder tree.",
            Explanation = "Same as File Explorer → Options → View → Navigation pane → \"Expand to open folder\".",
            Ops = [RegOp.DWord(Hive.HKCU, ExplorerAdv, "NavPaneExpandToCurrentFolder", 1, 0)],
        },
        new()
        {
            Id = "win.separateprocess", Name = "Open folder windows in a separate process", Category = TweakCategory.Windows,
            Description = "File Explorer windows run separately from the taskbar and desktop.",
            ExpectedEffect = "If a File Explorer window crashes or hangs, your taskbar and desktop keep working. Uses a little more memory.",
            Explanation = "Same as File Explorer → Options → View → \"Launch folder windows in a separate process\".",
            AppliesAfter = "Reopen File Explorer windows",
            Ops = [RegOp.DWord(Hive.HKCU, ExplorerAdv, "SeparateProcess", 1, 0)],
        },
        new()
        {
            Id = "win.restorefolders", Name = "Reopen folder windows after restarting", Category = TweakCategory.Windows,
            Description = "File Explorer windows you had open come back when you sign in.",
            ExpectedEffect = "Pick up where you left off after a restart or update.",
            Explanation = "Same as File Explorer → Options → View → \"Restore previous folder windows at logon\".",
            Ops = [RegOp.DWord(Hive.HKCU, ExplorerAdv, "PersistBrowsers", 1, 0)],
        },
        new()
        {
            Id = "vfx.signinblur", Name = "Clear sign-in screen background", Category = TweakCategory.VisualEffects,
            Description = "The sign-in screen shows your lock-screen picture sharp instead of blurred.",
            ExpectedEffect = "A crisper sign-in screen. Purely cosmetic.",
            Explanation = "Sets the documented policy \"Show clear logon background\" (DisableAcrylicBackgroundOnLogon=1).",
            RequiresAdmin = true,
            Ops = [RegOp.DWord(Hive.HKLM, @"SOFTWARE\Policies\Microsoft\Windows\System", "DisableAcrylicBackgroundOnLogon", 1, null)],
        },
        new()
        {
            Id = "net.mapsupdate", Name = "Don't auto-update offline maps", Category = TweakCategory.Network,
            Description = "Windows stops downloading map updates in the background.",
            ExpectedEffect = "No surprise map downloads using bandwidth or disk. Only matters if you downloaded offline maps.",
            Explanation = "Same as Settings → Apps → Offline maps → Map updates → \"Update automatically when plugged in and on Wi-Fi\" off.",
            RequiresAdmin = true,
            Ops = [RegOp.DWord(Hive.HKLM, @"SYSTEM\Maps", "AutoUpdateEnabled", 0, 1)],
        },

        // ───────────────────────────── Added in 2.6
        new()
        {
            Id = "win.folderdiscovery", Name = "Stop File Explorer guessing folder types", Category = TweakCategory.Windows,
            Description = "Explorer stops scanning a folder's files to decide whether to show it as Pictures, Music or Videos.",
            ExpectedEffect = "Big folders like Downloads open faster and keep the same layout instead of switching to a photo or music view. Folders you set a type for yourself keep it.",
            Explanation = "Sets FolderType=NotSpecified on Explorer's AllFolders template. Without it, Explorer reads the files in each new folder to pick a template (automatic folder type discovery), which can make large folders slow to open. Turning this off deletes the value.",
            AppliesAfter = "Explorer restart",
            Ops = [RegOp.Str(Hive.HKCU, @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\Bags\AllFolders\Shell", "FolderType", "NotSpecified", null)],
        },
        new()
        {
            Id = "startup.chromebg", Name = "Stop Google Chrome running in the background", Category = TweakCategory.Startup,
            Description = "Chrome closes fully when you close its last window instead of staying in the system tray.",
            ExpectedEffect = "Frees the memory Chrome and its extensions use after you close it. Chrome apps and extensions can't send notifications while Chrome is closed.",
            Explanation = "Sets Google's documented Chrome policy BackgroundModeEnabled=0, the same as turning off Settings → System → \"Continue running background apps when Google Chrome is closed\" but in a way Chrome can't turn back on. Chrome shows \"Managed by your organization\" while a policy is set.",
            RequiresAdmin = true,
            SupportCheck = () => AppInstalled("chrome.exe") ? null : "Google Chrome isn't installed.",
            Ops = [RegOp.DWord(Hive.HKLM, @"SOFTWARE\Policies\Google\Chrome", "BackgroundModeEnabled", 0, null)],
        },
        new()
        {
            Id = "win.edgeextras", Name = "Turn off Edge's shopping assistant and sidebar", Category = TweakCategory.Windows,
            Description = "Edge stops popping up coupons and price comparisons on shopping sites, and hides the sidebar on the right.",
            ExpectedEffect = "Fewer pop-ups and a less cluttered Edge. Edge no longer sends the shopping pages you visit to Microsoft to look for deals.",
            Explanation = "Sets Microsoft's documented Edge policies EdgeShoppingAssistantEnabled=0 and HubsSidebarEnabled=0. Edge shows \"Your browser is managed by your organization\" while these policies are set.",
            RequiresAdmin = true, AppliesAfter = "Restart Edge",
            Ops =
            [
                RegOp.DWord(Hive.HKLM, @"SOFTWARE\Policies\Microsoft\Edge", "EdgeShoppingAssistantEnabled", 0, null),
                RegOp.DWord(Hive.HKLM, @"SOFTWARE\Policies\Microsoft\Edge", "HubsSidebarEnabled", 0, null),
            ],
        },
        new()
        {
            Id = "privacy.apptelemetry", Name = "Turn off app usage telemetry and inventory", Category = TweakCategory.Privacy,
            Description = "Windows stops tracking how you use apps and stops sending a list of your installed apps and drivers to Microsoft.",
            ExpectedEffect = "Less data about your apps leaves your PC, and two background collectors stop running. Compatibility fixes for old apps keep working.",
            Explanation = "Sets two documented Group Policy settings: \"Turn off Application Telemetry\" (AITEnable=0) and \"Turn off Inventory Collector\" (DisableInventory=1). Neither touches Windows Update, Defender or any security feature.",
            Risk = Risk.Moderate, RequiresAdmin = true,
            Ops =
            [
                RegOp.DWord(Hive.HKLM, @"SOFTWARE\Policies\Microsoft\Windows\AppCompat", "AITEnable", 0, null),
                RegOp.DWord(Hive.HKLM, @"SOFTWARE\Policies\Microsoft\Windows\AppCompat", "DisableInventory", 1, null),
            ],
        },
        new()
        {
            Id = "privacy.pwshtelemetry", Name = "Turn off PowerShell 7 telemetry", Category = TweakCategory.Privacy,
            Description = "PowerShell 7 stops sending usage data to Microsoft each time it starts.",
            ExpectedEffect = "No PowerShell usage data leaves your PC. PowerShell works exactly the same.",
            Explanation = "Sets the system environment variable POWERSHELL_TELEMETRY_OPTOUT=1, the opt-out Microsoft documents for PowerShell 7. Windows PowerShell 5.1 sends no telemetry and isn't affected. PowerShell windows that are already open keep their old setting until you reopen them.",
            RequiresAdmin = true,
            SupportCheck = () => PwshInstalled() ? null : "PowerShell 7 isn't installed.",
            AfterChange = _ => Win32.BroadcastSettingChange("Environment"),
            Ops = [RegOp.Str(Hive.HKLM, @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment", "POWERSHELL_TELEMETRY_OPTOUT", "1", null)],
        },
        new()
        {
            Id = "win.bsoddetails", Name = "Show technical details on blue screens", Category = TweakCategory.Windows,
            Description = "If Windows crashes, the blue (or black) error screen also shows the four technical parameters of the stop code.",
            ExpectedEffect = "When a crash happens, you can photograph the details a forum or support person needs to find the cause. It doesn't change how often crashes happen.",
            Explanation = "Sets DisplayParameters=1 under CrashControl, the setting Microsoft documents for showing bug check parameters on the stop screen.",
            RequiresAdmin = true, AppliesAfter = "Restart",
            Ops = [RegOp.DWord(Hive.HKLM, @"SYSTEM\CurrentControlSet\Control\CrashControl", "DisplayParameters", 1, null)],
        },

        // ───────────────────────────── Laptops (only offered on PCs with a battery)
        new()
        {
            Id = "win.batterypercent", Name = "Show battery percentage on the taskbar", Category = TweakCategory.Windows,
            Description = "The battery icon next to the clock also shows the exact charge, like 64%.",
            ExpectedEffect = "You see how much battery is left at a glance instead of hovering over the icon. Cosmetic.",
            Explanation = "Same as Settings → System → Power & battery → \"Battery percentage\" (IsBatteryPercentageEnabled=1), added to Windows 11 in 2025.",
            AppliesAfter = "Explorer restart", MinBuild = 26100,
            Compatibility = "Windows 11 24H2 with the mid-2025 updates, or newer. Laptops and tablets only.",
            SupportCheck = () => PowerCaps.HasBattery ? null : "This PC has no battery.",
            Ops = [RegOp.DWord(Hive.HKCU, ExplorerAdv, "IsBatteryPercentageEnabled", 1, 0)],
        },
        new()
        {
            Id = "net.standbybattery", Name = "Go offline while asleep on battery", Category = TweakCategory.Power,
            Description = "When the laptop sleeps on battery, it disconnects from the network instead of staying online in the background.",
            ExpectedEffect = "Less battery lost overnight, and the laptop is less likely to wake up warm in a bag. Mail, chat and updates don't sync while it sleeps on battery; they catch up within seconds of opening the lid. Plugged in, nothing changes.",
            Explanation = "Laptops with Modern Standby (S0 sleep) stay connected while asleep by default. This sets the documented Group Policy \"Allow network connectivity during connected-standby (on battery)\" to Disabled (DCSettingIndex=0).",
            RequiresAdmin = true,
            Compatibility = "Windows 10 and 11 laptops that use Modern Standby.",
            SupportCheck = () => !PowerCaps.HasBattery ? "This PC has no battery." : !PowerCaps.ModernStandby ? "This PC uses classic sleep (S3), which already turns the network off while asleep." : null,
            Ops = [RegOp.DWord(Hive.HKLM, @"SOFTWARE\Policies\Microsoft\Power\PowerSettings\f15576e8-98b7-4186-b944-eafa664402d9", "DCSettingIndex", 0, null)],
        },

        // ───────────────────────────── Performance (2.6)
        new()
        {
            Id = "cpu.fullspeed", Name = "Remove CPU speed caps when plugged in", Category = TweakCategory.Power,
            Description = "Makes sure the active power plan lets the processor reach 100% and use turbo boost on AC power.",
            ExpectedEffect = "If a power plan, an OEM tool or a \"lower your temps\" trick capped the CPU (maximum processor state below 100%, or boost turned off), games and apps get their full clock speed back. That cap often costs 20–40% of CPU performance. If nothing was capped, this changes nothing and shows as already on.",
            Explanation = "Checks two documented processor settings on the active plan for plugged-in use: \"Maximum processor state\" (PROCTHROTTLEMAX) is raised to 100%, and \"Processor performance boost mode\" (PERFBOOSTMODE), only if it is Disabled, is set to Aggressive, the Windows default. Turning this off restores the previous values, so a cap you set on purpose (to keep a laptop cool, say) comes back.",
            Risk = Risk.Moderate, Compatibility = "Windows 10 and 11. Battery behaviour is unchanged.",
            ChangesText = "Active power plan → Processor power management → Maximum processor state (plugged in) = 100%, and boost mode (plugged in) = Aggressive if it was Disabled",
            CustomState = () => CpuCaps() is ({ } max, var boost) ? max >= 100 && boost is not 0 : null,
            CustomApply = () => FullSpeedAsync(true),
            CustomRevert = () => FullSpeedAsync(false),
        },
        new()
        {
            Id = "win.widgets", Name = "Turn off Widgets", Category = TweakCategory.Performance,
            Description = "Removes the Widgets board (news, weather, stocks) and stops its background processes.",
            ExpectedEffect = "Widgets.exe, the Widgets service and the WebView2 browser processes behind them no longer run. Once started (at sign-in or the first hover over the weather button) they usually hold 100–300 MB of RAM and refresh news in the background. The taskbar weather button and Win+W go away.",
            Explanation = "Sets Microsoft's documented Group Policy \"Allow widgets\" to Disabled (AllowNewsAndInterests=0). Unlike hiding the taskbar button, this stops Widgets from running at all. Turning this off removes the policy.",
            RequiresAdmin = true, AppliesAfter = "Sign out", MinBuild = 22000, Compatibility = "Windows 11.",
            Ops = [RegOp.DWord(Hive.HKLM, @"SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests", 0, null)],
        },
        new()
        {
            Id = "perf.fth", Name = "Don't slow down apps after they crash", Category = TweakCategory.Performance,
            Description = "Turns off the Fault Tolerant Heap, which Windows applies to apps that crash repeatedly.",
            ExpectedEffect = "When an app or game crashes 3 times within an hour, Windows quietly switches it to the Fault Tolerant Heap for good, which makes its memory handling slower. With this off, crash-prone games (often modded ones) keep their normal speed. An app with a memory bug that the heap was covering for may crash more often.",
            Explanation = "Sets Enabled=0 under HKLM\\Software\\Microsoft\\FTH, the switch Microsoft's Fault Tolerant Heap documentation describes. It takes effect for every app after a restart, including ones it already applies to. Turning this off sets Enabled back to 1.",
            Risk = Risk.Moderate, RequiresAdmin = true, AppliesAfter = "Restart", Compatibility = "Windows 10 and 11.",
            Ops = [RegOp.DWord(Hive.HKLM, Fth, "Enabled", 0, 1)],
        },

        // ───────────────────────────── Mouse (2.6)
        new()
        {
            Id = "input.pointer1to1", Name = "Set pointer speed to the 1:1 notch (6 of 11)", Category = TweakCategory.Gaming,
            Description = "Puts the Windows pointer speed slider back on the middle notch, where one count from the mouse moves the cursor exactly one pixel.",
            ExpectedEffect = "Every other notch scales the mouse's movement. Faster notches skip pixels, so fine aim gets jumpy, and slower ones throw away movement. At 6 of 11 the cursor follows the sensor exactly, so change your sensitivity with the mouse's DPI instead. Affects the desktop, menus and games that use the Windows cursor; games with raw input ignore this slider.",
            Explanation = "Same as Settings → Bluetooth & devices → Mouse → Mouse pointer speed set to 10 (the 6th notch in the classic Control Panel), the Windows default. Applied immediately. Best together with \"Enhance pointer precision\" turned off. Turning this off restores your previous speed.",
            Ops = [RegOp.Str(Hive.HKCU, MouseKey, "MouseSensitivity", "10", "10")],
            AfterChange = _ => ApplyPointerSpeed(),
        },
        new()
        {
            Id = "input.mousekeys", Name = "Turn off the Mouse Keys shortcut", Category = TweakCategory.Gaming,
            Description = "Left Alt + Left Shift + Num Lock no longer turns on Mouse Keys.",
            ExpectedEffect = "No surprise prompt, and the number pad keeps working as keys instead of moving the cursor, when you hit that combination mid-game. Mouse Keys itself still works if you turn it on in Settings.",
            Explanation = "Same as Settings → Accessibility → Mouse → \"Mouse keys\" keyboard shortcut. Clears only the shortcut bit (MKF_HOTKEYACTIVE) in the Mouse Keys flags, leaving your other Mouse Keys settings as they are. Turning this off restores the previous flags.",
            AppliesAfter = "Sign out",
            ChangesText = @"HKCU\Control Panel\Accessibility\MouseKeys\Flags: shortcut bit (4) cleared",
            CustomState = () => FlagBitClear(MouseKeysKey, HotkeyActive),
            CustomApply = () => SetFlagBit("input.mousekeys", MouseKeysKey, HotkeyActive, true, "Mouse Keys shortcut"),
            CustomRevert = () => SetFlagBit("input.mousekeys", MouseKeysKey, HotkeyActive, false, "Mouse Keys shortcut"),
        },
        new()
        {
            Id = "input.touchpadoff", Name = "Turn off the touchpad when a mouse is connected", Category = TweakCategory.Gaming,
            Description = "On a laptop, the touchpad stops responding while a mouse is plugged in or paired.",
            ExpectedEffect = "Your palm or wrist brushing the touchpad can't nudge the cursor, click or scroll while you play with a mouse. Unplug the mouse and the touchpad works again.",
            Explanation = "Same as Settings → Bluetooth & devices → Touchpad → untick \"Leave touchpad on when a mouse is connected\" (LeaveOnWithMouse=0). Needs a Precision Touchpad, which nearly every Windows laptop since 2017 has.",
            AppliesAfter = "Sign out", Compatibility = "Windows 10 and 11 laptops with a Precision Touchpad.",
            SupportCheck = () => !PowerCaps.HasBattery ? "This PC has no battery, so it has no built-in touchpad." : null,
            Ops = [RegOp.DWord(Hive.HKCU, @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad", "LeaveOnWithMouse", 0, 1)],
        },
    ];

    // ───────────────────────────── Mouse helpers

    private const string MouseKey = @"Control Panel\Mouse";
    private const string MouseKeysKey = @"Control Panel\Accessibility\MouseKeys";
    private const int HotkeyActive = 0x4;          // MKF_HOTKEYACTIVE
    private const uint SpiSetMouseSpeed = 0x0071;  // SPI_SETMOUSESPEED

    /// <summary>Tells Windows the pointer speed now in the registry, so it applies without signing out.</summary>
    private static void ApplyPointerSpeed()
    {
        if (Reg.Read(Hive.HKCU, MouseKey, "MouseSensitivity") is string s && int.TryParse(s, out var v) && v is >= 1 and <= 20)
            Win32.SystemParametersInfo(SpiSetMouseSpeed, 0, (IntPtr)v, Win32.SPIF_SENDCHANGE);
    }

    /// <summary>True when the given bit is clear in an accessibility Flags string (null if unreadable).</summary>
    private static bool? FlagBitClear(string path, int bit) =>
        Reg.Read(Hive.HKCU, path, "Flags") is string s && int.TryParse(s, out var f) ? (f & bit) == 0 : null;

    /// <summary>Clears one bit in an accessibility Flags string (journaling the old value), or restores it.</summary>
    private static Task<(bool, string)> SetFlagBit(string id, string path, int bit, bool clear, string label) => Task.Run<(bool, string)>(() =>
    {
        int f = Reg.Read(Hive.HKCU, path, "Flags") is string s && int.TryParse(s, out var p) ? p : -1;
        if (clear)
        {
            if (f < 0) return (false, "Windows didn't return the current setting.");
            var snap = Reg.Capture(Hive.HKCU, path, "Flags");
            Reg.Write(Hive.HKCU, path, "Flags", (f & ~bit).ToString(), Microsoft.Win32.RegistryValueKind.String);
            Journal.Add(new ChangeRecord { Kind = ChangeKind.Tweak, Target = id + ":raw", Title = $"{label}: Flags {f} → {f & ~bit}", Detail = "Previous value recorded; turning the tweak off restores it.", Snapshots = [snap] });
            return (true, $"{label} turned off. Takes effect after you sign out.");
        }
        var rec = Journal.All.FirstOrDefault(r => r.Target == id + ":raw" && !r.RolledBack);
        if (rec is not null) { foreach (var sn in rec.Snapshots) Reg.Restore(sn); Journal.MarkRolledBack(rec); }
        else if (f >= 0) Reg.Write(Hive.HKCU, path, "Flags", (f | bit).ToString(), Microsoft.Win32.RegistryValueKind.String);
        else return (false, "Windows didn't return the current setting.");
        return (true, $"{label} restored. Takes effect after you sign out.");
    });

    // ───────────────────────────── CPU speed caps

    private const string ProcThrottleMax = "bc5038f7-23e0-4960-96da-33abaf5935ec";   // Maximum processor state
    private const string PerfBoostMode = "be337238-0d82-4146-a960-4f3749d470c7";     // Processor performance boost mode
    public const string Fth = @"SOFTWARE\Microsoft\FTH";

    /// <summary>The active plan's plugged-in maximum processor state (%) and boost mode (0 = Disabled), or nulls if unreadable.</summary>
    public static (uint? MaxState, uint? BoostMode) CpuCaps() => (ReadAc(SubProcessor, ProcThrottleMax), ReadAc(SubProcessor, PerfBoostMode));

    /// <summary>Lifts only the caps that are actually set, and on revert restores only what VYTRIX changed.</summary>
    private static async Task<(bool, string)> FullSpeedAsync(bool on)
    {
        var done = new List<string>();
        foreach (var (key, setting, target, label) in new[]
        {
            ("cpu.fullspeed.max", ProcThrottleMax, 100u, "Maximum processor state (plugged in)"),
            ("cpu.fullspeed.boost", PerfBoostMode, 2u, "Processor boost mode (plugged in)"),
        })
        {
            bool needed = on
                ? ReadAc(SubProcessor, setting) is { } v && (setting == ProcThrottleMax ? v < 100 : v == 0)
                : Journal.All.Any(r => r.Target == key + ":raw" && !r.RolledBack);
            if (!needed) continue;
            var (ok, msg) = await SetAcPower(key, SubProcessor, setting, target, on, target, label);
            if (!ok) return (false, msg);
            done.Add(msg);
        }
        if (done.Count == 0) return (true, on ? "Nothing was capped: the CPU can already run at full speed when plugged in." : "Nothing to restore: VYTRIX hadn't changed these settings.");
        return (true, string.Join(" ", done));
    }

    private const string AppPaths = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\";

    /// <summary>True when an app registers itself under App Paths (how Win+R finds it), for this user or the machine.</summary>
    private static bool AppInstalled(string exe) => Reg.KeyExists(Hive.HKLM, AppPaths + exe) || Reg.KeyExists(Hive.HKCU, AppPaths + exe);

    private static bool PwshInstalled()
    {
        if (AppInstalled("pwsh.exe")) return true;
        try
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell");
            if (Directory.Exists(root) && Directory.EnumerateFiles(root, "pwsh.exe", SearchOption.AllDirectories).Any()) return true;
        }
        catch (Exception) { }
        return File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\pwsh.exe"));
    }
}

public static partial class TweakCatalog
{
    private static readonly Lazy<HashSet<string>> NewIds = new(() => BuildMore().Concat(BuildNetwork()).Select(t => t.Id).ToHashSet());

    /// <summary>True for tweaks added in VYTRIX 2 (shown with a "New" badge and under "New in VYTRIX 2").</summary>
    public static bool IsNew(Tweak t) => NewIds.Value.Contains(t.Id);
}

/// <summary>What the firmware reports about power (GetPwrCapabilities): a real battery, and Modern Standby (S0 sleep).</summary>
public static class PowerCaps
{
    // SYSTEM_POWER_CAPABILITIES byte offsets: AoAc = 20, SystemBatteriesPresent = 30, BatteriesAreShortTerm = 31 (a UPS).
    private static readonly Lazy<byte[]?> Caps = new(() =>
    {
        try { var b = new byte[256]; return GetPwrCapabilities(b) ? b : null; }
        catch (Exception) { return null; }
    });

    public static bool HasBattery => Caps.Value is { } b && b[30] != 0 && b[31] == 0;
    public static bool ModernStandby => Caps.Value is { } b && b[20] != 0;

    /// <summary>True on mains power (or when Windows can't say). ACLineStatus: 0 = battery, 1 = mains, 255 = unknown.</summary>
    public static bool OnAc
    {
        get
        {
            var s = new byte[12];   // SYSTEM_POWER_STATUS
            return !GetSystemPowerStatus(s) || s[0] != 0;
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus([System.Runtime.InteropServices.Out] byte[] status);

    [System.Runtime.InteropServices.DllImport("powrprof.dll")]
    private static extern bool GetPwrCapabilities([System.Runtime.InteropServices.Out] byte[] caps);
}
