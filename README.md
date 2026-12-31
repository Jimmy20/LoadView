# LoadView

[![Latest release](https://img.shields.io/github/v/release/Jimmy20/LoadView)](https://github.com/Jimmy20/LoadView/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/Jimmy20/LoadView/total)](https://github.com/Jimmy20/LoadView/releases)
[![License: MIT](https://img.shields.io/github/license/Jimmy20/LoadView)](LICENSE)
![Platform](https://img.shields.io/badge/platform-Windows%2010%20%2F%2011-0078D6)

<table>
<tr>
<td valign="top">
<p><strong>Task Manager's performance graphs, pinned to the corner of your screen.</strong>
LoadView is a lightweight, always-on-top overlay showing live <strong>CPU, GPU, RAM, disk and
network</strong> graphs — plus <strong>temperature tiles for the CPU, GPU and every disk</strong>,
fan speeds, <strong>batteries</strong> (the laptop's, and your wireless mouse, keyboard, headset, controller and phone), per-drive usage, top processes, a clock and your IP — as a
<strong>single portable <code>.exe</code></strong>. No install, no dependencies.</p>
<p><em>A tiny, portable alternative to Rainmeter, Sidebar Diagnostics and heavyweight monitoring suites.</em></p>
<p><strong>⬇ <a href="https://github.com/Jimmy20/LoadView/releases/latest">Download the latest release</a></strong> &nbsp;·&nbsp; Windows 10/11 &nbsp;·&nbsp; free &amp; open-source</p>
<h3>Highlights</h3>
<ul>
<li><strong>Everything at a glance</strong> — live CPU / GPU / RAM / disk / network graphs, plus <strong>session data-transfer totals</strong> (downloaded / uploaded), <strong>power in watts</strong>, the top apps by CPU, RAM, GPU, disk and network, and a clock, date &amp; weekday.</li>
<li><strong>Temperature tiles</strong> — CPU, GPU and <strong>every disk that reports one</strong>, as labelled squares. <strong>Disk temperatures need no driver and no administrator</strong> (SATA drives included, read from SMART). Each kind of component has its own "too hot" threshold, because 70&nbsp;°C is an ordinary CPU and a worrying disk.</li>
<li><strong>Fan speeds (RPM)</strong> — their own section on boards that expose them, next to a <strong>chipset temperature</strong>.</li>
<li><strong>Batteries</strong> — the laptop's own with its <strong>charge rate, time left and wear</strong>, Bluetooth headphones, mice and keyboards, Xbox controllers, <strong>Logitech devices on their receivers</strong> and, experimentally, <strong>Razer, ASUS ROG, HyperX, Pulsar, VGN, Lamzu, Keychron and hundreds of other models</strong>, PlayStation and Switch controllers, earbuds (each bud and the case), <strong>AirPods and Beats</strong> (experimental) and an Android phone. <strong>No G HUB, Synapse or iCUE needed</strong>, no administrator rights.</li>
<li><strong>Power and what it costs</strong> — the processor's and graphics card's draw in watts (on battery, the whole laptop's), the CPU's <strong>real clock</strong> and a <strong>"limited" badge</strong> when it is held back by heat or a power limit; optionally what the PC costs to run per hour, day and month.</li>
<li><strong>Notifications</strong> — a Windows notification when a wireless device's battery runs low, something stays too hot, the CPU is throttled, a drive is almost full or reports a problem, or the connection drops. Each one has its own switch.</li>
<li><strong>Connection quality</strong> (optional) — ping, jitter and loss to your router and to the internet, and whether an outage is <strong>on your side or your provider's</strong>, with a log of outages.</li>
<li><strong>Data used this period</strong> (optional) — how much data the PC has used in your billing period, from Windows' own figures, <strong>against your plan's limit</strong>, today's, where the period is heading, and which apps used it; a notification near the limit.</li>
<li><strong>History</strong> (optional) — a click on a graph shows what it did over the last hour, day, week, 30 or 90 days, with the busiest apps of each moment; kept on this PC only.</li>
<li><strong>Who uses the microphone and the camera</strong> (optional) — a line that appears only while an app is listening or watching, and says when the microphone is muted.</li>
<li><strong>SSD health</strong> — wear, data written and warnings for drives that report them, <strong>no administrator needed</strong>; a hard disk that has spun down is left asleep.</li>
<li><strong>Processes by app</strong> — every TOP list (CPU, RAM, GPU, disk, network) counts each app together with its helper processes under the app's own name — <em>Microsoft Teams</em>, not <code>msedgewebview2</code>; TOP RAM also puts Windows' own background processes on one line and says whether the RAM is enough.</li>
<li><strong>Accurate CPU temperature</strong> (optional) — one administrator prompt (and one after each update), otherwise it starts silently on every launch, <strong>works with Windows Memory Integrity on</strong>, and keeps working <strong>even when your Windows account is not an administrator</strong>.</li>
<li><strong>Drives &amp; IP</strong> — per-drive usage bars with free space, <strong>including mapped network drives</strong>, plus your <strong>LAN and public (WAN) IP</strong> with an optional country and flag.</li>
<li><strong>Dark, light or follow-system theme</strong>; vendor-neutral and DPI-agnostic — the same counters Task Manager uses, crisp at any scaling, and it remembers its position per screen resolution.</li>
<li><strong>Fully configurable</strong> — resize, reorder or hide any section; per-graph colours, max &amp; red alerts; MB/s or Mbps; °C/°F; opacity; always-on-top or coverable; lock.</li>
<li><strong>Single portable exe</strong> — one <code>LoadView.exe</code>, no install and no dependencies; runs on any Windows 10/11 PC.</li>
</ul>
</td>
<td valign="top" width="260">
<img src="docs/Screenshot.png" width="245" alt="LoadView overlay: clock, microphone and camera, temperature tiles, fan speeds, battery tiles, CPU/GPU/RAM/disk/network/power graphs, top apps, drives with SSD health, IP and connection quality">
</td>
</tr>
</table>

<p align="center"><img src="docs/demo.gif" width="900" alt="LoadView running: the overlay in the corner of the desktop with battery tiles, temperatures and moving CPU, GPU and network graphs while a download runs, and the graphical meter in the taskbar beside the clock"></p>

## Build

Requires nothing beyond a stock Windows 10/11 (uses the in-box .NET Framework compiler).

```powershell
./build.ps1
```

This produces `bin\LoadView.exe`.

## Run

```powershell
./bin/LoadView.exe
```

- **Drag** anywhere on the panel to move it; the position is saved **per screen resolution**
  (each display layout remembers its own spot and is restored when you return to it).
- **Right-click** the panel (or the tray icon) for: *Lock*, *Always on top*, *Dock to edge* ▸,
  *Reserve screen space*, *Taskbar meter*, *Refresh WAN now*, *Reset position*, *History…*, *Settings…*,
  *Contact me*, *About*, *Exit*.
- **Left-click the tray icon** to bring the overlay to the front (even in background mode).
- **Fold a graph or a process list:** hover it and a small ▾ appears left of its title; click it to
  fold it down to one line and ▸ to unfold it. A folded graph keeps its value with a small pie of it
  (the network graph shows a tiny line of the last minute instead); a folded TOP list shows its busiest
  process. Graphs keep recording while folded, and LoadView remembers what is folded.
- **Click a graph** (or right-click → *History…*) for its **history** — once it is switched on under
  *Settings → History* (off by default): the last hour, day, week, 30 or 90 days as a
  graph — average and peak, which apps were busiest, drag to zoom in, ◀ ▶ for the day before, *Copy* and
  *Save as CSV…*. Kept on this PC only, in `%LOCALAPPDATA%\LoadView\history.bin` (about a megabyte with 30
  days); a gap means LoadView was not running or the PC was asleep.

All settings are stored in `%APPDATA%\LoadView\settings.ini` (delete it to reset to defaults).

## Settings

Right-click → **Settings…** opens a dialog with a **category sidebar** on the left; picking a
category shows its options on the right. Changes **preview live on the overlay** as you make
them — **OK** keeps them, **Cancel** reverts. Categories:

- **Window** — theme, language, width, opacity; *Always on top*; *Lock position*; **Start with
  Windows**; **Dock to edge** (side, whether to reserve the space, and whether it applies to every
  display setup).
- **Taskbar** — the **taskbar meter**: on/off, style (text, or graphical with pies and tiles), where (in
  the taskbar, or a strip above it), **which display** (the main taskbar, another display's, or every
  display's), **keep clear of the taskbar buttons**, its position, text size, which readings in which
  order, and *Hide the overlay window*.
- **Sections** — a checklist that controls both **visibility** (the checkbox) and **order**
  (the ▲▼ buttons) for every section: clock, microphone & camera, temperatures, fans, batteries, each graph
  (POWER included), net totals, data used this period, top CPU, RAM, GPU, VRAM, disk and network, drives, IP,
  connection, date/weekday.
- **Graphs** — graph height; per graph (POWER included): accent **colour**, **scale** (*Auto* or a fixed
  top), and a red **alert** threshold (e.g. CPU ≥ 90 turns the whole graph red). The network scale is in
  the selected unit; the NET graph's download / upload colours are here too. The CPU graph's **real
  clock** and **"limited" badge** each have a switch.
- **Power** — where the POWER graph's watts come from (processor, graphics card, the battery on a
  laptop), and the optional **running cost**: price per kWh, currency, an estimate for the rest of the PC
  (with typical values), and which figures to show (per hour, today, this month).
- **History** — record it or not (**off by default**), keep 7, 30 or 90 days, whether a click on a graph opens
  it, which readings are recorded (the busiest apps' names can be left out on their own), and **Delete
  history**.
- **Clock & date** — show-seconds; size + colour for clock/date/weekday; **bold** toggles for
  date and weekday; the weekday's language.
- **Microphone & camera** — the section that shows who uses them (off by default), the mute always
  shown, a click to mute or unmute, and apps to leave out (those that always listen to process the
  sound, such as NVIDIA Broadcast or Krisp, are left out by default).
- **Drives & processes** — drive row height, label size + bold; **drive health** (*Off*, *Only when there
  is a problem* — the default — or *Always*, with each drive's figures); how many processes the TOP lists
  show, and their text size; **Group by app** (every TOP list), **Windows as one line** (TOP RAM and
  TOP VRAM), **Is the RAM enough?**; **TOP NET** (off by default, see [TOP NET](#top-net-optional-helper)).
  TOP VRAM (off by default) is switched on under *Sections*.
- **Network & IP** — unit (**MB/s** bytes or **Mbps** bits); net-totals text size; IP text size;
  **LAN / WAN IP refresh** intervals (seconds); public IP on/off; **show WAN country** and
  **flag** under the public IP (off by default); **Data usage** — the day the billing period starts, the
  plan's **data limit** and which connections count, and what the DATA section shows (see
  [Data used this period](#data-used-this-period)).
- **Connection** — the **connection quality** section (off by default): the internet target (1.1.1.1 by
  default, an address or a host name) and the **outage log**.
- **Temperatures** — which tiles in which order, °C/°F, the optional **sensor driver** for the
  real CPU temperature, a **"too hot"** threshold per kind of component, tile sizes, and square
  tiles or tiles that **fill the row**.
- **Fans** — which fan tiles, and the separate switch for chipset + fan sensors.
- **Batteries** — which batteries in which order, the charge they turn red at, whether to ask
  Logitech devices and the other makers' (experimental), whether to listen for AirPods and Beats
  (experimental), and *Report a device* (see [Batteries](#batteries)).
- **Notifications** — one switch for all of them, a **test** notification, and every rule with its
  number (see [Notifications](#notifications)).
- **New version** (only when there is one) — what changed, **Update now** and the download page (see
  [Updating](#updating)).
- **Advanced** — refresh interval; **check for new versions**; **write debug log**; **Export / Import
  settings** and **Keep in sync through a folder** (see [Settings on other PCs](#settings-on-other-pcs));
  *Save current as defaults* writes your config to `defaults.ini`, *Reset to defaults* restores it. When
  `settings.ini` is absent the app falls back to `defaults.ini` (then to the built-in defaults).

Only one instance runs at a time (launching again is a no-op).

The right-click menu order is **Lock · Always on top · Dock to edge ▸ · Reserve screen space ·
Taskbar meter · Refresh WAN now · Reset position · History… · Settings… · Contact me · About · Exit**. *Refresh WAN now* re-fetches your public IP on demand.
About shows the version and changelog.

## Settings on other PCs

*Settings → Advanced → Settings on other PCs* carries your settings to another PC, two ways:

- **Export settings… / Import settings…** — a file, `LoadView-settings.ini`, to take over by hand (a USB stick,
  an e-mail, a work PC and a home PC with different clouds). Import also takes another PC's `settings.ini`.
  The imported settings show at once; **OK** keeps them, **Cancel** goes back.
- **Keep in sync through a folder** (off by default) — choose a folder that OneDrive, Google Drive, Dropbox or a
  NAS keeps the same on your PCs. LoadView keeps that one file there and takes in what your other PCs change;
  **the last change wins**. The folder is remembered **on each PC on its own**, so it can be
  `C:\Users\…\Google Drive\LoadView` on one and `D:\Google Drive\LoadView` on the other. LoadView looks at the
  file when it starts, when Windows says the file changed and, as a backstop, once a minute (then only its
  size and time). A folder that is not there yet — a cloud drive still mounting — is waited for, never taken
  as empty. If the folder already holds settings when you switch this on, LoadView asks whose to keep.

**What does not travel — it stays on each PC, whichever way you use:**

- where the window sits, and its docks — *Use on every display setup* too;
- which temperature, fan and battery **tiles** show (they are that PC's own sensors and devices — another PC's
  list would hide them);
- *Accurate CPU temperature*, *Read chipset + fan sensors* and *Wake it to read it* (set up per PC, with Windows'
  consent — a file never switches them on);
- *Show TOP NET* (likewise: it has the helper that runs with system rights start a network trace, and where that
  helper is not set up yet, switching it on asks for the setup — another PC's settings never do either);
- whether the **Batteries** section is on, and the taskbar meter's *Batteries* — either has the PC ask its
  devices for their battery levels, so another PC's settings never switch that on — and *Ask Logitech devices*
  and *Ask these devices* (battery requests to devices);
- *AirPods and Beats* (it has this PC's Bluetooth listen for their broadcasts);
- *Rest of the PC (W)* on the Power page;
- the data plan under *Data usage*: *Period starts on day*, *Data limit* and *Count* (a desktop on a home line
  and a laptop on a phone's hotspot are on different plans; what the **DATA** section shows travels);
- the taskbar meter's *Which display*, and its *Ping to the internet* (its *Batteries* are above). One
  consequence: when another PC's settings switch the meter on here while this PC neither pings nor reads
  batteries, this PC's *Ping to the internet* or *Batteries* tick in the meter is dropped rather than have it
  start doing so — tick it again here if you want it;
- the internet connections LoadView may make there: *Show public (WAN) IP* and how often it is asked for
  (*WAN refresh (s)*), *Show country*, *Show flag*, *Check for new versions*, whether the **Connection** section
  is on (it pings), its *Internet target* and *Ping every (s)* — what you allowed at home is no answer for a work
  PC, another PC's settings never make this one start pinging, and whoever can write to the folder cannot choose
  whom your PCs ping, nor how often;
- on the History page *Record history*, *Keep* and *What is recorded* — and the history itself, which never
  leaves the PC it was recorded on (whether a PC keeps one, with the busiest apps' names in it, is that PC's
  own choice, and fewer days kept delete older history only after that PC's own OK);
- the sync folder itself.

Settings shows the same list under *Keep in sync through a folder*. LoadView itself sends nothing anywhere: it
reads and writes the one file, and your cloud client moves it. With nothing changed on a PC, it simply takes in
what the folder holds; only when two PCs both changed something does the later change win — so a PC whose
clock is off cannot put old settings back.

## Start with Windows

Tick **Start with Windows** in Settings. It creates a shortcut in your Startup folder
(`shell:startup`) — no admin needed. (It deliberately does **not** write the `HKCU\…\Run`
key; see *Antivirus / Defender* below.)

## Antivirus / Defender

LoadView is a single **unsigned** exe, so Microsoft Defender's machine-learning heuristics may
occasionally flag a freshly-downloaded build as a **false positive** — typically
**`Trojan:Win32/Wacatac.B!ml`** or **`Trojan:Win32/Bearfoos.A!ml`**, *generic* ML "catch-alls" for
unknown, low-reputation executables (4.2.0's `Bearfoos.A!ml` was submitted to Microsoft and cleared
the day after release). The `!ml` suffix means it's a heuristic guess, **not** a signature match, and the
Microsoft encyclopedia page for it is generic family boilerplate, not an analysis of this file.
Because every new unsigned release starts with near-zero reputation, this can recur on new
versions until reputation builds up (or the exe is signed).

> An older heuristic, **`Behavior:Win32/Persistence.A!ml`**, used to trip on apps writing to
> `HKCU\…\Run`. LoadView hasn't done that since v2.4.0 — it uses a Startup-folder shortcut — so
> that one shouldn't occur on current versions.

Why it happens: the exe is **unsigned** and each release is **freshly built** (near-zero download
reputation), and the *optional* accurate-CPU-temp feature downloads and installs a driver and runs
an elevated helper — benign and **off by default**, but a pattern ML models are trained on. None of
this is malware; the binary is built by GitHub Actions from the public source in this repo.

When Defender refuses the helper (Task Scheduler then reports *"the file contains a virus"*), LoadView
4.1.3 and later say so under the temperatures, in TOP NET and in Settings, and **do not try again by
themselves** for that version — one detection, not a series of them. If security software instead stops
the helper after it has started, LoadView gives up after two tries. On a work or managed computer,
ask your IT department before switching the accurate CPU temperature or TOP NET on.

**Verify integrity:** compare your download's hash with the release asset —
`Get-FileHash LoadView.exe -Algorithm SHA256` — or upload it to
[VirusTotal](https://www.virustotal.com/): only a couple of engines flagging it with generic/`!ml`
names is the hallmark of a false positive.

If Defender flags it:

1. **Restore / allow it**: Windows Security → *Virus & threat protection* → *Protection history* →
   allow or restore the item; optionally add a folder exclusion while testing.
2. **Report the false positive** so Microsoft clears it for everyone (free, usually 1–3 days):
   <https://www.microsoft.com/wdsi/filesubmission> — submit as *Software developer* →
   *Incorrectly detected as malware*, include the SHA-256 and a link to this repo.
3. **Reputation heals it**: as more people download the same build, the ML reputation score rises
   and the detection typically fades on its own.
4. **Sign it** (the durable fix) — see below. A signed binary with reputation is trusted; CI signs
   automatically once the signing secret is set.

## Continuous build & releases

A GitHub Actions workflow ([.github/workflows/build.yml](.github/workflows/build.yml))
builds `LoadView.exe` on every push to `main` using the in-box compiler and uploads it as an
artifact; pushing a tag like `v2.1.0` publishes a GitHub Release with the exe attached.

### Code signing (optional)

The exe is unsigned by default, so SmartScreen / some corporate antivirus may warn on first
run. Where to get a certificate:

- **Azure Trusted Signing** — Microsoft's service, ~$10/month, real Authenticode, CI-friendly.
- **SignPath.io Foundation** — free code signing for open-source projects.
- **Certum Open Source** — cheap OSS cert (USB token).
- **Commercial OV/EV** (Sectigo, DigiCert, GlobalSign, SSL.com) — ~$100–700/yr; **EV** gives
  near-instant SmartScreen reputation. (Self-signed certs do **not** help.)

To sign locally:

```powershell
signtool sign /f your-cert.pfx /p PASSWORD /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 bin\LoadView.exe
```

CI signs automatically if you add repo secrets `SIGN_PFX_BASE64` (base64 of your `.pfx`)
and `SIGN_PFX_PASSWORD`; otherwise that step is skipped.

## Sections (default order, all reorderable & hideable)

| Section     | Shows                                                                 |
|-------------|-----------------------------------------------------------------------|
| Clock       | current time (`HH:mm:ss` or `HH:mm`)                                   |
| Microphone & camera | `MIC` / `CAM` and the apps using them, only while one is; `muted` when the microphone is — **off by default** |
| CPU         | % utilization (`· 52°C` when a temp is available)                     |
| GPU         | % of busiest GPU (`· 61°C` on NVIDIA / AMD / Intel)                   |
| MEM         | % physical RAM, e.g. `20.3/31.7 GB (64%)`                             |
| DISK        | % active time across **all** disks + `R / W MB/s`                    |
| NET         | down + up graph, in MB/s or Mbps                                      |
| POWER       | watts: the processor package (Intel), the graphics card (NVIDIA, AMD) or, on battery, the whole laptop; optionally the running cost — on for new installs, off after an update; hidden where nothing can be read |
| Net totals  | session download / upload volume, e.g. `Total ↓ 1.2 GB  ↑ 350 MB`     |
| Data        | data used this billing period, against the plan's limit (amber from 80 %, red at it), today's, where the period is heading and which apps used it ([Data used this period](#data-used-this-period)) — **off by default** |
| Top CPU     | top apps by CPU (each app with its helpers, see *Group by app*; by exe name with it off; 5 by default, 1–15) |
| Top RAM     | top apps by memory (private working set, as Task Manager's Memory column), helpers counted under their app, Windows as one line; *enough* / *tight* beside the heading |
| Top VRAM    | top apps by graphics memory — **off by default**                       |
| Top GPU     | top apps by GPU, each by its busiest engine, as Task Manager counts it |
| Top disk    | top apps by disk read + write (MB/s) — what each program reads and writes, cache hits included, so it can exceed the DISK graph |
| Top network | top apps by network traffic, received + sent, `↓`/`↑` for the main direction — **off by default**, needs a one-time setup ([TOP NET](#top-net-optional-helper)) |
| Batteries   | a tile per battery: name, charge (red when low), a bar; the laptop's charge rate, time left and wear underneath ([Batteries](#batteries)) |
| Drives      | per drive: usage bar (red ≥90%), used/total, **free space** on the right; includes mapped network drives (read every 15 s, the others every 3 s); a **health** line for a drive that reports a problem (wear, data written and hours on hover) |
| IP          | `LAN:` internal + `WAN:` public address, optionally with the WAN country + flag |
| Connection  | ping, jitter and loss to the router and the internet, a small graph each, and whose outage it is — **off by default** |
| Date        | `29.06.2026` then the weekday below                                   |

If a metric's counter isn't available on a given machine, that row shows `n/a` and the
rest keep working.

### Temperatures

Temperatures have their own section of labelled tiles — CPU, GPU, every disk that reports one, and
the chipset where the optional driver can reach it. Under **Settings → Temperatures** you choose which
of them to show and in what order, switch °C/°F, and set the temperature each turns red at.

That red threshold is **one per kind of component**, because they do not share a normal range: 70 °C is
an unremarkable afternoon for a CPU and a bad day for a hard disk. Each of **CPU**, **GPU**, **Disks**
and **Chipset & others** has its own, and each can be off. The suggested starting points are 90, 85, 55
and 80 °C — for disks that is a "worth a look" figure rather than a failure, since a drive typically
declares its own warning around 83 °C.

- **GPU** is read in **user-mode from the GPU vendor's own driver library** — NVIDIA (NVML),
  AMD (ADL) and Intel (IGCL) — so it works across vendors with **no admin and no extra files**
  (nothing is bundled; the libraries ship with the graphics driver). The hottest GPU is shown.
  Very old Intel iGPUs expose no sensor and simply stay blank.
- **CPU** uses the ACPI thermal zone (WMI). Many machines — most Intel laptops included — expose
  nothing there, or report a chipset zone rather than the CPU die, so the CPU temperature is
  often blank or approximate. Reading the true per-core temperature requires a **kernel driver**,
  which LoadView keeps as an **opt-in** feature (off by default) so the default stays a portable,
  no-install, no-admin single exe.

**Gaming laptops.** A laptop with two graphics chips (NVIDIA Optimus, AMD, Intel Arc) switches the faster
one off when nothing needs it. LoadView does not wake it to read its temperature — doing that every few
seconds would keep it on and drain the battery several times faster. While it sleeps, the GPU tile shows the
other graphics chip, or a moon. *Settings → Temperatures → Sleeping graphics card* can wake it anyway.

If a temperature isn't available it is simply omitted and everything else keeps working.

#### Accurate CPU temperature (optional driver)

The true per-core CPU temperature lives in the CPU's MSR registers, which can only be read from a
**kernel driver** — there is no user-mode API for it. LoadView keeps this as an **opt-in** so the
default download stays a portable, no-install, no-admin single exe.

Enable **Settings → Temperatures → "Accurate CPU temp (driver)"** to turn it on. LoadView then offers
to set it up; you get **one administrator prompt** (and one again after each LoadView update, because the
copy in `Program Files` has to be refreshed), and otherwise the temperature appears silently on every
launch — **including when your own Windows account is not an administrator**, which is the normal case on a
managed work PC. On a work or managed computer, ask your IT department first: security software may treat
a setup like this as an attack. What the setup does:

- Installs **[PawnIO](https://pawnio.eu/)** — a free, open-source, **digitally-signed** sensor driver
  that is **HVCI-compatible**, so this works **even with Windows Memory Integrity turned on** (unlike
  the old WinRing0 driver, which HVCI blocks). A pinned version is downloaded from its official source
  and its **SHA-256**, its signature and its publisher's **exact certificate** are all verified before it
  is run — the signature by Windows itself (WinVerifyTrust), with no PowerShell involved; nothing is
  bundled in `LoadView.exe`. Since 4.4.0 both downloads (PawnIO and the sensor library) happen in
  LoadView itself, as you, before the administrator prompt; the part that runs with administrator
  rights **downloads nothing** — it takes the two files only from a local disk and checks them again
  (Windows' own signature check may still look up online whether PawnIO's certificate was revoked, as
  for any signed program). If a download fails, no prompt appears and Settings says so.
- Copies the reader (LoadView itself) and **LibreHardwareMonitor** (verified by SHA-256) into
  `C:\Program Files\LoadView\`, and registers a **Task Scheduler** task named
  *LoadView Helper* (up to 3.4.0: *LoadView CPU Temp Helper*) that runs it as the **SYSTEM** account
  on demand. The same helper serves [TOP NET](#top-net-optional-helper). SYSTEM is what makes the
  sensor readable without you being an administrator: the driver's device can only be opened by
  SYSTEM/Administrators, and a task set to "highest available privileges" gives a standard user
  nothing extra.
- The task can be **started** by any interactive user but **not modified** by one, and every folder it
  involves is locked down (`Program Files` copy and library: read-only for users; the overlay may only
  write its heartbeat and its requests — temperature, chipset and fans, TOP NET — into
  `C:\ProgramData\LoadView\in`, as files whose presence (and for the heartbeat, its time) is the whole
  message; since 4.4.0 the heartbeat is one file whose time is renewed, not a new file every 3 s). That combination is deliberate — a SYSTEM task
  that could run or load a file a normal user can overwrite would be a privilege-escalation hole.
- Setup makes each of those folders **with its final permissions from the start**. One that already
  exists and is not LoadView's own (a standard user can create folders under `C:\ProgramData`) is never
  taken over, emptied or re-permissioned: the setup stops and says which folder to delete as an
  administrator. Users may only **add files** to `in`, never folders, each file its maker's alone; the
  helper looks at them by their metadata only, through handles that do not follow links. Since 4.1.3 an
  `in` made by an older version is moved aside and deleted by handles that never follow a link — up to
  4.1.2 the setup deleted it by path, which a junction planted at the right moment could have redirected.
- The task is created, started, stopped and removed through Task Scheduler's own interface, with its
  permissions set in the same step; `schtasks.exe` is never run. Nothing is set up while a DLL, a
  `.config` or a `.local` sits next to `LoadView.exe` (Windows could load it into the elevated setup):
  keep `LoadView.exe` in a folder of its own.
- LoadView never starts the helper over and over: **at most two starts by itself**, then it stops and says
  so. The one exception is Modern Standby: Windows freezes LoadView but not the helper, which then ends; if
  it had been running for at least five minutes, it is started again after the freeze (at most 48 times a
  session). Once the antivirus has refused it, **no more starts at all** for that version,
  until you click *Try again* — in Settings or the menu — or LoadView is updated. Sleep and hibernation
  do not count as the overlay being gone: the helper measures only the time the computer is awake, and
  the overlay's heartbeat keeps its own 3-second pace whatever the refresh interval. (Up to 4.1.2 a
  resume from a long hibernation made the helper quit and LoadView start it again every 15 s, which
  Defender took for an attack.)
- The reader hands the CPU package temperature to the overlay through **shared memory** that only it
  (SYSTEM) can write and signed-in users can only read; a standard user cannot even create a block of that
  name, so nobody can put one there first. Up to 3.4.0 this went through small files in
  `C:\ProgramData\LoadView\out`, which security software inspected on every update — that alone cost
  about a tenth of a CPU core; in memory it costs well under 1 % of one. `out` now holds only the helper's
  log. The overlay itself always stays unelevated.
- If anything fails (offline, policy, or you decline the prompt), LoadView falls back to the ACPI /
  blank reading — nothing breaks. Diagnostics: `C:\ProgramData\LoadView\out\helper.log`.

To undo all of it, run once from an administrator prompt — this removes the task and both folders and
stops TOP NET's trace if one is left (PawnIO is deliberately left installed, since other tools may use it):

```
LoadView.exe --temp-remove
```

Leave the option **off** (the default) to stay completely driver-free and admin-free. It only affects
**CPU** temperature; GPU temperature never needs a driver.

#### TOP NET (optional helper)

TOP NET lists the programs using the network most — received and sent together, with an arrow for the
direction most of it went (`↓` for a download, `↑` for an upload), in the NET graph's unit. Windows tells
which program uses the network only to administrators, which is why Resource Monitor can show it and an
ordinary program cannot. So TOP NET is **off by default**, and switching it on (*Settings → Drives &
processes → Show TOP NET*, or *Top network* under *Sections*) sets up the same helper the accurate CPU
temperature uses: **one administrator prompt**, and again after each update. LoadView itself keeps running
without administrator rights.

Like the other lists, TOP NET counts programs **by app** (*Group by app*, on by default): the traffic of
the WebView2 helpers that Teams, Outlook or OneDrive go online through shows under *Microsoft Teams* or
*Outlook*, not as one `msedgewebview2` line. Windows' own services show as `svchost` — in TOP NET they
keep their own line, so a Windows Update download is easy to tell apart.

- The helper starts a Windows **event trace** of the `Microsoft-Windows-Kernel-Network` provider (a session
  named *LoadView Net*), the source Resource Monitor reads too, and adds up the bytes each program sends and
  receives over TCP and UDP. Traffic that never leaves the computer (loopback) is left out, as it is in the
  NET graph.
- It keeps **only a byte count per process ID**. The events also carry addresses and ports; those are used
  to recognise loopback and are never stored or shown. Nothing is sent anywhere.
- Every second it hands those counts to the overlay through shared memory, the same way as the
  temperature: nothing about it is written to disk. Signed-in users can read it, only the helper can write
  it, and the overlay turns the process IDs into names itself.
- It costs the helper under 1 % of one CPU core, also under heavy traffic.
- It needs neither PawnIO nor LibreHardwareMonitor: if TOP NET is all you use, setup installs neither.
- Where web traffic goes through a filter or proxy running on the PC itself, as on many work computers,
  downloads show under that program rather than the browser: the browser only talks to it over
  loopback, which is not counted. That is still what goes over the network.
- Switching TOP NET off, or closing LoadView, stops the trace. One left behind by a helper that was killed
  is stopped the next time the helper, setup or `--temp-remove` runs.

## Temperatures and fans

Temperatures have their own section — small labelled tiles, under the clock by default:

- **Disks** need **no driver and no administrator**. LoadView asks the drive itself over a query that
  Windows allows any user to make, so an SSD's temperature just appears. Tiles are labelled by drive
  letter (`C:`) where one can be determined.
- **GPU** works wherever the graphics driver reports it (NVIDIA / AMD / Intel).
- **CPU** shows the ACPI sensor if your firmware exposes one — many laptops do not. For the real core
  temperature, enable the optional driver (see below).
- **Chipset temperatures and fan speeds** live on the motherboard's controller chip, which cannot be
  read without the driver **and** a second switch (*Settings → Fans*). Plenty of laptops expose none
  even then; the section hides itself when there is nothing to show, rather than showing an empty box.

Pick which components appear, and in what order, under *Settings → Temperatures* and *Settings → Fans*.
Selections are remembered per component (by serial number for disks), so adding a drive later does not
shuffle what you chose.

## Batteries

<img src="docs/batteries.png" width="1019" alt="The BATTERIES section with tiles for the laptop (charging), a mouse, a headset running low in red, a keyboard, a controller (charging) and a phone, a line with the charge rate, time to full and health, and the same batteries as pies in the taskbar meter (illustrative readings)">

The **BATTERIES** section has a tile per battery — its name, its charge (red at 20 % or below unless it is
charging, adjustable) and a bar along the bottom. A bolt means it is charging; `~` means the device reports
only a rough level. The section hides itself when there is no battery to show. Everything below works
**without administrator rights, without a driver and without the helper**:

- **The computer's battery** — the percentage as the tray icon shows it, and a line under the tiles with the
  **charge or discharge rate in watts**, **time left** (or time to full) and the battery's **health** (its
  full-charge capacity against what it was designed for). A UPS on USB shows up here too.
- **Bluetooth headphones and other devices** — the level Windows itself shows in *Settings → Bluetooth &
  devices*, and the standard Battery Service of Bluetooth LE mice, keyboards and controllers.
- **Xbox controllers** through XInput (a rough level).
- **Devices that report a standard HID battery value** (some keyboards and receivers).
- **Logitech mice, keyboards and headsets** — on a Unifying, Bolt or Lightspeed receiver, a cable or
  Bluetooth. They only report their battery when asked, in Logitech's own protocol (HID++), so LoadView asks
  every two minutes, with reading requests only. *Settings → Batteries → Ask Logitech devices* turns it off,
  should it ever get in the way of Logitech's own software.
- **Other makers (experimental)** — each speaks a protocol of its own, and LoadView knows over 800 USB IDs
  of some 70 makers:
  - **mice and keyboards** on their receivers or cables: Razer, ASUS ROG and TUF, HyperX Pulsefire, Pulsar,
    VGN, VXE, ATK, Lamzu, WLMouse, Glorious, Kysona, Scyrox, Keychron, Endgame Gear, Finalmouse, ROCCAT,
    NZXT, CHERRY, VAXEE, AULA, MonsGeek, Akko, Epomaker, AJAZZ and dozens more;
  - **game controllers**: PlayStation (DualSense, DualShock 4), Switch Pro and Joy-Con, 8BitDo, GameSir,
    Flydigi;
  - **headsets**: SteelSeries Arctis and Arctis Nova, Corsair Void, Virtuoso and HS80, HyperX Cloud, Audeze
    Maxwell, Sony PULSE Explore and others;
  - **earbuds read directly** over Bluetooth — Sony, Samsung Galaxy Buds and Nothing — with **each bud and
    the case** on a line under the tiles;
  - **AirPods and Beats** (a switch of their own, *AirPods and Beats*, off by default): Windows shows nothing
    of their battery, but they announce each bud's and the case's level to iPhones nearby in a Bluetooth
    broadcast. LoadView listens for it passively — nothing is sent, nothing connects — a few seconds a minute,
    only while AirPods paired with this PC are connected and their tile is shown, and shows the levels in steps
    of 10 % (`~`). It leaves out other people's earbuds as well as it can; with several pairs of the same model
    nearby it shows nothing until only one is heard. The broadcast carries no name, so if yours go unheard
    while one other pair of the same model is the only one around, that pair's levels can show for a while —
    the reason it is experimental. With one bud in the ear and the other in the open case, the case level may
    not show;
  - an **Android phone** through Phone Link (the card it writes for the Start menu; nothing is asked).

  LoadView asks only devices it recognises by their IDs, only what their makers' own apps ask to show the
  battery — never anything that changes a setting, a mode or a profile — at most every two minutes, and a
  device that does not answer less and less often. It never opens the collection Xbox-mode controllers are
  read through, and only listens to PlayStation and Switch controllers: asking one over Bluetooth switches
  it into a mode other games then cannot read. All of it is written from public descriptions and few of
  the devices have been tried on real hardware, so a reading may be missing or wrong: *Settings →
  Batteries → Report a device* shows what LoadView sees of one device — IDs, report sizes, the last
  question and answer, names masked — for you to check, edit and send by e-mail. *Ask these devices*
  turns all of it off.

*Settings → Batteries* picks which batteries appear and in what order. The **taskbar meter** can show the same
batteries as pies (*Settings → Taskbar*, item *Batteries*). With thanks to
[BatTray](https://github.com/MertBak/battray) (MIT) for the idea and for a reference to the protocols, and to
[Solaar](https://github.com/pwr-Solaar/Solaar), whose HID++ work LoadView's Logitech reading was checked against.
The other makers' protocols were checked against what else is published about them — the Linux kernel
(hid-playstation, hid-nintendo, hid-pulsar, hid-steelseries-arctis, hid-corsair-void), SDL, OpenRazer,
G-Helper, libratbag, HeadsetControl, HyperHeadset, rivalcfg, ckb-next, OpenRGB, OpenMouse, HaloBattery,
BatteryHub, Gadgetbridge, GalaxyBudsClient and others — and corrected where those show BatTray's reading to be
wrong (facts only; no code was copied).

## Notifications

LoadView can tell you, with a Windows notification from its tray icon, when something needs your attention.
Each thing is told once, not over and over, and a notification waits while Windows says you should not
be disturbed: a full-screen game or presentation, a locked screen. *Settings → Notifications* has one switch
for all of them, a **test** notification, and each rule with its own switch and number:

| Rule | Default |
|---|---|
| A wireless device's battery below 15 % (once per charge) | on |
| A CPU, GPU or disk at its *Highlight when hot* temperature for 30 s | on |
| The CPU throttled for 60 s (heat or a power limit, as the POWER badge says) | on, where the CPU reports it |
| A fixed drive (external USB disks included; not memory cards, network shares or drives under 2 GB) below 10 % **and** 20 GB free | on |
| A drive reports a problem, or 90 % wear; new drive errors | on |
| The connection lost for 30 s, and back again (with *Connection quality* on) | on |
| The data used this period at 80 % of the limit, and at the limit — once per period each (once a limit is set) | on |
| The laptop charged to 80 %; the laptop battery below 20 % | off |
| The public IP changed; a high ping; the microphone or camera in use | off |

The device battery rule watches only the devices the BATTERIES section or the taskbar meter already reads;
nothing is asked of a device just for a notification. The notifications use the tray icon, so nothing is
registered with Windows for them.

## Power and the CPU's clock

The **POWER** graph shows watts where Windows or the drivers report them: the processor package from
Windows' own energy meter (Intel; no administrator needed), the graphics card from NVIDIA's NVML or AMD's
ADL (not yet tried on an AMD card), and on battery the whole laptop's draw. Its header says what the total covers (`CPU 13 + GPU 8 = 21 W`);
a graphics card that is asleep has no figure rather than 0 W, and is not woken for one. Optionally it shows
what the PC costs to run per hour, today and this month, with an estimate for the rest of the PC that
*Settings → Power* suggests typical values for; the energy is kept in `%APPDATA%\LoadView\energy.ini` only
while the cost is on.

The CPU graph's header shows the **real clock** — what the cores run at now, not the nominal speed — and a
**"limited"** badge while the CPU is held back: orange for heat or a power limit, grey when it is just the
energy saver or the battery.

## Connection quality

Switch the **Connection** section on (*Settings → Connection*) to see whether a slow or broken connection is
on your side or your provider's. LoadView pings your router every 2 s and an internet target (1.1.1.1 by
default, editable) every 5 s — about 2 MB a day — and shows each one's latest ping, jitter, loss and a
small graph; on a metered connection or with battery saver on, at most every 10 s. When the internet stops
answering it says whose outage it is: the provider's (the router still answers), behind a VPN, or no
connection to the router at all. Sleep, the first seconds after waking up and a change of network are not
outages. Outages go into `%APPDATA%\LoadView\outages.txt` (90 days), shown with **Show outage log**.

## Data used this period

Switch the **DATA** section on (*Settings → Sections*) to see how much data this PC has used in your billing
period — for a capped plan, a phone's hotspot or a mobile connection. Set the day the period starts and the
plan's limit under *Settings → Network & IP → Data usage*, and whether all connections count or only the ones
Windows treats as metered. The figures are Windows' own: it counts every connection's data whether or not
LoadView runs and keeps it for about two months (*Windows Settings → Network → Data usage* shows the same,
per app). LoadView reads them read-only, now and then — every answer costs Windows' service a moment of
processor time — and in between adds its own count of the network adapters' byte counters, so the figure
moves while a download runs. A VPN's traffic is counted once. The section can also show today's data, where
the period is heading, the last period and the apps that used the most; a notification can tell you when the
limit comes near (*Settings → Notifications*). The plan settings are this PC's own and never travel to
another PC.

## Updating

When **Check for new versions** is on (*Settings → Advanced*) and a newer release is out, Settings opens on a
**New version** page with what changed. **Update now** then:

1. downloads the release's `LoadView.exe` from GitHub into the folder LoadView is in;
2. checks it against the **SHA-256 GitHub publishes for the file**, and that it really is LoadView of that
   version;
3. starts it once in a test mode that only loads it and exits — so an exe Windows or security software would
   block is caught while nothing has changed yet;
4. renames the running exe to `LoadView.exe.old`, puts the new one in its place, starts it and closes; the new
   one deletes the `.old` once the old one is gone.

Your settings stay. If anything fails before the last step, nothing is changed; if the last step fails, the old
exe is put back. LoadView needs to be able to write to its own folder for this (otherwise the page offers the
download link, as before). With the sensor driver or TOP NET on, Windows asks for administrator permission once
for the new version, as after any update.

## Theme

*Settings → Window → Theme*: **Follow system** (the default), **Dark** or **Light**. Follow system
tracks the Windows app-theme setting and switches with it while running. If you never picked your own
clock / date / weekday colours, they move to colours that suit the new background; colours you did pick
are left alone.

## Dock to edge

<img src="docs/band.png" width="960" alt="LoadView docked at the bottom of the screen: temperature tiles, the five graphs and the top CPU processes side by side above the taskbar, which holds the graphical meter">

Right-click → **Dock to edge** ▸ *Left · Right · Top · Bottom* holds the overlay against that edge of the
monitor it is on:

- **Left / Right** — a full-height sidebar (the work-area height, so it stops at the taskbar).
- **Top / Bottom** — the sections line up **side by side** in a band **as tall as a graph** (*Settings →
  Graphs → Graph height*). At the bottom that is a strip of graphs right above the taskbar. Every section
  is a column as wide as the overlay; temperature and fan tiles and drives take as many columns as they
  need at that height; the graphs share whatever width is left, so the band fills the screen. If it does
  not all fit, the graphs narrow first and then sections drop off from the right.

**Reserve screen space** decides whether the strip is also kept free, the way the taskbar keeps its own:
reserved, **maximized windows stop at its edge instead of covering it**; not reserved, the overlay only
sits there and windows can still go underneath. On a floating overlay the menu item docks it to the nearer
side and reserves that strip in one go.

*Settings → Window → Dock to edge* has the same choices. Like the window position, they are remembered
**per display setup** (monitor layout and resolution): a laptop on its own screen and the same laptop on a
dock can differ. Tick **Use on every display setup** for one choice everywhere. While docked the overlay
cannot be dragged and *Reset position* is disabled; *Off* returns it to where it floated before. A
reserved strip is handed back when LoadView exits, survives an Explorer restart, and a fullscreen game or
video on that monitor is not covered. Settings from 3.1.0 carry over as a reserved left or right dock.

## Taskbar meter

<img src="docs/meter-graphic.png" width="1072" alt="The graphical taskbar meter: pies for CPU, RAM, GPU and drive C:, a CPU temperature tile, download/upload and disk read/write speeds, and battery pies for a mouse and a headset running low, beside the clock">

<img src="docs/meter-text.png" width="894" alt="The text taskbar meter: the same readings in two rows">

Right-click → **Taskbar meter** puts a compact, XMeters-style readout on the taskbar, just left of the
notification icons: two rows filled column by column, by default **CPU / RAM**, **GPU / CPU
temperature** and **download / upload**. Disk activity, GPU temperature, **disk read and write speed**
and **drives** (the used space of every drive in the DRIVES section) can be added, and so can
**batteries** (those of the BATTERIES section, as pies; the label turns yellow while one charges), the
CPU's **real clock** (`CLK`), the **power draw** (`PWR`), the **ping** of the connection-quality section
(`PING`), **who uses the microphone or camera** (`MIC` / `CAM`, the apps in its hover text) and the **data used this
period** (against the limit, when there is one). A value turns red past
the same thresholds the graphs and tiles use, a drive from 90 %. **Click** it to show or hide the overlay;
**right-click** it for the menu. Tick *Settings → Taskbar → Hide the overlay window* to keep just the
meter.

*Settings → Taskbar → Style* offers two looks:

- **Text** (the default) — labels and values, as described above.
- **Graphical: pies and tiles** — one row: CPU, RAM, GPU, disk activity and drives as **pies** in the
  graphs' colours with their label and value beside them, temperatures as **tiles** like the overlay's,
  and speeds as **pairs** (download over upload, read over write). On a vertical taskbar it stays text.

*Settings → Taskbar → Where* offers two placements, for either look:

- **In the taskbar (experimental)** — inside the taskbar itself, so it moves, auto-hides and steps
  behind fullscreen apps along with it, and follows the taskbar's light/dark colour. Windows 11 removed
  the documented way in (desk bands, which XMeters used), so this uses an undocumented one that works on
  current Windows 10 and 11 but that a Windows update could break. If Windows refuses, LoadView lays the
  meter **over** the taskbar instead; the Settings page says which one you got.
- **Strip above the taskbar** — the documented way: a thin band reserved above the taskbar (the same
  mechanism as *Reserve screen space*), so maximized windows stop above it. In the graphical look it is
  two lines tall, to fit the pies.

*Settings → Taskbar → Display* puts the meter on the main taskbar (the default), on another display's
taskbar (with Windows' *Show my taskbar on all displays*), or on every display's. A display is remembered
by its monitor; while that one is not connected, the meter goes on the main taskbar and the page says so.

*Keep clear of the taskbar buttons* (on by default) finds where the taskbar's buttons are — read-only, with
Windows' UI Automation — and keeps the meter beside them: next to the notification area while there is
room, otherwise at the free start of a centred taskbar, and rather with fewer readings, or none, than over
a button. Off, the meter is placed exactly as before and nothing looks at the buttons.

## Language

*Settings → Window → Language*: **Follow system** (the default) uses the Windows display language when
LoadView has it — **English, Čeština, Español, Deutsch, Français, Italiano** — and English otherwise.
Any of them can also be picked directly; the dialog switches as you choose.

The **weekday** under the date has its own setting (*Settings → Clock & date → Weekday → Language*),
because it is the one word that followed Windows' *regional format* rather than its display language:
**Windows regional format** (the default, as before), **Same as the interface**, or any of the six
languages — for instance English weekdays on a Czech Windows. The date itself is always `dd.MM.yyyy`.

## Privacy

LoadView collects no personal data, keeps everything on your own PC and has **no telemetry or analytics**.
On its **first start** — and once after updating to 3.2.0 — it asks which of its internet connections you
want; the answer is saved, and from then on each one is an ordinary switch in Settings. It talks to these
services, always over HTTPS, and to nothing else:

| Service | What for | When | Switch |
|---|---|---|---|
| `api.ipify.org` | Your public (WAN) IP | Every 10 minutes (adjustable) while the IP section is on screen, or while the *Public IP changed* notification and notifications as a whole are on; **Refresh WAN now** on demand | *Settings → Network & IP → Show public (WAN) IP* |
| `ipwho.is`, `flagcdn.com` | Country and flag of that IP | Once per address, while the IP section is on screen; off by default | *Show country* / *Show flag* on the same page |
| `api.github.com` | Is there a newer LoadView? | A little after start, twice a day, when Settings opens | *Settings → Advanced → Check for new versions* |
| `github.com` (this project's release) | The new `LoadView.exe` | Only when you click **Update now** | — |
| `github.com` (LibreHardwareMonitor, PawnIO releases) | Sensor library and driver | Only when you turn on *Accurate CPU temperature*, which asks first | Leave that option off (the default) |

TOP NET makes no connection at all: its helper reads Windows' own record of local network traffic and keeps
only how many bytes each program sent and received (see [TOP NET](#top-net-optional-helper)).

*Connection quality* (off by default) sends Windows' own ping (ICMP echo) packets to your router and to the
internet target you set — 1.1.1.1, Cloudflare's public DNS, unless you change it — and nothing else; a host
name you enter is looked up with your normal DNS. The microphone and camera section asks Windows' audio
engine which apps take a microphone's sound and Windows' camera service (Media Foundation) which apps stream
from a camera, and reads Windows' own record of their users where Windows still keeps it; nothing is
recorded or sent. Drive health, power and notifications are read and shown on the PC only. The history
(*Settings → History*) is a file in your Windows profile, `%LOCALAPPDATA%\LoadView\history.bin`, that is never
sent anywhere; with *Busiest apps (names)* ticked it holds the names of the apps that were busiest, which
administrators of the PC can read, and *Delete history* removes it. *Data used this period* (the DATA section,
off by default) only reads Windows' own data usage figures, on the PC; what it keeps between runs — its own
counts, and the apps Windows listed for each network under a hashed id, no network names — is in
`%LOCALAPPDATA%\LoadView\datausage.ini`, which no export or sync folder carries. For each app that file holds
its program's path as Windows reports it, which can include your user folder's name
(`…\users\<you>\appdata\…`), and Windows' name for it. The sync folder
(off by default) is one file that LoadView reads and writes in the folder you choose; moving it between PCs
is your cloud client's job.

A request carries nothing beyond what any web request does: the service sees your IP address and a
`LoadView` User-Agent. Replies are treated as untrusted input — size-capped, and only the fields used are
read (a country code is only accepted as two letters, since it becomes part of a file name; a release link
is only followed if it points at this project's releases). The flag images are cached in
`%APPDATA%\LoadView\flags`. LoadView never downloads a new version of itself on its own: when one is out,
**Settings opens on a page saying so**, with the release notes, a link to the download and **Update now**,
which is the only thing that downloads it ([Updating](#updating)).

Batteries are read on the PC only. What LoadView sends to a device is a battery request — Logitech's
(HID++) with *Ask Logitech devices* on, and the other makers' with *Ask these devices* on — and only to
devices it recognises by their IDs. *Report a device* sends nothing by itself: it opens your e-mail program
with the text you have seen and edited.

## Notes

- Metrics refresh once per second; drives, top processes and IPs are sampled on background
  threads so a slow disk/share or web lookup never stalls the overlay.
- After resuming from sleep/hibernation the rate metrics (CPU/disk/network) briefly hold their
  last value while the performance counters re-baseline — this avoids a false 100% CPU spike.
- Disk and network values are aggregated across all physical disks / real network
  adapters (loopback and tunnel pseudo-interfaces are excluded).
- **Where you run it from matters.** Windows looks for a program's libraries next to the program
  first, so a file named `pdh.dll`, `nvml.dll`, `atiadlxx.dll`, `ControlLib.dll`, `setupapi.dll`, `hid.dll`,
  `BluetoothApis.dll` or `xinput1_4.dll` sitting beside
  `LoadView.exe` could otherwise be loaded as part of the app. LoadView refuses to use any of those
  libraries if it finds one there (the affected reading simply shows `n/a`). Even so, prefer a folder
  only you can write to rather than a shared or public one.
- Reading performance counters does not require administrator rights.
