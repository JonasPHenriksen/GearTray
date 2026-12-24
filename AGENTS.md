# Working on GearTray (for coding agents)

GearTray is a Windows tray app (C#, .NET 10, WinForms) for one desk's
peripherals. `README.md` says what it does and how it talks to each device,
`CHANGELOG.md` what changed when. This file is how to build, check and verify
a change.

## Ground rules

- Everything stays inside this folder: the .NET SDK in `.dotnet\`, NuGet's
  files in `.nuget\`, git in `.mingit\` (run it through `git.bat`; both are only
  on the owner's PC, not in a clone). Never
  install an SDK, git or anything else system-wide. The one exception is the
  PawnIO driver for the CPU temperature, and only when the person agrees
  (`build.bat` asks).
- A person approves every admin (UAC) prompt. Installing GearTray, and changing
  the installed GearTray's settings from a command line, need one. Never try to
  get around a prompt.
- The repository is public. Never commit settings exports, `status.json`, logs,
  history, `publish\` or `.mingit\` (it holds the deploy key), and no personal
  details: names, places, IP addresses, serial numbers. Push only when the
  person says so.
- Devices get only the commands of the open-source projects the README credits
  for them. Don't invent new ones.
- Windows' own settings are changed only by a click on the PC tab, noted first and
  read back (`GearTray/Util/PcSettings.cs`). No automatic changes (but for the
  refresh rate a person chose, after a screen switch, and HDR, once a person has
  turned on "HDR in games" or clicked it in the tray menu:
  `GearTray/Util/GameHdr.cs`), none from a file or the
  command line (but for `--hdr-switch-test`, which puts HDR back), and nothing that touches Defender, the firewall, UAC,
  Windows Update, services, drivers or the hardware's limits. Ask the person before
  a test changes one.
- The installed GearTray runs with admin rights, so anything it reads from a
  place other programs can change is a risk. The README's "Running with admin
  rights" lists the rules; keep to them.

## Conventions

- Files are stored as written, with LF endings (`.gitattributes`: `* -text`).
  Batch files use no labels (cmd can miss them in a file with LF endings).
  `build.ps1` stays ASCII (Windows PowerShell 5.1 reads it in the PC's ANSI
  code page).
- A change users will notice bumps `<Version>` in `GearTray/GearTray.csproj`
  (minor for a feature, patch for a fix) and gets a `CHANGELOG.md` entry; keep
  `README.md` in step with what the program does. Commit messages read
  `X.Y.Z: what changed`.
- Code comments, docs and UI text: plain, concrete sentences that say what
  happens and why, like the existing ones.

## Build and check

```bat
build.bat -NoOptional -Check
```

This builds `publish\GearTray.exe`, one exe with .NET included. On first use it
downloads the SDK into `.dotnet\` and the packages into `.nuget\`. Then it runs
every offline check (`--self-test`), and it stops if one fails. `-NoOptional`
answers no to the optional steps (CPU temperature, installing). Plain
`build.bat` asks each question, and `-Yes` says yes to everything, which
includes installing (one admin prompt). Each build looks whether Microsoft has
a newer .NET 10 SDK; `-NoOptional` keeps the one there is and says so. The exe
carries .NET inside it, so before a release build with the newest (plain
`build.bat`, or `-Yes`). Keep the folder's path under about 90
characters unless Windows' long paths are on.

`GearTray.exe` is a Windows (GUI) program: PowerShell's `&` doesn't wait for
it, and its console output goes nowhere. Start it with `Start-Process -Wait`
and send the output to a file with `--out`:

```powershell
$p = Start-Process publish\GearTray.exe -ArgumentList '--self-test', '--out', "$env:TEMP\gt.txt" -Wait -PassThru
Get-Content "$env:TEMP\gt.txt"; $p.ExitCode
```

Several commands can run in one go, separated by `;;`.

- `--self-test` runs the offline checks, each in its own process with a time
  limit, and prints PASS or FAIL for each; exit code 0 means all passed. A new
  check that needs no device and no admin rights, types nothing, shows nothing
  on screen and writes only into temp folders belongs in `SelfTests` in
  `GearTray/Cli.cs`.
- Changed the keyboard hook? `--kb-hook-test` also covers GearTray's own
  windows, where Windows treats the hook differently (see the notes in
  `GearTray/Input/KeyboardHook.cs`). It types keys and opens a small window.
- Checks that need the devices, admin rights or the desktop (they type keys,
  flash the screen or change the display setup) are listed in the README's
  command list. Run those only while the person is there and agrees.
- `--screenshot DIR` renders every settings tab and section to PNG files
  without touching the installed GearTray. Use it to look at a UI change.

## Verify against the running GearTray

- `--status json`: what the running GearTray sees right now: devices and
  whether they're connected (or why not), batteries, controllers, CPU
  temperature, game mode, program profile, tablet driver. Needs no admin
  rights and reads no device.
- `--setting` lists every setting, `--setting NAME` shows one (as
  `settings.json` names it, for example `Tablet.LeftHanded`), and neither needs
  admin rights. `--setting NAME VALUE` changes one: the running GearTray
  restarts with it, and the installed one takes that only from a command line
  with admin rights.
- `--export-settings FILE` and `--import-settings FILE` move all settings at
  once, with the same rights rules.
- The settings window is hard to drive with UI Automation: the dark tab strip
  shows no tab items, and pressing a button that opens a dialog with Invoke
  blocks every later request to the app until the dialog closes. Use the
  commands above.
  When a window itself has to be tested, plain window messages work, from a script with
  admin rights and with the person's OK: `PostMessage` with BM_CLICK for buttons and
  boxes, TCM_SETCURFOCUS for a tab, CB_SETCURSEL and then WM_COMMAND to the parent for
  a list.
- Most mouse and headset settings (DPI, EQ and so on) live in the devices, not
  in `settings.json`; the backups in `Data\backups` have them as last read. The
  device commands (`--mouse`, `--headset`,
  `--kb-light` and the rest) read and change them directly, beside the running
  GearTray, which shows a change after Reload or when its window opens again.
  Ask the person before changing a device.

## Install (a person approves)

`update.bat` is the person's way: it compares the source with GitHub, builds,
checks, scans and installs, and puts the old exe back if the new one doesn't come
up. It asks when the source isn't what's on GitHub, which it isn't while a change
hasn't been pushed. For a build in progress, run `build.bat` and answer yes to
installing, or run
`publish\GearTray.exe --install-startup` as administrator. It replaces the
running GearTray and starts the new one; `--status` then shows its version. The
installed GearTray keeps its settings and log in
`C:\Program Files\GearTray\Data` (the person who installed it can read them,
only administrators can change them).

The logon task runs GearTray's `--start-for` step as SYSTEM, which starts
GearTray with a short list of environment variables (`GearTray/Util/CleanStart.cs`,
and the README's "Running with admin rights"). After installing, the log's
latest start should say "startup: clean environment". Anything that starts
GearTray with admin rights another way brings the hole back that this closes.

## Where things are

The README's "Source layout" lists the folders. The command line is
`GearTray/Cli.cs`; the tray, which also answers `--status` and the settings
commands, is `GearTray/UI/TrayContext.cs`. The hidden window that receives
those requests is `DeviceChangeWindow` in `GearTray/UI/Controls.cs`.
