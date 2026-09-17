![Screenshot](Screenshot%202026-09-16%20202902.png)

# Codex Traymeter

A Windows 11 x64 tray utility. Hover for Codex's 5-hour and 7-day limits; right-click for Display, Start with Windows, Refresh, and Exit. No main window or notifications.

Each available reset appears after the percentage: `5h: 66% remaining - 10:46pm 03:35 left` and `7d: 29% remaining - Oct 13 5:58pm 1d 13hrs left`. Reset times use your Windows local time zone. The 5-hour countdown rounds up to the next minute; the weekly countdown shows complete days and hours. Countdown text updates locally every 30 seconds and on hover, without extra server requests. Missing reset timestamps are omitted; elapsed resets show zero time left until Codex supplies a new reading.

## Build and run

Requires the .NET 8 SDK and an installed Codex CLI signed in through Codex itself (`codex login`). The app finds `codex.exe` on PATH or the native binary in a standard npm installation. It never reads authentication files.

```powershell
dotnet build CodexTraymeter.csproj -c Release
.\bin\Release\net8.0-windows\CodexTraymeter.exe
```

## Standalone Windows x64 executable

```powershell
dotnet publish CodexTraymeter.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o publish
.\publish\CodexTraymeter.exe
```

No .NET installation is needed for the published app; Codex CLI is still required. Keep the executable in a stable folder before enabling **Start with Windows**. Windows may initially put the icon in the tray overflow; drag it into the visible notification area if desired.

Display mode is saved in `%LOCALAPPDATA%\CodexTraymeter\settings.json`. Startup uses the current user's `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` entry named `CodexTraymeter`, without administrator privileges. Disable startup before moving or deleting the executable. The menu also checks Windows' StartupApproved state.

The app keeps one `codex app-server --listen stdio://` child, sends `initialize` / `initialized`, reads `account/rateLimits/read`, and listens for `account/rateLimits/updated`. It also refreshes every two minutes. Requests time out after 20 seconds; failures retain the last reading with a subtle stale label and retry on the next refresh. Exit closes stdin and, if needed, terminates its own child tree. Analytics and OpenTelemetry export are disabled for the child. Usage values are never saved.

Protocol checked against installed Codex **0.122.0**, generated TypeScript definitions, and current official source on 2026-09-16. Selects `rateLimitsByLimitId.codex` when available and matches windows by 300 / 10080 minutes. Other quota buckets are ignored.

- [Official app-server documentation](https://developers.openai.com/codex/app-server)
- [Official protocol definitions](https://github.com/openai/codex/tree/main/codex-rs/app-server-protocol/schema/typescript/v2)

## Checks

```powershell
dotnet run --project tests/CodexTraymeter.Checks.csproj
dotnet run --project tests/CodexTraymeter.Checks.csproj -- --live
```

The live check uses Codex's existing sign-in, verifies repeated reads on one connection, stops only its own test child to check recovery, then checks child cleanup. It does not run a model or change credentials. If unavailable, sign in with Codex, verify `codex --version`, and choose Refresh. There are no error dialogs or diagnostic logs containing account data.

Verified locally: Release build and standalone publish, parsing/formatting checks, live reads, recovery and child cleanup, no main window, and second-instance exit. Visual hover/menu behavior and an actual Windows sign-in startup cycle still need a manual check.
