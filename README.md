# VYTRIX
**Precision Performance. Zero Compromise.**

VYTRIX is a Windows 10/11 optimization suite built on safety. Every change it makes is a documented Windows setting, is shown to you before it is applied, has its previous value recorded, and can be rolled back with one click. VYTRIX has no placebo tweaks, no fake RAM cleaners, no "ping booster", and it never touches Defender, Firewall, Windows Update or core services.

---

## Quick start

| What you want | How |
|---|---|
| Run it now | `dist\VYTRIX\VYTRIX.exe` (portable, self-contained, no install needed) |
| Portable zip | `dist\VYTRIX-1.0.0-win-x64.zip` |
| Rebuild everything + run tests | `powershell -ExecutionPolicy Bypass -File build.ps1` |
| Install it | `dist\VYTRIX-Setup-1.0.0.exe` (Start menu shortcut, optional desktop shortcut, uninstall from Apps & features) |
| Rebuild the installer | Needs [Inno Setup 6](https://jrsoftware.org/isinfo.php) (`winget install JRSoftware.InnoSetup`), then `build.ps1 -Installer` |
| Installer QA | `tools\installer-qa.ps1`: silent install → verify → launch → silent uninstall → verify removal (one UAC prompt) |

VYTRIX starts in **standard mode**. Changes that affect the whole machine (HKLM settings, services, DNS, restore points, WinSAT) need **Relaunch as administrator** (bottom of the sidebar), which goes through the normal UAC prompt.

### Requirements to build
- Windows 10 2004+ / Windows 11, x64
- Visual Studio 2022/2026 with **Desktop development with C++** (MSVC + Windows SDK)
- .NET 10 SDK

---

## Technology choices

| Layer | Choice | Why |
|---|---|---|
| System core | **C++20 DLL** (`native/VytrixCore`) | Direct, low-overhead access to PDH counters, DXGI/D3DKMT, PowrProf, ICMP, Toolhelp/PSAPI and NVML. Sampling all live metrics takes well under 1 ms. |
| UI | **WPF on .NET 10** | Native Windows desktop UI with full styling control, GPU-composited rendering, mature async model and small idle footprint (≈0.2% CPU while live monitoring). Compiles with the toolchain already on the machine. |
| Interop | P/Invoke with blittable/sequential structs | No COM registration, no C++/CLI; the DLL can be tested independently. |
| Persistence | JSON (settings, journal, game profiles) + JSON-lines logs | Human-readable, diff-able, atomic writes (`.tmp` + replace). |

Electron/Tauri were rejected for footprint and because the native work is in C++ anyway; WinUI 3 was rejected because WPF gives the same visual result with fewer deployment requirements.

---

## Architecture

```
native/VytrixCore/          C++ core (VytrixCore.dll)
  VytrixCore.h/.cpp         telemetry, GPU/HAGS, processes, power plans, ping, recycle bin
src/Vytrix/
  Native/NativeMethods.cs   P/Invoke surface (VxNative) + SystemParametersInfo helpers
  Core/AppCore.cs           paths, structured logger, elevation, formatting, command runner
  Core/Safety.cs            registry snapshot/restore, .reg backups, change journal,
                            System Restore (WMI), settings
  Services/Tweaks.cs        tweak model, TweakEngine (apply/revert/rollback), TweakCatalog
  Services/SystemInfo.cs    static hardware info + live Telemetry pump
  Services/SystemServices.cs processes, startup manager, power plans, network/DNS
  Services/StorageService.cs cleanup categories (preview → delete), folder sizing
  Services/ExtraServices.cs services viewer, installed apps, WinSAT benchmark,
                            profiles, game launch profiles, fullscreen-opt flag,
                            reports, updater
  Controls/                 Sparkline, Meter, RingGauge, Spinner, ResponsiveGrid,
                            ThemeManager, UI kit
  Views/                    one class per page
  Themes/Theme.xaml         palette, typography, custom icon set, control styles
tests/Vytrix.Tests/         xUnit tests (182, incl. 13 admin)
legal/TERMS.txt             Terms of Agreement (embedded in the app and shown by the installer)
tools/                      icon generator, screenshot + UI-automation QA scripts
installer/vytrix.iss        Inno Setup script
```

Design rules applied throughout:
- **No fabricated readings.** The native core returns `-1` for any sensor it cannot read. The UI shows "Unavailable" with an explanation, never a number.
- **No false success.** Every operation returns `(bool ok, string message)`, and the UI shows the operation's own result. Windows' silent 24-hour skip on restore points is detected and reported.
- **UI never blocks.** System calls run on background tasks. Live telemetry is sampled on a timer thread and published to the UI only while a page that shows it is visible.

---

## Safety and restore system

1. **Change journal** (`%LocalAppData%\VYTRIX\journal.json`). Before any registry write, VYTRIX captures each value exactly: whether it existed, its type and its data, and which keys it is about to create. DNS changes record the previous servers and mode. Power-plan changes record the previous plan. Startup and service changes record the previous registry values.
2. **Registry backups.** Every affected key is exported with `reg export` to `%LocalAppData%\VYTRIX\backups\*.reg` before modification. You can toggle this in Settings.
3. **System Restore points** via the documented WMI `SystemRestore` class, created automatically before profiles in administrator mode.
4. **One-click rollback.** Restore Center → *Roll back* on any change, or *Roll back everything* (newest first). Turning a tweak off restores the exact recorded value. If no record exists (the setting was changed outside VYTRIX), it restores the documented Windows default instead.
5. **Protected components.** Defender, Firewall, Windows Update, BITS, cryptographic, RPC, audio, networking and other core services are locked in the Services viewer. Core and security processes can never be ended. Cleanup only targets system-managed temp and cache folders, never personal folders, and re-checks each file's location at delete time.
6. **Action log.** Structured JSON-lines log per day in `%LocalAppData%\VYTRIX\logs`, viewable in the Restore Center.

> **Before uninstalling**, use Restore Center → *Roll back everything* if you want Windows returned to its previous state. The journal and backups are deliberately kept on uninstall.

## Terms of Agreement

The VYTRIX Terms of Agreement are in [legal/TERMS.txt](legal/TERMS.txt). They cover:
- what VYTRIX changes;
- the license;
- your responsibilities;
- the limits of rollback;
- privacy (no analytics; the free assistant stays on the PC; what Gemini or Claude mode sends, only with your own key);
- third-party components;
- the warranty disclaimer and limitation of liability.

The installer shows them and won't continue unless you accept. The app asks on first launch: **Accept** stays disabled until the "I have read and agree" box is ticked, and **Decline** exits. Acceptance (version and time) is stored in settings. Changing `Terms.Version` in `Core/Safety.cs` makes everyone accept again. You can re-read the terms in Settings → Terms of Agreement.

These terms were drafted for this project and are not legal advice. Have a lawyer review them before distributing VYTRIX commercially.

---

## Features

- **Overview:** live CPU / GPU / RAM / network and disk graphs, CPU and GPU models, temperatures where exposed, Windows version, uptime, power plan, background process count, startup app count, health checks, optimization status and quick actions.
- **Optimization:** the Balanced, Gaming, Competitive, Creator and Custom profiles. Each one opens a full review showing every change and its state before anything is applied, and has a one-click revert. Also recommendations generated from your actual configuration, background apps (excluding Windows components), background permissions and visual effects.
- **Gaming:** Game Mode, hardware-accelerated GPU scheduling (support read from the driver), background recording, windowed-game optimizations and mouse settings (acceleration, 1:1 pointer speed, accessibility shortcuts, laptop touchpad). A mouse polling-rate test counts the reports your mouse actually sends. Also power-plan management (it can add the hidden High/Ultimate plans), game launch profiles (power plan, priority, closing chosen apps, restoring the plan on exit), per-game fullscreen-optimization flags, and a launcher/overlay view.
- **Network:** adapter details (link speed, IPs, gateway, DNS mode), latency, jitter and packet-loss diagnostics with plain-language interpretation, DNS presets (Cloudflare, Google, Quad9) with rollback, and flush DNS / renew IP / reset Winsock with explanations.
- **Memory:** in use, available, committed, commit limit, cache and kernel memory; the top 20 apps by private bytes or working set; installed modules; Windows Memory Diagnostic and Resource Monitor.
- **Storage:** volumes and disk health, a cleanup scan that previews every file, permanent-delete confirmation, and a drill-down large-folder analyzer.
- **Tweaks:** 129 tweaks organised by component: CPU, GPU, Memory, Storage, Network, Input, Display & visuals, Windows & startup, and Privacy. A filter rail shows each part with how many are on; rows expand for the full explanation; search and state filters narrow the list; **Select** turns several on or off together after one review. The Memory section explains why it has no tweaks. See [docs/OPTIMIZATIONS.md](docs/OPTIMIZATIONS.md).
- **BIOS & Firmware** (`Services/Firmware.cs`, `Views/FirmwarePage.cs`): reads the board, BIOS version and age, UEFI/legacy boot, Secure Boot, CPU virtualization, Resizable BAR (NVIDIA, from `nvidia-smi`'s BAR1 size) and every memory module. It compares each module's running speed with the speed in its part number (G.Skill, Corsair, Kingston FURY, Crucial, TeamGroup…) to spot XMP/EXPO/D.O.C.P. being off, and checks the slot layout for dual-channel. Findings come with menu paths for ASUS, MSI, Gigabyte and ASRock, and **Restart to BIOS setup** runs `shutdown /r /fw`. VYTRIX never writes firmware settings.
- **Smart suggestions** (`Services/Advisor.cs`): hardware-aware checks on the Optimization page: memory profile and channels, Resizable BAR, monitors running below their highest refresh rate, monitors plugged into the motherboard instead of the graphics card, wired links stuck at 100 Mbps, 2.4 GHz Wi-Fi, Windows on a hard drive, a disabled page file and year-old GPU drivers. Each says what was measured, why it matters and exactly how to fix it; nothing changes automatically.
- **Tweak Proof Lab** (`Services/ProofLab.cs`, `Views/ProofLabPage.cs`, under Tweaks): A/B-tests a tweak in a running game. Frame times come from DirectX's own ETW providers (DXGI Present start events 42/55, D3D9 event 1, via Microsoft's TraceEvent), the tweak alternates off/on for several rounds with 3 s settling discarded, and a one-second block bootstrap gives 95% ranges for the change in average FPS and 1% lows. Verdict: helps / makes it worse only when the whole range is beyond ±1%, otherwise "no measurable difference". Needs administrator mode; DirectX 9–12 only; read-only, so anti-cheat safe.
- **Time Machine** (`Services/TimeMachine.cs`, under Restore Center): a daily snapshot (60 kept) of drivers, Windows updates, installed apps, services, startup apps, every tweak state, the power plan and BIOS version. Comparing any earlier day with now lists the changes, with one-click undo for settings, startup apps, services and the power plan, and links to Device Manager or Update history for drivers and updates.
- **Drift Guard** (`Services/DriftGuard.cs`, under Restore Center): every 15 minutes re-reads the tweaks VYTRIX applied and the profile's power plan; changes are reported with when they were last right and the Windows updates/driver installs in that window (Store and definition updates ignored). Put it back or keep the change; nothing is automatic.
- **Pro game tools** (under Gaming): **Session Reports** (`GameWatcher` recognises games from Windows' GameConfigStore list; `GameSessions` records via `ActivityRecorder` and writes a report card with FPS, 1% lows, worst stutters with causes, temperatures and a comparison with earlier sessions), **Flight Recorder** (last 120 s in memory; Ctrl+Shift+F9 saves and explains stutters: app CPU bursts from one `NtQuerySystemInformation` call per second, disk/network bursts, new processes, low memory), and **Latency Detective** (`DriverLatency`: kernel ETW DPC/ISR durations mapped to driver images, LatencyMon-style verdicts and fixes; admin).
- **Throttle Detective** (`Services/Throttle.cs`, Pro, under Gaming): records once a second while you play. GPU throttle reasons come from NVIDIA's NVML (power cap, temperature target, hardware thermal slowdown, power brake); CPU caps come from the PDH counters `% Processor Performance` / `% Performance Limit` and Kernel-Processor-Power event 37. It reports what slowed things down and the fix. Read-only.
- **Network Lab** (`Services/NetworkLab.cs`, Pro, under Network): pings the router and an internet target (or your game server) 5×/s, at rest and then while saturating the link with Cloudflare speed-test downloads and uploads. It reports median/p95 latency, jitter, loss and spikes, a Waveform-style bufferbloat grade, and where the problem is (Wi-Fi/cable, ISP, or bufferbloat → router SQM). Read-only.
- **Interrupt Tuner** (`Services/Interrupts.cs`, free, under Hardware): the actual interrupt mode of each graphics, network, USB, audio and storage controller (from its allocated IRQs; MSI shows as message numbers). It can set the documented `MSISupported = 1` for non-storage devices still on line interrupts. Each change is journaled with a registry snapshot, takes effect after a restart, and is undone from the page or the Restore Center.
- **Tweak Doctor** (`Services/TweakDoctor.cs`, under Tweaks): finds settings other optimizer tools leave behind that slow Windows down, break features or weaken security: Spectre/Meltdown protections turned off, Windows Time / AppX / Web Account Manager / Search services disabled, LargeSystemCache, the prefetcher, TRIM, the weekly drive optimization, undocumented raw mouse throttle values, and (admin) forced HPET / dynamic-tick boot settings and memory compression. One click restores Windows' default; every fix is journaled (`ChangeKind.Doctor`) and undone from the Restore Center, including the commands it ran (schtasks, fsutil, bcdedit, MMAgent). Never touches Defender, the firewall or Windows Update.
- **In-game settings** (`Services/GameSettings.cs`, Gaming page): reads Fortnite's `GameUserSettings.ini` and Roblox's `GlobalBasicSettings_13.xml` and flags what costs FPS or adds input lag (rendering mode, window mode, V-Sync, frame cap vs. the monitor's refresh rate, Reflex on NVIDIA, heavy effects, grass; Roblox's frame cap). Edits are format-preserving, the file is backed up first, and undo restores the backup. Refuses to write while the game is running.
- **Background Calm** (`Services/BackgroundCalm.cs`, Pro, opt-in, Gaming page): while a game runs and the CPU is busy, a background app using over 10% of the CPU for 3 seconds gets Below normal priority, and Normal back once it calms down or the game closes. Never closes anything; Windows, voice/streaming tools and anti-cheat are excluded.
- **Windows Repair** (`Services/SystemRepair.cs`, under Restore Center, admin): runs `DISM /RestoreHealth` then `sfc /scannow` with live progress and explains the result in plain words.
- **Built-in apps** (`Services/BuiltInApps.cs`, under Apps & services): removes preinstalled Store apps from a reviewed list (Clipchamp, News, Solitaire, Cortana, Teams, Copilot…) for the current user with `Remove-AppxPackage`, and lists removed ones with a Reinstall from Store button. The Store, Xbox apps, frameworks and everyday tools are never offered.
- **VYTRIX Pro** (`Services/Pro.cs`, `server/supabase/pro.sql`, `server/supabase/functions/stripe-webhook`): $2 CAD/month via Stripe (Managed Payments, merchant of record) with a Payment Link. The webhook verifies Stripe's signature and writes `vytrix_pro`; the app only reads its own row. Until a checkout link is set, Pro tools are free for everyone. Setup: [docs/PRO.md](docs/PRO.md).
- **Startup:** the Run keys and Startup folders, with publisher and missing-file detection. Entries are enabled or disabled the same way Task Manager does it (StartupApproved), never deleted.
- **Restore Center:** restore points, the change history with per-item and full rollback, backup and log folders, and today's log.
- **Hardware:** CPU (CPUID and topology), GPUs (DXGI), memory modules, motherboard, BIOS, disks (MSFT_PhysicalDisk) and the sensors available on this PC.
- **Installed Apps:** search and sort, and opens each app's own uninstaller (never silent).
- **Services:** every service, classified Protected / Optional / Caution. Startup-type changes are journaled.
- **Benchmark:** the Windows System Assessment Tool (`winsat`) for disk sequential/random, memory bandwidth, CPU encryption and a full assessment with scores.
- **Christmas edition (default theme):** a midnight-pine palette with crimson and gold.
  - The Overview hero shows a decorated tree drawn in code (`Controls/Christmas.cs`): tiered boughs with snow, a gold garland, ornaments, three banks of fairy lights that twinkle out of phase, a glowing star and presents.
  - Snow drifts across the window, and the hero shows a days-until-Christmas greeting.
- **Carols:** music-box arrangements of five public-domain carols, *synthesized by VYTRIX on your PC* (`Services/Carols.cs`). No downloads, no recordings, no licensing questions.
  - The carols are Jingle Bells (1857), We Wish You a Merry Christmas (traditional), Deck the Halls (traditional), Silent Night (1818) and Joy to the World (1839).
  - The first press of **Play carols** renders them to small WAV files in about 3 seconds.
  - Music never starts on its own, pauses while VYTRIX is minimised and stops when it closes. There's a volume control in Settings.
- **Polish:**
  - a branded splash that waits for the first live reading;
  - a title-bar theme switcher and music controls;
  - glossy primary buttons, cards that respond on hover, sliding toasts with a coloured edge, and a deep scrim behind dialogs.
- **Settings already on are shown as on.** VYTRIX reads the real state of every tweak. If you (or Windows) already turned a setting on, the tweak shows **Already on**, separate from **Applied by VYTRIX**, with a tooltip saying where it's set. This covers:
  - **Windows defaults** that are already on (Game Mode, background recording off on Windows 11);
  - **driver defaults** (HAGS on newer GPU drivers);
  - **settings stored in a second place** by Windows Settings (Bing web search, diagnostic data, Delivery Optimization);
  - **Group Policies**;
  - **settings that are off because of another setting** (Fast Startup is off when hibernation is disabled).

  Turning such a tweak off really turns it off. If it's controlled somewhere VYTRIX shouldn't change, such as a policy, VYTRIX says exactly where instead of claiming success.
- **Themes:** **Christmas** (default), **Cherry Blossom** or **Graphite**, switchable live from the title bar or Settings.
  - Cherry Blossom is a night-sakura palette.
  - The Overview has a hero banner with a procedurally generated cherry tree whose limbs sway in the wind, with smaller branches riding on bigger ones (`Controls/Sakura.cs`). The same tree stands behind every other page.
  - Petals drift across the window. You can turn them off.
  - The scene animates only while VYTRIX is the active window. It pauses when minimised, in the background or with Reduce motion on, and costs about 0.3–0.5% CPU while animating.
- **Settings:** theme, accent colour (Violet / Cyan / Emerald / Amber / Rose / Sakura), falling petals, reduced motion, monitoring interval, safety switches, update feed, report export and Explorer restart.
- **Help:** a built-in guide (Views/HelpPage.cs, content in Services/Help.cs) with a quick start, topics with jump-to-page buttons, a badge legend, common questions and a filter. Help topics also appear in global search.
- **AI Assistant (free by default):** chat about your PC (`Views/AssistantPage.cs`). The free mode runs an open model (Qwen3 4B or 8B) on the user's own PC through Ollama (`Services/LocalAI.cs`): VYTRIX can install Ollama with winget, downloads the model with a progress bar, and talks to it only on 127.0.0.1, so nothing leaves the PC. Optional Gemini mode (`gemini-3.8-flash`, free tier with the user's own Google AI Studio key, generateContent REST with thought signatures echoed back, `Services/Gemini.cs`) and Claude mode (`claude-opus-5-5`, official Anthropic C# SDK, `Services/Assistant.cs`) uses the user's own Anthropic API key, stored encrypted with Windows DPAPI. Both engines share the same tools. Claude gets read-only tools (PC overview, tweak list and details, profiles, top apps by memory, undoable change history) and one `suggest_actions` tool that turns recommendations into buttons. The assistant can never change anything itself: tweak buttons go through the normal confirmation and journal. "Share PC details" can be turned off; the computer name and user name are never sent. Server-side refusal fallbacks are enabled. Tests drive the full tool loop against a local fake of the Messages API (`AssistantTests`, `LocalAITests` against a fake Ollama, `GeminiTests` against a fake generateContent).
- **Boot times** (Startup page, `Services/BootTime.cs`): Windows' measured boot time and the apps, drivers and services it flagged as slowing startup (Diagnostics-Performance events 100-103, administrator mode); in standard mode, power-on to sign-in from the System log, labelled as such.
- **Before and after** (Optimization page, `Services/Snapshots.cs`): a snapshot of background processes, startup apps, CPU, memory and boot time is taken just before a profile is applied and compared with now; startup time updates after the next restart.
- **Graphics driver check** (Gaming page and Overview health checks, `Services/Drivers.cs`): installed driver version (NVIDIA shown as its familiar number, e.g. 621.24), release date, plain-language advice and a link to the official download page.
- **New Year theme**: midnight navy and gold with a fireworks skyline (`Controls/NewYear.cs`) and gold glitter. Seasonal themes switch Christmas to New Year from 27 December to 6 January, then back to Graphite; a theme picked by hand is never changed.
- **Move your setup to another PC** (Settings, `Services/TweakSetup.cs`): export the tweaks that are on to a `.vytrix.json` file; importing loads them into the Custom profile for review, never applying anything by itself.
- **Code signing**: optional, see `docs/CODE-SIGNING.md`; set `VYTRIX_SIGN_THUMBPRINT` and `build.ps1` signs the app and installer.
- **Accounts & sync (required)** (`SignInWindow.cs`, `Services/Accounts.cs`, `Views/AccountPage.cs`): VYTRIX opens on a separate sign-in window and only opens the main window once signed in (a saved session skips it; it is re-checked in the background, and a rejected one returns to sign-in; offline keeps the saved session). Sign in with Google, Microsoft, GitHub, Discord or email through Supabase Auth (browser sign-in with PKCE and a loopback redirect; only the methods turned on in the project are shown). Save this PC's setup (tweaks that are on, Custom profile, appearance) and load it on another PC; tweaks go to the Custom profile for review. Refresh tokens are DPAPI-encrypted; access tokens stay in memory. Row Level Security in `server/supabase/schema.sql` limits every account to its own row; people can delete their synced data or account. Setup is in `docs/ACCOUNTS.md`. QA copies get a saved test session from `tools/qa-common.ps1` (`-SignedOut` to test the sign-in window).
- **Global search** (Ctrl+K) across pages, tweaks, profiles and help topics.
- **Reports:** HTML and JSON system reports in `Documents\VYTRIX Reports`.
- **Auto-update from GitHub releases.** VYTRIX reads `releases/latest/download/latest.json` from [VYTRIXTWEAKS/VYTRIX](https://github.com/VYTRIXTWEAKS/VYTRIX/releases) at startup and every 6 hours.
  - If there's a newer version, it downloads the installer in the background (only from GitHub release hosting, including after redirects) and verifies its SHA-256.
  - It then offers **Install now / Later** with the release notes. Install now runs setup in update mode: a progress window and one administrator prompt. VYTRIX closes, updates in place (settings, journal and backups are kept) and reopens as the normal user.
  - Nothing ever installs without your confirmation. Automatic checks and background downloads can be turned off in Settings → Updates.
  - Verified end to end: 1.0.0 updated itself to 1.0.1 from the live releases (`tools\update-e2e.ps1`).

### Publishing a release
```powershell
powershell -File tools\publish-release.ps1 -Version 1.0.2 -Notes "What changed"
```
This builds at that version, runs the tests, compiles the installer, computes the SHA-256, writes `latest.json`, and creates GitHub release `v1.0.2` with the installer, the portable zip and `latest.json`. Every installed copy is offered it automatically. Version numbers must increase. Releases aren't code-signed yet, so Windows SmartScreen may warn on a first manual download until the publisher has a code-signing certificate.

---

## Testing

```powershell
dotnet test tests\Vytrix.Tests\Vytrix.Tests.csproj     # 182 automated tests (admin ones skip unless elevated)
powershell -File tools\qa-music.ps1                     # carols: render, play (15% volume), pause, CPU
powershell -File tools\qa-motion.ps1                    # proves the tree animates; CPU active vs minimised
powershell -File tools\qa-theme-switch.ps1              # live theme switching via Settings
powershell -File tools\admin-qa.ps1                     # elevated QA: full suite as admin + admin UI checks (UAC prompt)
powershell -File tools\ui-smoke.ps1                     # UI automation smoke test (read-only actions)
powershell -File tools\qa-screens.ps1                   # screenshot of every page
```

The automated tests cover:
- the registry snapshot/restore round trip for every value type, including key creation and removal;
- tweak apply → revert restoring exact prior values, the fallback to Windows defaults, and generic journal rollback;
- the admin-refusal path, and unsupported tweaks never reporting success;
- catalog integrity: complete documentation, every category covered, HKLM tweaks requiring admin, no security or update paths, no placebo network values;
- profile references;
- protected services and processes;
- cleanup never targeting personal folders, and skipping recent files;
- parsing and formatting;
- and against the real C++ core: CPU, memory, range-checked samples, process list, power plans, ping, GPU enumeration, sampling cost, and handle-leak checks.

Tests run in an isolated data folder (`VYTRIX_DATA_DIR`) and a scratch registry key that is deleted afterwards.

The UI smoke test checks:
- startup time, and navigation to all 15 pages;
- the storage scan, and that the delete confirmation dialog appears and Cancel aborts it;
- the profile review dialog;
- idle CPU under 2% and working set under 400 MB;
- that the app shuts down cleanly.

## Known limitations
- **CPU temperature:** Windows exposes no CPU package sensor without a kernel driver, which VYTRIX deliberately does not install. VYTRIX shows the ACPI thermal zone when the firmware provides one; otherwise it shows "Unavailable".
- **GPU temperature:** read through NVIDIA NVML. AMD and Intel GPUs show "Unavailable".
- **DNS:** changes apply to IPv4 only; IPv6 DNS is left unchanged and the UI says so.
- **Administrator QA** (`tools\admin-qa.ps1`) makes real, temporary changes and verifies each one is restored exactly: an HKLM policy tweak, an optional service's startup type, Ethernet DNS and the power plan. It also creates a real System Restore point and runs a WinSAT memory test. Results go to `qa-results\admin-report.txt`.
