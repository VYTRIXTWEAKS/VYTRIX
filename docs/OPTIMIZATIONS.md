# VYTRIX optimization reference

The Tweak Library has 107 tweaks, organised by the part of your PC they act on. Every tweak is a documented Windows setting: a Settings app toggle, a Group Policy, a documented registry value or a power-plan setting. Each entry lists the exact change, its real effect and its risk. All of them can be reversed: turning a tweak off restores the value recorded before VYTRIX changed it.

This file is generated from the app's catalogue (`VYTRIX.exe --dump-tweak-docs docs\OPTIMIZATIONS.md`). Tweaks marked *(new in 2.0)* were added in version 2.0.

**Risk levels:**
- **Low:** a user preference; no effect on stability.
- **Moderate:** a system behaviour change with trade-offs (power, heat, compatibility, privacy features).
- **Advanced:** changes low-level system behaviour; useful in specific situations, explained in full before it's applied.

**Never touched:** Microsoft Defender, Windows Firewall and Windows Update. A test enforces this.

## CPU
| Tweak | Change | Real effect | Risk |
|---|---|---|---|
| Game Mode | `HKCU\Software\Microsoft\GameBar\AutoGameModeEnabled = 1 (on) / 0 (off)` | Fewer background interruptions (Windows Update installs and driver installs pause; notifications are reduced) while a game is focused. | Low |
| Disable power throttling | `HKLM\SYSTEM\CurrentControlSet\Control\Power\PowerThrottling\PowerThrottlingOff = 1 (admin, restart, Windows 10 1709+ / Windows 11. Most noticeable on laptops and hybrid CPUs)` | Background renders, compiles and encodes keep full CPU speed when their window isn't focused. Increases power draw — not recommended on battery. | Moderate |
| Keep all CPU cores unparked when plugged in *(new in 2.0)* | `Active power plan → Processor power management → Core parking min cores (plugged in) = 100%` | Threads don't wait for a parked core to wake, which can smooth out stutter in some games. Slightly higher idle power and heat. | Moderate |
| Keep CPU clocks up when plugged in | `Active power plan → Processor power management → Minimum processor state (plugged in) = 100%; (powrprof: PowerWriteACValueIndex SUB_PROCESSOR/PROCTHROTTLEMIN, then re-applies the plan)` | The CPU doesn't drop to its lowest clock between bursts of work, removing clock ramp-up delay. Raises idle power draw and temperature. Little difference on CPUs with fast hardware P-states (Ryzen CPPC, Intel Speed Shift). | Moderate |
| Prefer CPU performance over energy saving (plugged in) *(new in 2.0)* | `Active power plan → Processor power management → Energy performance preference (plugged in) = 0%` | The CPU ramps up to full clocks faster when a game or app needs it. Higher power use and temperatures. | Moderate |
| Honour high timer resolution for every app *(new in 2.0)* | `HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\kernel\GlobalTimerResolutionRequests = 1 (admin, restart, Windows 11 only)` | Can make frame pacing more even in games that rely on another process (like a frame limiter) to raise timer resolution. Slightly higher power use. | Advanced |

## GPU
| Tweak | Change | Real effect | Risk |
|---|---|---|---|
| Auto HDR for games *(new in 2.0)* | `AutoHDREnable=1 in HKCU\Software\Microsoft\DirectX\UserGpuPreferences\DirectXUserGlobalSettings (other entries kept) (Windows 11 with an HDR-capable display and HDR on)` | Brighter highlights and richer colour in older games on an HDR display. No effect without an HDR display with HDR turned on. | Low |
| Optimizations for windowed games | `SwapEffectUpgradeEnable=1 in HKCU\Software\Microsoft\DirectX\UserGpuPreferences\DirectXUserGlobalSettings (other entries kept) (Windows 11 only)` | Lower latency in borderless/windowed mode and support for Auto HDR and VRR in older DirectX games. | Low |
| Turn off background game recording | `HKCU\Software\Microsoft\Windows\CurrentVersion\GameDVR\HistoricalCaptureEnabled = 0` | Frees the GPU video encoder and some disk writes during games. Manual captures (Win+Alt+R, screenshots) keep working. | Low |
| Variable refresh rate for windowed games | `VRROptimizeEnable=1 in HKCU\Software\Microsoft\DirectX\UserGpuPreferences\DirectXUserGlobalSettings (other entries kept) (Windows 10 1903+ / Windows 11, WDDM 2.6+ driver, VRR-capable display)` | Smoother motion without tearing in those games on a VRR-capable display. No effect if your monitor doesn't support VRR. | Low |
| Hardware-accelerated GPU scheduling | `HKLM\SYSTEM\CurrentControlSet\Control\GraphicsDrivers\HwSchMode = 2 (admin, restart, Windows 10 2004+ / Windows 11 with a supporting driver (NVIDIA GTX 10-series+, AMD RX 5000+, recent Intel))` | Can slightly reduce CPU overhead and input latency in GPU-bound games. Required for DLSS Frame Generation on NVIDIA RTX 40/50 GPUs. | Moderate |
| Turn off PCI Express link power saving when plugged in | `Active power plan → PCI Express → Link State Power Management (plugged in) = Off` | Can remove small wake-up delays and rare stutters on some systems. Raises idle power use a little; most modern PCs won't notice a difference. | Moderate |
| Give the GPU longer before Windows resets it *(new in 2.0)* | `HKLM\SYSTEM\CurrentControlSet\Control\GraphicsDrivers\TdrDelay = 8 (admin, restart)` | Heavy renders, AI tools and shader compiles are less likely to crash with "display driver stopped responding and has recovered". A truly hung GPU takes longer to recover. | Advanced |

## Memory
No tweaks, by design. Windows already uses spare RAM as a cache and frees it instantly; "RAM cleaners" and similar tricks make things slower. The Memory page shows what is really using your RAM.

## Storage
| Tweak | Change | Real effect | Risk |
|---|---|---|---|
| Allow long file paths | `HKLM\SYSTEM\CurrentControlSet\Control\FileSystem\LongPathsEnabled = 1 (admin, Windows 10 1607+ / Windows 11)` | Fixes "path too long" errors with deep game mod folders, Node.js, Git and similar tools. | Low |
| Never turn off hard disks when plugged in | `Active power plan → Hard disk → Turn off hard disk after (plugged in) = Never` | No several-second pause while a sleeping hard drive spins back up. No effect on SSDs. | Low |
| Show icons instead of thumbnails | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\IconsOnly = 1` | Folders full of photos or videos open faster, especially on hard drives and network shares. You lose the previews. | Low |
| Turn on Storage Sense | `HKCU\Software\Microsoft\Windows\CurrentVersion\StorageSense\Parameters\StoragePolicy\01 = 1 (Windows 10 1809+ / Windows 11)` | Keeps free space available without manual cleanup. What gets cleaned (temp files, Recycle Bin and Downloads age limits) follows the rules shown in Settings → System → Storage → Storage Sense. | Low |
| Disable hibernation | `powercfg /hibernate off   (revert: powercfg /hibernate on) (admin)` | Frees disk space equal to roughly 40% of your RAM. Also disables Fast Startup. Not recommended on laptops that rely on hibernate. | Moderate |

## Network
| Tweak | Change | Real effect | Risk |
|---|---|---|---|
| Delivery Optimization: local network only | `HKLM\SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization\DODownloadMode = 1 (admin)` | Stops your upload bandwidth being used to send updates to strangers. It does not change your ping. | Low |
| Don't auto-update offline maps *(new in 2.0)* | `HKLM\SYSTEM\Maps\AutoUpdateEnabled = 0 (admin)` | No surprise map downloads using bandwidth or disk. Only matters if you downloaded offline maps. | Low |
| Turn off LLMNR name lookups *(new in 2.0)* | `HKLM\SOFTWARE\Policies\Microsoft\Windows NT\DNSClient\EnableMulticast = 0 (admin)` | Less local broadcast chatter, and it closes a common way attackers on public Wi-Fi capture sign-in hashes. Local names that only LLMNR could resolve stop working. | Moderate |

## Input
| Tweak | Change | Real effect | Risk |
|---|---|---|---|
| Controller Xbox button doesn't open Game Bar | `HKCU\Software\Microsoft\GameBar\UseNexusForGameBarEnabled = 0` | No overlay popping up when you press the guide button in games or Steam Big Picture. Win+G still opens Game Bar. | Low |
| Disable "Enhance pointer precision" | `HKCU\Control Panel\Mouse\MouseSpeed = 0; HKCU\Control Panel\Mouse\MouseThreshold1 = 0; HKCU\Control Panel\Mouse\MouseThreshold2 = 0` | Consistent, predictable aim. This is about consistency, not FPS. | Low |
| Faster hover pop-ups *(new in 2.0)* | `HKCU\Control Panel\Mouse\MouseHoverTime = 150 (sign out)` | Tooltips and other hover pop-ups appear after 150 ms instead of 400 ms. | Low |
| Keep USB devices awake when plugged in | `Active power plan → USB settings → USB selective suspend (plugged in) = Disabled` | Can fix mice, headsets, controllers and USB audio cutting out or lagging after a moment idle. Slightly higher idle power use. | Low |
| Num Lock on when you sign in *(new in 2.0)* | `HKCU\Control Panel\Keyboard\InitialKeyboardIndicators = 2 (sign out)` | The number pad types numbers straight away, without pressing Num Lock first. | Low |
| Shorter key repeat delay | `HKCU\Control Panel\Keyboard\KeyboardDelay = 0` | Faster held-key repeat in text and menus. Games that read keys directly are unaffected. | Low |
| Turn off Alt+Shift language switching *(new in 2.0)* | `HKCU\Keyboard Layout\Toggle\Hotkey = 3; HKCU\Keyboard Layout\Toggle\Language Hotkey = 3; HKCU\Keyboard Layout\Toggle\Layout Hotkey = 3 (sign out)` | Holding Shift and Alt in games doesn't flip your keyboard to another layout. Win+Space still switches. | Low |
| Turn off the Filter Keys shortcut | `HKCU\Control Panel\Accessibility\Keyboard Response\Flags = 122 (sign out)` | No pop-up when you hold Shift to sprint or crouch. Filter Keys itself still works if you turn it on in Settings. | Low |
| Turn off the Narrator shortcut *(new in 2.0)* | `HKCU\Software\Microsoft\Narrator\NoRoam\WinEnterLaunchEnabled = 0` | No surprise screen reader talking over your game after an accidental key combo. Narrator still starts from Settings. | Low |
| Turn off the Sticky Keys shortcut | `HKCU\Control Panel\Accessibility\StickyKeys\Flags = 506 (sign out)` | No more pop-up stealing focus from your game when you tap Shift repeatedly. Sticky Keys itself still works if you turn it on in Settings. | Low |
| Turn off the Toggle Keys shortcut | `HKCU\Control Panel\Accessibility\ToggleKeys\Flags = 58 (sign out)` | No surprise prompt or beeps from holding Num Lock. Toggle Keys itself still works if you turn it on in Settings. | Low |

## Display & visuals
| Tweak | Change | Real effect | Risk |
|---|---|---|---|
| Always show scrollbars *(new in 2.0)* | `HKCU\Control Panel\Accessibility\DynamicScrollbars = 0` | You can always see where you are in a page and grab the scrollbar straight away. | Low |
| Clear sign-in screen background *(new in 2.0)* | `HKLM\SOFTWARE\Policies\Microsoft\Windows\System\DisableAcrylicBackgroundOnLogon = 1 (admin)` | A crisper sign-in screen. Purely cosmetic. | Low |
| Dark mode for Windows and apps *(new in 2.0)* | `HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\AppsUseLightTheme = 0; HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\SystemUsesLightTheme = 0` | Darker taskbar, Start, Settings, File Explorer and supported apps. Easier on the eyes at night. | Low |
| Don't show window contents while dragging | `HKCU\Control Panel\Desktop\DragFullWindows = 0` | Less redrawing while dragging windows. Mostly helps older or integrated GPUs; cosmetic on gaming PCs. | Low |
| Don't suggest windows after snapping *(new in 2.0)* | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\SnapAssist = 0` | Snapping is instant and doesn't take over the screen. Snap itself keeps working. | Low |
| Faster menu display | `HKCU\Control Panel\Desktop\MenuShowDelay = 100` | Menus feel snappier. Purely a UI responsiveness change. | Low |
| Full-quality desktop wallpaper *(new in 2.0)* | `HKCU\Control Panel\Desktop\JPEGImportQuality = 100 (set the wallpaper again)` | Sharper wallpaper without compression blocks, especially on large or high-resolution screens. | Low |
| No snap bar when dragging windows to the top *(new in 2.0)* | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\EnableSnapBar = 0 (Windows 11 22H2 and newer)` | Moving windows around doesn't trigger the snap bar by accident. | Low |
| No snap layouts on the maximize button *(new in 2.0)* | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\EnableSnapAssistFlyout = 0 (Windows 11 only)` | No pop-up when you aim for maximize. Win+Z still opens snap layouts. | Low |
| Turn off desktop icon label shadows | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\ListviewShadow = 0 (explorer restart)` | Crisper icon labels and a tiny bit less drawing. Cosmetic. | Low |
| Turn off Peek | `HKCU\Software\Microsoft\Windows\DWM\EnableAeroPeek = 0 (sign out)` | No accidental desktop previews when your mouse touches the corner mid-game. Clicking the corner still shows the desktop. | Low |
| Turn off taskbar animations | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\TaskbarAnimations = 0 (explorer restart)` | Slightly snappier taskbar. Cosmetic. | Low |
| Turn off translucent selection rectangle | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\ListviewAlphaSelect = 0 (explorer restart)` | Slightly lighter drawing when selecting many files. Cosmetic. | Low |
| Turn off transparency effects | `HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\EnableTransparency = 0` | Slightly less GPU composition work. Most noticeable on integrated graphics. | Low |
| Turn off window minimise/maximise animation | `HKCU\Control Panel\Desktop\WindowMetrics\MinAnimate = 0` | Window actions feel instant. Purely cosmetic responsiveness. | Low |

## Windows & startup
| Tweak | Change | Real effect | Risk |
|---|---|---|---|
| Add "End task" to taskbar right-click | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\TaskbarDeveloperSettings\TaskbarEndTask = 1 (Windows 11 23H2 and newer)` | Close a frozen game or app in two clicks, without opening Task Manager. | Low |
| Align the taskbar to the left *(new in 2.0)* | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\TaskbarAl = 0 (Windows 11 only)` | Start is always in the bottom-left corner, where muscle memory expects it. | Low |
| Always show copy details *(new in 2.0)* | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\OperationStatusManager\EnthusiastMode = 1` | See transfer speed and what's being copied without clicking More details each time. | Low |
| Block background Store apps | `HKCU\Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications\GlobalUserDisabled = 1` | Fewer background processes and wake-ups. Store apps (Mail, Weather, etc.) won't refresh live tiles or notifications until opened. | Low |
| Classic right-click menu | `HKCU\Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32\(Default) =  (explorer restart, Windows 11 only)` | One click less for shell extensions such as 7-Zip, Git or antivirus scans. | Low |
| Compact view in File Explorer *(new in 2.0)* | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\UseCompactMode = 1 (reopen file explorer windows, Windows 11 only)` | More files fit on screen without scrolling. | Low |
| Detailed status messages at startup and shutdown *(new in 2.0)* | `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\VerboseStatus = 1 (admin)` | When startup or shutdown is slow, you can see what it's waiting for. | Low |
| Disable Fast Startup | `HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Power\HiberbootEnabled = 0 (admin)` | Fixes problems with drivers, dual-boot and "uptime never resets". Cold boot may be a few seconds slower. | Low |
| Don't reopen apps after restarting | `HKCU\Software\Microsoft\Windows NT\CurrentVersion\Winlogon\RestartApps = 0` | A cleaner, quicker start after updates and restarts; open only what you need. | Low |
| Don't show recent and frequent items in Quick Access *(new in 2.0)* | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\ShowRecent = 0; HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\ShowFrequent = 0` | A cleaner File Explorer home, and your recent activity isn't on display. Pinned folders stay. | Low |
| Don't show recent files in Start and Jump Lists *(new in 2.0)* | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\Start_TrackDocs = 0` | Someone glancing at your screen doesn't see what you've been working on. Recent-file shortcuts go away. | Low |
| Hide taskbar badges *(new in 2.0)* | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\TaskbarBadges = 0 (Windows 11 only)` | A calmer taskbar without red counters on chat and mail apps. | Low |
| Hide the Task View button | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\ShowTaskViewButton = 0` | A tidier taskbar. Win+Tab still opens Task View. | Low |
| Hide the taskbar search box *(new in 2.0)* | `HKCU\Software\Microsoft\Windows\CurrentVersion\Search\SearchboxTaskbarMode = 0` | More room on the taskbar. Press the Windows key and start typing to search, exactly as before. | Low |
| Navigation pane follows the open folder *(new in 2.0)* | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\NavPaneExpandToCurrentFolder = 1` | You can see where the current folder sits in the folder tree. | Low |
| Never combine taskbar buttons *(new in 2.0)* | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\TaskbarGlomLevel = 2 (Windows 11 23H2 and newer)` | Switch between several windows of the same app in one click, and read their titles at a glance. | Low |
| No "finish setting up your device" reminders *(new in 2.0)* | `HKCU\Software\Microsoft\Windows\CurrentVersion\UserProfileEngagement\ScoobeSystemSettingEnabled = 0` | No more "Let's finish setting up your device" screens offering OneDrive, Microsoft 365 or Phone Link. | Low |
| No account notifications in Start *(new in 2.0)* | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\Start_AccountNotifications = 0 (Windows 11 22H2 and newer)` | No account badge or reminders on your Start profile picture. | Low |
| No OneDrive and Microsoft 365 notices in File Explorer *(new in 2.0)* | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\ShowSyncProviderNotifications = 0` | No "Back up your files" or Microsoft 365 banners at the top of File Explorer. | Low |
| No suggestion notifications *(new in 2.0)* | `HKCU\Software\Microsoft\Windows\CurrentVersion\Notifications\Settings\Windows.SystemToast.Suggested\Enabled = 0` | Fewer pop-ups that aren't from apps you use. | Low |
| No welcome screen after updates *(new in 2.0)* | `HKCU\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager\SubscribedContent-310093Enabled = 0` | You go straight to your desktop after an update. | Low |
| Open File Explorer to This PC | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\LaunchTo = 1` | Drives are one click away, and Explorer doesn't have to load recent files and cloud items on open. | Low |
| Open folder windows in a separate process *(new in 2.0)* | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\SeparateProcess = 1 (reopen file explorer windows)` | If a File Explorer window crashes or hangs, your taskbar and desktop keep working. Uses a little more memory. | Low |
| Remove startup app delay | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Serialize\StartupDelayInMSec = 0` | Startup programs appear sooner. Trade-off: sign-in can feel busier if you have many startup apps — trim them in Startup first. | Low |
| Remove web results from Start search | `HKCU\Software\Policies\Microsoft\Windows\Explorer\DisableSearchBoxSuggestions = 1 (sign out or explorer restart)` | Faster, less cluttered Start search with no queries sent to Bing. | Low |
| Reopen folder windows after restarting *(new in 2.0)* | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\PersistBrowsers = 1` | Pick up where you left off after a restart or update. | Low |
| Show file extensions | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\HideFileExt = 0` | Easier to recognise file types and spot disguised files like invoice.pdf.exe. A safety improvement. | Low |
| Show hidden files and folders | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\Hidden = 1` | Easier to find game saves, configs and mod folders. Protected operating system files stay hidden. | Low |
| Show seconds in the taskbar clock *(new in 2.0)* | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\ShowSecondsInSystemClock = 1` | Handy for timing things. Uses slightly more power because the clock redraws every second. | Low |
| Show the full path in File Explorer's title *(new in 2.0)* | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\CabinetState\FullPath = 1 (reopen file explorer windows)` | You always know exactly which folder you're in, for example two "Downloads" folders on different drives. | Low |
| Start menu: more pins *(new in 2.0)* | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\Start_Layout = 1 (Windows 11 22H2 and newer)` | An extra row of pinned apps in Start. | Low |
| Stop Microsoft Edge running in the background *(new in 2.0)* | `HKLM\SOFTWARE\Policies\Microsoft\Edge\StartupBoostEnabled = 0; HKLM\SOFTWARE\Policies\Microsoft\Edge\BackgroundModeEnabled = 0 (admin, restart)` | Frees memory and a little startup time when you don't use Edge. Edge opens a moment slower the first time. | Low |
| Stop taskbar icons flashing *(new in 2.0)* | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\TaskbarFlashing = 0 (Windows 11 22H2 and newer)` | No orange flashing on the taskbar while you're in a game or watching something. | Low |
| Turn off AutoPlay | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\AutoplayHandlers\DisableAutoplay = 1` | No pop-ups interrupting you, and media can't start an action automatically. Open drives yourself from File Explorer. | Low |
| Turn off lock screen tips and fun facts | `HKCU\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager\RotatingLockScreenOverlayEnabled = 0; HKCU\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager\SubscribedContent-338387Enabled = 0` | A clean lock screen. Your chosen picture or slideshow stays. | Low |
| Turn off Start menu recommendations | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\Start_IrisRecommendations = 0 (Windows 11 22H2 and newer)` | A less cluttered Start menu with fewer promotions. Your recent files setting is separate. | Low |
| Turn off tips and suggestions | `HKCU\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager\SubscribedContent-338389Enabled = 0; HKCU\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager\SystemPaneSuggestionsEnabled = 0; HKCU\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager\SilentInstalledAppsEnabled = 0` | Fewer promotional notifications and no automatically suggested app installs. | Low |
| Turn on clipboard history (Win+V) *(new in 2.0)* | `HKCU\Software\Microsoft\Clipboard\EnableClipboardHistory = 1` | Paste something you copied a few minutes ago. History stays on this PC unless you also turn on cloud sync. | Low |
| Close frozen apps automatically at shutdown *(new in 2.0)* | `HKCU\Control Panel\Desktop\AutoEndTasks = 1 (sign out)` | Shutdown and restart don't get stuck. Unsaved work in an app that's still open is lost, so save first. | Moderate |

## Privacy
| Tweak | Change | Real effect | Risk |
|---|---|---|---|
| Disable activity history | `HKLM\SOFTWARE\Policies\Microsoft\Windows\System\PublishUserActivities = 0; HKLM\SOFTWARE\Policies\Microsoft\Windows\System\UploadUserActivities = 0 (admin)` | Less local tracking and no activity upload to your Microsoft account. | Low |
| Don't include cloud content in search | `HKCU\Software\Microsoft\Windows\CurrentVersion\SearchSettings\IsMSACloudSearchEnabled = 0; HKCU\Software\Microsoft\Windows\CurrentVersion\SearchSettings\IsAADCloudSearchEnabled = 0` | Search shows only what's on this PC, and doesn't query your OneDrive, Outlook or Bing account history. | Low |
| Don't let apps listen for voice keywords *(new in 2.0)* | `HKCU\Software\Microsoft\Speech_OneCore\Settings\VoiceActivation\UserPreferenceForAllApps\AgentActivationEnabled = 0` | No app keeps your microphone open for voice activation. Push-to-talk and normal mic use are unaffected. | Low |
| Don't let apps read other apps' diagnostics *(new in 2.0)* | `HKCU\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\appDiagnostics\Value = Deny` | Store apps can't list what else you have running. | Low |
| Don't let apps use your location *(new in 2.0)* | `HKCU\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location\Value = Deny` | Weather, Maps and other apps stop using your location; you can type a place instead. Find my device isn't affected. | Low |
| Don't share your language list with websites | `HKCU\Control Panel\International\User Profile\HttpAcceptLanguageOptOut = 1` | One less detail websites can use to identify you. Sites use your browser's language setting instead. | Low |
| Don't track app launches | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\Start_TrackProgs = 0` | Less local tracking. Start no longer shows a "most used" list. | Low |
| Hide notifications on the lock screen *(new in 2.0)* | `HKCU\Software\Microsoft\Windows\CurrentVersion\Notifications\Settings\NOC_GLOBAL_SETTING_ALLOW_TOASTS_ABOVE_LOCK = 0; HKCU\Software\Microsoft\Windows\CurrentVersion\PushNotifications\LockScreenToastEnabled = 0` | Message previews aren't visible to anyone walking past your locked PC. | Low |
| Never ask for feedback | `HKCU\Software\Microsoft\Siuf\Rules\NumberOfSIUFInPeriod = 0` | No feedback prompts. You can still send feedback yourself with the Feedback Hub. | Low |
| Turn off advertising ID | `HKCU\Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo\Enabled = 0` | Apps can no longer link your activity through a shared ad identifier. | Low |
| Turn off inking and typing personalization | `HKCU\Software\Microsoft\InputPersonalization\RestrictImplicitInkCollection = 1; HKCU\Software\Microsoft\InputPersonalization\RestrictImplicitTextCollection = 1; HKCU\Software\Microsoft\InputPersonalization\TrainedDataStore\HarvestContacts = 0; HKCU\Software\Microsoft\Personalization\Settings\AcceptedPrivacyPolicy = 0` | Your typed words and handwriting aren't collected for suggestions. Typing suggestions may be less personal. | Low |
| Turn off online speech recognition | `HKCU\Software\Microsoft\Speech_OneCore\Settings\OnlineSpeechPrivacy\HasAccepted = 0` | Voice clips are no longer sent to Microsoft's cloud. Dictation accuracy may drop. | Low |
| Turn off Recall snapshots *(new in 2.0)* | `HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsAI\DisableAIDataAnalysis = 1 (admin, Windows 11 24H2 and newer. Recall itself only exists on Copilot+ PCs)` | Nothing you do on screen is captured or analysed by Recall. Only Copilot+ PCs have Recall; elsewhere this changes nothing. | Low |
| Turn off search highlights *(new in 2.0)* | `HKCU\Software\Microsoft\Windows\CurrentVersion\SearchSettings\IsDynamicSearchBoxEnabled = 0` | Search shows only your own stuff, without web trends or Bing content. | Low |
| Turn off search history on this device | `HKCU\Software\Microsoft\Windows\CurrentVersion\SearchSettings\IsDeviceSearchHistoryEnabled = 0` | No saved search history. Search results lose past-search shortcuts. | Low |
| Turn off sharing across devices *(new in 2.0)* | `HKCU\Software\Microsoft\Windows\CurrentVersion\CDP\RomeSdkChannelUserAuthzPolicy = 0; HKCU\Software\Microsoft\Windows\CurrentVersion\CDP\CdpSessionUserAuthzPolicy = 0` | Less background activity linking this PC to your phone and other PCs. Nearby sharing and Continue on PC stop working. | Low |
| Turn off suggested content in Settings | `HKCU\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager\SubscribedContent-338393Enabled = 0; HKCU\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager\SubscribedContent-353694Enabled = 0; HKCU\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager\SubscribedContent-353696Enabled = 0` | Fewer promotions inside Settings. | Low |
| Turn off tailored experiences | `HKCU\Software\Microsoft\Windows\CurrentVersion\Privacy\TailoredExperiencesWithDiagnosticDataEnabled = 0` | Fewer personalised recommendations. | Low |
| Turn off typing insights *(new in 2.0)* | `HKCU\Software\Microsoft\input\Settings\InsightsEnabled = 0 (Windows 11 only)` | No typing statistics kept on this PC. | Low |
| Don't send crash reports to Microsoft *(new in 2.0)* | `HKLM\SOFTWARE\Policies\Microsoft\Windows\Windows Error Reporting\Disabled = 1 (admin)` | No crash data leaves your PC. Microsoft and app makers can't use your crashes to find fixes, and Problem Reports stays empty. | Moderate |
| Send only required diagnostic data | `HKLM\SOFTWARE\Policies\Microsoft\Windows\DataCollection\AllowTelemetry = 1 (admin)` | Less diagnostic data sent to Microsoft. Windows Update and security features keep working. | Moderate |

## Profiles
| Profile | Tweaks | Power plan |
|---|---|---|
| **Balanced** | Game Mode, Turn off tips and suggestions, Turn off advertising ID, Turn off tailored experiences, Show file extensions, No welcome screen after updates, No "finish setting up your device" reminders | Balanced |
| **Gaming** | Game Mode, Turn off background game recording, Optimizations for windowed games, Hardware-accelerated GPU scheduling, Turn off the Sticky Keys shortcut, Turn off the Filter Keys shortcut, Turn off the Toggle Keys shortcut, Turn off the Narrator shortcut, Turn off Alt+Shift language switching, Stop taskbar icons flashing, Turn off tips and suggestions, Turn off advertising ID | High performance (if present) |
| **Competitive** | Game Mode, Turn off background game recording, Optimizations for windowed games, Hardware-accelerated GPU scheduling, Turn off the Sticky Keys shortcut, Turn off the Filter Keys shortcut, Turn off the Toggle Keys shortcut, Turn off the Narrator shortcut, Turn off Alt+Shift language switching, Keep USB devices awake when plugged in, Disable "Enhance pointer precision", Keep all CPU cores unparked when plugged in, Stop taskbar icons flashing, Turn off transparency effects, Turn off window minimise/maximise animation, Turn off taskbar animations, Remove web results from Start search, Turn off tips and suggestions, Delivery Optimization: local network only, Block background Store apps, Turn off advertising ID, Turn off tailored experiences | High performance (if present) |
| **Creator** | Disable power throttling, Give the GPU longer before Windows resets it, Turn off background game recording, Remove startup app delay, Show file extensions, Always show copy details, Turn on clipboard history (Win+V), Turn off tips and suggestions, Faster menu display | High performance (if present) |
| **Privacy** | Send only required diagnostic data, Turn off advertising ID, Turn off tailored experiences, Disable activity history, Don't let apps use your location, Don't let apps read other apps' diagnostics, Hide notifications on the lock screen, Don't include cloud content in search, Turn off search highlights, Never ask for feedback, Turn off inking and typing personalization, Turn off typing insights, Don't let apps listen for voice keywords, Turn off Recall snapshots, Don't show recent files in Start and Jump Lists, Don't show recent and frequent items in Quick Access | Unchanged |
| **Declutter** | Turn off tips and suggestions, No welcome screen after updates, No "finish setting up your device" reminders, No suggestion notifications, Turn off Start menu recommendations, No account notifications in Start, No OneDrive and Microsoft 365 notices in File Explorer, Turn off lock screen tips and fun facts, Turn off suggested content in Settings, Hide the Task View button, Hide taskbar badges, Remove web results from Start search | Unchanged |
| **Custom** | Exactly the tweaks you tick on the Optimization page | Your choice: unchanged, Balanced or High performance |

Before a profile is applied, a review dialog lists each tweak as **Will apply**, **Already set** or **Skipped** (with the reason), along with the power plan change. In administrator mode a restore point is created first. *Revert* restores every setting the profile changed, plus the previous power plan.

In the Tweak Library you can also click **Select**, tick several tweaks and turn them on or off together after one review. Turning off only undoes changes VYTRIX made; settings you chose in Windows are left alone.
