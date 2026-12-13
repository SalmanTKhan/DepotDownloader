DepotDownloader
===============

Steam depot downloader utilizing the SteamKit2 library. This fork targets .NET 10.0.

The CLI is the primary application. This fork also includes an optional Avalonia desktop preview; see [desktop frontend setup](docs/desktop-frontend.md).

## Installation

### Directly from GitHub

Download a binary from [the releases page](https://github.com/SteamRE/DepotDownloader/releases/latest).

### via Windows Package Manager CLI (aka winget)

On Windows, [winget](https://github.com/microsoft/winget-cli) users can download and install
the latest Terminal release by installing the `SteamRE.DepotDownloader`
package:

```powershell
winget install --exact --id SteamRE.DepotDownloader
```

### via Homebrew

On macOS, [Homebrew](https://brew.sh) users can download and install that latest release by running the following commands:

```shell
brew tap steamre/tools
brew install depotdownloader
```

## Usage

### Downloading one or all depots for an app
```powershell
./DepotDownloader -app <id> [-depot <id> [-manifest <id>]]
                 [-username <username> [-password <password>]] [other options]
```

For example: `./DepotDownloader -app 730 -depot 731 -manifest 7617088375292372759`

By default it will use anonymous account ([view which apps are available on it here](https://steamdb.info/sub/17906/)).

To use your account, specify the `-username <username>` parameter. Password will be asked interactively if you do
not use specify the `-password` parameter.

### Downloading the latest build of several apps
```powershell
./DepotDownloader -app <id> <id> ... [-username <username> [-password <password>]] [other options]
```

For example: `./DepotDownloader -app 740 90 -dir servers`

Each app's current build on the selected branch is downloaded in turn. When `-dir` is given, each app is placed in
`<installdir>/<appid>`. Otherwise, multi-app downloads use `depots/<appid>/<depotid>/<branch-buildid>`. `-depot`, `-manifest`, `-pubfile` and `-ugc` can only be used with a single app. If some apps
fail, the remaining apps are still downloaded and the exit code is non-zero.

### Listing the current build id of apps
```powershell
./DepotDownloader -app <id> <id> ... -list-builds [-branch <branchname>]
```

For example: `./DepotDownloader -app 90 740 -list-builds`

Prints the current build id and update time of each app on the branch (default: `public`) and exits without downloading anything.

### Downloading several historical manifests

Specify one depot followed by multiple manifest IDs, or provide matching depot/manifest pairs.

```powershell
./DepotDownloader -app <id> -depot <id> -manifest <manifest1> <manifest2>
./DepotDownloader -app <id> -depot <id1> <id2> -manifest <manifest1> <manifest2>
./DepotDownloader -app <id> -depot <id> -manifest <manifest1> <manifest2> -dir 'versions/%(depot_id)/%(manifest_id)'
```

Without `-dir`, distinct historical versions of the same depot are placed in
`depots/<depotid>/<branch-buildid>/<manifestid>`. For a custom output path,
use `%(manifest_id)` to keep versions separate; conflicting destinations are rejected.
The build ID in the default directory is the selected branch's current build, not necessarily
the historical manifest's original build ID.

Installation metadata is now stored in each actual output directory's
`.DepotDownloader/depot.config`. Existing default-layout installations will be checked
again on their first run with this version; the old shared metadata is not migrated
because it cannot safely identify which directory contains which manifest. Manifest-only
queries do not invalidate installed-file metadata.

### Downloading a workshop item using pubfile id
```powershell
./DepotDownloader -app <id> -pubfile <id> [-username <username> [-password <password>]]
```

For example: `./DepotDownloader -app 730 -pubfile 1885082371`

### Downloading a workshop item using ugc id
```powershell
./DepotDownloader -app <id> -ugc <id> [-username <username> [-password <password>]]
```

For example: `./DepotDownloader -app 730 -ugc 770604181014286929`

## Parameters

#### Authentication

Parameter               | Description
----------------------- | -----------
`-username <user>`      | the username of the account to login to for restricted content.
`-password <pass>`      | the password of the account to login to for restricted content.
`-remember-password`    | if set, remember the password for subsequent logins of this user. (Use `-username <username> -remember-password` as login credentials)
`-qr`                   | display a login QR code to be scanned with the Steam mobile app
`-no-mobile`            | prefer entering a 2FA code instead of prompting to accept in the Steam mobile app.
`-loginid <#>`          | a unique 32-bit integer Steam LogonID in decimal, required if running multiple instances of DepotDownloader concurrently.

#### Downloading

Parameter                | Description
------------------------ | -----------
`-app <# ...>`           | the AppID(s) to download. Multiple ids download the latest build of each app.
`-depot <#>`             | the DepotID to download.
`-manifest <id>`         | manifest id of content to download (requires `-depot`, default: current for branch).
`-ugc <#>`               | the UGC ID to download.
`-pubfile <#>`           | the PublishedFileId to download. (Will automatically resolve to UGC id)
`-branch <branchname>`   | download from specified branch if available (default: Public).
`-branchpassword <pass>` | branch password if applicable.
`-list-builds`           | print the current build id of each `-app` on the branch and exit without downloading.

#### Download configuration

Parameter               | Description
----------------------- | -----------
`-all-platforms`        | downloads all platform-specific depots when `-app` is used.
`-os <os>`              | the operating system for which to download the game (windows, macos or linux, default: OS the program is currently running on)
`-osarch <arch>`        | the architecture for which to download the game (32 or 64, default: the host's architecture)
`-all-archs`            | download all architecture-specific depots when `-app` is used.
`-all-languages`        | download all language-specific depots when `-app` is used.
`-language <lang>`      | the language for which to download the game (default: english)
`-lowviolence`          | download low violence depots when `-app` is used.
`-dir <installdir>`     | the directory in which to place downloaded files. With multiple `-app` ids, each app goes in `<installdir>/<appid>`. Supports `%(depot_id)`, `%(depot_version)`, and `%(manifest_id)`.
`-filelist <file.txt>`  | the name of a local file that contains a list of files to download (from the manifest). prefix file path with `regex:` if you want to match with regex. each file path should be on their own line.
`-validate`             | include checksum verification of files already downloaded.
`-manifest-only`        | downloads a human readable manifest for any depots that would be downloaded.
`-cellid <#>`           | the overridden CellID of the content server to download from.
`-max-downloads <#>`    | maximum number of chunks to download concurrently. (default: 8).
`-progress-interval <#>` | seconds between live progress reports (default: 5; 0 disables periodic reports). Reports preparation, depot/app completion, transfer rates, ETA, elapsed time, reused bytes, file/chunk counts, retries and active file progress.
`-plain-progress`       | force periodic plain-text reports instead of the in-place ANSI progress panel. Redirected output, unsupported terminals and debug mode automatically use plain text.
`-json`                 | optional frontend protocol: versioned NDJSON events on stdout, JSON commands on stdin, diagnostics on stderr. See [Frontend protocol v1](docs/frontend-protocol.md).
`-use-lancache`         | forces downloads over the local network via a Lancache instance.

Live rates use a rolling approximately 15-second window (at least one reporting interval); ETA is unavailable when no new chunks complete in the latest interval. CDN throughput measures completed compressed chunk payloads, not wire traffic; write throughput measures uncompressed chunk bytes, not physical disk I/O. The final summary includes reused bytes, elapsed time, average throughput over chunk-transfer time and sampled peak throughput. Retry counts include CDN authentication retries; error counts exclude normal authentication challenges but include timeouts.

Interactive mode replaces per-file preparation messages with an aggregate preparation panel while retaining completion and fatal error logs. Preparation shows logical file bytes processed, actual checksum bytes read, read rate, fully classified file counts, confirmed reusable bytes, known download bytes and undecided bytes. Preparation ETA is approximate: allocation and staging work have different costs, and no ETA is shown when progress stops or all bytes have been classified but files are still being finalized. The final summary includes preparation duration and checksum work.

HTTP failures are counted by status code. Interactive mode displays the latest retry and the number of workers in backoff; repeated recoverable HTTP 503 and 429 messages are compacted after the first occurrence per depot. Plain-text and debug modes retain detailed retry messages. Retry timing, authorization and checksum verification are unchanged.

#### Other

Parameter               | Description
----------------------- | -----------
`-debug`                | enable verbose debug logging.
`-V` or `--version`     | print version and runtime.

## Frequently Asked Questions

### Why am I prompted to enter a 2-factor code every time I run the app?
Your 2-factor code authenticates a Steam session. You need to "remember" your session with `-remember-password` which persists the login key for your Steam session.

### Can I run DepotDownloader while an account is already connected to Steam?
Any connection to Steam will be closed if they share a LoginID. You can specify a different LoginID with `-loginid`.

### Why doesn't my password containing special characters work? Do I have to specify the password on the command line?
If you pass the `-password` parameter with a password that contains special characters, you will need to escape the command appropriately for the shell you are using. You do not have to include the `-password` parameter on the command line as long as you include a `-username`. You will be prompted to enter your password interactively.

### I am getting error 401 or no manifest code returned for old manifest ids
Try logging in with a Steam account, this may happen when using anonymous account.

Steam allows developers to block downloading old manifests, in which case no manifest code is returned even when parameters appear correct.

### Why am I getting slow download speeds and frequent connection timeouts?
When downloading old builds, cache server may not have the chunks readily available which makes downloading slower.
Try increasing `-max-downloads` to saturate the network more.
