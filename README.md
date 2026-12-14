# GearTray

A small tray app (one ~500 KB exe, no dependencies beyond the .NET 10 Desktop
Runtime) that replaces Armoury Crate, Razer Synapse, SteelSeries GG and the
Xbox Accessories app for one desk's peripherals. It talks to the devices
directly, using the byte-level protocols worked out by open-source projects
and the controller APIs that ship with Windows. It sends nothing those
projects don't send.

MIT licensed; the version history is in `CHANGELOG.md`.

## The devices it knows

| Device | USB ID | What GearTray does with it |
|---|---|---|
| ASUS ROG Harpe Ace Aim Lab Edition via the ROG Omni receiver (and the other Omni mice in G-Helper's list) | 0B05:1ACE | battery, the 5 onboard profiles, DPI stages and their colors, DPI stage in use, polling rate, button response, angle snapping, angle tuning, acceleration / deceleration, lift-off distance, button remapping (mouse actions, keys, media keys), sleep timer, low-battery warning, lighting, serial number |
| Razer Huntsman Elite | 1532:0226 | the keyboard's own lighting effects, per-key colors (keys, underglow, wrist rest), Ripple, GearTray's Ambient and Audio-meter effects, game-mode light, layout (read from the keyboard) |
| SteelSeries Arctis Nova Pro Wireless (also the Xbox versions) | 1038:12E0 / 12E5 / 225D | headset and spare battery, noise cancelling / transparency (+ level), volume, headphone gain, mic volume, sidetone, muted-mic light, 19 EQ presets and a 10-band custom EQ, line-out mode and stream mix, Bluetooth at power-up and call behaviour, wireless mode, auto-off, base-station screen brightness, dim timer and home screen, firmware versions, and GearTray's own base-station screen |
| Xbox controllers (tested: Xbox One S Controller by USB cable) | 045E:02EA and others | connection, model and battery, firmware version, live button / stick / trigger test, stick-drift check, rumble test for the main motors and the impulse triggers, Xbox button light (pattern and brightness), turning a wireless controller off |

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
  while gaming. If duplication is unavailable it falls back to a GDI copy at a
  lower rate.
- **Audio meter**: left channel on the top key rows, right channel on the
  bottom rows, underglow pulsing with the level, from the Windows Core Audio
  peak meter of the default playback device.
- **Per-key colors**: painted on a picture of the keyboard that shows the key
  names of your Windows layout (Æ, Ø, Å on a Danish one), including the
  underglow and the wrist rest.
- **Ripple**: the keyboard's own if its firmware has it, otherwise drawn by
  GearTray from the keys you press.
- **Game mode**: blocks the Windows key, and optionally Alt+Tab and Alt+F4,
  with a low-level keyboard hook. It can switch on by itself while a game is
  the program in front: anything under a Steam `steamapps\common`, `XboxGames`,
  Epic Games or GOG folder, plus names you add.
- **Key remapping**: any key to another key, or disabled, re-sent as scan codes
  the way AutoHotkey does it.
- **Macros**: recorded key presses (with or without their timing) or a piece
  of text, on any trigger key with Ctrl / Shift / Alt.
- **Program profiles**: while a listed program is in front, GearTray switches
  keyboard lighting, game mode, the mouse's onboard profile and/or the headset
  EQ preset, and switches back afterwards.
- **Lights off** when the screen turns off or after a chosen idle time.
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
  off.
- **Xbox button light**: controllers forget it on every reconnect, so GearTray
  sets it again each time.

## Insights: the PC's history

The **Insights** tab shows what the PC has been doing, from a history GearTray
keeps in `C:\Program Files\GearTray\Data\history` (CSV files; a `README.txt`
there describes every column):

- **Performance**: CPU load (and the busiest core), CPU and GPU temperature,
  GPU load, power, clocks, fan and what limits its clock, memory, video memory,
  FPS and 1% low, network speed. Every second while a game runs, otherwise one
  row per minute with averages and maxima.
- **Game sessions**: length, average FPS, the 1% low over the whole session,
  hitches (frames over 50 ms) and a best guess at what limited it (GPU, CPU or
  a frame cap), with temperatures; plus daily summaries.
- **Batteries** of the mouse, headset (and spare) and controller, when they
  change; **devices** connecting, sleep and wake, displays on and off.
- **Problems Windows reports** (read hourly from its event log): unexpected
  shutdowns, blue screens, hardware (WHEA) errors, GPU driver resets, disk
  errors, installed updates and crashes of games (other programs' crashes are
  skipped).
- **The hardware list** once a day (Windows build, CPU, motherboard and BIOS
  version, memory modules and speed, GPU, driver and PCIe lanes, monitors,
  disks, peripherals and firmware) with what changed, and **disk health**
  (temperature, NVMe wear, spare, media errors, power-on hours).
- **What was busy**, only at the moments that need explaining: the PC busy
  without a game (CPU over 20% or GPU over 30% for 2 minutes or more), a game
  stuttering (3 or more frames over 50 ms within 10 seconds), or the memory
  nearly full (90% for 2 minutes or more). Each moment gets one line with the
  three programs responsible, by name only. Also Microsoft Defender's scans of
  a minute or longer.
- **Programs that start by themselves** (checked hourly): what's new or gone
  in the Run keys, startup folders, the logon shell, scheduled tasks, and
  services and drivers that aren't disabled. This is how most software, and
  most malware, keeps itself running. Version and hash changes (a driver or
  Defender update) don't count as new.
- **Uploading without a game** (1 MB/s for 10 minutes or more) and **running
  hot** (CPU 95 °C or GPU 85 °C for 2 minutes or more).

**Notifications** (switchable per kind) say when something looks wrong:
- a Defender threat it didn't deal with, its protection off, or a new exclusion
- a new program starting by itself (not Windows' own)
- a game crash, an unclean shutdown, hardware, driver or disk errors, or a
  disk's error count going up
- the GPU busy without a game for 10 minutes or the CPU for 30, a long upload,
  or memory nearly full
- the CPU or GPU running hot

They wait while a game runs, and clicking one opens Insights.
- Optionally **every frame's time** in games, for finding stutter.

Never recorded: key presses, mouse or controller input, window titles, which
programs you use or for how long (program names appear only in the "what was
busy" lines above), music or video, the screen, sound, serial numbers, network
addresses or the weather place. Each part can be switched off on the tab, and
so can the whole history.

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
- Firmware updates for any device.

## Install, update, remove

GearTray needs administrator rights for one thing: Windows only lets an
elevated process open the Razer keyboard's control channel. So it is
installed to `C:\Program Files\GearTray` (only administrators can change files
there, so nobody can swap the file that runs elevated) with a Start-menu
shortcut and an entry in Settings > Apps > Installed apps, and a Task
Scheduler task starts it with highest privileges at sign-in, without a UAC
prompt.

```bat
build.bat
publish\GearTray.exe --install-startup      (run as administrator)
```

`build.bat` uses the .NET 10 SDK kept inside this folder: `.dotnet\` is the
official SDK zip (`dotnet-sdk-10.0.x-win-x64.zip` from
[dotnet.microsoft.com](https://dotnet.microsoft.com/download/dotnet/10.0))
unpacked, NuGet's packages and caches go to `.nuget\`, and `nuget.config` is
the only NuGet config it reads. Both folders are gitignored and nothing is
installed machine-wide; without `.dotnet\`, a dotnet SDK on PATH builds it
instead. The installed GearTray itself needs only the .NET 10 Desktop Runtime.

To update, run the same two lines; the installer asks the running GearTray to
exit before replacing it (versions before 0.3.0 have to be exited from the tray
icon first).

To remove it, choose **Uninstall** on GearTray in Settings > Apps > Installed
apps (or run `GearTray.exe --uninstall`). It asks whether your settings and
log should go too; then, after one admin prompt, it removes the logon task,
the Start-menu shortcut, the Installed apps entry and
`C:\Program Files\GearTray` (keeping its `Data` folder if you said no). The
exe the uninstaller runs from can't be deleted while it runs, so it is renamed
and Windows deletes it at the next restart. `%APPDATA%\GearTray` is deleted
with your normal rights, never with admin rights. Unticking "Start GearTray
when I sign in" on the General tab only removes the logon task.

The CPU temperature on the stats page needs the PawnIO driver
([pawnio.eu](https://pawnio.eu), installer from
[namazso/PawnIO.Setup](https://github.com/namazso/PawnIO.Setup/releases)) and
the signed `AMDFamily17.bin` from
[namazso/PawnIO.Modules](https://github.com/namazso/PawnIO.Modules/releases)
next to `GearTray.exe` (`--install-startup` copies it along). Without them the
page simply leaves the CPU temperature out.

With admin rights (the installed GearTray) the settings and the log
(`settings.json`, `log.txt`) are in `C:\Program Files\GearTray\Data`: you can
read them, only administrators can change them. Without admin rights they're
in `%APPDATA%\GearTray`. The first start with admin rights since 0.7.0 imports
the settings from `%APPDATA%\GearTray`; after that the installed GearTray
doesn't use that folder, and it can be deleted. Mouse and headset settings are
stored in the devices themselves; keyboard lighting is kept in `settings.json`
because the keyboard can't report its current effect, and is put back after
sleep, replugging or sign-in.

## Running with admin rights

A program running with admin rights has to be careful with everything the
user's other programs can change: they run without admin rights and could use
it to get them. GearTray:

- runs from `C:\Program Files\GearTray` and keeps its settings and log in its
  `Data` folder, both changeable by administrators only;
- opens the log and the settings folder through the desktop's Explorer, so the
  program showing them runs with your normal rights (which program opens a
  file type is set in per-user registry keys any program can change);
- writes the task definition into its own folder while installing, not into
  `%TEMP%`, and starts `schtasks.exe` by its full path;
- ignores `DOTNET_STARTUP_HOOKS` and `DOTNET_ROOT` (build settings in the
  `.csproj`): the logon task hands it your environment variables, and these two
  could have loaded other code into it.

What's left: .NET reads a few more environment variables at start (profiler
and diagnostics settings) that an app can't turn off. Closing those too would
need a small separate admin service, with GearTray itself running without
admin rights.

## Command line

The same exe has a command-line mode, used for testing. Output goes to the
console when redirected, or to a file with `--out FILE`. `--trace` logs every
HID report. Several commands can be chained with `;;` (one UAC prompt for a
whole test run).

```
--probe                              read-only report of every device
--list-hid                           every HID interface Windows has
--mouse dpi1=800 polling=1000 ...    dpi1..dpi4, polling, debounce, angle=on|off, angletune, accel, decel,
                                     lod=low|high, sleep=MIN, lowbatt=PCT, stage
--mouse-light MODE [RRGGBB] [BRIGHT] [--save]
--mouse-button-test                  remaps the wheel click to Back, reads it back, restores it
--kb-light EFFECT [RRGGBB] [BRIGHT] [--save]
--kb-gamemode on|off                 the keyboard's game-mode light
--kb-polling                         read the keyboard's polling rate
--kb-frame-test SECONDS              scrolling rainbow, per key
--kb-keys-test SECONDS               W A S D green, arrows blue, Esc red, left underglow yellow
--kb-effect-test ambient|audiometer|ripple SECONDS
--kb-exit-test                       from a pink frame to static green, then to Wave (leaving per-key mode)
--headset noise=anc sidetone=1 ...   noise, transparency, sidetone, mic, micled, autooff, oled, eq, eqbands
--screen-test SECONDS                GearTray's screen with its page rotation on the base station, then the screen back
--screen-preview FILE.png            every screen page as a picture (no device needed)
--screen-data [N]                    what Now playing and PC stats read, N times a second apart
--screen-speed                       how long a whole and a half picture take to reach the base station
--fps-test SECONDS [kernel]          present calls per second of every process (admin); kernel: also DxgKrnl's, by event
--fps-watch PID SECONDS [ID]         the FPS counter on one process, once a second, then its CPU time (admin)
--is-game PATH                       whether GearTray takes this exe for a game, asked as the running app asks
--cpu-temp                           CPU temperature through PawnIO, three readings (admin)
--xbox                               Xbox controllers: XInput state, battery, ids, firmware
--xbox-light MODE [0-47]             off|on|blinkfast|blinkslow|fadeslow|fadefast
--xbox-light-test                    brightest, very dim, slow fade, then Windows' level again
--sample-test                        screen sampler check (no device needed)
--audio-test                         audio meter check (no device needed)
--install-startup / --uninstall-startup
--uninstall                          remove GearTray (what Installed apps runs)
--open-test PATH                     open PATH through the desktop's Explorer, as the Open buttons do with admin rights
--write-icon FILE.ico [PREVIEW.png]  write the app icon (and a sheet of all its sizes) from the logo drawing
--theme-preview FILE.png             a sample window and menu in the light and the dark look, captured from the screen
--weather PLACE                      look a place up and print its weather now (Open-Meteo)
--screenshot DIR [--history HDIR]    render each settings tab to a PNG (the Insights tab from the history in HDIR)
--history-sample DIR                 write a made-up history (with this PC's real hardware list) for previews
--history-bench SECONDS [nobusy]     what recording the history costs: each reading's parts, CPU use, file sizes
--busy-test                          offline checks of "what was busy", memory nearly full and the startup list's rules
--busy-bench                         what a process snapshot and a per-program GPU reading cost
--startup-check                      the programs that start by themselves on this PC (run elevated), and a check of the diff
--hardware                           the hardware list, disk health and the last 30 days of Windows' problem reports
--endsession-test                    a pretend game session, then Windows' shutdown messages: is everything saved?
```

## How it talks to the devices

| Device | Transport | Sources |
|---|---|---|
| ROG mouse | 64-byte output reports, report ID 0x03, interface 2 collection 3 (usage page 0xFF01); the paired model from collection 1 (`01 A0`) | [G-Helper](https://github.com/seerge/g-helper), [libratbag](https://github.com/libratbag/libratbag) |
| Razer keyboard | 91-byte feature reports (report ID 0 + Razer's 90-byte report, XOR checksum) on interface 2, the mouse-usage collection; extended-matrix class 0x0F, custom frames row by row | [OpenRazer](https://github.com/openrazer/openrazer), [OpenRGB](https://gitlab.com/CalcProgrammer1/OpenRGB), [Polychromatic](https://github.com/polychromatic/polychromatic) |
| Arctis base station | 64-byte output reports, report ID 0x06, interface 4 collection 1 (usage page 0xFFC0); `06 09` saves; the screen takes 1024-byte feature reports | [HeadsetControl](https://github.com/Sapd/HeadsetControl), [Linux-Arctis-Manager](https://github.com/elegos/Linux-Arctis-Manager), [arctis-omni-linux](https://github.com/LDCanetti/arctis-omni-linux) |
| Xbox controller | XInput (`xinput1_4.dll`, including its unnamed exports for the Xbox button, ids and power-off); Windows.Gaming.Input for the trigger motors; Windows' Xbox driver (`\\.\XboxGIP`) for the light and the firmware version, sending only the GIP LED command | [Microsoft XInput docs](https://learn.microsoft.com/windows/win32/api/xinput/), [SDL](https://github.com/libsdl-org/SDL), [xbledctl](https://github.com/Leclowndu93150/xbledctl), [MS-GIPUSB](https://learn.microsoft.com/openspecs/windows_protocols/ms-gipusb/), [Linux xpad](https://github.com/torvalds/linux/blob/master/drivers/input/joystick/xpad.c) |

Every HID operation runs on one device thread, so the UI never blocks and a
device never sees two commands at once. Writes that only need to last until
the next power cycle (re-applying at startup, streamed frames) are sent
without saving, so the devices' flash is written only when you change a
setting.

## Source layout

```
GearTray/
├── GearTray.ico            the app icon, written from UI/Logo.cs by --write-icon
├── Program.cs              entry: tray mode, CLI, single instance
├── Cli.cs                  command-line mode
├── Hid/                    SetupAPI enumeration, overlapped HID I/O, feature reports
├── Devices/                one class per device, the keyboard's LED map, Xbox controllers, the device thread
├── Effects/                Ambient (DXGI / GDI screen sampling), audio meter, ripple, base-station screen
├── Input/                  keyboard hook (game mode, remaps, macros), macro player, game detection
├── UI/                     tray icon, logo, light/dark theme, settings window (one file per tab), keyboard painter, controller view
└── Util/                   settings, log, elevation and the logon task, PC stats and the shared sampler, the history
                            (recorder, hardware list, disk health, Windows' problem reports)
```
