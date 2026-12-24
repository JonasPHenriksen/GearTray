# GearTray

A tray app (one exe with .NET included, so there's nothing else to install)
that replaces Armoury Crate, Razer Synapse, SteelSeries GG and the
Xbox Accessories app for one desk's peripherals, and is a basic driver for a
Wacom drawing tablet's pen. It talks to the devices
directly, using the byte-level protocols worked out by open-source projects
and the controller APIs that ship with Windows. It sends nothing those
projects don't send.

It runs on 64-bit Windows 10 and 11 (made and used on Windows 11).

MIT licensed; the version history is in `CHANGELOG.md`, and `AGENTS.md` is
the guide for coding agents working on it (how to build, check and verify).

## The devices it knows

| Device | USB ID | What GearTray does with it |
|---|---|---|
| ASUS ROG Harpe Ace Aim Lab Edition via the ROG Omni receiver, or by its cable; by the receiver also the other Omni mice in G-Helper's list (the Strix Impact III Wireless, and mice not in it, are only read) | 0B05:1ACE (receiver), 0B05:1A92 (cable) | battery, the 5 onboard profiles, DPI stages and their colors, DPI stage in use, polling rate, button response, angle snapping, angle tuning, acceleration / deceleration, lift-off distance, button remapping (mouse actions, keys, media keys), sleep timer, low-battery warning, lighting, serial number |
| Razer Huntsman Elite | 1532:0226 | the keyboard's own lighting effects, per-key colors (keys, underglow, wrist rest), Ripple, GearTray's Ambient and Audio-meter effects, game-mode light, layout (read from the keyboard) |
| SteelSeries Arctis Nova Pro Wireless (also the Xbox versions) | 1038:12E0 / 12E5 / 225D | headset and spare battery, noise cancelling / transparency (+ level), volume, headphone gain, mic volume, sidetone, muted-mic light, 18 EQ presets and a 10-band custom one, line-out mode and stream mix, Bluetooth at power-up and call behaviour, wireless mode, auto-off, base-station screen brightness, dim timer and home screen, firmware versions, and GearTray's own base-station screen |
| Xbox controllers (tested: Xbox One S Controller by USB cable) | 045E:02EA and others | connection, model and battery, firmware version, live button / stick / trigger test, stick-drift check, rumble test for the main motors and the impulse triggers, Xbox button light (pattern and brightness), turning a wireless controller off |
| Wacom Intuos S and M, also the Bluetooth models by USB cable (tested: Intuos BT S, CTL-4100WL) | 056A:0374 / 0375 / 0376 / 0378 | the pen as the mouse (hover moves the cursor, the tip clicks, the side buttons as chosen) on the main screen, one screen or all of them, proportions kept or stretched, left-handed, battery and charging, the pen and ExpressKeys live |

The motherboard's ASUS Aura controller is deliberately left out: GearTray never
sends it anything.

## Hide what you don't use

Every block of settings has a **hide** link next to its title. Hidden blocks
disappear from the settings window and from the tray menu. The General tab
lists every tab and block with a checkbox, to show them again (or to hide a
whole tab).

## Dark mode

The **Dark mode** switch at the bottom right of the settings window gives the
window, its title bar, its tab strip and the tray menu the dark colours of
Wabbajack Wizard. Until it's used, GearTray follows Windows' app mode
(Settings > Personalization > Colors).

## What runs in software

Some of what the vendor apps offer lives in the app, not in the device.
GearTray does those parts itself:

- **Ambient**: the keyboard mirrors the screen. The picture comes from DXGI
  desktop duplication and is shrunk on the graphics card (mipmaps), so only a
  ~50×20 pixel image is read back: a few milliseconds per update, safe to run
  while gaming. While duplication isn't available (the lock screen, a UAC
  prompt) it uses a GDI copy at a lower rate. When the screen it follows is
  turned off, it follows the main one.
- **Audio meter**: left channel on the top key rows, right channel on the
  bottom rows, underglow pulsing with the level, from the Windows Core Audio
  peak meter of the default playback device.
- **Per-key colors**: painted on a picture of the keyboard that shows the key
  names of your Windows layout (Æ, Ø, Å on a Danish one), including the
  underglow and the wrist rest.
- **Ripple**: the keyboard's own if its firmware has it, otherwise drawn by
  GearTray from the keys you press.
- **The tablet's pen**: with no Wacom driver installed, Windows sees the
  tablet only as a vendor-defined device and the pen does nothing. GearTray
  reads the pen's reports itself and turns them into mouse input, the way
  OpenTabletDriver's absolute mode does: the tablet stands for the chosen
  screen, hovering moves the cursor there and touching clicks. A second tap
  within the double-click time and 1 mm of the first lands on the same pixel,
  so double-clicks work. The installed GearTray has admin rights, so the pen
  also works in programs running as administrator. If Wacom's driver is
  installed, GearTray leaves the pen to it.
- **Game mode**: turns on the keyboard's game-mode light and makes the "Off in
  games" column of the Shortcuts list count (below). It is switched on by hand,
  by a program profile, or by itself while a game is the program in front:
  anything in the game library folder of Steam, Epic, Xbox, GOG or another
  launcher, the programs Windows' Game Bar knows as games, plus names you add
  (minus names you mark as never a game).
- **Shortcuts**: the Keyboard tab lists Windows' own shortcuts (every Win+key
  combination by name, a tap of the Windows key, Ctrl+Esc, Alt+Tab, Alt+F4,
  Alt+Esc, Alt+Space, Ctrl+Shift+Esc, the Mail, Calculator and browser keys,
  F1 on the desktop and in File Explorer), each with an "Off" box (blocked all
  the time) and an "Off in games" box (blocked while a game is in front or game
  mode is on). One **Block** switch turns the whole list on or off; every row
  starts out as Off except Alt+Tab. The keys are blocked with a low-level
  keyboard hook. Some rows are Windows settings that GearTray changes instead,
  for all the time: in the registry under `HKEY_CURRENT_USER`, the Xbox button
  opening the Game Bar (`Software\Microsoft\GameBar`, `UseNexusForGameBarEnabled`),
  Print Screen opening the Snipping Tool (`Control Panel\Keyboard`,
  `PrintScreenKeyForSnippingEnabled`), Bing results in Start search (the policy
  `Software\Policies\Microsoft\Windows\Explorer`, `DisableSearchBoxSuggestions`,
  only with admin rights) and Alt+Shift / Ctrl+Shift switching the keyboard
  layout (`Keyboard Layout\Toggle`); through Windows' system parameters
  (`SystemParametersInfo`), the hotkeys of Sticky Keys, Filter Keys, Toggle
  Keys, Mouse Keys and High Contrast, with Sticky Keys, Filter Keys and Toggle
  Keys themselves kept off. The original values are noted in
  `Data\windows-shortcuts.json` before anything is changed, and put back when
  a row is switched back, Block is unticked, or GearTray is uninstalled (a
  GearTray run without admin rights keeps its own notes in
  `%APPDATA%\GearTray`: untick Block in it before you remove it). Win+L
  and Ctrl+Alt+Del can't be blocked by any program. Your own macros win over a
  shortcut on the same key.
- **Screen keys** for three monitors: a key per screen, chosen under Screen keys
  on the Keyboard tab (here Print Screen, Scroll Lock and Pause are screens 1, 2
  and 3, as `--screen-keys` sets them up). Screens are numbered left to right as
  they're arranged in Windows. Press one key to show exactly that screen; hold several together,
  or tap them within a second of each other, to show exactly those. The switch
  comes a second after the last key is let go. The order is learned whenever
  every screen is on and kept in `Data\screen-order.txt`, so a screen keeps its
  number while another is unplugged. All screens come back as set up in
  Windows; a smaller set is made once per layout by turning every screen on and
  then the others off (each keeps its resolution, rotation and place, and the
  gaps are closed), and after that Windows brings it back from memory. Before
  the others go off, GearTray waits until the wanted screens stay on (a screen
  that has just woken can drop off DisplayPort for a moment), and tries up to
  three times. When every screen that was on has gone off, a "Keep this
  screen?" notice shows on the new one: any mouse movement or key press keeps
  it, and after 15 seconds without input GearTray switches back by itself. A
  second screen key pressed within half a minute counts as "I couldn't see
  that one": the way back is then to the screens before the first. If
  switching back fails, it turns every screen on.
- **Key remapping**: any key to another key, or disabled, re-sent as scan codes
  the way AutoHotkey does it.
- **Macros**: recorded key presses (with or without their timing) or a piece
  of text, on any trigger key with Ctrl / Shift / Alt. Recording takes every
  key you press and ends when you switch to another window.
- **Program profiles**: while a listed program is in front, GearTray switches
  keyboard lighting, game mode, the mouse's onboard profile and/or the headset
  EQ preset, and switches back afterwards.
- **Sound follows the headset**: turned on, what plays on the other output you
  chose moves to it; turned off, sound moves away after ten seconds, so swapping
  the battery doesn't count. (The base station stays a sound output with the
  headset off, so Windows doesn't switch by itself.) Only at those moments, and
  only between the two chosen outputs; the microphone and programs set to an
  output of their own are left alone. Windows offers programs no documented way
  to change the default output, so this uses the one its own Sound settings use
  (`IPolicyConfig`), as SoundSwitch and EarTrumpet do; a Windows update could
  stop it from working.
- **Lights off** when the screen turns off or after a chosen idle time. A
  keyboard whose lighting was never set in GearTray is only turned down and up
  again, since it can't say which effect it's showing.
- **Mouse wheel only on low battery**: the wheel stays dark and breathes in a
  warning color once the battery drops below the limit.
- **Base-station screen**: GearTray's own home page on the Arctis base
  station's screen: the clock with seconds, the date, download and upload
  speed, one tight bottom line with the volume, the headset's and the mouse's
  battery (with a bolt while charging) and the weather outside, a picture and
  the temperature, when you've typed a town or city under "Weather for" on the
  Headset tab (from Open-Meteo, open-meteo.com: free, no account, every 15
  minutes), and, if you set one, whether a server answers ping ("Server: On" or "Off",
  checked every second). Pages take turns with it only while they
  apply: now playing (from Windows' media controls: the title, the artist and
  the player, the sound of the last 13 seconds as a moving wave, and the time
  with a slim bar) while something plays, and
  PC stats (the game's FPS, CPU, GPU load and temperature, video memory, RAM,
  the game and how long it has run) while a game runs. FPS comes from
  Windows' own graphics events (ETW: DXGI and Direct3D 9 presents), as
  PresentMon does it; for OpenGL and Vulkan games (no DirectX presents after
  5 s) from the graphics kernel's (DxgKrnl) present events. Short pop-ups show game mode, program
  profile and controller changes. Shifted a pixel each minute against burn-in;
  it steps aside while you turn a knob and gives the screen back when switched
  off. It goes black when the PC sleeps or shuts down (or gives the screen
  back then, if you choose that), so no picture stays on it.
- **Xbox button light**: controllers forget it on every reconnect, so GearTray
  sets it again each time.

## The PC's own settings

The **PC** tab shows some of Windows' settings and changes them:

| Block | What | How |
|---|---|---|
| Screens | refresh rate and HDR of each screen | Windows' display functions (`ChangeDisplaySettingsEx`, `DisplayConfigSetDeviceInfo`) |
| Mouse in Windows | mouse acceleration ("Enhance pointer precision"), pointer speed | `SystemParametersInfo` |
| Power | the power plan; when the screens turn off and the PC sleeps | Windows' power functions (`powrprof.dll`) |
| Programs that start with Windows | the Run keys and startup folders, on or off | the switch Task Manager uses (`StartupApproved` in the registry); the program's own entry isn't touched |
| Games | Windows' Game Mode, background recording | `AutoGameModeEnabled` and `HistoricalCaptureEnabled` in the registry, as Windows' Settings app writes them |
| Hardware | the graphics card's power and its limits, fan, clocks, temperatures, memory; graphics scheduling | **only shown** |

- A change counts at once, and only when you click: nothing here is changed by
  itself (but for a refresh rate you chose, see below, and HDR if you turn on
  "HDR in games", the next section), by a program profile, or
  by a settings file or a backup.
- What a setting was is written to `Data\pc-settings.json` before it is changed
  the first time, and **Put back** next to it brings exactly that back. After
  each change GearTray reads the setting again and says so if Windows kept
  another value. (A GearTray run without admin rights keeps its own notes in
  `%APPDATA%\GearTray`, and knows nothing of the installed one's.)
- A new refresh rate is tried out first, without saving it: unless you press
  "Keep" within 15 seconds the old one comes back, and so it does when a screen
  key is pressed or GearTray ends meanwhile. Windows remembers a rate for each
  combination of screens, so GearTray remembers the one you chose for a screen,
  and sets it again when a screen key brings that screen up on another. "Put
  back" therefore sets the old rate for all combinations too. A rate you set in
  Windows counts instead, from then on.
- Uninstalling GearTray leaves these settings as you set them.
- Left alone on purpose: Defender, the firewall, UAC, Windows Update, services,
  drivers and scheduled tasks, and overclocking, fans, voltages and power
  limits. The last take the graphics card maker's program or the BIOS.
  Graphics scheduling is only shown, since Windows doesn't say how it keeps it.

## HDR in games

Windows has one HDR switch for a whole screen, and with it on, everything that
isn't HDR looks different. **HDR in games** on the PC tab, once you turn it on, keeps it
off on the desktop and switches it on while a ticked game runs:

- **Which games.** The list has the installed games of Steam, Epic, GOG and the
  Xbox app, the ones Windows' Game Bar knows, and any other GearTray sees
  running. A game is ticked by itself if its store lists HDR: Steam does ("HDR
  available"), and the Microsoft Store does, for the PC and the Xbox separately.
  Epic and GOG games are looked up on Steam by name, and only a game with exactly
  that name counts. A yes can be relied on, a no can't: Red Dead
  Redemption 2 has HDR and Steam doesn't list it. So your own tick always
  counts, and after ten minutes in a game that ran without HDR GearTray says so,
  once per game.
- **When.** On as soon as Steam says it's starting the game or its first program
  runs (GearTray looks four times a second), because some games look for HDR only
  while they start. Off a few seconds after its last program has ended; a
  launcher that closes gets 45 seconds to bring up the game. In between it stays
  on, also while another window is in front: each switch makes the screen black
  for a moment. If you switch HDR by hand meanwhile, GearTray leaves it so until
  the game has ended.
- **Which screens.** The main one, if it's ticked. Every screen with HDR that
  GearTray has seen is listed, since many take HDR and look worse with it.
- **For once**, in the tray menu: **HDR for the next game** switches it on right
  away and off after that game, whatever its tick, or after five minutes if none
  was started. **HDR for this video** keeps it on while a video plays (a browser
  or player keeps the display on then, which `powercfg /requests` shows) and
  switches it off five minutes after the last one, or when the program is
  closed. Reload the page (F5) after switching it on: YouTube in Firefox only looks
  for HDR when it opens.

The look-ups go to store.steampowered.com (a game's Steam number, or its name for
a game from elsewhere) and displaycatalog.mp.microsoft.com (its store id), once
per game, and again every two months for one that wasn't listed. Only yes or no is taken from
an answer. They start when HDR in games is turned on, and can be switched off.
Neither address is documented for programs; if one changes, the block says so.
The list, the ticks and which screen has to be switched off again are in
`Data\hdr-games.json`, not in the settings file or the backups. After a crash the
next start switches HDR off.

## Insights: the PC's history

The **Insights** tab shows what the PC has been doing, from a history GearTray
keeps in `C:\Program Files\GearTray\Data\history` (CSV files; a `README.txt`
there describes every column):

- **What stands out**, at the top: only what is worth doing something about, with
  a button to where that's done if there is such a place. A screen well below the refresh rate it
  offers, a program that has started with Windows for less than a week, a disk
  warning, the CPU or GPU running hot, games stuttering while Windows'
  background recording is on, and newer firmware.
- **Before and after a change**: for each change on the PC tab that can matter to
  games, and each new graphics driver, a game's frame rate, 1% low, GPU
  temperature and power in the sessions before it and after it. It takes at least
  two sessions of ten minutes on each side with no other change between them. The
  changes are recorded with the devices' events, so it needs those ticked.
- **Performance**: CPU load (and the busiest core), CPU and GPU temperature,
  GPU load, power, clocks, fan and what limits its clock, memory, video memory,
  FPS and 1% low, network speed. Every second while a game runs, otherwise one
  row per minute with averages and maxima.
- **Game sessions**: length, average FPS, the 1% low over the whole session,
  hitches (frames over 50 ms) and a best guess at what limited it (GPU, CPU or
  a frame cap), with temperatures; plus daily summaries.
- **Batteries** of the mouse, headset (and spare), controller and tablet, when
  they change; **devices** connecting, sleep and wake, displays on and off.
- **Problems Windows reports** (read hourly from its event log): unexpected
  shutdowns, blue screens, hardware (WHEA) errors, GPU driver resets, disk
  errors, installed updates and crashes of games and GearTray itself (other
  programs' crashes are skipped). The first time, it and Defender's log are
  read 30 days back.
- **The hardware list** once a day (Windows build, CPU, motherboard and BIOS
  version, memory modules and speed, GPU, driver and PCIe lanes, monitors,
  disks, peripherals and firmware) with what changed, and **disk health**
  (temperature, NVMe wear, spare, media errors, power-on hours).
- **What was busy**, only at the moments that need explaining: the PC busy
  without a game (CPU over 20% or GPU over 30% for 2 minutes or more), a game
  stuttering (3 or more frames over 50 ms in one 10-second block), or the memory
  nearly full (90% for 2 minutes or more). Each moment gets one line with the
  three programs responsible, by name only. Also Microsoft Defender's scans of
  a minute or longer.
- **Programs that start by themselves** (checked hourly): what's new or gone
  in the Run keys, startup folders, the logon shell, scheduled tasks (hidden
  ones too), and services and drivers that aren't disabled. This is how most software, and
  most malware, keeps itself running. Version and hash changes (a driver or
  Defender update) don't count as new.
- **Uploading without a game** (1 MB/s for 10 minutes or more) and **running
  hot** (CPU 95 °C or GPU 85 °C for 2 minutes or more).

**Notifications** (switchable per kind) say when something looks wrong:
- a Defender threat it didn't deal with, its protection off, or a new exclusion
- a new program starting by itself (not Windows' own)
- a game crash, an unclean shutdown, hardware, driver or disk errors, or a
  disk's error count going up
- a drive with less than 10% and less than 50 GB free, or an NVMe disk that is
  90% worn, short of spare or reports a fault itself (checked daily, each told
  once for as long as it lasts)
- the GPU busy without a game for 10 minutes or the CPU for 30, a long upload,
  or memory nearly full
- the CPU or GPU running hot

They wait while a game runs (until the next start, if you shut down right after
playing), and clicking one opens Insights, or the PC tab for a program that can
be switched off there.
- Optionally **every frame's time** in games, for finding stutter.

Never recorded: key presses, mouse or controller input, window titles, which
programs you use or for how long (besides games), music or video, the screen,
sound, serial numbers, network addresses or the weather place. Programs are
named only in the game sessions, the "what was busy" lines, the programs that
start by themselves and Defender's findings; the last two also give file
paths, with your user folder written as `%USERPROFILE%`. A file Defender
found is written without the address it was downloaded from, and an address
excluded from Defender's scans is noted without the address. Each part can be
switched off on the tab, and so can the whole history. GearTray's log, which
isn't part of the history, does name the program that switches a program
profile on.

### What the history still can't tell

Left out on purpose, for cost or privacy (decided 2026-12-13):

- **Which program used the network.** Upload and download are recorded for the
  whole PC only, so an upload with no program to blame is the biggest
  remaining blind spot for malware. A long upload is noted and notified, with
  the busiest program on the CPU as a hint, but not who sent it. Attributing traffic per program needs
  Windows' kernel network tracing (ETW) running all the time, which is too
  heavy for a tray app.
- **Which program used the disk.** Same reason: per-program disk I/O needs the
  same tracing, and the disk counters say nothing about who.
- **Stutter that isn't caused by load**, like a driver holding up the system
  (DPC/interrupt latency) or shader compilation inside the game. The stutter
  line then says "nothing else was busy". That's a useful clue, but not an
  answer. Measuring driver latency also needs kernel tracing.
- **Other places programs can start from**: browser extensions, Office
  add-ins, WMI event subscriptions, shell extensions, AppInit DLLs and image
  hijacks. They're rarer and slower to read; Defender watches most of them.
- **How long each program is used.** Never: that's activity tracking, not
  diagnostics.

It costs well under a millisecond a second: one shared reading feeds both the
base-station screen and the history, the network adapters are listed only when
they change, rows are written every 30 seconds (about 0.45 MB per hour of play,
a sixth of that once compressed), and the event log, hardware list and disks
are read on a lowest-priority thread. Files older than a week are compressed,
second and minute rows are deleted after 90 days and frame times after 14
(all adjustable); summaries, sessions and events are kept.

## Not possible without the vendor's software

- Razer: Hypershift, and macros or remaps stored on the keyboard, need Razer's
  driver. The Huntsman Elite answers "not supported" to the polling-rate
  command, so that setting is hidden for it.
- SteelSeries: Sonar (spatial audio, mic noise reduction, the per-app mixer) is
  a virtual audio driver, not a headset setting.
- Xbox controllers: button remapping and the Xbox Accessories app's profiles go
  through a Windows API that only Microsoft-approved apps may use; Bluetooth
  connections don't expose the Xbox button light or the firmware version.
  Trigger rumble only works while GearTray's window is in front (a Windows
  rule).
- Wacom: apps see the pen as a mouse, so drawing apps get no pressure or tilt
  (that takes Wacom's driver, or Windows Ink pen injection, which GearTray
  doesn't do). The ExpressKeys are shown but do nothing yet. By Bluetooth the
  tablet sends other reports, so GearTray knows it only by USB cable.
- Firmware updates for any device: GearTray can only say that there is newer
  firmware, or remind you to look (below).

## Newer firmware

GearTray looks once a week whether there's newer firmware, notifies you once per
version, and keeps it at the top of Insights for a month. The **Firmware** block on
the General tab shows what is known, opens the maker's page, and can switch the
check off. It installs nothing. What it can say depends on what the makers
publish and the devices tell:

| | What GearTray compares |
|---|---|
| ASUS motherboard | its BIOS version with the newest finished one on ASUS's support site; betas don't count |
| ROG mouse (Harpe Ace Aim Lab Edition, Gladius III and Keris Wireless Aimpoint) | the newest firmware package on ASUS's site with the one there last time. The mouse's own version isn't documented, so GearTray can't tell whether it has the newest already |
| Xbox One S controller (045E:02EA, by cable or Xbox Wireless Adapter) | its version with 5.0, the line Microsoft started in 2021. Microsoft publishes no list, so anything newer than that isn't noticed |
| Razer keyboard, Arctis headset, Wacom tablet | nothing: Razer's download page is made for people only, and the other two name no versions a program could compare. The block has a button to each maker's page, and twice a year a notification reminds you to look yourself |

The question goes to rog.asus.com, to the address its own download pages use, and
has the public names of the motherboard and the mouse in it, nothing else about
you or the PC. ASUS doesn't document that address: if it changes, the block says
that the check didn't work.

## Install, update, remove

GearTray runs with administrator rights, above all because Windows only lets
an elevated process open the Razer keyboard's control channel; FPS, the CPU
temperature, disk health and blocking Bing in Start search need them too. So it
is installed to `C:\Program Files\GearTray` (only administrators can change
files there, so nobody can swap the file that runs elevated) with a Start-menu
shortcut and an entry in Settings > Apps > Installed apps, and a Task
Scheduler task starts it with admin rights at sign-in, without a UAC prompt.

```bat
build.bat
```

`build.bat` builds `publish\GearTray.exe`, one file of about 100 MB with .NET
included, and asks before it downloads or installs anything:

- the .NET 10 SDK: the official zip from Microsoft
  (`dotnet-sdk-10.0.x-win-x64.zip`), used only if it matches the SHA-512 in
  Microsoft's release list, unpacked into `.dotnet\`. A .NET 10 SDK already
  installed on the PC is used instead when there's no `.dotnet\`. Every build
  looks whether Microsoft has a newer one and offers it: the exe carries .NET
  inside it, so Windows Update doesn't patch that .NET, only a new build does.
  Microsoft releases fixes about once a month, so build and update GearTray
  now and then even when nothing in it has changed;
- .NET's runtime packages from nuget.org, which go inside the exe, into
  `.nuget\`;
- optional, for the CPU temperature on AMD Ryzen: PawnIO's signed
  `AMDFamily17.bin` next to the exe, and the PawnIO driver, which its own
  installer puts in system-wide (see below);
- optional: installing GearTray, or updating it (one admin prompt). That is
  `publish\GearTray.exe --install-startup` run as administrator, which also
  works by hand. It closes the running GearTray, starts the installed one and
  sets up its start at sign-in (again, if you had turned that off).

`.dotnet\` and `.nuget\` are gitignored, `nuget.config` is the only NuGet
config read, and apart from PawnIO nothing is installed machine-wide
(`global.json` holds the build to a .NET 10 SDK, so a newer major version can't
build it unnoticed). `build.bat -Yes` answers yes to everything,
`build.bat -NoOptional` yes to what the build needs and no to the rest (a newer
.NET too: it says when it builds with an older one), and
`build.bat -Check` also runs every offline check after the build
(`GearTray.exe --self-test`), stopping if one fails. Unless
Windows' long paths are turned on, the folder's own path must stay under about
90 characters: the SDK's deepest files are 160 characters further down, and
Windows stops at 260.

To update, press **Update** on the General tab, or run `update.bat`. It stops at
the first thing that's wrong, and until its last step the installed GearTray
runs on as it is:

1. every source file is compared, by its contents, with the version on GitHub;
   if any differs, or there are files GitHub doesn't have, it lists them and
   asks whether to go on;
2. a newer .NET 10 is fetched from Microsoft and checked against its SHA-512;
3. GearTray is built with it, and the new exe runs every offline check;
4. Microsoft Defender scans the new exe (if it's the PC's antivirus);
5. one admin prompt, and it is installed and started. If that fails, or the new
   one doesn't come up, stay up and answer, the one from before (kept as
   `GearTray.previous.exe`) is put back.

GearTray looks once a day whether there is a newer .NET than the one inside it,
in Microsoft's public release list (`releases-index.json` on
builds.dotnet.microsoft.com, 7 KB; the request says nothing about you or the
PC), and notifies you once per version. The General tab can switch that off.
Running `build.bat` again and saying yes to updating still works too, without
the comparison, the scan and the way back.

To remove it, choose **Uninstall** on GearTray in Settings > Apps > Installed
apps (or run `GearTray.exe --uninstall`). It asks whether your settings, log
and PC history should go too; then, after one admin prompt, it removes the logon task,
the Start-menu shortcut, the Installed apps entry and
`C:\Program Files\GearTray` (keeping its `Data` folder if you said no). The
exe the uninstaller runs from can't be deleted while it runs, so it is renamed
and Windows deletes it at the next restart. If you said yes,
`%APPDATA%\GearTray` goes too, with your normal rights, never with admin rights
(so not when the uninstall itself was started as administrator). Unticking
"Start GearTray when I sign in" on the General tab only removes the logon task;
GearTray opened from the Start menu then runs without admin rights, with
settings and a history of its own, until you choose "Restart with admin
rights".

The CPU temperature on the stats page needs the PawnIO driver
([pawnio.eu](https://pawnio.eu), installer from
[namazso/PawnIO.Setup](https://github.com/namazso/PawnIO.Setup/releases)) and
the signed `AMDFamily17.bin` from
[namazso/PawnIO.Modules](https://github.com/namazso/PawnIO.Modules/releases)
next to `GearTray.exe` (`--install-startup` copies it along). Without them the
page simply leaves the CPU temperature out. `build.bat` offers both: it takes
the latest releases from those two pages, uses them only if they match the
SHA-256 GitHub lists for them, runs PawnIO's installer only if it is validly
signed by namazso.eu, and leaves clicking through it to you. PawnIO is a
driver, so it is installed system-wide and listed in Installed apps, where it
can be removed again.

**Backup** on the General tab keeps dated copies of everything GearTray sets:
its own settings (the same JSON as `settings.json`), and in a part called
"Devices" what the mouse and the headset keep themselves, except the volume. A
copy is made shortly after a change, and a daily look catches what was changed
on a device. The last 20 are kept, among them the newest of each of the last ten
days that have one, in `Data\backups` and, if you choose one, in a second folder. **Put back** shows what a copy would change, and you tick what to
take: GearTray's settings (it restarts), the mouse, the headset. A device is
written only where it differs, with the same commands the tabs use, and read
again afterwards. The mouse's settings only go to the same model, and a button
action GearTray doesn't know is left out and named. Reading or writing all five
mouse profiles switches the mouse through them for a moment; the copies made by
themselves read only the one in use, except the first time, and have the others
as they were when GearTray last read or changed them.

**Export settings** saves the same into a file you choose, and **Import
settings** puts one back, for example on a new PC. Import and Put back first
show the macros and key remaps in the file, since GearTray will type them, and
refuse a file that isn't GearTray's settings. Whether the lights are off stays
as it is now. A value that
can't be used (a colour that isn't one, a number out of range, something
missing) gets its default or the nearest allowed value, here and at every
start, and the log says which.

With admin rights (the installed GearTray) the settings and the log
(`settings.json`, `log.txt`) are in `C:\Program Files\GearTray\Data`: you can
read them, only administrators can change them, and other people's accounts
and Store apps can't read them. Without admin rights they're in
`%APPDATA%\GearTray`. The installed GearTray never takes settings from
`%APPDATA%\GearTray` (any program of yours could change that file): without a
settings file of its own it starts with its defaults. Mouse and headset settings are
stored in the devices themselves; keyboard lighting is kept in `settings.json`
because the keyboard can't report its current effect, and is put back after
sleep, replugging or sign-in.

## Running with admin rights

A program running with admin rights has to be careful with everything the
user's other programs can change: they run without admin rights and could use
it to get them. GearTray:

- runs from `C:\Program Files\GearTray` and keeps its settings and log in its
  `Data` folder, both changeable by administrators only;
- starts with none of your environment variables. .NET acts on some before any
  of GearTray's own code runs, and a few of them (`CORECLR_PROFILER_PATH`,
  `DOTNET_GCPath` and others) name a library to load; any program can set
  variables for you, without admin rights, and Windows gives those to
  everything it starts for you. So the logon task runs
  `GearTray.exe --start-for <your account's ID>` for a moment as Windows'
  SYSTEM account, whose variables only administrators can change. That step
  takes nothing from you but who you are and starts the installed GearTray
  in your session, with your admin rights and a short list of variables from
  places only administrators can change (`Util/CleanStart.cs`). The task can
  be run by you, but changed only by administrators, and run as yourself
  instead of as SYSTEM it does nothing. The log says "clean environment" at
  each such start;
- loads Windows' libraries from Windows' own folder only, never from the
  folder it's started in or along `PATH`;
- opens the log and the settings folder through the desktop's Explorer, so the
  program showing them runs with your normal rights (which program opens a
  file type is set in per-user registry keys any program can change);
- hands the logon task to Windows directly, not through a file, and passes a
  change made with `--setting` on in its `Data` folder: in `%TEMP%` any program
  could change either on the way. Windows' own tools are started by their full
  path;
- takes imported settings only from a file you pick in its own window
  (General tab, Import settings), after showing you what the file would have it
  type, or from `--import-settings` on a command line that has admin rights
  too: Windows keeps that message from programs without them, and GearTray
  doesn't let it through. Any program can change a file in your folders, so
  look at that list, also for a file you exported yourself;
- writes copies of its backups into the second folder with your normal rights,
  not its own (`Util/AsUser.cs`): any program can change that folder, and could
  otherwise send the write somewhere else with a link;
- finds installed games in files and a registry value that other programs can change
  (`Util/InstalledGames.cs`). It never runs or writes anything there, reads only
  from this PC's drives and up to a size, and takes a name, a folder to compare
  with and a number. The worst another program can do with them is switch HDR on;
- changes Windows' settings from its own window and tray menu only, never because a
  file, a command line or another program asks (HDR for a game you ticked is the
  one exception): `Data\pc-settings.json` isn't part
  of the settings file or the backups, and an entry another program made for its
  start is only ever switched on or off, by its name;
- only opens `update.bat` through Explorer, with your normal rights, and takes
  from Microsoft's release list nothing but version numbers and dates. What it
  installs always goes through Windows' admin prompt: without that, any program
  that can change the source folder could get admin rights;
- takes from ASUS's list of downloads nothing but version numbers and dates too
  (`Util/FirmwareCheck.cs`), and never downloads firmware. The pages its buttons
  open are fixed addresses, opened with your normal rights;
- lets programs without admin rights ask it for two things only: to show its
  window, and to write `status.json` into its own folder (`--status`). Neither
  request carries a path or any data. (Explorer's notice that the taskbar was
  restarted is let through as well.) An installer or a command line only talks
  to a window that really belongs to a GearTray.exe;
- doesn't act on keys sent by programs without admin rights (Windows marks
  them): they don't start key or text macros, aren't remapped and aren't
  recorded into a macro, since what GearTray types in answer would reach
  windows those programs can't type into. Screen keys and shortcut blocking
  still apply to them, as neither types anything on their behalf.

What's left:

- **UAC prompts you approve.** Installing, uninstalling and "Restart with admin
  rights" without the logon task go through Windows' prompt, which starts
  GearTray with your environment variables, as it does any program. A program
  already running as you could wait for that. Approve a prompt for GearTray
  only when you have just asked for one.
- **The build.** GearTray is built, and installed from, a folder your programs
  can write to, and the exe isn't signed. `build.bat` keeps the exe from being
  changed between building and installing it, and an update compares the source
  with GitHub and has Defender scan the exe. That catches a changed file and
  known malware, not a program that goes after the tools in this folder: the
  comparison itself (`build.ps1`, `git.bat`, `.mingit\`, the address in
  `.git\config`) or the .NET SDK in `.dotnet\`. An install is only as
  trustworthy as the PC it's built on.
- **File dialogs** (Export and Import settings, the backup folder) run with GearTray's admin
  rights, and so would a program you started from their right-click menu.

Doing away with these would take a separate admin service, with GearTray itself
running without admin rights.

## Command line

The same exe has a command-line mode, used for testing. Output goes to the
console when redirected, or to a file with `--out FILE`. `--trace` logs every
HID report. Several commands can be chained with `;;` (one UAC prompt for a
whole test run), except `--screenshot` and `--uninstall`.

```
--help                               every command by name
--probe                              read-only report of every device
--list-hid                           every HID interface Windows has
--mouse dpi1=800 polling=1000 ...    dpi1..dpi4, polling, debounce, angle=on|off, angletune, accel, decel,
                                     lod=low|high, sleep=MIN, lowbatt=PCT, stage
--mouse-light MODE [RRGGBB] [BRIGHT] [--save]
--mouse-button-test                  remaps the wheel click to Back, reads it back, puts back what it did before
--kb-light EFFECT [RRGGBB] [BRIGHT] [--save]
--kb-gamemode on|off                 the keyboard's game-mode light
--kb-polling                         read the keyboard's polling rate
--kb-frame-test SECONDS              scrolling rainbow, per key, then the saved keyboard look back
--kb-keys-test SECONDS               W A S D green, arrows blue, Esc red, left underglow yellow, then the saved look back
--kb-effect-test ambient|audiometer|ripple SECONDS
--kb-exit-test                       from a pink frame to static green, then to Wave (leaving per-key mode), then the
                                     saved look back, also stored in the keyboard
--kb-hook-test                       the keyboard hook removed behind its back, then F24 pressed: does the watchdog put
                                     it back? Then the hook, a macro recording and a key box in a small window of
                                     GearTray's own (types keys on the desktop)
--shortcut-test                      offline checks of the Shortcuts list and the key handling (nothing typed, no Windows
                                     setting touched)
--shortcut-hook-test                 Alt+F24 made a blocked shortcut and pressed 25 times: the hook must answer fast and
                                     never be dropped (types keys on the desktop)
--shortcut-live-test                 a tap of the Windows key and Win+R with the default rows blocked: neither Start nor
                                     the Run box may open (types keys on the desktop)
--shortcuts-preview FILE [dark|light]
                                     the whole Shortcuts list with its defaults, as a picture
--headset noise=anc sidetone=1 ...   noise, transparency, sidetone, mic, micled, autooff, oled, eq, eqbands
--screen-test SECONDS                GearTray's screen with its page rotation on the base station, then the screen back
--screen-preview FILE.png            every screen page as a picture (no device needed)
--screen-data [N]                    what Now playing and PC stats read, N times a second apart
--screen-speed                       how long a whole and a half picture take to reach the base station
--display-requests                   a check of the powercfg /requests reader, then the programs keeping the display on
                                     now (admin)
--fps-test SECONDS [kernel]          present calls per second of every process (admin); kernel: also DxgKrnl's, by event
--fps-watch PID SECONDS [ID]         the FPS counter on one process, once a second, then its CPU time (admin)
--is-game PATH                       whether GearTray takes this exe for a game, asked as the running app asks
--games                              the games in Windows' own list, each marked whether GearTray takes it for a game
--cpu-temp                           CPU temperature through PawnIO, three readings (admin)
--recovery-test                      the GPU library and PawnIO let go of and set up again, and the keyboard's connection
                                     reported dead: does each come back?
--xbox                               Xbox controllers: XInput state, battery, ids, firmware
--xbox-light MODE [0-47]             off|on|blinkfast|blinkslow|fadeslow|fadefast
--xbox-light-test                    brightest, very dim, slow fade, then Windows' level again
--tablet [SECONDS]                   Wacom tablet: details, then the pen, ExpressKeys and battery as reported (the cursor
                                     doesn't move)
--tablet-drive [SECONDS]             the pen moves the cursor for a while (30 s), with the saved tablet settings; first a
                                     check that Windows takes the pen's input
--tablet-test                        offline checks of the pen report and the tablet-to-screen mapping
--screens                            the connected monitors, whether each is on, and its output
--switch-screen                      show only the next monitor, as a "switch screen" macro does (changes the display setup)
--show-screens N [N…]                show exactly these screens, numbered left to right, as screen keys held together do
                                     (changes the display setup)
--screen-keys                        Print Screen, Scroll Lock and Pause become screen keys 1, 2 and 3, in place of the
                                     older screen macros (changes settings.json; admin for the installed GearTray's)
--add-screen-macro both|switch VK NAME
                                     a "show both screens" or "switch screen" macro on the key VK (hex), unless that key
                                     already starts a macro (changes settings.json; admin as above)
--screen-keys-test                   offline checks of the screen keys: held keys, numbering, closing gaps, the way back
--switch-notice-preview FILE.png     the "Keep this screen?" notice in the light and the dark look, side by side
--sample-test                        screen sampler check (no device needed; flashes the main screen)
--ambient-test [screens]             offline checks of a turned screen's picture; screens: also this PC's own screens
--audio-test                         audio meter check (no device needed)
--settings-test                      a broken settings file in a temp folder: set aside, the last start's copy used, the
                                     user told; values that can't be used put right; export and import
--clean-start-test                   offline checks of the clean start: the variables GearTray gets, that it runs with
                                     only those, the logon task and the rights the installer gives
--install-startup / --uninstall-startup
                                     install this exe and start it / remove the logon task (admin). --install-startup
                                     update: put the one from before back if the new one doesn't come up
--start-installed                    start the installed GearTray through its logon task, as the Start menu does (no admin
                                     rights needed)
--start-for ID                       what the logon task runs, as SYSTEM (see "Running with admin rights"); by hand it
                                     does nothing
--uninstall                          remove GearTray (what Installed apps runs)
--self-test                          every offline check in turn (no device, no admin rights, nothing typed or shown, only
                                     temp folders written), then a summary; exit code 0 = all passed
--setting [NAME [VALUE]]             every setting, one (e.g. Tablet.LeftHanded), or a change to one: the running GearTray
                                     restarts with it; reading needs no admin rights
--status [json]                      what the running GearTray knows now: devices, batteries, CPU temperature, game mode,
                                     program profile, tablet driver (json: for scripts and agents); no admin rights needed
--sound-test [live]                  offline checks of when sound follows the headset, and this PC's outputs; live: also sets
                                     each default output to what it is already, to see whether Windows takes that
--backup-test                        offline checks of the backups on a made-up mouse and headset, in a temp folder
--update-test [ask]                  offline checks of which .NET and firmware are newer; ask: also asks Microsoft and
                                     ASUS now
--pc                                 the settings on the PC tab as Windows has them now, and what they were before GearTray
                                     changed them (only reads)
--pc-test                            offline checks: Windows' settings changed and put back on a stand-in, the refresh rates
                                     over a screen switch, "what stands out", before and after
--hdr [ask]                          the screens' HDR, the installed games and whether HDR comes on for each (only reads);
                                     ask: also asks Steam and Microsoft now
--hdr-watch SECONDS                  start a game meanwhile: when Steam's note, its first program and its window come, and
                                     when HDR is on (only reads)
--hdr-switch-test                    the main screen's HDR switched and back: how long it takes, and whether the refresh rate
                                     stays (the screen goes black for a moment)
--hdr-test                           offline checks of HDR in games on a made-up PC: when it's on, which games are found,
                                     what the stores' answers mean
--export-settings FILE               the running GearTray writes its settings to FILE, as Export settings does, with the
                                     mouse's and headset's as last read (with none
                                     running, the installed GearTray's saved settings are copied)
--import-settings FILE               the running GearTray takes FILE's settings and restarts with them, as Import settings
                                     does, but leaves the mouse and headset alone; this waits for the new GearTray
--open-test PATH                     open PATH through the desktop's Explorer, as the Open buttons do with admin rights
--write-icon FILE.ico [PREVIEW.png]  write the app icon (and a sheet of all its sizes) from the logo drawing
--theme-preview FILE.png             a sample window and menu in the light and the dark look, captured from the screen
--weather PLACE                      look a place up and print its weather now (Open-Meteo)
--screenshot DIR [--history HDIR]    render each settings tab to a PNG (the Insights tab from the history in HDIR)
--history-sample DIR                 write a made-up history (with this PC's real hardware list) for previews
--history-bench SECONDS [nobusy]     what recording the history costs: each reading's parts, CPU use, file sizes
--history-gaps-test                  offline checks: a file held open by another program loses no rows, a crash keeps its
                                     game session, a session the PC slept through counts only the time the game ran,
                                     small traffic adds up, compressing, deleting
--history-repair [DIR]               blank impossible GPU and network readings and work those days' summaries out again;
                                     without DIR the real history (changes it; admin for the installed GearTray's)
--history-repair-test                --history-repair on a made-up history in a temp folder
--busy-test                          offline checks of "what was busy", memory nearly full and the startup list's rules
--busy-bench                         what a process snapshot and a per-program GPU reading cost
--startup-check                      the programs that start by themselves on this PC, and a check of the diff (admin)
--hardware                           the hardware list, disk health and the last 30 days of Windows' problem reports
--endsession-test                    a pretend game session, then Windows' shutdown messages: is everything saved?
```

A command that fails, or a test that finds something wrong, exits with another
code than 0. An unknown or mistyped command (also after `--trace`, and after
`;;`) prints "Unknown command" and exits with code 2; it never starts GearTray.
`--screenshot` only renders the window: no second tray icon, no keyboard hook,
nothing drawn on the base station, nothing written to the history or the
settings. `--screen-keys`, `--add-screen-macro` and `--history-repair` on the
real history refuse while GearTray runs, since it would write over their
change or into the same files. `--history-sample DIR` writes only into a new
or empty folder, or one holding an earlier sample (it leaves
`geartray-sample.txt` there). `--startup-check` needs admin rights and says so.
`--status` asks the running GearTray to write `status.json` next to its
settings, then shows it. GearTray builds it from what it already has (the
last battery readings, the device list, the last PC sample), so asking reads
no device, and any command line may ask: the request carries nothing, and
GearTray only writes into its own folder. `--export-settings`,
`--import-settings` and a change with `--setting` ask the running GearTray
too, so scripts and tests can work with its settings without operating its
window. `--setting` reads the saved settings itself, and you may read
them; a change goes to GearTray as an import, after the value has been
checked against the setting (a number in its range for a number, a known name
for a choice, a colour for a colour). The installed GearTray has admin rights, so exports, imports and
changes need a command line with admin rights too, and say so otherwise. An
import is checked before it is handed over: a file that isn't GearTray's
settings is refused and nothing restarts.
`--kb-keys-test`, `--kb-frame-test` and `--kb-exit-test` put the saved
keyboard look back afterwards, and `--mouse-button-test` what the wheel click
did before. `--tablet` and `--tablet-drive` switch the tablet to the reports
they read only if it isn't sending them already, and `--tablet-drive` lets go
of every button the pen held when it ends. `--fps-test` and
`--fps-watch` use a trace session of their own and leave a running GearTray's
FPS counter alone. Lines that command-line runs write to the log are marked
`(cli)`, and logged errors carry the stack trace.

## How it talks to the devices

| Device | Transport | Sources |
|---|---|---|
| ROG mouse | 64-byte output reports, report ID 0x03, interface 2 collection 3 (usage page 0xFF01); the paired model from collection 1 (`01 A0`). By cable (0B05:1A92): the same commands on interface 0 (usage page 0xFF01), without a report ID (0x00); the product ID names the model | [G-Helper](https://github.com/seerge/g-helper), [libratbag](https://github.com/libratbag/libratbag) |
| Razer keyboard | 91-byte feature reports (report ID 0 + Razer's 90-byte report, XOR checksum) on interface 2, the mouse-usage collection; extended-matrix class 0x0F, custom frames row by row | [OpenRazer](https://github.com/openrazer/openrazer), [OpenRGB](https://gitlab.com/CalcProgrammer1/OpenRGB), [Polychromatic](https://github.com/polychromatic/polychromatic) |
| Arctis base station | 64-byte output reports, report ID 0x06, interface 4 collection 1 (usage page 0xFFC0); `06 09` saves; the screen takes 1024-byte feature reports | [HeadsetControl](https://github.com/Sapd/HeadsetControl), [Linux-Arctis-Manager](https://github.com/elegos/Linux-Arctis-Manager), [arctis-omni-linux](https://github.com/LDCanetti/arctis-omni-linux) |
| Xbox controller | XInput (`xinput1_4.dll`, including its unnamed exports for the Xbox button, ids and power-off); Windows.Gaming.Input for the trigger motors; Windows' Xbox driver (`\\.\XboxGIP`) for the light and the firmware version, sending only the GIP LED command | [Microsoft XInput docs](https://learn.microsoft.com/windows/win32/api/xinput/), [SDL](https://github.com/libsdl-org/SDL), [xbledctl](https://github.com/Leclowndu93150/xbledctl), [MS-GIPUSB](https://learn.microsoft.com/openspecs/windows_protocols/ms-gipusb/), [Linux xpad](https://github.com/torvalds/linux/blob/master/drivers/input/joystick/xpad.c) |
| Wacom tablet | the vendor-defined collection (usage page 0xFF0D) by USB; feature report `02 02` selects the tablet's own reports, sent only if it isn't in that mode already: 0x10 pen (24-bit X and Y, pressure, hover distance, buttons), 0x11 ExpressKeys, 0x13 battery (percent and a charging bit). The area's size comes from the report descriptor. The pen becomes mouse input through SendInput, absolute across the whole desktop | [Linux wacom](https://github.com/torvalds/linux/blob/master/drivers/hid/wacom_wac.c), [OpenTabletDriver](https://github.com/OpenTabletDriver/OpenTabletDriver) |

Every HID command runs on one device thread, so the UI never blocks and a
device never sees two commands at once (the tablet's reports are read on a
thread of their own). Writes that only need to last until the next power cycle
(re-applying at startup, streamed frames) are sent without saving, so the
devices' flash is written only when you change a setting. The one exception may
be the keyboard's game-mode light: the only command known for it is the one
that also stores it.

## Source layout

```
GearTray/
├── GearTray.ico            the app icon, written from UI/Logo.cs by --write-icon
├── Program.cs              entry: tray mode, CLI, single instance
├── Cli.cs                  command-line mode (Cli.Checks.cs, Cli.Pc.cs, Cli.Hdr.cs: more of its offline checks)
├── HistorySample.cs        the made-up history for previews, and the history's tests and measurements
├── Hid/                    SetupAPI enumeration, overlapped HID I/O, feature reports
├── Devices/                one class per device, the keyboard's LED map, Xbox controllers, the device thread
├── Effects/                Ambient (DXGI / GDI screen sampling), audio meter, ripple, base-station screen
├── Input/                  keyboard hook (shortcuts, remaps, macros, screen keys), macro player, game detection,
│                           the Shortcuts list and its blocker, the tablet's pen driver
├── UI/                     tray icon, logo, light/dark theme, settings window (one file per tab), keyboard painter, controller view
└── Util/                   settings, log, elevation, the logon task and its clean start, PC stats and the shared
                            sampler, the history (recorder, hardware list, disk health, Windows' problem reports),
                            the PC tab's settings, HDR in games
```
