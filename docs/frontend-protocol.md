# Frontend protocol v1 (GUI-01)

The optional CLI switch -json enables a single-job process protocol for a frontend.
The normal CLI does not require GUI assemblies and remains the default. A frontend
must launch the executable with redirected stdin, stdout and stderr; keep stdin open
until the job has ended and drain both output streams concurrently.

## Transport

- UTF-8 newline-delimited JSON (NDJSON) on stdout, one object per line, no ANSI.
- Human-readable diagnostics on stderr. Do not parse these to obtain progress.
- UTF-8 JSON commands on stdin. No human prompt parsing.
- Every event has v: 1, seq (monotonically increasing), and type.
- First event: hello with protocol: 1. Final event: result with exitCode and status
  (completed, failed, cancelled). Exit codes 0, 1, and 130 respectively.
- A crash, forcibly terminated process, missing result, invalid protocol version
  or inconsistent process exit code must not be treated as a completed download.
- Unknown event types/fields should be ignored by clients. Manifest IDs are decimal
  strings, not JSON numbers. Byte totals are uncompressed unless named compressed.
- A process runs one CLI invocation. Do not run competing jobs against the same
  directory or account store. Queue jobs sequentially until lock support is added.

## Input commands

    {"type":"response","requestId":1,"value":"<user input>"}
    {"type":"cancel"}

Responses must match the outstanding prompt ID. Malformed or stale commands emit
protocol_error without reflecting the supplied input. EOF on stdin requests cancellation.
Cancellation is cooperative; outstanding Steam/CDN calls may take time to return.
The frontend may offer a force-stop fallback, but should warn that an interrupted
update may require revalidation. There is no true pause command in v1.

Never pass a password or Steam Guard code via arguments, persist it in job profiles,
or record response commands. QR challenge URLs are short-lived authentication
material: display as a QR code locally, do not log or share them. Account tokens are not protocol fields. Frontend jobs only persist newly
acquired tokens and guard data when -remember-password is present; this does
not erase existing credentials. Normal CLI persistence remains unchanged.
JSON mode rejects -debug, -password/-pass, -branchpassword/-betapassword,
-pubfile and -ugc in v1. Normal CLI modes are unaffected.

## Events

| Event | Fields beyond v/seq/type |
|---|---|
| hello | protocol |
| auth_started | none |
| prompt | requestId, kind (password/device_code/email_code), message, previousIncorrect |
| mobile_confirmation | none; user approves in Steam mobile app |
| qr_challenge | url; replaces previous challenge |
| authenticated | accountName (nullable for anonymous sessions) |
| auth_failed | reason (token_rejected, service_unavailable, authentication_failed) |
| app_started / app_completed / app_failed | appId |
| build | appId, branch, found; buildId, name, updatedUtc when available |
| depot_manifest | depotId, manifestId, directory |
| depot_started | depotId, manifestId, directory, totalBytes |
| preparation | depotId, manifestId, processedBytes, totalBytes, filesReady, fileCount, checksumBytes, checksumBytesPerSecond, reusedBytes, neededBytes, undecidedBytes, elapsedSeconds, etaSeconds (nullable) |
| preparation_completed | depotId, manifestId, fileCount, filesCompleted, totalBytes, reusedBytes, neededBytes, checksumBytes, chunkCount, elapsedSeconds |
| progress | depotId, manifestId, completedBytes, totalBytes, appCompletedBytes, appTotalBytes, cdnBytesPerSecond, writeBytesPerSecond, averageCdnBytesPerSecond, peakCdnBytesPerSecond, reusedBytes, elapsedSeconds, etaSeconds (nullable), filesCompleted, fileCount, chunksCompleted, chunkCount, activeChunks, maxDownloads, retries, errors, timeouts, authRetries, waitingRetries, httpErrors (status-code map), activeFiles (up to 20 objects with path, completedBytes, totalBytes) |
| retry | depotId, manifestId, path, httpStatus (nullable), delaySeconds, retryCount |
| depot_completed | depotId, manifestId, compressedBytes, writtenBytes, totalBytes, filesCompleted |
| summary | totalBytes, compressedBytes, writtenBytes, reusedBytes, filesCompleted, chunksCompleted, elapsedSeconds, preparationSeconds, transferSeconds, retries, errors, timeouts, authRetries, httpErrors; optional additive fields: checksumBytes, validatedFiles, peakCdnBytesPerSecond (nullable), peakWriteBytesPerSecond (nullable) |
| cancelling | none |
| error / protocol_error | message |
| result | exitCode, status |

Progress snapshots obey -progress-interval (default 5 seconds; 0 disables periodic
snapshots, not lifecycle events). A fast job can complete before any periodic snapshot.
Use phase completion events and result, not an inferred 100% progress value.
Manifest-only requests may have no transfer or depot_completed events.
Build listing emits build events rather than download progress.
The summary is per app invocation; the final result covers the whole CLI process.

## Manual verification (no Steam login or download required)

After building the CLI, run:

    python tools/frontend_protocol_smoke.py dotnet DepotDownloader/bin/Release/net10.0/DepotDownloader.dll

This tests failure/result framing, rejection of command-line credentials,
correlated password prompts, malformed-command handling, and cancellation.
For live testing, a frontend should launch -json -app 372000 -depot 372001
-manifest 1475582979936908023 -dir <folder> -qr -progress-interval 1,
display the QR challenge locally and keep stdin open.
