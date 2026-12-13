# Optional desktop frontend (GUI-04)

The Avalonia desktop preview targets .NET 10 and pins Avalonia 11.3.23 and QRCoder 1.9.0. It
is a separate executable using the CLI's [frontend protocol](frontend-protocol.md).
The root DepotDownloader.sln intentionally contains only the CLI. Desktop
dependencies are not required for CLI builds or publishing.

## Build and run from the repository root

    dotnet build -c Release
    dotnet run --project DepotDownloader.Gui/DepotDownloader.Gui.csproj -c Release

The second command builds the GUI and launches it. The root build only builds
the CLI; do not use --no-build until the desktop project has been built.
Alternatively, build the GUI separately and launch its generated executable.

The frontend looks for a bundled CLI beside its executable first, then searches
for the sibling project's Debug or Release output. You can also browse to a CLI
executable or DepotDownloader.dll built from dev (GUI-01 or later). A DLL requires
the dotnet host on PATH or DOTNET_HOST_PATH.

The GUI supports anonymous, Steam account and Steam Mobile QR login for single
app/depot/manifest jobs, build queries, manifest-only requests and checksum
validation. Configuration, the live dashboard and diagnostics have separate tabs.
Job controls remain visible while navigating. The dashboard opens automatically
when a job starts or authentication requires attention.

Select Steam account and enter your account name. The CLI requests a password
or Steam Guard code only when needed. Alternatively select Steam Mobile QR code
and scan the displayed, automatically refreshed challenge in the mobile app.
Remember session is opt-in; new tokens and guard data are saved by the existing
CLI account store only when selected for a frontend job. This does not erase
previously remembered sessions. To reuse a remembered QR session, select Steam
account, use the account name returned on login, and enable Remember session.
If a remembered token is rejected, explicitly retry with remembering disabled
or use QR. No automatic password fallback is attempted.

Password and code input is masked and cleared after submission or cancellation;
responses are sent through the private stdin pipe, not command arguments. The
GUI does not persist raw protocol events or QR challenge URLs. During account
authentication, raw diagnostics are suppressed; structured failure messages are
shown instead. The existing CLI account store is not an OS credential vault.
The CLI continues to support its normal authentication and multi-manifest modes.

The form accepts unsigned 64-bit manifest IDs without loss of precision. A
manifest requires a depot. Build queries use app and branch only. Existing
directories may be updated in place, including deletion of files from a prior
manifest; choose a different directory to preserve a historical installation.

Only one job can run at a time within the GUI. Do not start another process
against the same output directory or account settings while a job is active.
Cancel sends a protocol command. Force stop is enabled after requesting
cancellation; it can leave an incomplete installation needing revalidation.
Closing the window is blocked until the active process has exited.
The diagnostics panel holds the latest 250 lines in memory, not on disk.

## Offline process-client smoke test

    dotnet run --project DepotDownloader.Gui.Tests/DepotDownloader.Gui.Tests.csproj -c Release

This standalone console harness does not reference Avalonia or SteamKit and
uses a simulated CLI child. It exercises exact argument passing (including
64-bit IDs and spaces), ordered event handling, concurrent stderr draining,
cooperative cancellation, password/Steam Guard responses, QR refresh events,
authentication argument isolation and rejection of invalid/missing terminal results
or exit-code mismatches.

## Manual desktop verification

1. Build and launch the CLI and frontend separately.
2. Check that the CLI path is auto-detected or can be selected manually.
3. Verify App ID, Depot ID, Manifest ID, branch, folder and worker validation.
4. Select a directory with spaces. Test anonymous metadata lookup and account
   or QR authentication using an app you can access. Check password, Steam Guard,
   QR refresh, remembered-session reuse and cancellation during authentication.
5. Verify progress updates and that the form is disabled during a job.
6. Cancel an active job, confirm it exits, then start another.
7. Verify a failed process is never presented as a successful download.
8. Verify the existing CLI build and protocol smoke test remain unchanged.

Windows is the first manual validation target. Linux/macOS desktop runtime
and standalone packaging are not yet verified; packaging is GUI-06.

## Live dashboard

The dashboard distinguishes local preparation progress from installed-byte
progress. It displays depot and application totals, reused and remaining data,
checksum read throughput, worker and chunk counts, rolling/average/peak CDN
rates, write rate, ETA, HTTP status counts, retry details, and up to 20 active
files. The native chart keeps up to 120 seconds (121 samples) of current-depot
rates on a shared scale. Each depot resets its chart and depot-local counters.
The final app summary includes elapsed, preparation and transfer duration,
reuse, average and sampled peak rates, validation work and retries. Optional
summary fields from newer CLI builds display as unavailable on older builds.
A summary or 100% progress is not a successful job until the result and process
exit code agree.

Cancel and restart with the same arguments and directory to resume. This is not
an in-process pause; Steam authentication and revalidation may be required.
The headless harness now also replays preparation, progress, retries, completion,
summary, stale preparation and new-depot transitions without Steam or Avalonia.
