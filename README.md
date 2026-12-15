## Antec Flux Pro Display Service (lean fork)

> **Fork notice:** this is a personal fork of [shroudedhorizon/antec-flux-pro-display-lightweight](https://github.com/shroudedhorizon/antec-flux-pro-display-lightweight) (v2.4.1), modified by jones2026 in December 2026 on the `lean-tray` branch. It is tuned for one PC (AMD Ryzen + NVIDIA GeForce) and is not intended as an upstream contribution. Licensed GPL-3.0, like the original.

A small background app that reads CPU and GPU temperatures and shows them on the Antec Flux Pro's side-panel display. This fork does the same job as v2.4.1 with about a third of the memory and about 1/200th of the CPU time.

## Results

Measured on the same PC (Ryzen 7 9800X3D, RTX 5070 Ti, Windows 11), one build at a time, after a 20-second warm-up, over the same 2-minute window, with the default 1.3 s update interval:

| | v2.4.1 (upstream) | This fork |
|---|---|---|
| Memory, working set | 99.4 MB | **38.9 MB** (−61%) |
| Memory, private | 48.3 MB | **25.2 MB** (−48%) |
| CPU, % of one core (cycle count) | 2.46% | **0.011%** |
| CPU, % of one core (standard counter) | 2.40% | 0 (below the counter's resolution) |
| CPU cycles in 2 minutes | 13.9 billion | **62.6 million** (221× fewer) |
| Threads | 10 | 2 |
| Needs the .NET runtime installed | Yes (.NET 10 Desktop) | **No** (single native exe) |
| GPU temperature precision | fractional (NVAPI via LHM) | fractional, 1/32 °C (NVML, matches `nvidia-smi`) |

"% of one core" is a share of a single logical processor. Task Manager shows a share of the whole CPU, so divide by the number of logical processors (16 on a 9800X3D). The standard counter (`GetProcessTimes`, what Task Manager uses) only charges time in ~15.6 ms clock ticks, so the fork's sub-millisecond updates mostly register as zero there. The cycle count (`QueryProcessCycleTime`) is exact; it is converted to time at 4.7 GHz, and on v2.4.1 both methods agree (2.46% vs 2.40%).

How each change contributed, measured as the work progressed:

| Stage | Working set | CPU, one core |
|---|---|---|
| v2.4.1 | 106 MB | 2.45% |
| GPU read through NVML, WinForms replaced | 94 MB | ~1.0% |
| + Native AOT build | 52–56 MB | ~1.0–1.3% |
| + LibreHardwareMonitor removed (CPU via PawnIO) | 45 MB | 0.78% |
| + direct HID writes (no device scan per tick) | 39 MB | ~0.01% |

## What changed

- **GPU temperature from NVML.** Each tick, LibreHardwareMonitor refreshed every sensor on the card, including two PCIe throughput samples that block for ~20 ms each. The fork makes one call to `nvml.dll` (installed with every NVIDIA driver) and reads NVML field 308, which gives the same 1/32 °C value `nvidia-smi` prints, falling back to whole degrees if a driver doesn't offer it.
- **CPU temperature straight from PawnIO.** The fork loads PawnIO's signed `AMDFamily17` module and reads the Tctl register (SMN `0x59800`) with the same formula LibreHardwareMonitor uses, holding the shared `Global\Access_PCI` mutex so it can run alongside HWiNFO, FanControl or LHM. LibreHardwareMonitor also read every core's clocks, power and voltages each tick; that is gone.
- **Direct HID writes.** HidLibrary's `Write()` checks `IsConnected` first, which enumerates every HID device on the system; the app also called `IsConnected` itself, so that was two full device scans per tick. HidLibrary now only finds the display once, and writes go to a handle kept open. A failed write (unplug, sleep) reconnects on the next tick.
- **No WinForms.** The tray icon, menu and message boxes use the Win32 API directly (`Shell_NotifyIcon`, `TrackPopupMenuEx`, `MessageBoxW`). The menu is rebuilt each time it opens, and the tray tooltip shows the connection status and both temperatures.
- **Native AOT.** With WinForms gone, the app compiles to a single native exe. The "Start with Windows" task is now managed with the built-in `schtasks.exe`, since the TaskScheduler package's COM interop doesn't work under Native AOT; the task it creates is the same as before (elevated at logon, no time limit). `appsettings.json` is read with the System.Text.Json source generator.

## What this fork does not support

LibreHardwareMonitor is gone, so this fork only reads:
- **CPU:** AMD Ryzen (Zen, family 17h and newer). Intel CPUs show a blank CPU temperature.
- **GPU:** NVIDIA. AMD Radeon and Intel Arc GPUs show a blank GPU temperature. (The Radeon graphics built into Ryzen 7000/9000 desktop CPUs reports no temperature anyway.)

If you need those, use the [upstream project](https://github.com/shroudedhorizon/antec-flux-pro-display-lightweight).

## Installation
1. Extract the files anywhere, for example `C:\Program Files\antecfluxprodisplay`, and run `FluxProDisplay.exe`. It needs Administrator rights to read the CPU temperature through PawnIO.
2. If the PawnIO driver is missing or outdated, the app offers to install it.
3. The app appears in the [system tray](https://dsurf.net/images/W11-HiddenIcons01-B.png). Right-click it for the GPU choice, "Start with Windows" and Quit. Antec's iUnity must not be running at the same time.

## Building
A Native AOT build needs the .NET 10 SDK and the Visual Studio C++ build tools (Desktop development with C++), and has to be built on Windows:

```
dotnet publish FluxProDisplay -c Release -r win-x64 -p:PublishAot=true -p:PublishSingleFile=false
```

The upstream command still works and produces a regular .NET build (which needs the .NET 10 runtime):

```
dotnet publish -c Release -r win-x64 -p:SelfContained=false
```

## Dependencies and credits
- [**PawnIO**](https://github.com/namazso/PawnIO): a signed kernel driver that only runs signed modules. It replaced WinRing0, which Microsoft Defender flags as a vulnerable driver ([details](https://support.microsoft.com/en-us/windows/microsoft-defender-antivirus-alert-vulnerabledriver-winnt-winring0-eb057830-d77b-41a2-9a34-015a5d203c42)). The embedded `AMDFamily17.bin` module comes from [PawnIO.Modules](https://github.com/namazso/PawnIO.Modules/releases/tag/0.2.11) 0.2.11 and is licensed LGPL-2.1 (`Assets/PawnIo/COPYING`).
- [**LibreHardwareMonitor**](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor): no longer a dependency, but the CPU temperature reading follows its `Amd17Cpu.cs`, and its PawnIO client was the reference for this fork's.
- [**NVML**](https://developer.nvidia.com/management-library-nvml): NVIDIA's management library, part of the driver.
- [**HidLibrary**](https://github.com/mikeobrien/HidLibrary): used to locate the display.
- Original app by [shroudedhorizon](https://github.com/shroudedhorizon/antec-flux-pro-display-lightweight).
