# FlightDeck

![FlightDeck](assets/FlightDeck.png)

A portable Windows 11 x64 system tray utility for flight simulator peripherals. No installer, SDK, PowerShell module, service, network connection or execution-policy change is needed to run it. Uses the .NET Framework 4.8 runtime included with Windows 11.

## Run

Extract the portable ZIP and open `FlightDeck.exe` (or `dist/FlightDeck.exe` after a source build) and accept the Windows administrator prompt. Elevation is required to change device state. The application is unsigned, so Windows may also show a publisher warning. The dashboard opens on launch; closing it leaves FlightDeck running in the notification area. Double-click the tray icon to reopen it. Only one copy can run in each Windows session.

Right-click the tray icon to **Enable Flight Sim mode** or **Disable Flight Sim mode**. The aircraft icon has a coloured count panel displaying the number of currently enabled, connected, managed devices. Green means all are enabled, grey means none enabled, amber means mixed states, and red means a device problem. `?` means discovery failed. Windows may initially place the icon in the overflow area: move it to the visible notification area using Windows taskbar settings so the count stays visible.

In the dashboard, select a device and choose **Enable selected** or **Disable selected** for independent control. **Manage / exclude product** changes whether that product participates in bulk and individual operations. Inclusion applies to every unit with the same vendor/product pair, across USB ports. Excluding a product does not change its device state; enable it first if you want to leave it usable.

Use **Exit (leave devices as they are)** from the tray menu to quit. Exit is unavailable while a scan or operation is running. Tick **Start with Windows** to launch FlightDeck with administrator privileges when your Windows account signs in. Keep the executable at the same path, or untick and tick the option again from the new location. Untick the option to remove FlightDeck's startup task. Reconnecting or moving a device triggers discovery through polling; its actual Windows state is displayed, without automatically applying the previous mode.

## Device boundaries

Automatically managed products:

| Vendor | Product | Label |
| --- | --- | --- |
| Thrustmaster `044F` | `0405` | T.A320 Pilot |
| Thrustmaster `044F` | `0407` | TCA Q-Eng 1&2 |
| WINCTRL `4098` | `BB36` | WINCTRL BB36 |
| WINCTRL `4098` | `BC1D` | WINCTRL BC1D |

Other products from these vendors appear for explicit inclusion, but are excluded by default. Other vendors are never eligible. This is intentionally narrower than the reference script's vendor-wide management, to protect unrelated racing peripherals and controllers.

Discovery uses Windows SetupAPI and Configuration Manager directly. It enumerates both installed and present USB devices every three seconds, distinguishing disconnected historical instances from current ones. Disabled devices remain enumerable. Only physical parent IDs matching `USB\VID_xxxx&PID_xxxx\instance` are accepted; HID children and `&MI_` USB interfaces are rejected. No port-specific instance IDs are stored in settings.

Device commands use the Windows system copy of `pnputil.exe` with an exact instance ID, matching the verified reference approach. There are no wildcard, force, uninstall, driver-removal or restart commands. Problem code 22 is treated as intentionally disabled; 0 as enabled; 14 as restart required. Other states block changes.

Each operation freshly discovers targets, preflights the entire selection, rechecks each device immediately before its command, skips devices already in the desired state, and polls to verify success. Operations run off the UI thread and cannot overlap. A failure, disconnect, restart requirement, timeout or unverified result stops the remaining batch. Earlier successful changes remain applied and the dashboard shows the resulting mixed state; there is no automatic rollback. Exit code 0 alone is insufficient to report success. A command exceeding 30 seconds is terminated; review the refreshed states before retrying.

## Settings and diagnostics

- `%LOCALAPPDATA%\FlightDeck\managed-products.txt`: approved vendor/product pairs. Saved when product inclusion changes.
- `%LOCALAPPDATA%\FlightDeck\activity.log`: command output, exit codes and operation exceptions. Logs rotate at approximately 1 MB; older logs can be removed manually.

Logs include device identifiers, which may include serial numbers. No telemetry or data upload is implemented. To reset product selections, exit the app and delete `managed-products.txt`. To uninstall, exit and delete the executable and optionally the settings directory. Device states remain as they were.

## Viewing logs and investigating restart requests

Open **Logs and diagnostics** from the dashboard or tray menu. The viewer refreshes
automatically while **Follow latest** is enabled. Select an older activity log from
the file list, pause following to inspect it, or use **Open log folder** for the full
files. The viewer shows at most the last 256 KB of a file.

**Capture diagnostics** is read-only: it records discovered device states, Windows
problem/status codes, driver version/INF, service and filter names, recent
Windows device-install logs and PnP event context. Historical
sections retain their timestamps and may not correspond to the latest operation.
Absent events or log sections do not rule out a driver problem.

Each operation records a correlation ID, requested action, preflight and before/after
states, command output, numeric exit code, elapsed time, and the reason it stopped.
Discovery changes are logged without repeating identical inventories every three
seconds. Logs stay local; no diagnostic output is committed or uploaded automatically.

If Windows returns PnPUtil exit 3010 or reports device problem 14, FlightDeck remembers
that instance's restart request for the current app session and blocks more toggles
of it, even if a later status query reports problem 0. Reopening FlightDeck does not
resolve Windows' pending operation; the session guard is not persisted across launches.
The app never forces a reset, changes drivers or restarts Windows.

When a restart is reported, capture diagnostics before restarting if practical. Note
whether a simulator, controller control panel or other game was open. Compare the
first failing operation with a successful one, rather than repeatedly retrying a
pending operation. Exit codes establish what Windows reported, not why it happened.

**Copy redacted log** masks USB/HID instance suffixes and Windows user-profile paths,
even if masking is turned off in the viewer. This is not a complete anonymizer:
review device names, timestamps and other Windows messages before sharing. The raw
local files still contain the original details.

### Automatic evidence folders

Every real device operation creates a private folder under
%LOCALAPPDATA%\FlightDeck\diagnostics. It captures before/after device properties,
parent/child relationships, effective driver stacks and driver versions using
read-only PnPUtil enumeration commands. Process names/PIDs, uptime, build identity
and global Windows reboot indicators are recorded as context. Process arguments,
window titles and executable paths are not collected by the process inventory.
A process name or a global reboot flag does not establish the cause of a failure.

Restart requests, command errors/timeouts, unverified results and blocked preflight
checks automatically trigger extended collection: the last 8 MB of each SetupAPI
log, the recent activity log, and raw XML plus formatted messages from relevant
Windows event providers. Automatic events cover the operation and two minutes
before it, with a short 1.5-second grace period for asynchronous event writes.
Manual **Capture diagnostics** covers up to the previous 12 hours. Event collection
is capped at 1,000 records per channel; truncation, disabled channels, unavailable
sources and timeouts are recorded. Windows may emit events later or omit the
specific reason a device could not stop; these captures cannot guarantee a cause.

Reports from the latest 100 capture folders appear in the log viewer's file list.
**Open capture folders** opens all saved evidence, including raw XML and device-tree
files. Captures survive Windows restarts and are retained until manually removed.
Successful operations keep lightweight comparison data; extended snapshots can be
larger. Read-only collection can add a few seconds to an operation. Each PnPUtil
diagnostic query has a five-second timeout, and collection errors do not prevent
the requested operation or erase its result. Device state is rechecked after
pre-command collection.

Raw capture files can contain device serials, computer/user names and other
Windows event details. They stay local and are excluded from Git. Review them
before sharing; the viewer's redacted-copy feature is not a complete anonymizer.
The app does not automatically enable Windows event channels, perform continuous
ETW tracing, enumerate process handles, change drivers or force devices to stop.

## Build and verify

From the repository root in PowerShell:

```powershell
.\build.ps1
.\dist\FlightDeck.Tests.exe --discover
.\dist\FlightDeck.Tests.exe --ui-smoke
```

The build uses the Windows .NET Framework C# compiler and needs no package restore. If local script policy blocks `build.ps1`, use an approved local script-running method or the individual compiler commands in the script; running FlightDeck itself never requires changing PowerShell policy. The test executable has no elevation manifest and never calls the real mutation routine. `--discover` reads real device information; `--ui-smoke` briefly opens the dashboard, refreshes devices and writes `dist/ui-preview.png` without clicking controls.

The automated assertions cover parent/interface filtering, unfamiliar products, port-independent identity, device states, individual isolation, bulk skipping, whole-batch preflight, command errors, reboot results, false success, and disconnect races using an injected device backend.

Automated checks cover device-selection policy and simulated operations. An optional local dashboard smoke test checks rendering and discovery. Live hardware enable/disable behavior must be verified separately for supported devices.

## First hardware acceptance check

1. Close games and launch FlightDeck. Confirm only intended flight peripherals are marked Managed.
2. Disable Flight Sim mode. Confirm the four connected rows become Disabled and the tray count becomes 0. If a partial failure occurs, inspect the result and log rather than repeatedly retrying.
3. Check that the separate game controller still works and test monitor inactivity and controller behavior in other games.
4. Enable Flight Sim mode. Confirm the count returns to 4 and the peripherals work in the simulator.
5. Test a single-device toggle, then unplug/reconnect and move a peripheral to a different USB port. Confirm it appears within a few seconds, the current instance is managed, and any old disconnected row is never acted on.

If Windows reports restart required, FlightDeck will not reboot the machine. Resolve that state before further toggles. If necessary, devices can be re-enabled using Device Manager or elevated `pnputil /enable-device "<current USB parent instance ID>"`.

## Implementation references

- [Microsoft: PnPUtil command syntax](https://learn.microsoft.com/en-us/windows-hardware/drivers/devtest/pnputil-command-syntax)
- [Microsoft: SetupDiGetClassDevsW](https://learn.microsoft.com/en-us/windows/win32/api/setupapi/nf-setupapi-setupdigetclassdevsw)
- [Microsoft: Device status and problem codes](https://learn.microsoft.com/en-us/windows-hardware/drivers/install/retrieving-the-status-and-problem-code-for-a-device-instance)

## Tray artwork

![Tray states at large and actual tray sizes on light and dark backgrounds](assets/tray-preview.png)

The executable and window use an aircraft icon. The tray combines that silhouette
with the enabled-device count. Artwork is generated locally from original drawing
code, with ICO frames for 16, 20, 24, 32, 40, 48, 64 and 256 pixels. No external icon
library or downloaded artwork is used. Counts above 99 display as 99+; the tooltip
and dashboard retain the full count.

## Reconnecting devices

A USB port is not an identity: connecting an unrelated device to a previously used
port does not make it managed. Vendor/product inclusion persists, while Flight Sim
mode is a one-time operation rather than a rule enforced on reconnect. Windows may
retain a disabled state for a device instance, but FlightDeck reads the actual state
after reconnection and does not assume it persisted across ports.

## Repository and releases

Run ./build.ps1 -Package to generate dist/FlightDeck-portable.zip after the automated
tests pass. The package includes the executable, documentation and MIT license.
The Windows GitHub Actions workflow performs that same build and uploads the ZIP
as an artifact. Version tags (vMAJOR.MINOR.PATCH) also publish a GitHub release with
FlightDeck.exe and the portable ZIP attached after tests pass.
The build does not require connected peripherals, administrator privileges,
secrets or a .NET SDK. Interactive smoke and hardware tests remain local checks.

See [CONTRIBUTING.md](CONTRIBUTING.md) for development, GitHub push steps and release instructions,
and [CHANGELOG.md](CHANGELOG.md) for changes. Source and original artwork are covered
by the [MIT license](LICENSE).
