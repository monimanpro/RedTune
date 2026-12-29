<h1 align="center">Red Tune</h1>

<p align="center">
  <b>One control panel for AMD Ryzen laptops.</b><br>
  Power limits and presets, fan curves, a per-core voltage curve with an automatic tune,<br>
  graphics card tuning, a system-wide sound effect, every display, memory timings, clean-up — with one look.
</p>

<p align="center">
  <a href="https://github.com/monimanpro/RedTune/releases/latest"><img src="https://img.shields.io/github/v/release/monimanpro/RedTune?style=for-the-badge&label=download&color=d33c44" alt="Download"></a>
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-2b2a2a?style=for-the-badge" alt="Windows 10 | 11">
  <img src="https://img.shields.io/badge/AMD-Ryzen%205000%E2%80%939000-2b2a2a?style=for-the-badge" alt="AMD Ryzen 5000–9000">
  <img src="https://img.shields.io/badge/languages-9-2b2a2a?style=for-the-badge" alt="9 languages">
  <img src="https://img.shields.io/github/license/monimanpro/RedTune?style=for-the-badge&color=2b2a2a" alt="License">
</p>

<p align="center">
  <img src="docs/screenshots/home.png" alt="Red Tune: the home page">
</p>

Red Tune reads the hardware when it starts and shows only the pages that fit the machine. It is aimed at laptops with Ryzen 5000 to 9000 series processors of any brand; desktop PCs with a Ryzen processor run it in a generic mode. It is in beta and has been checked on one laptop so far — [a report from yours](#help-test-it) helps.

> **Warning.** Red Tune changes processor, graphics card, memory and firmware settings. Wrong values can crash the computer, corrupt data or keep it from starting. You use it at your own risk. If something went wrong, hold **Shift** while Red Tune starts: it then applies nothing.

## What it does

### Home
Load, clocks, temperatures, fan speeds and power («now / limit») of the processor, the graphics card and memory; a card per drive; the power mode switch.

### Power
Presets of your own power mode, each holding everything below, with step back and forward (Ctrl+Z / Ctrl+Y). A press on a slider's track puts the pointer onto its knob, and the drag goes from there. The page has five tabs.

- **Processor** — power limits (sustained, short, peak), temperature limit, current limits. On laptops whose firmware offers a tuning interface the limits go through it; elsewhere they are written straight to the processor's management unit (PPT, TDC, EDC, or STAPM / fast / slow on mobile chips).
- **Graphics card** — the card's power and temperature limits where the firmware exposes them, and which graphics preset goes with the power preset.
- **Fans** — your own fan curves by temperature: one per fan or one for both, with a safety net (a critical temperature always wins), hysteresis and smoothing. In expert mode the curve can lead the fans below the firmware's stated minimum, from 1000 rpm (tried on a Legion R7000P: its fans hold down to ~800 rpm). A laptop with a third fan (its firmware lists it, as on some Legion R9000P) gets it driven too: it follows the higher of the two curves, as a share of its own top speed; not yet confirmed on such a laptop. On ASUS laptops whose firmware has no fan curves, the same curves run through ASUS's own driver (from ASUS System Control Interface, the one MyASUS uses) by a small helper of Red Tune; not yet confirmed on a real ASUS laptop.
- **Power plans** — which Windows power plan belongs to each mode, and the plan's processor settings in one place: clock ceiling, boost mode, energy preference, minimum state, core parking, the plan's kind, and the Windows power mode laid over balanced plans.
- **Curves** — which voltage curve belongs to each mode.

<table>
  <tr>
    <td width="50%"><img src="docs/screenshots/power.png" alt="Power: the processor limits of a preset"></td>
    <td width="50%"><img src="docs/screenshots/fans.png" alt="Power: a fan curve"></td>
  </tr>
</table>

### Curve
The Curve Optimizer value of every core, on any number of cores and chiplets: sliders, presets, history, and «Bring the chosen curve back»: at Windows start, after sleep and on a power source change Red Tune reads the cores and writes the curve again only if it was lost.

- **Auto-tune** finds values by itself. It loads the cores (its own load written for this, or Prime95 if you point to it), watches the hardware error records Windows keeps, steps back from the values that fail and leaves a margin. Two modes: *daily* (deeper, a value per core) and *strict* (holds whatever set of cores is busy, noticeably shallower). A run survives restarts: after a crash it goes on from where it stopped. For the run it switches to the «Custom» mode with the preset «00 Tuning» (everything as in the laptop's factory «Performance» mode, temperatures no higher than 90 °C, the firmware's fans, the factory curve and graphics card, and a Windows plan of its own; Red Tune sets these values and they cannot be edited), and puts back what stood before when it stops. Before the whole set is tuned it checks the factory curve under load on all cores; when even that fails at the full power peak, the peak is lowered to the short-term limit + 10 W for the run and the result says at which peak the curve was tested. While a run goes on, the power mode, limits, curve and graphics card cannot be changed in Red Tune; a change of mode with Fn+Q (the firmware's own key) stops the run, and Red Tune asks whether to go on from the same place. «Power for the tune» can also take your own processor limits (no higher than «Performance»): the curve is then found for them, and the result is a locked power preset with these limits and this curve, where only the Windows plan, the graphics preset and power, the fans and a lower processor temperature can be changed. When a run stops because even the factory curve fails, **«Run the diagnosis»** (on the auto-tune page and in About) finds out why: 17 short tests, 10 to 20 minutes, every core on the factory curve. Each test is three load starts and a short steady load (the failures it looks for come seconds after a load starts) and changes one thing against the auto-tune's own load (16 Prime95 copies at once, each pinned to its core, AVX2, small FFTs, started again for every burst): plain Prime95 as one program on all cores; the copies paused instead of restarted; not pinned; one thread per core; no AVX; AVX-512; large FFTs; started one by one; Red Tune's own load; the usual Windows plan; the usual power mode and preset; fans at full speed; 70 / 80 / 90 W; a lower TDC; a lower EDC; and the auto-tune's load once more at the end. The processor cools down between tests. It records power, current, temperatures, clocks and voltages of every core, the fans and the battery every half second, Prime95's own error text, puts every limit back and sends the report to the author by itself.
- **Watchdog** reads the processor's corrected-error records once a minute and advises which core to raise; it never writes without your button.

<table>
  <tr>
    <td width="50%"><img src="docs/screenshots/curve.png" alt="Curve: a value per core"></td>
    <td width="50%"><img src="docs/screenshots/autotune.png" alt="Auto-tune"></td>
  </tr>
</table>

### Graphics card (NVIDIA)
The card's voltage/clock curve as points you drag, a memory clock offset, presets («Save» writes the opened preset, «Apply» writes the card and the preset), step back and forward (Ctrl+Z / Ctrl+Y), and automatic apply with a power preset or, with «Apply automatically», at start and after sleep when the driver forgot it.
- **Voltage offset** of the core: the graph shows the curve moved by it against the factory line.
- **Clock domains** — the XBAR, SYS and Video curves with their live clocks, a clock offset and a voltage offset for each.
- **Hold clocks under load** — the driver's «prefer maximum performance» mode, so the card stays in its top memory state instead of dropping to a lower one mid-game.
- All of it is part of a graphics preset; a middle click puts a slider back to 0.
- **Core voltage range** — what the driver lets the core rail do: its working range, the voltage now and the overvoltage ceiling (MSVDD too where the card has it as a rail of its own).

<img src="docs/screenshots/graphics.png" alt="Graphics card: the voltage/clock curve">

### Sound
A sound effect of Red Tune's own that Windows runs for every program on the output device or the microphone you pick.

- **Equalizer** — 12 bands (bell, shelves, cuts, notch) drawn as a curve over the live spectrum; points are dragged, strips beside the plot give the same bands as faders and dials, with a slope dial for each: cuts from 12 to 48 dB per octave, steeper shelves, a bell that flattens into a plateau.
- **Compressor** — in one, two or three frequency bands, each with its own threshold, ratio, knee, attack, release and make-up gain. It measures the sound it squeezes, after the equalizer: a bass raised there is held by the compressor, not left for the limiter to cut. A picture shows the transfer curve with draggable points, eight dials, and a monitor that is either the last ten seconds or the bands across the frequencies with their live levels. Bands can be soloed and muted for listening. Four characters: clean, and three modelled on how the classic boxes work, each with that box's own knobs — FET-76 (feedback, its attack and release scales, ratios 4/8/12/20, its own grit), Opto-2A (the optical cell's soft knee and two-stage release, Peak Reduction, Compress/Limit) and Vari-Mu (the tubes squeeze: the ratio grows with the level, Time Constant 1–6). An optional colour (tube, transistor, tape, transformer) adds harmonics, oversampled four times; a mix control gives parallel compression.
- **Limiter** — touches only the peaks: about a millisecond around each, the true peak of the wave never past the ceiling; a held bass note or tone is held still instead of clipped.
- **Microphone** — a chain for the input: Red Tune's own network, trained for this program (noise and the room's reverb), a resonance suppressor (narrow cuts on what stands out, 23 Hz fine), a low cut, a gate, the equalizer, a de-esser, a pre-compressor, the compressor and the limiter. Every program that records from that microphone (calls, streaming, recording) gets the processed sound; a switch lets you hear yourself. «For my voice» listens to 2 seconds of silence and 8 of speech and sets the «Podcast» preset to that microphone: the levels, and the equalizer that brings the microphone's colour to a full, clear podcast sound.
- Presets, settings per device, step back and forward, a level meter, and a switch for a laptop maker's own sound effects that would otherwise add to Red Tune's.

<img src="docs/screenshots/sound-eq.png" alt="Sound: the equalizer over the live spectrum">

<img src="docs/screenshots/sound-compressor.png" alt="Sound: the three-band compressor and its monitor: the input in grey, the output in white, how much it turned the sound down in red, the threshold dashed">

### Display
A tab per screen, the laptop's own and every monitor; the settings above the tabs are for all of them.

- **Brightness** — the built-in screen through Windows, an external monitor through DDC/CI (as its own buttons do).
- **Resolution, refresh rate, scale** — a monitor's «60 Hz» that really runs at 59.95 is shown and set as 60.
- **Colour profile** — the profiles Windows applies to the screen, including the ones a laptop maker measured for its panel (sRGB, DCI-P3, Display P3 …); a profile made for another screen is flagged. Profiles can be added from a file.
- **HDR** and **automatic colour management** told apart. Windows switches automatic colour management on by itself for 10-bit screens; it maps everything through what the monitor reports of its colours, and a monitor that reports them wrongly gets a colour cast. Turned off on the page, it is kept off for that monitor on every cable.
- **Signal** — what goes down the cable: RGB or YCbCr and the bits per channel.
- **Main monitor**, the screen mode of Win+P, the panel's overdrive on supported laptops, the built-in screen's refresh rate following the power source (high on mains, low on battery), one brightness for all power plans, and the displays off (Red Tune wakes them at the first key or mouse move).

<img src="docs/screenshots/display.png" alt="Display: a tab per screen">

### Memory
Live timings and clocks, profiles, a memory test, and writing the memory speed and timings on machines whose BIOS exposes AMD's overclocking interface. Red Tune works out by itself what a machine allows, in three levels:

- **Verified** — the model and BIOS it was developed on: what was written is read back and compared.
- **Experimental** — any other AMD machine whose BIOS has the interface with commands for timings, and socketed DDR4 or DDR5 memory. The command numbers and the allowed ranges are taken from that machine's own BIOS. Writing is off until you switch on «Experimental writing» on the page; the consent is kept for that model and BIOS version. This path has not been run on a second machine yet.
- **View only** — no such interface in the BIOS, soldered (LP) memory, or a processor that is not AMD: the page shows the live values and says why it cannot write.

<img src="docs/screenshots/memory.png" alt="Memory: timings, a check and the latency curve">

### Clean-up
- **Memory** — closes what was started after you signed in, as if the computer had just started: with a white list and a black list, a polite close first and a question before anything is forced. «Selective clean-up» opens the list of what would be closed, with each program's memory and a switch.
- **Files on disk** — measures, then deletes only what you tick: temporary files, the Recycle Bin, update and browser caches, error reports, thumbnail and shader caches, crash dumps. Personal folders are never looked at. «Rules» sets how old temporary files and logs must be, a «never touch» list (paths, masks such as `*.iso`, words) and folders of your own to clean the same way; a drive, your user folder, personal folders, Windows, Program Files and AppData cannot be added.
- **Removing programs** — lists classic programs and Microsoft Store apps, runs the program's own uninstaller (Store apps are removed by Windows), then finds what it left behind: folders, registry keys, shortcuts, startup entries and tasks, firewall rules, Windows accounts and groups it made, services and drivers, context menu entries, PATH entries. «Leftovers of removed» does the same for programs removed long ago, Program Files included. Only what is tied to the program by evidence is offered (its file is in the program's folder, or the file is gone); Windows' own things, device filter drivers, certificates, folders Explorer loads an extension from and anything found only through a publisher's folder are never offered. «Rules» shows what is looked for and lets you switch kinds off, keep your own «never touch» list and add your own program folders. Folders go to the Recycle Bin, the rest is removed at once.

### Apps
- **Distribution** (processors with two chiplets) — pins programs to a chiplet by folder or process name: games on one, the background on the other. To add one, pick a running program, its exe or simply its folder; the rule is made from it and says in plain words what it will cover. On an X3D processor the chiplet with 3D V-Cache is the game one. Games from the Steam, Epic, Xbox, EA, Ubisoft, GOG and Riot folders, and whatever a launcher starts outside its own folder, go to it without a rule of their own. A program without a rule that keeps the processor busy for a minute becomes a suggestion: the game chiplet if it was busy while on screen, the background one if not, all cores if it uses more than one chiplet has; one click takes it.
- **Startup** — everything that starts with Windows in one list: Run keys, startup folders, scheduled tasks, packaged apps.

### Settings
- **General** — language, interface scale, start with Windows, close to the tray, update check, expert functions; a backup of all settings into one zip and back (from another computer the curve, memory timings and graphics card tuning stay out: they were found for that hardware); what the mini panel shows; notifications; the overlay.
- **Device** (laptops with a supported firmware interface) — **Lenovo**: keyboard backlight, charging mode, USB power while asleep, the graphics card's working mode and the Fn keys. **ASUS**: the battery's charge limit, the keyboard backlight, the Fn lock and the fan speeds (both fans also on Home), each only where the laptop's firmware has it; the performance modes (quiet, balanced, performance) are on Home and Power, with Red Tune's own «Custom» mode and its presets on top, whose processor limits go straight to the processor. Written from the reports of one model (Vivobook Pro 14 OLED M3401) and not yet confirmed on a real ASUS laptop.
- **Components** — which sections work on this machine and what each part needs (PawnIO, the auto-tune's load).

<img src="docs/screenshots/settings.png" alt="Settings">

### Around the window
- **Mini panel** — a click on the tray icon opens small glass blocks: power mode, power preset, curve, graphics preset, output device, overlay, memory clean-up, displays off.
- **Notifications** — an on-screen note when the power mode, a Fn key, Caps Lock and the like change; position, duration and look are yours to set.
- **Overlay** — a line or a column in a corner of the screen over games, with the values you pick: frame rate, its 1% and 0.1% lows and a frame time graph, temperature, clock, load, power and fan speed of the processor and the graphics card, video memory, RAM, battery, the time.
- **Taskbar readings** — a small strip in the Windows taskbar, left of the icons by the clock: temperature and load of the processor and the graphics card, download and upload speed of the internet; you pick which of them.
- **Hot keys** — key combinations of your own that work in any program while Red Tune runs: the next sound output device, the overlay on or off, the taskbar readings on or off.

## How it works

- **One program, no service.** A single executable for .NET Framework 4.8 (part of Windows 10 and 11) plus two small native libraries of its own: the load for the auto-tune and the sound effect. A scheduled task starts it in the tray when you sign in, if you ask for that. In the tray it takes under one percent of a single processor core and 70–80 MB of memory; with its own fan curve on, Windows' WMI service adds about as much again (the curve reads the temperatures and fan speeds twice a second).
- **The processor** is reached through the [PawnIO](https://pawnio.eu/) driver: Red Tune talks to the processor's system management unit to read the power table and to write the voltage curve and the power limits. PawnIO's own signed installer comes with Red Tune and is run when the driver is missing (by the setup, or by «Install» on the «Components» page); without the driver everything except those parts still works.
- **Laptop firmware.** Where a laptop's firmware offers a management interface in Windows (Lenovo's WMI classes, ASUS's system control driver), Red Tune uses it for power modes, limits, fans and device settings. Without one, those rows are hidden and the processor limits go the direct way.
- **Windows power plans** are read and written through Windows' own power API. Changes in the plan block wait for a button; nothing is written while you are still choosing.
- **The graphics card** is tuned through NVIDIA's own driver interfaces.
- **Sound** is an audio processing object: the kind of plug-in Windows' audio engine loads for a device. Red Tune registers it, places it in the device's chain of effects, and talks to it through a small shared file (settings in, meters and a spectrum back). The processing takes about one to two percent of a single processor core for the output and about three percent for a full microphone chain. The page's live pictures repaint only what the sound moves, and nothing that is scrolled out of view.
- **Memory timings** are read from the processor's registers and written through AMD's overclocking interface in the BIOS, where it exists.
- **Network: updates, and a report when you send one.** Once a day Red Tune asks GitHub for this repository's latest release (`api.github.com`); nothing about the computer is sent, and Settings → «Check for updates» switches it off. A new version is downloaded only when you press «Install» in «About»: the installer is checked against the SHA-256 GitHub keeps for the release file, then updates Red Tune and starts it again, keeping the settings; after an update «Bring back …» returns the version that was there before, the same way. «Send the report» on «About» is the only other time Red Tune sends anything, and only when you press it: an archive with the hardware report, Red Tune's journal, the last error, the auto-tune's state and Red Tune's own settings and presets. The Windows user name and the computer name are cut out of every file, serial numbers are never read. The archive is encrypted on your computer and goes to the author's private repository on GitHub (`api.github.com`); only the author can open it. When it cannot be sent it is left on your desktop instead. Other links (PawnIO, Prime95) open in your browser when you click them.

### Safety nets
- **Safe start.** Hold **Shift** at start, or run with `--safe`: nothing is applied. If the previous start broke off within three minutes of applying (a freeze, a blue screen), the next one applies nothing either. Home then shows a banner with «Apply now».
- **Expert functions.** The curve, memory timings and direct processor limits are hidden until you switch them on in Settings and confirm.
- **Values the hardware did not report are never written** just because a slider stood somewhere: such sliders read «do not change».
- **Other tuning programs.** Red Tune warns when a program that changes the same settings starts with Windows: two of them would fight.
- **Errors are kept for a report.** An error nothing caught is written to `crash.txt` in the settings folder (the version, Windows, the exception and the end of the journal, with the user's and the computer's names taken out). «About» shows the last one with «Send the report», which sends it to the author the same way as the hardware report on that page (see «Network» above); after a crash the next start says so.

## Requirements

- Windows 10 or 11, 64-bit; administrator rights.
- An AMD Ryzen processor. Intel is not supported.
- [PawnIO](https://pawnio.eu/) for the curve, the direct processor limits and the processor temperature (its installer comes with Red Tune).
- An NVIDIA card for the «Graphics card» page.
- Prime95 is optional: the auto-tune has a load of its own.

## Install

1. Download `RedTune-Setup-x.y.z.exe` from [Releases](../../releases).
2. The installer is not code-signed, so Windows shows «Windows protected your PC»: choose **More info → Run anyway**.
3. If PawnIO is missing, the installer puts it in too (the task «Install the PawnIO driver», on by default), with PawnIO's own signed installer.

**If an antivirus complains.** Red Tune reaches the processor through a kernel driver, registers an effect in Windows' audio engine and can load every core to its limit: heuristic scanners sometimes flag tools that do such things. Each release lists the installer's SHA-256 and a VirusTotal link; compare the hash with `Get-FileHash .\RedTune-Setup-x.y.z.exe`. The whole source is in this repository, and `.\build.ps1 -Installer` builds the same installer from it.

**Uninstall** from Windows' «Installed apps». It removes the sign-in task, takes the sound effect off every device and unregisters it, and asks whether to keep your settings.

**Where things are kept:** settings, presets, curves and the journal in `%APPDATA%\RedTune`; the sound effect's registered copy in `%ProgramFiles%\RedTune\Audio` and its shared file in `%ProgramData%\RedTune`.

## Languages

English, Spanish, Portuguese (Brazil), Russian, Simplified Chinese, Korean, Thai, Vietnamese and Indonesian (Settings → Language). A first start follows the language of Windows. The interface is written in Russian and translated; all translations except English are machine translations that no native speaker has reviewed yet — corrections are welcome (`tools\lang`).

## Status

Red Tune is developed and tested on one laptop: a Lenovo Legion R7000P with a Ryzen 9 8945HX and an RTX 5070 Laptop. On other machines it works out what is available and hides the rest, but writing the curve and the limits on other Ryzen families, the generic mode for other brands and for desktop PCs, and the sound effect on other audio drivers have not been verified on real hardware. The system report (About → «Copy report») is what helps to add a model.

### Help test it

Red Tune is in beta. A report from your machine is the most useful thing you can give, even if everything works.

1. **Start with what changes nothing risky:** Home, power modes, fan curves, Sound, Display, Clean-up. Check that the readings match what you know (another monitoring tool, the laptop's own app).
2. **Expert functions** (curve, auto-tune, memory, direct processor limits) are off until you switch them on in Settings. The auto-tune looks for the edge on purpose, so a freeze or a blue screen during a run is expected: Windows records the hardware error, and after the restart the run steps back and goes on. If anything else goes wrong, hold **Shift** while Red Tune starts: it then applies nothing.
3. **Send a report:** About → «Send the report» sends it by itself: one press, no GitHub account. It shows the report's number; mention it when you write about a problem. To describe what works and what does not, use the forms here: [Hardware report](../../issues/new?template=hardware-report.yml) or [Bug](../../issues/new?template=bug.yml). Russian is fine as well as English.

## Build from source

You need the Roslyn C# compiler from Visual Studio or the Build Tools, a C/C++ compiler for the two native libraries (the built ones are kept in `native\`, so the program builds without it), and [Inno Setup 6](https://jrsoftware.org/isinfo.php) for the installer.

```powershell
.\build.ps1              # the program in bin\
.\build.ps1 -Installer   # and dist\RedTune-Setup-<version>.exe
```

The sound effect has a test bench that runs on every build of it; a library that fails a check is not kept.

Checks that write nothing to the hardware:

| Command | What it does |
|---|---|
| `RedTune.exe --hw-report out.txt` | what was found on this machine |
| `RedTune.exe --page-png <page> out.png` | a page drawn off screen (`RT_HW_SIM=cores8,nolenovo,…` pretends to be other hardware) |
| `RedTune.exe --lang-check out.txt` | how much of the interface each language covers |
| `RedTune.exe --comp-graph-check out.txt`, `--eq-strips-check`, `--motion-check`, `--sound-undo-check`, `--ui-edit-check` | the interface driven by mouse messages in a window of its own |
| `RedTune.exe --simulate-tune …` | the auto-tune against a made-up processor |
| `RedTune.exe --diagnose` | the running copy starts the auto-tune diagnosis, as its button does; a second one stops it |
| `RedTune.exe --fan-check out.txt` | the fan curves' logic against made-up temperatures |
| `RedTune.exe --asus-fan-check out.txt` | the commands for ASUS fans against what ASUS's own library sends |
| `RedTune.exe --eq-fit-check out.txt` | «For my voice»: the equalizer fitted on recorded microphones |
| `RedTune.exe --display-check out.txt` | every screen as Windows reports it: modes, colour, profiles, brightness |
| `RedTune.exe --dist-check out.txt` | where programs land on the chiplets and what the suggestions offer |
| `RedTune.exe --motion-frames out.txt` | how smoothly rows come and go |

Translations: `tools\lang` holds the scripts and the translated texts (`tr\<code>.json`); `node build.js <repo>` writes `lang\<code>.txt`, which the build embeds.

## License

GPL-3.0 — see [LICENSE](LICENSE). The three third-party files that ship with Red Tune, and the open projects it learned the hardware's interfaces from, are listed with their licenses in [THIRD-PARTY.md](THIRD-PARTY.md).
