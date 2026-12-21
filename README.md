# Cotton Sync Client

Cross-platform Cotton Sync client suite.

This repository contains the sync engine, application services, Windows/Linux desktop client, Windows CLI, tests, and release packaging workflow. It consumes the public `Cotton` and `Cotton.Sdk` NuGet packages instead of depending on the Cotton server monorepo.

## Build

```powershell
dotnet restore src/Cotton.sln
dotnet build src/Cotton.sln --configuration Release --no-restore
dotnet test src/Cotton.sln --configuration Release --no-build
```

## Publish Locally

```powershell
dotnet publish src/Cotton.Sync.Desktop/Cotton.Sync.Desktop.csproj /p:PublishProfile=win-x64
dotnet publish src/Cotton.Sync.Cli/Cotton.Sync.Cli.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:PublishTrimmed=false -p:PublishReadyToRun=false
```

## Desktop bandwidth

Choose a mode in **Settings → Preferences → Bandwidth**. Changes apply to ongoing sync transfers across all folders, including Windows on-demand reads.

- **Adaptive** is enabled by default. It adjusts upload and download rates independently using transfer speed and server response times. After congestion it briefly probes for spare capacity before raising the sustained rate. Short peaks are possible.
- **Manual limits** sets separate download and upload limits from 1 to 10,000 Mbps. Parallel transfers share the limit for their direction.
- **Unlimited** removes both limits. Switching modes preserves the last manual values.

Adaptive and manual modes share up to four active content downloads across all folders. Metadata requests use a separate path. During sustained transfers, the client log records the average payload rate and current target in Mbps for each direction. These measurements cover Cotton Sync traffic only.

## Windows Virtual Files

The first public Windows release is a normal full-mirror sync client. Windows virtual files/placeholders are tracked separately in the QA report and must not be treated as release-ready without the relevant installed-client evidence. See `docs/qa.md`.

## Linux Desktop

Linux supports full-mirror synchronization, native notifications, XDG autostart and the StatusNotifier tray used by KDE Plasma. Debian packages support in-app update download and installation through the system package manager, with administrator authorization. Archive installations require manual replacement. See [Linux support and validation](docs/linux.md).

## Diagnostic Logs

The desktop client writes `cotton-sync.log` and a separate `cloud-files.log` in its data directory (`%APPDATA%\Cotton\Sync` on Windows). Cloud Files events are written as they occur, including the operation, status, file path, Windows error code, and details. Exporting diagnostics is not required to save these events.

Each journal rotates at 5 MiB and retains three previous files (`.1` through `.3`). Diagnostic archives include both journals and their retained files. Older events are removed as the logs rotate.
