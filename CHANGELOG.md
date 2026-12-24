# Changelog

## 0.30.0 (2026-12-24)

- **HDR in games.** Windows has one HDR switch for a whole screen, and the
  desktop looks better without it. Turned on, the new block on the PC tab keeps
  HDR off on the desktop and switches it on while a ticked game runs. A game is
  ticked by itself if Steam or the Microsoft Store lists HDR for it, and your
  own tick always counts. Not every game with HDR is listed, so GearTray says
  so once when you've played one without it. Games from Steam, Epic, GOG, the
  Xbox app and Windows' own list are found. You choose on which screens. Off
  until you switch it on.
- **HDR for once, in the tray menu.** "HDR for the next game" switches it on
  before the game starts, for games that only look for HDR then. "HDR for this
  video" keeps it on until no video has played for five minutes, or the browser
  is closed; reload the page after switching it on.
- **Command line.** `--hdr` lists the games, `--hdr-watch` shows when a starting
  game can be noticed, `--hdr-switch-test` switches HDR and back, and
  `--hdr-test` is new in `--self-test`. `--status` says what HDR is on for.

## 0.29.0 (2026-12-23)

- **Newer firmware is noticed.** Once a week GearTray looks whether ASUS has a
  newer BIOS for the motherboard or new firmware for the mouse, and whether an
  Xbox One S controller still has firmware from before 2021. It notifies you once
  per version, and the new Firmware block on the General tab says what is known
  and opens the maker's page. It installs nothing. ASUS is asked with the names
  of the motherboard and mouse only, and the check can be switched off.
- **A reminder for the rest.** Razer, SteelSeries and Wacom publish nothing a
  program could compare, so for the keyboard, headset and tablet the block has a
  button to the maker's page, and GearTray reminds you twice a year to look.
- **An update no longer stops because the PC is busy.** One of the offline checks
  failed while three other programs used more of the CPU than its own test did
  (Steam downloading a game, say). It now measures what really was busy.

## 0.28.0 (2026-12-23)

- **PC tab: Windows' own settings.** Each screen's refresh rate and HDR, mouse
  acceleration and pointer speed, the power plan and when the screens turn off
  and the PC sleeps, the programs that start with Windows, Windows' Game Mode and
  background recording. A change counts at once, only when you click, and "Put
  back" brings back exactly what was there before GearTray changed it. The
  hardware (the graphics card's power and limits, fan, clocks, temperatures) is
  only shown.
- **Refresh rates that last.** A new rate goes back by itself after 15 seconds
  unless you keep it. The rate you choose for a screen also stays when the screen
  keys switch screens: Windows remembers one for each combination, so it could
  come up on another.
- **Insights: what stands out.** At the top, only what is worth doing something
  about, with a button to the setting: a screen below its refresh rate, a new
  program that starts with Windows, a disk warning, heat, and stutter while
  background recording is on.
- **Insights: before and after a change.** A game's frame rate, 1% low, GPU
  temperature and power before and after a change on the PC tab or a new graphics
  driver, once there are enough sessions on both sides.
- **Notifications** about a new program that starts with Windows open its switch
  on the PC tab.
- **Command line.** `--pc` lists those settings; `--pc-test` is new, and
  `--self-test` runs it.

## 0.27.0 (2026-12-23)

- **Backups, with the mouse and headset in them.** What the devices keep
  themselves (DPI, buttons, lighting and the rest of all five mouse profiles;
  the headset's EQ, microphone, noise control and so on) was in no file. Now a
  dated copy of everything is made shortly after a change, and the last 20 are
  kept, one for each of the last ten days among them. A second folder, on another drive say, can get them too: GearTray writes
  there with your normal rights, and says so when it hasn't been able to for a
  week. "Put back" on the General tab shows what would change, takes back
  GearTray's settings, the mouse or the headset, and reads the device again to
  see whether it took. Export and Import settings use the same file; older
  files still import. No new commands are sent to the devices.
- **A newer .NET is noticed, and one click updates.** GearTray.exe carries .NET
  inside it, which Windows Update doesn't patch. GearTray now asks Microsoft's
  public release list once a day (it can be switched off) and notifies you.
  Update on the General tab, or `update.bat`, compares every source file with
  the version on GitHub, fetches and checks the newer .NET, builds, runs the
  offline checks, has Microsoft Defender scan the new exe, and installs it after
  one admin prompt. If the new GearTray doesn't come up, the one from before is
  put back.
- **Sound follows the headset.** Turned on, what plays on the other output you
  chose moves to it; turned off, sound moves away after ten seconds (a battery
  swap doesn't count). Off until you switch it on, on the Headset tab. The base
  station stays an output with the headset off, so Windows doesn't do this.
- **Screen keys have a block of their own** on the Keyboard tab, a key per
  screen with the screen's name. The Macros block can now be hidden without
  losing them, and one key for two things is refused.
- **Disk warnings.** A notification when a drive has less than 10% and less
  than 50 GB free, and when an NVMe disk is 90% worn, short of spare, or reports
  a fault itself. Each comes once for as long as it lasts.
- **Notifications** open the tab they are about.
- **Command line.** `build.bat -Update` is what `update.bat` runs.
  `--sound-test`, `--backup-test` and `--update-test` are new, and `--self-test`
  runs them. A build no longer takes in MSBuild files from folders above this
  one.

## 0.26.0 (2026-12-22)

Getting ready for 1.0.0: a review of all the code, and the fixes for what it
found.

- **No program can get admin rights through GearTray's start any more.** The
  logon task started GearTray with your environment variables, and .NET loads a
  library some of them name (its profiler settings, and `DOTNET_GCPath`), so
  any program running as you could have had its code loaded with admin rights.
  The task now runs a short step as Windows' SYSTEM account, which starts
  GearTray for you with a short list of variables only administrators can
  change. The log says "clean environment" at each such start. Installing
  replaces the old task. When GearTray can't be started this way, it says so
  and offers to open without admin rights.
- **More for a program with admin rights.** A change made with `--setting` no
  longer passes through `%TEMP%`, where another program could have swapped it
  for one with a macro. Import settings shows every macro and key remap in the
  file, whole, before it takes them. The `Data` folder can be read by you and
  administrators, no longer by every account and Store app on the PC. Windows'
  libraries are loaded from Windows' folder only. A window that only pretends
  to be GearTray's no longer gets its messages.
- **The keyboard hook works in GearTray's own windows.** Since 0.16.0 Windows
  didn't call it there: recorded macros stayed empty, and blocked shortcuts and
  remaps didn't count while the settings window was in front. (Windows leaves
  out a program's keyboard hook in its own windows if the program also takes
  raw keyboard input, which the hook's watchdog did.) The watchdog took that
  for a removed hook and filled the log with "it had stopped being called". A
  "press a key" box now takes any key as it is, also one that starts a macro or
  is remapped, and Print Screen. The hook's thread goes ahead of busy programs.
- **Macros.** Recording ends when you switch to another window, instead of
  taking what you type there. A macro recorded with a key still down lets go of
  it at the end. "On / off" waits for Apply.
- **A damaged setting can't stop GearTray.** `null`, a colour that isn't one, a
  number out of range or an unknown choice in `settings.json` (edited by hand,
  imported, or set with `--setting`) could keep GearTray from starting, and the
  backup got the same value. Each is now put right on its own, and the log says
  which. A settings file another program holds for a moment isn't taken for
  broken.
- **Settings window.** Changes you haven't applied stay when a device connects
  or a program switches something. Apply on the Keyboard tab changes the
  lighting only if you changed it, and works only once the tab is filled in
  (before that it would have deleted every macro and remap). The Mouse tab
  doesn't save one profile's settings into another that a program profile has
  switched to meanwhile. The list on the General tab can no longer be hidden
  for good, and keeps its place. Ticking "Start GearTray when I sign in" in a
  GearTray that isn't installed no longer freezes and closes it. A connected
  controller shows without Refresh.
- **Lights.** A keyboard that was never set up in GearTray no longer stays dark
  after the screen was off. "Keyboard and mouse lights off" ends for both when
  you set new lighting for either.
- **Screen keys.** Pressing a second screen key because the first one's screen
  is dark no longer makes "Keep this screen?" go back to the dark one. An error
  from Windows in the middle of a switch no longer skips the way back.
- **Ambient** follows the main screen when its own is turned off, instead of
  freezing, shows an upright screen the right way round, and goes back to the
  graphics card's picture after starting on the lock screen.
- **Base station.** The screen goes dark (or is given back) when Windows shuts
  down, so no clock stands still on it. After an error it pauses for 5 seconds
  instead of trying five times a second.
- **After a game,** the mouse gets its own profile back also when it was asleep
  or Windows shuts down, and a program's EQ doesn't stay in the base station
  when something else was saved meanwhile. A device whose connection was lost is
  tried again every minute. The pen lets go of its button when a UAC prompt came
  up while it was down.
- **History.** Network totals count small traffic (0.04 MB/s was rounded to
  nothing). One power cut is one problem, not two; a blue screen isn't called a
  game's crash; a session's length doesn't include sleep. Defender's lines write
  your folder as `%USERPROFILE%` everywhere. Hidden scheduled tasks and
  programs in folders that only look like Windows' own are noticed. Events
  aren't missed when the PC's clock was ahead. "Delete all history" doesn't
  bring the last 30 days back. A file that was deleted meanwhile gets its header
  again, and compressing can't add rows twice. Notifications that waited for a
  game to end are kept over a shutdown.
- **build.bat** says when Microsoft has a newer .NET 10 and offers it: the exe
  carries .NET inside, so only a new build brings its security fixes. A
  mistyped switch is an error, a download without a published checksum isn't
  used, and the exe can't be swapped between building and installing.
- **Command line.** Commands and tests that fail say so in their exit code.
  `--help` lists the commands, `--start-installed` starts the installed
  GearTray without a prompt. `--clean-start-test` and `--ambient-test` are
  new; `--self-test` runs both, and no longer writes to GearTray's log.

## 0.25.0 (2026-12-21)

Easier to change, check and verify, also for coding agents.

- **`--self-test`** runs every offline check in turn, each in its own process
  with a time limit: the settings file, the tablet, screen keys, the Shortcuts
  list, "what was busy", the history's gaps, repair and shutdown saving, and
  the audio meter. It prints PASS or FAIL for each and a summary; exit code 0
  means all passed. `build.bat -Check` runs it after the build and stops if a
  check fails.
- **`--setting`** gives the settings window's settings without the window:
  alone it lists them all, with a name it shows one (`Tablet.LeftHanded`), and
  with a name and a value it changes that one. The running GearTray restarts
  with the change. A value that doesn't fit the setting is refused first.
  Reading needs no admin rights; a change to the installed GearTray needs a
  command line with them.
- **`AGENTS.md`** (and `CLAUDE.md`, which points to it) tells coding agents
  how to build, check and verify GearTray, and what they must leave to a
  person: admin prompts, pushing, changing devices.

## 0.24.0 (2026-12-21)

- **`--status`.** Asks the running GearTray what it knows right now and shows
  it: each device and whether it's connected (or why it can't be used), the
  last battery readings, Xbox controllers, the CPU temperature, game mode, the
  game and program profile, and whether GearTray's tablet driver is on.
  `--status json` gives the same as JSON for scripts and agents. GearTray
  builds it from what it already has, so asking reads no device, and it works
  from any command line, also without admin rights: the request carries
  nothing, and GearTray writes the answer only into its own folder
  (`status.json` next to its settings).

## 0.23.0 (2026-12-21)

GearTray builds as one exe with .NET included, and settings move as a file.

- **build.bat does the whole setup.** It builds `publish\GearTray.exe` with
  .NET inside (about 100 MB), so the PC needs no .NET runtime, and it asks
  before each download or install. It gets the .NET 10 SDK into `.dotnet\`,
  checked against the SHA-512 in Microsoft's release list, and .NET's runtime
  packages into `.nuget\`. For the CPU temperature on AMD Ryzen it can fetch
  PawnIO's signed `AMDFamily17.bin` next to the exe and run PawnIO's installer,
  the one thing that goes in system-wide: only if the downloads match GitHub's
  checksums and the installer is validly signed by namazso.eu. Last, it offers
  to install or update GearTray. `-Yes` and `-NoOptional` answer for you. The
  work is in `build.ps1`, which `build.bat` starts.
- **Export and Import settings.** The General tab's new Settings file block
  saves all settings into a file you keep, and imports them again, for example
  after installing on a new PC. Import refuses a file that isn't GearTray's
  settings, asks first, and restarts GearTray to use them. The new GearTray
  waits until the old one has let go of the devices.
- **Export and import from the command line.** `--export-settings FILE` and
  `--import-settings FILE` ask the running GearTray to do what the two buttons
  do, so scripts and tests needn't operate its window. An elevated GearTray
  takes them only from a command line with admin rights (Windows keeps the
  message from other programs), since imported settings can hold macros it
  types.

## 0.22.0 (2026-12-20)

A Wacom drawing tablet's pen works without Wacom's driver.

- **Wacom Intuos (S and M, and the Bluetooth models by USB cable).** With no
  Wacom driver installed, GearTray reads the pen and moves the cursor: hold
  the pen over the tablet to move it, touch to click. The side buttons
  right-click and middle-click by default (or back, forward, nothing). The
  tablet stands for the main screen, a chosen screen or all of them. It keeps
  the screen's proportions so circles stay round, or stretches to use the
  whole tablet, and it can be turned around for the left hand. A second tap
  close to the first lands on the same pixel, so double-clicks work. Apps see
  a mouse: no pressure or tilt.
- **Tablet tab.** Connection, active area, battery and charging, the pen and
  the ExpressKeys live, and the pen's settings, which take effect at once. The
  tray menu and tooltip show the tablet's battery, and the history records it.
- With Wacom's driver installed, GearTray leaves the pen to it.
- `--tablet`, `--tablet-drive` and `--tablet-test` on the command line.

## 0.21.1 (2026-12-14)

A round of fixes from a full review of the code.

- **FPS goes blank when a game stops drawing.** Minimised or paused, a game
  kept its last FPS on the base station and in the history. The trace's time
  stamps came as clock time, not as the counter GearTray compares them with,
  so "nothing for 3 s" never fired. They now stay counter ticks.
- **Screen keys hold up better.** When a set of screens is made by turning
  every screen on and then the others off, GearTray now waits until the wanted
  screens stay on and tries up to three times before giving up: a screen that
  had just woken could drop off for a moment, and that made one switch fail on
  14 December. The last resort no longer hands Windows a screen that isn't
  there. "Keep this screen?" is asked by what is really showing, also after a
  switch that failed halfway, and a switch back that fails turns every screen
  on.
- **Clicking a notification opens Insights.** It never did: the click was
  checked against the tray icon's balloon title, which showing a notification
  doesn't set.
- **Typing isn't blocked after Win+L.** A Windows key let go on the lock screen
  never reached GearTray, so with the Shortcuts list on, ordinary keys were
  taken for Win+key and blocked until the Windows key was tapped again. GearTray
  now asks Windows whether the Windows key is really down.
- **Keyboard hook.** Keys sent by programs without admin rights no longer start
  key or text macros, aren't remapped and aren't recorded into a macro (screen
  keys and shortcut blocking still apply), so such a program can't type with
  GearTray's admin rights. An error inside the hook passes the key on instead
  of ending GearTray. The watchdog writes to the log from another thread, not
  from the hook's own, and says what it knows ("it had stopped being called")
  instead of always blaming a slow answer.
- **Macros.** A screen key pressed while a macro plays (or a macro while a slow
  screen switch runs) is no longer lost. A macro on Ctrl, Shift or Alt + key
  waits (up to half a second) until those are let go, so Ctrl+F5 playing "a"
  no longer gives Ctrl+A. Sending Pause no longer sends Ctrl.
- **Windows' shortcut settings.** A `windows-shortcuts.json` that can't be read
  is left alone, with Windows' settings as they are, instead of having the
  values GearTray already changed saved over the originals.
- **FPS counter, further.** A trace stopped from outside is noticed and started
  again. The DirectX providers are enabled for their present events only (the
  old way if Windows refuses the filter). A trace left running by a GearTray
  that crashed is stopped at the next start. A failed DxgKrnl add is tried
  again once a minute, not every second with a warning each time.
- **Sensors.** The PawnIO handle isn't left open when the module file can't be
  read. The first CPU reading after start is a real one, not 0 %. NVML's
  functions are looked up before it is started.
- **Devices.** A keyboard that Windows lists but that doesn't answer no longer
  causes rescan after rescan. A keyboard opened again after its connection died
  gets its look back. The Razer keyboard's fallbacks also catch the error the
  HID layer really throws. A program profile's headset EQ is no longer saved in
  the base station on every switch; an active profile's mouse profile and EQ
  are put back when GearTray exits; and the log no longer names the program
  that came to the front when a profile ends.
- **Keyboard effects.** A frame equal to the last one isn't sent again (except
  every 2 s), so a quiet audio meter or a still picture doesn't keep the device
  thread busy. A stop that timed out can no longer leave two effect threads
  running.
- **Base-station screen.** A late update while GearTray exits can't crash it.
  "Keep the screen on while a video plays" has a real 5 s limit on powercfg
  and tries again 10 minutes after a failure instead of never. A media player
  that doesn't answer is asked again only after 15 s, with its last title kept
  meanwhile. A failed weather request for the old place no longer delays the
  new place.
- **History.** The compress and keep-for rules also apply to files written
  since GearTray started. Compressing is safe against a crash or power cut
  (written beside the old file, flushed to the disk, then swapped), and only
  one clean-up runs at a time. A file's age comes from the date in its name, so
  a repair doesn't make old files new. The event readers' marks are saved
  before the daily part, and each daily step runs on its own. No false "stopped
  unexpectedly" after switching the history on mid-run. A line cut short by a
  power cut no longer swallows the next row. Defender's file paths are written
  without the download address and with the user's folder as `%USERPROFILE%`,
  and an address excluded from its scans without the address. No second set of
  disk rows for one day. The day's summary includes its last minute. Busy, hot
  and memory notifications aren't held back while the hourly upkeep runs.
- **Settings window.** A closed window is let go of straight away. Sliders,
  number boxes and the server name are saved once the changes pause, not on
  every step. The "Start GearTray when I sign in" box no longer runs schtasks on
  the window's thread. On exit the window closes before the keyboard hook and
  the effects are shut down.
- **Command line and tests.** An unknown or mistyped command (also after
  `--trace` or `;;`) prints "Unknown command" and exits with code 2; it used to
  start GearTray, which opened the running GearTray's window. `--screenshot`
  only renders the window: no second tray icon, keyboard hook or base-station
  screen, and nothing written to the history or the settings. `--screen-keys`
  and `--add-screen-macro` refuse while GearTray runs, as `--history-repair` on
  the real history already did. `--history-sample DIR` writes only into a new
  or empty folder, or one holding an earlier sample (`geartray-sample.txt`).
  `--startup-check` needs admin rights and says so. `--kb-keys-test`,
  `--kb-frame-test` and `--kb-exit-test` put the saved keyboard look back, and
  `--mouse-button-test` what the wheel click did before (not always middle
  click). `--fps-test` and `--fps-watch` use their own trace session and leave
  a running GearTray's FPS counter alone. `--settings-test` puts the settings
  path back for the commands after it. The self-tests use temp folders with
  random names. `--shortcut-test` has two new offline checks for the Windows
  key fix. Lines logged by command-line runs are marked `(cli)`, and logged
  errors carry the stack trace.
- README: brought in line with the code (exe size, the mouse by cable, game
  mode, the Shortcuts list, screen keys, the settings import that's gone, what
  the history names, the stutter rule, keys from programs without admin
  rights, the whole command list, the source layout); a `global.json` keeps
  the build on a .NET 10 SDK.

So far the FPS in a game, the screen keys on the three monitors, the
notification click and typing after Win+L have only been checked by reading
and offline tests, and want a look in real use.

## 0.21.0 (2026-12-14)

- **Notifications when something looks wrong.** A new Notifications section
  on the Insights tab, on by default, with five kinds that can each be
  switched off:
  - Defender: a threat it didn't deal with, protection turned off, tamper
    protection stopping a change, or something new excluded from its scans.
    Threats it quarantined itself and your own restores are left out, since
    Defender shows its own notification for those.
  - A new program set to start by itself: Windows' own programs are left out,
    but script hosts (powershell.exe, rundll32.exe…) and new kernel drivers
    outside the driver store are included.
  - A game crash, an unclean shutdown, hardware, driver and disk errors, and
    (new, checked daily) a disk's media-error count going up.
  - Busy without a game: the GPU for 10 minutes, the CPU for 30 (not while
    Defender, Windows Update or the search index is the busiest), uploading
    1 MB/s or more for 10 minutes, or memory nearly full.
  - Running hot: the CPU at 95 °C or the GPU at 85 °C for 2 minutes.

  Each kind comes from its part of the recording. The hourly ones arrive as
  one notification, nothing older than a day notifies, and live ones come at
  most once an hour each. While a game runs they wait until it ends. Clicking
  one opens Insights. There's a "Show a test notification" button. The log
  keeps only the title, since the text can name programs.
- "What was busy" also records uploading without a game (1 MB/s for 10
  minutes or more: how much was sent and the busiest program on the CPU
  meanwhile, as a hint) and running hot (CPU 95 °C or GPU 85 °C for 2 minutes
  or more, with the game if one was running).
- The startup check counts manual services and disabled tasks too, because
  Windows switches some of its own between on and off (BITS and the Update
  Orchestrator's task showed up as "new" after a reboot). The list was built
  again quietly: 404 drivers, 266 services, 242 tasks. It now takes 35 ms an
  hour.

## 0.20.1 (2026-12-13)

- **Memory nearly full** is part of "what was busy". When RAM use averages 90%
  or more for 2 minutes or more, one event gives how long, the peak, and the
  three programs holding the most memory at the peak, as Task Manager counts
  it. It comes from the same process snapshot, so it costs nothing extra. On
  this PC (64 GB, never above 19.8 GB in use) it's a safety net.
- **Programs that start by themselves.** A new history setting, on by
  default, checked hourly: the Run and RunOnce keys of the machine and every
  account, startup folders, the logon shell, enabled scheduled tasks, and
  services and drivers that start automatically. New and removed entries
  become "startup" events, listed in a new table under "This PC". The first
  check writes only the counts (here 194 tasks, 143 drivers, 74 services, 8 Run
  key entries, 2 logon settings). Entries keep the program's path but not its
  arguments, except for script hosts such as powershell.exe or rundll32.exe,
  where the arguments are what runs. The user's folder is shown as
  %USERPROFILE%. Version numbers, hashes and GUIDs are ignored when comparing,
  so driver and Defender updates don't show as new. A part that can't be read
  keeps its old list. More than 30 changes at once are counted rather than
  listed. Cost: 29 ms an hour on the lowest-priority thread.
- README: the history section now covers "what was busy" and the startup
  check, and has a "What the history still can't tell" list (per-program
  network and disk, driver latency, rarer startup places) with the reasons.

## 0.20.0 (2026-12-13)

- **What was busy.** A new history setting, on by default: when the PC is
  busy without a game (CPU over 20% or GPU over 30% for 2 minutes or more in
  a row) or a game stutters (3 or more frames over 50 ms within 10 seconds),
  one "busy" event is written for the whole stretch with the three busiest
  programs by name and their share of the whole CPU. A busy GPU adds the
  programs using it, and a stutter adds the game's own share. Nothing is
  written while the PC is quiet, and only program names are kept (no paths,
  command lines or window titles). A single busy minute isn't written, a game
  gets at most 20 stutter events, and sleep ends a stretch. Defender's scans
  of a minute or longer are written too, as "background" events (the first
  run looks back 30 days). Insights has a new "What was busy" table with
  When, What and Busiest columns. This relaxes the 2026-11-27 rule of never
  naming non-game programs, by the user's choice.
- Cost, measured: one snapshot of every process (217 here) takes 0.65 ms.
  That's one a minute on the desktop (0.001% of one CPU thread) and one every
  10 seconds in a game (0.007%). The per-program GPU reading takes 16 ms of
  CPU (170 ms the first time) and runs only while the GPU is busy without a
  game, once a minute. The process list buffer is about 1 MB.

## 0.19.2 (2026-12-13)

- **Defender's findings in the history.** The hourly upkeep that reads
  Windows' problem reports now also reads Microsoft Defender's own log and
  records "security" events: a threat found (name, severity, the file) and
  what Defender did about it (one line, not "found" and "quarantined"), a
  clean-up that failed, a file restored from quarantine, real-time protection
  or scanning switched off, tamper protection stopping a change, and
  exclusions (files, folders and programs Defender doesn't scan) added or
  removed, one line per change made at once, programs first. Its many other
  setting changes are skipped. The first run looks back 30 days. Insights
  shows them under "Problems Windows reported" in the warning colour and
  counts them in the Problems tile ("1 Defender alert, +2"); an exclusion
  being removed is listed in the file but isn't counted as a problem. GearTray
  doesn't scan anything itself. Cost: 45 ms once for 30 days of the log, then
  about 6 ms an hour on the lowest-priority thread.
- **The spare battery on the base-station screen.** While the headset is off,
  the home page's bottom row shows a battery lying down and the spare
  battery's level (12.5% steps, as the base station reports it) after "off".
  It comes with the status the screen already reads every 3 seconds, so no
  extra query. No charging bolt: the base station doesn't say whether the
  spare is charging. The user picked the lying battery over an upright one,
  which looked too much like the mouse.
- **The log no longer names other programs.** "Base station screen: kept on"
  named the program keeping the display on (firefox.exe, parsecd.exe); it now
  says only that a program does, as GearTray doesn't record which programs are
  used besides games.
- **Insights tables show a cut-off cell's whole text** (a file path at the end
  of a long line) when the mouse is over it.
- **No more network spikes after a wake.** The first reading after almost
  every wake counted the network adapter's whole total since Windows started
  as one second's traffic (on 2026-12-02, 148 GB in 16 seconds, half of that
  day's "298 GB"). Each adapter's counters are now followed on their own: one
  that drops out of the list and comes back, or whose counter goes back,
  starts counting again from its next reading. Readings faster than the
  links allow (1.5 × their speed, never below 10 Gbit/s) count as no reading.
  `--history-repair` now also blanks old rows that are faster than the link,
  or that moved more than 100 MB in the two minutes after a wake, and works
  those days' daily.csv totals out again (19 rows on this PC).

## 0.19.1 (2026-12-12)

- **Settings are never taken from the user folder any more.** When the
  installed GearTray (admin) had no settings file of its own, it copied
  `%APPDATA%\GearTray\settings.json`, a file every program of the user can
  change, and then acted on it, typing its macros with admin rights. That
  import was only for the move to the Data folder in 0.7.0; without a file
  GearTray now simply starts with its defaults.

## 0.19.0 (2026-12-12)

- **FPS for OpenGL and Vulkan games** (Minecraft Java, Stardew Valley), which
  showed "–" before. When the game being watched has made no DirectX present
  for 5 seconds, the FPS counter also listens to the graphics kernel's
  (DxgKrnl) Present event, filtered to that one event where Windows writes it,
  and drops it again for the next game or once the game turns out to use
  DirectX after all; the two kinds are never mixed. DirectX games never turn it
  on. The number shows about 8 s after the game starts drawing. The log says
  when it's switched on and off again, and why (DirectX presents after all,
  another game, no game). Tested with an
  OpenGL window on the RTX 5080: 175 counted for 175 drawn, windowed and
  fullscreen, with no change in its frame rate (174.6 alone, 174.7 counted)
  and under 2 ms of GearTray's CPU time a second. Tested with a Vulkan window
  too: with vsync the NVIDIA driver presents it through DXGI, which was
  already counted (64 and 175 counted for 64 and 175 drawn); without vsync
  it doesn't, and the graphics kernel's event counts it (175 for 175, frame
  rate 174.7 alone and 174.8 counted, about 1 ms of CPU time a second).
  Minecraft Java itself turned out to present through DXGI on this PC (119
  counted); it showed no FPS because GearTray didn't take it for a game, see
  below.
- **Windows' game list is really used now.** Since 0.16.0 the running app never
  read it: the "read again after a minute" check started from `long.MinValue`,
  and `now - long.MinValue` overflows to a negative number, so the first read
  never happened (`--games` read the list itself, so it looked fine). Games
  found only through that list (Minecraft's Java, a Skyrim modlist, Stardew
  through SMAPI) were never recognised; Minecraft sessions were logged as
  "Minecraft Launcher" (which sits in C:\XboxGames) with no FPS. The list is
  now read at the first check and then whole at most once a minute (an entry
  changed in place no longer slips through). `--is-game PATH` asks exactly
  what the running app asks.
- `--fps-test N kernel` lists every DxgKrnl present event by process and ID;
  `--fps-watch PID N [ID]` runs the counter on one process and prints its CPU time.

## 0.18.0 (2026-12-12)

- **Screen keys for three monitors.** Print Screen, Scroll Lock and Pause are
  screen 1, 2 and 3, numbered left to right as the screens are arranged in
  Windows. Press one to show only that screen; hold several together, or tap
  them one after another, to show exactly those (1-2, 2-3, 1-3 or all
  three): the switch comes a second after the last key is let go, and keys
  pressed while a switch is still going run right after it. Every switch
  waits (up to 10 s) until Windows really shows the screens, since a screen
  waking up can take seconds. The order is learned
  whenever every screen is on and kept in `Data\screen-order.txt`, so a screen
  keeps its number while another is unplugged. All three come back as set up
  in Windows Settings. Each smaller set is made once per layout by turning
  every screen on and then the others off, which keeps each screen's
  resolution, rotation and place, closes the gaps and keeps the main screen
  (else the largest landscape one); after that Windows brings it back from
  memory in under a second. Older setups Windows remembered (such as the
  upright screen lying flat on its own) are not used. "Keep this screen?" now asks only when every screen that was on went
  off. The macro editor's two screen modes became one "Screen key: screen N".
  `--screen-keys` sets the three keys up in place of the older screen macros,
  `--show-screens N…` shows a set from the command line, and
  `--screen-keys-test` checks the held keys, numbering and gap closing.

## 0.17.2 (2026-12-06)

- **No more impossible GPU numbers in the history.** A driver in a strange
  state can answer "fine" with garbage: on 1 December during one minute the
  history got a GPU load of 15 million %, 8,388,369 °C and 95 kW, which
  ruined that day's summary on the Insights tab; on 29 November, just after
  waking from sleep, one minute had 3,634 W. GPU readings no graphics card can
  have (load over 100%, temperature from 130 °C, power from 2 kW, and the
  like) now count as no reading, and garbage load and temperature together
  count as the GPU not answering, so NVML is set up again after five seconds.
  `--history-repair` blanks such values in the history recorded before
  (only while GearTray isn't running) and works those days out again; it ran
  once with this install. `--history-repair-test` checks it.

## 0.17.1 (2026-12-06)

- **A tap of the Windows key really stays blocked.** With "Windows key: opens
  Start" off, Start still opened: the mask key that tells Windows the key
  wasn't pressed alone was sent after the key's release, so Windows had
  already seen a lone tap. The release is now held back and sent after the
  mask key (the same for the Office key pressed Win-first).
  `--shortcut-live-test` types a Windows key tap and Win+R on the real desktop
  and checks that neither Start nor the Run box opens; `--shortcut-hook-test`
  checks that the hook answers fast and isn't dropped while blocking.
- **Show both screens with one key.** A new macro action next to "Switch to
  the other screen": every connected screen on, side by side, the way
  Win+P → Extend does it. On this PC it's on Scroll Lock.
- When Windows drops the keyboard hook, the log now says how slow its slowest
  answer was.

## 0.17.0 (2026-12-06)

- **Turn Windows' shortcuts off, one by one.** A new Shortcuts list on the
  Keyboard tab, with an "Off" and an "Off in games" box for every shortcut (in
  games: while a game is in front or game mode is on). Everything starts out
  blocked except Alt+Tab; one "Block" switch turns the whole list on or off.
  - It lists every Windows key combination by name (Game Bar, the Copilot
    key, Search, Snipping Tool, the Office key, Win+D, Win+P, Win+arrows …)
    plus "any other Win+key", also when the program behind it isn't installed;
    a tap of the Windows key (Start), Ctrl+Esc, Alt+Tab, Alt+F4, Alt+Esc,
    Alt+Space, Ctrl+Shift+Esc; the Mail, Calculator and browser keys; and F1 on
    the desktop and in File Explorer, which opens "Get help" as a Bing search
    (F1 in games still works).
  - Some rows are Windows settings that GearTray changes: the Xbox button
    opening the Game Bar, Print Screen opening the Snipping Tool, Bing results
    in Start search, Alt+Shift/Ctrl+Shift switching the keyboard layout, and
    the accessibility hotkeys (Shift five times …), with Sticky Keys, Filter
    Keys and Toggle Keys themselves kept off. What each setting was is kept in
    `windows-shortcuts.json`, so allowing a row again, unticking Block, or
    uninstalling puts it back as it was.
  - Win+L and Ctrl+Alt+Del can't be blocked by any program. Your own macros
    still win over a shortcut on the same key.
  - Game mode's "Blocks" row (Windows key, Alt+Tab, Alt+F4) is gone: the "Off
    in games" column does that now, for every shortcut.
  - `--shortcut-test` checks the list and the key handling;
    `--shortcuts-preview FILE` draws the whole list.

## 0.16.1 (2026-11-29)

- **The base-station screen stays on while you watch something.** Burn-in
  protection turned it off after 10 minutes without mouse or keyboard input,
  even in the middle of a Netflix episode. It now also stays on while any
  program asks Windows to keep the display on, which is what browsers and
  video players do while a video plays (and what keeps the monitor on). Paused
  video, a hidden tab or music alone don't count, so it still goes off then,
  within about a minute. Checked with `powercfg /requests`, once a minute and
  only after the idle time has passed. `--display-requests` shows what holds
  the display right now.

## 0.16.0 (2026-11-28)

Closing the places where something could stop working, or record wrong data,
without saying so.

- **Games found wherever they're installed.** Besides the Steam, Xbox, Epic and
  GOG folders, GearTray now also uses Windows' own list of games (Game Bar's)
  and the Ubisoft, EA, Riot, Rockstar, Battle.net and Amazon folders. On this
  PC that adds the NordicSouls Skyrim modlist, Stardew Valley through SMAPI,
  Minecraft and The Division 2, which never counted before: no sessions, no
  PC stats page, no game mode. `--games` lists what Windows knows.
- **GPU stats, CPU temperature and FPS recover by themselves.** Each was set up
  once at start and stayed off after a failure, so a GPU driver update left
  the GPU columns empty until GearTray restarted. NVML is now set up again when
  the GPU stops answering and retried every minute; PawnIO every 5 minutes;
  the FPS trace every minute while a game runs. A driver update in progress no
  longer shows up as "GPU (gone)" in the hardware changes.
- **No lost history rows when a file is open in Excel.** Excel locks the CSV;
  the rows used to be dropped. They now wait and are written once it's closed.
- **A crash no longer loses the game session**, and GearTray restarts itself:
  Windows starts it again after a crash or hang (after it ran for a minute).
  The next start notes "GearTray stopped unexpectedly" in the events, keeps the
  session that was running (from `open.json`, updated every 30 s), and shows a
  notification if it was in the last 10 minutes.
- **Session length counts only play.** It was end − start, so a PC put to sleep
  with a game open counted the night, and October's clock change could make a
  session negative (and lost). Now it's the seconds the game actually ran.
- **The keyboard hook comes back when Windows drops it.** Windows silently
  removes a keyboard hook that once answered too slowly (e.g. while a game
  loads); remaps, macros (the Pause/Break screen switch) and game mode's key
  blocking then stopped until a restart. A watchdog on raw keyboard input now
  notices and puts it back. `--kb-hook-test` checks this.
- **Dark base station before sleep, for sure.** The black frame was queued and
  Windows didn't wait for it, so the OLED could keep GearTray's last picture
  all night. GearTray now waits (up to 1.5 s) until it's sent.
- **The mouse's battery on the base station isn't shown as live when it isn't.**
  While the mouse sleeps: its last level without a charging bolt, and after an
  hour a dash. The tray says how old the reading is.
- **A device whose connection went dead is opened again.** Replugged faster than
  a rescan (or a USB reset), it stayed "connected" while every command failed.
- **All Xbox controllers**, not just the first: battery in the tray, warnings
  and the history for each (the Controller tab could already pick any).
- **Ambient keyboard effect** no longer freezes (and leaks a graphics device) after
  a fullscreen game, a refresh-rate or HDR change, and the keyboard effect
  starts over after an error instead of stopping on its last frame.
- **Without admin rights it says so**: a notification, a tray menu entry
  "Restart with admin rights", and the General tab list what's off (FPS, CPU
  temperature, disk health, keyboard lighting) and that settings and history
  are kept apart.
- **Uninstalling** says that the PC history is deleted with the settings (and
  how much there is), stops a leftover FPS trace, and mentions PawnIO.
- **The motherboard is never opened**: `--list-hid` used to read the name of
  every HID device, the ASUS Aura controller included. ASUS Aura motherboard
  controllers are now skipped before anything opens them.
- **A broken settings file no longer resets everything quietly.** Settings are
  written in one step and waited for on the disk; every start that reads them
  keeps a copy (`settings.json.bak`). An unreadable file is set aside (never
  overwritten), the copy is used, and a notification says so.
- **The tray icon comes back after Explorer restarts.** Windows kept Explorer's
  "taskbar created" message from the elevated GearTray, so the icon stayed gone.
- **Switching to a screen that shows nothing goes back by itself.** After the
  switch-screen key, a small "Keep this screen?" notice appears on the new
  screen; any mouse movement or key press keeps it (and the notice goes), and
  with no input for 15 seconds GearTray switches back.
- History's `state.json` and `hardware.json` are written in one step (no half
  files after a power cut). New checks: `--history-gaps-test`, `--recovery-test`,
  `--settings-test`, `--switch-notice-preview`.

## 0.15.1 (2026-11-27)

- **The history is saved when Windows shuts down, restarts or signs out.**
  Windows ends GearTray then without its normal exit (the log had 46 starts
  but only 13 exits), so the last up to 30 seconds of rows, and the session of
  a game still running, were lost. GearTray now writes everything out when
  Windows asks to end the session, and finishes the minute and any game
  session once it's certain. `--endsession-test` checks this path.

## 0.15.0 (2026-11-27)

- **Insights tab and the PC's history.** GearTray now keeps a history in
  `Data\history` (CSV, described in its README.txt) and shows it on a new tab:
  the last 7 days at a glance, CPU and GPU temperatures over 24 hours, 7 or 30
  days, game sessions (FPS, 1% low, hitches, likely limit), batteries,
  problems Windows reported, the hardware list with its changes and disk
  health. Recorded: performance every second in games and per minute
  otherwise, network speed, sessions, battery changes, devices, sleep and
  wake, Windows' problem reports (hourly; crashes only of games and GearTray),
  the hardware list and disks (daily), and optionally every frame's time.
  Never: key presses, input, window titles, other programs, media, the screen,
  sound, serial numbers, addresses or places. Every part has its own switch;
  compression (after 7 days) and cleanup (detail after 90 days, frame times
  after 14) are adjustable, with Clean up now and Delete all history buttons.
- **One shared reading** of the PC's load a second for the base-station screen
  and the history, with only what's needed right now. New: the busiest CPU
  core, GPU power, clocks, fan and clock limit.
- **Network speed is ~150× cheaper**: the adapter list is kept and made again
  only every 30 s or on a network change (it was 3.7 ms every second, now
  0.02 ms).
- `--history-sample`, `--history-bench`, `--hardware`; `--screenshot DIR
  --history HDIR` renders the Insights tab from a given history.

## 0.14.0 (2026-11-22)

- **Switch screens with one key.** A macro can now "Switch to the other
  screen" instead of playing keys or typing: each press shows only the next
  connected monitor and turns the other off (here: AOC only ↔ MSI only). It
  uses the same Windows display settings as Win+P, so each monitor comes back
  with the resolution and refresh rate Windows remembers for it (the MSI at
  175 Hz). Holding the key switches once. Set up on Pause/Break.
- The Pause key is now named "Pause" in key boxes (it read as "Ctrl").
- `--screens` lists the connected monitors and whether each is on;
  `--switch-screen` does what the macro does. `--screenshot` also saves the
  macro editor.

## 0.13.0 (2026-11-15)

- **Burn-in protection section** on the Headset tab, each part switchable:
  - Move the picture by a pixel every minute (as before, now optional). It
    stays a 2×2 square: the home page uses the full width, so a bigger move
    would cut off its edges.
  - **New:** turn the screen off after N minutes (default 10) without mouse or
    keyboard use; it comes back with the first input. Never while a game runs,
    since a controller doesn't count as input to Windows.
  - Leave the screen dark while the PC sleeps (from 0.12.0, moved here).
  - The burn-in test moved here too.

## 0.12.0 (2026-11-15)

- **Dark base-station screen while the PC sleeps.** On this PC the displays
  turning off is followed straight away by sleep, and until now GearTray handed
  the screen back then, so the base station's own detailed screen stayed up for
  hours and kept burning in. Now GearTray leaves an all-black picture instead
  (Headset tab → Base station screen, on by default). Exiting GearTray or
  unticking its screen still hands the screen back. Whether the base station
  keeps the black picture all through sleep is still to be seen.
- **Burn-in test.** A button on the same section lights every pixel at full
  brightness for a minute (worn areas show up darker), then puts the old
  brightness and screen back; clicking it again ends it early.
- `--probe` also prints the base station's dim timer and home-screen choice;
  `--screenshot` also saves each settings section on its own, so long tabs
  can be seen whole.

## 0.11.0 (2026-11-14)

- **The mouse by cable.** Plugged in to charge, the ROG Harpe Ace Aim Lab
  Edition (0B05:1A92) is now found directly, so its battery, the charging bolt
  on the base station and every mouse setting keep working without the Omni
  receiver. Plugging the cable in or pulling it switches between cable and
  receiver by itself. By cable the mouse's control interface has no report IDs,
  so commands go out with report ID 0 instead of 3; otherwise it is the same
  protocol.
- **Wheel light when charged.** Under "Only light up when the battery is low"
  there is now "Also light up when it has charged to N% in a color" (50–100%,
  default 100% green). Once the battery reaches that level while the cable is
  in, the wheel shines steadily in that color; it goes dark when you unplug.
  The low-battery warning no longer shows while the cable is in.

## 0.10.0 (2026-11-09)

- **Batteries on the base-station home page.** The bottom row is now one tight
  line spread over the width: a speaker and the volume (no more long bar), a
  headset and its battery, a mouse and its battery, and the weather. Small
  pixel pictures mark each, the numbers have no "%", and a lightning bolt
  follows a battery while it charges. With the headset off, "off" takes the
  place of the volume and its battery; the mouse is left out until its battery
  is known (it keeps the last level while the mouse sleeps). When the row gets
  very tight (three 100s and a two-digit temperature) the temperature drops its
  "C", the gaps narrow and, last of all, the bolt goes.
- The headset's battery comes with the volume reading the screen already makes
  every 3 seconds; the mouse's comes from the tray's own once-a-minute reading.
- The home page's live sound meter (shown only without a weather place) is
  gone; the sound is still read for the now-playing wave.

## 0.9.0 (2026-11-08)

- **New now-playing page** on the base-station screen: the title; the artist
  with the player (Spotify, Firefox…) on the right; the sound of the last 13
  seconds as a wave that moves with it (one bar per 200 ms, newest on the
  right, scaled to the loudest moment in view so it fills its band at any
  volume; silence is a dotted line); and the elapsed and remaining time with a
  slim bar and knob between them. Long titles end in "…" (they had two lines).
  While the player hasn't said where in the track it is, "playing for", as
  before.
- The sound meter is now also read while the now-playing page shows (the
  home page already read it), so that page is sent up to five times a second
  while there's sound.
- **Weather on the home page**, in the sound meter's place: a 12-px picture
  (sun or moon, partly cloudy, cloud, fog, drizzle, rain, snow, thunder) and
  the temperature ("7°C"), "…" until the first answer. Type a town or city
  under "Weather for" on the Headset tab; it's looked up a moment after you
  stop typing and shown as found ("Copenhagen, Capital Region, Denmark").
  The weather comes from Open-Meteo (free, no account) every 15 minutes, over
  HTTPS, with answers of at most 1 MB read within 10 seconds; after a failure
  it tries again in 2 minutes and keeps the last answer for up to 2 hours.
  Without a place, the sound meter stays.
- `--weather PLACE` looks a place up and prints its weather now.

## 0.8.0 (2026-11-07)

- **Dark mode**: a switch at the bottom right of the settings window, where
  Wabbajack Wizard has its own, with Wabbajack Wizard's dark colours. The
  title bar is asked for the window's own colours the same way (on Windows 11
  it matches exactly; Windows 10 gets its plain dark bar), the tab strip is
  drawn dark, and the tray menu and the macro and profile editors follow.
  Until the switch is used, GearTray follows Windows' app mode. Switching
  rebuilds the settings window in the same place and on the same tab (edits
  not yet applied to a device are dropped).
- The light look is unchanged.
- Opening GearTray from the Start menu while it runs (or while its startup
  task takes over) no longer creates `%APPDATA%\GearTray` for one log line:
  only the instance that keeps running logs.
- `--theme-preview FILE.png` shows a sample window and menu in both looks and
  saves them as captured from the screen, title bar included.

## 0.7.1 (2026-11-07)

- **App icon**: a white cog on a blue-to-violet rounded square, the shape of
  the battery badges, in Explorer, the Start menu, Installed apps, the UAC
  prompt, the taskbar and the window title bars (the settings window had the
  grey "G" badge, the editors WinForms' default icon). Drawn for every size,
  with six chunkier teeth below 24 px so small sizes stay crisp.
- The tray shows the logo while no battery level is known, instead of the
  grey "G".
- The installer tells Explorer that the exe and the Start-menu shortcut
  changed, so a new icon shows at once.
- `--write-icon FILE.ico [PREVIEW.png]` writes `GearTray.ico` (and a sheet of
  all its sizes) from the drawing code in `UI/Logo.cs`.

## 0.7.0 (2026-11-07)

- **Installed apps**: `--install-startup` also adds GearTray to Settings >
  Apps > Installed apps (version, publisher, size), and **Uninstall** there
  removes it: it asks whether your settings and log should go too, then,
  after one admin prompt, removes the logon task, the Start-menu shortcut, the
  entry and `C:\Program Files\GearTray`. The exe the uninstaller runs from is
  renamed and deleted by Windows at the next restart (renamed, so a GearTray
  installed again before then isn't deleted with it). `%APPDATA%\GearTray` is
  deleted with your normal rights, never with admin rights. `--uninstall` does
  the same from the command line.
- **Settings and log with admin rights** are kept in
  `C:\Program Files\GearTray\Data`, which only administrators can change,
  instead of `%APPDATA%\GearTray`, which every program you run can change: one
  could have swapped the folder for a link and made the elevated GearTray
  write or move other files, or planted a macro for it to type. The first
  start with admin rights imports the settings from `%APPDATA%\GearTray`; runs
  without admin rights keep using that folder.
- **Open log** and **Open settings folder** open through the desktop's
  Explorer, so the program showing them runs with your normal rights instead
  of GearTray's admin rights (which program opens a file type is set in
  per-user registry keys any program can change). If that fails, the path is
  copied instead.
- **Built to ignore** `DOTNET_STARTUP_HOOKS` and `DOTNET_ROOT`: the logon task
  hands GearTray your environment variables, and these two could have loaded
  other code into it with admin rights.
- Safer install: the task definition is written to the install folder instead
  of `%TEMP%`, and `schtasks.exe` is started by its full path instead of being
  looked up.
- `--open-test PATH` opens a file through Explorer the way those buttons do.

## 0.6.2 (2026-11-07)

- The screen no longer gathers the battery, controller, game-mode and profile
  details it stopped showing in 0.6.0 (they were collected five times a
  second).
- Headset tab: "Seconds per page" calls the home page "Home" instead of
  "Clock"; the saved value carries over.
- `--screen-preview` draws every page at a fixed time, so its pictures only
  change when the drawing does.

## 0.6.1 (2026-11-07)

- Home page rebalanced: a smaller clock (24 px, was 28) and everything else
  bigger and bolder (11 px semibold, was 10 px regular), with bigger arrows
  and headset icon, a taller volume bar and sound meter, and the rows evenly
  spaced. The meter now ends 2 px from the edge, like the text.
- Without a server to ping, a date too long for its line ("Wednesday 30
  September") shortens the month.

## 0.6.0 (2026-11-07)

- **New home page** on the base-station screen instead of the battery list
  (batteries stay in the tray): the clock with seconds, its digits in even
  cells so it doesn't shift as they tick; the date; download and upload speed,
  each centred in its half; and the headset row: the volume as a short bar
  with its percentage beside a live sound meter (left and right combined), or
  "Headset off" with a crossed-out headset. The volume is read every 3 s and
  right after the knob is turned.
- **Server to ping** (Headset tab): an IP address or name, pinged every second
  and shown beside a short date as "Server: On", or "Off" after two missed
  answers in a row. Without one, the full date shows.
- The screen sends only the half of the picture that changed (about 20 ms
  over USB, against 36 ms for the whole picture), and nothing when it's
  unchanged.
- `--screen-speed` times pictures sent to the base station.

## 0.5.2 (2026-11-07)

- **Average FPS** of the game, over the time it kept drawing (pauses over a
  second, like alt-tab, don't count), in the stats page's bottom line, which
  is now in three parts under the columns: "VRAM 9.1  RAM 18.4  avg 141".
  Until there are 5 seconds of frames it shows "avg –".

## 0.5.1 (2026-11-07)

- **CPU temperature** (Tctl) on the stats page for AMD Ryzen, through the
  PawnIO driver (namazso, the one LibreHardwareMonitor and FanControl use)
  and its signed AMDFamily17 module, which GearTray keeps next to its exe.
  It reads the CPU's SMN register 0x59800 under the shared "Global\Access_PCI"
  lock. Without PawnIO the label just says "CPU".
- `--cpu-temp` prints three readings; `--install-startup` also copies the
  module.

## 0.5.0 (2026-11-07)

- **FPS** and the **1% low** (the frame rate of the slowest 1% of frames over
  the last 10 s) of the game in front, counted from Windows' own graphics
  events (DXGI and Direct3D 9 present calls, as PresentMon does). Nothing to
  install; the trace runs only while a game does. Vulkan and OpenGL games
  whose frames can't be counted show "–".
- New PC stats layout: CPU | GPU | FPS columns with the numbers as big as
  their column allows, temperatures (and the 1% low) beside the labels, and
  VRAM and RAM with decimals, mirrored around the middle.
- `--fps-test N` lists every process's present rate over N seconds.

## 0.4.2 (2026-11-07)

- Base-station screen: seconds per page for the clock, Now playing and PC
  stats, set on the Headset tab (2–300 s; defaults 8, 6 and 8).

## 0.4.1 (2026-11-07)

- Now playing keeps the track's position. Firefox reports an all-zero
  timeline while a video plays and the real one only when you pause or skip,
  so GearTray keeps the last real position and counts forward from it. Until
  a player has reported one, the page shows how long it has been playing
  instead of the app's name.
- `--screen-data N` reads N times a second apart and shows the raw timeline.

## 0.4.0 (2026-11-07)

- Base-station screen pages that take turns with the clock, only while they
  apply:
  - **Now playing** while music or video plays (title, artist, time, progress
    bar), from Windows' own media controls, so Spotify, browsers and most
    players work. A new song shows right away.
  - **PC stats** while a game runs, even when you alt-tab out of it: the game's
    name and how long it has been running, CPU and GPU load, GPU temperature,
    video memory and RAM. GPU values come from NVIDIA's driver library
    (nvml.dll). While gaming this page gets the most time.
  - **Pop-ups** for a few seconds: game mode on/off, program profile, and the
    controller connecting or disconnecting.
  - Each can be switched off on the Headset tab.
- Game detection remembers the game's name (its library folder) and start time.
- `--screen-preview` renders every page; `--screen-test` runs the real
  rotation; `--screen-data` prints what Now playing and PC stats read.

## 0.3.2 (2026-11-07)

- Controller tab: the vibration test has Start and Stop buttons and runs until
  you stop it (at most two minutes), on the motors you tick: left, right, left
  trigger, right trigger. Strength and motors can be changed while it runs.

## 0.3.1 (2026-11-07)

- Fixed: switching the keyboard from one of GearTray's effects (Ambient, Audio
  meter, Ripple, per-key colors) to one of the keyboard's own (Wave, Spectrum,
  Static…) left the last frame frozen on the keys. Found by testing on the
  Huntsman Elite, three things were behind it:
  - effects saved to a profile don't show over per-key frames, so they are
    now sent live first;
  - a brightness command right after an effect undoes it, so it waits 300 ms;
  - Wave needs direction 1 or 2; the keyboard ignores 0, which OpenRazer
    sends for this model.
- Effects are saved to the keyboard's active onboard profile, read from the
  keyboard (class 05 / id 84), instead of always profile 1, where they were
  stored but never shown when another profile was active. The Keyboard tab
  shows which profile is in use.
- A per-key preview is undone when you leave the Keyboard tab or close the
  window without pressing Apply.
- Every keyboard lighting change is written to the log.

## 0.3.0 (2026-11-07)

- **Hide what you don't use.** Every settings block has a "hide" link, and the
  General tab lists all tabs and blocks with checkboxes to show them again.
  Hidden blocks also leave the tray menu.
- **Xbox controller** tab (no driver or app needed):
  - connection, model, battery (low-battery warning, tray icon option) and
    firmware version;
  - live button / stick / trigger test, stick-drift check;
  - rumble test for the main motors and the impulse triggers;
  - **Xbox button light**: pattern and brightness, set again whenever the
    controller connects (USB cable or Xbox Wireless Adapter);
  - turning a wireless controller off.
  - Vibration is always stopped when the tab is left or GearTray exits.
- **Programs** tab: program profiles. While a listed program is in front,
  GearTray switches keyboard lighting, game mode, the mouse's onboard profile
  and/or the headset EQ preset, and switches back afterwards.
- Keyboard:
  - **per-key colors**, painted on a picture of the keyboard with the key
    names of your Windows layout, including underglow and wrist rest;
  - **Ripple** (the firmware's own if it has one, otherwise drawn by GearTray);
  - **macros** (recorded key presses with timing, or text), on any trigger key
    with Ctrl/Shift/Alt;
  - the keyboard's layout (US/ISO) is read from the keyboard itself.
- Mouse:
  - acceleration and deceleration, angle tuning;
  - the 5 onboard profiles, and the DPI stage in use;
  - **button remapping** (8 buttons; the left button always stays left
    click), restore defaults;
  - serial number.
  - Lighting "Off" now uses the mouse's own off mode.
  - Button response limited to 12–32 ms, as G-Helper does for this model.
- Headset:
  - volume, headphone gain, line-out mode and stream mix;
  - Bluetooth on at power-up and call behaviour, Bluetooth status;
  - wireless mode (speed/range), screen dim timer, home screen;
  - all 19 EQ presets, firmware versions.
  - **GearTray's own base-station screen**: clock, date and every battery,
    with burn-in protection; it steps aside when a knob is turned and gives
    the screen back when switched off.
- Settings window split into one file per tab, with a fixed Apply/Reload bar.
- `--install-startup` asks a running GearTray to exit before replacing it.

## 0.2.0 (2026-11-07)

- Keyboard: **Ambient** effect. The keys follow the screen (or the whole
  keyboard takes its average color), with a color boost. Uses DXGI desktop
  duplication with GPU downscaling, GDI as a fallback.
- Keyboard: **Audio meter** effect from the default playback device.
- Keyboard: **game mode** in software. Blocks the Windows key, optionally
  Alt+Tab and Alt+F4. Can switch on by itself while a Steam, Epic, Xbox or GOG
  game is in front, plus extra and ignored program names. The keyboard's
  game-mode light follows it.
- Keyboard: **key remapping** (to another key, or disabled).
- Keyboard: lights off when the screen turns off, or after a chosen idle time.
- Keyboard: polling rate shown when the keyboard supports the command (the
  Huntsman Elite doesn't).
- Mouse: lighting option "only light up when the battery is low".
- Starting GearTray while it already runs opens its settings window.
- Per-key frames are sent with a 1 ms timer resolution while an effect runs
  (Windows' default 15.6 ms capped effects at 5 updates per second).

## 0.1.0 (2026-11-07)

- First version: tray icon with the lowest battery as a colored badge, and
  low-battery notifications.
- ROG mouse via the Omni receiver: DPI stages and colors, polling rate, button
  response, angle snapping, lift-off distance, sleep timer, low-battery
  warning, lighting.
- Razer Huntsman Elite: lighting effects, brightness, game-mode light.
- Arctis Nova Pro Wireless: noise control and transparency level, mic volume,
  sidetone, muted-mic light, EQ presets and custom bands, auto-off,
  base-station screen brightness, spare battery.
- Installed to Program Files with an elevated logon task.
