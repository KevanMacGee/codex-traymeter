![Screenshot](Screenshot%202026-09-16%20202902.png)

# Codex TrayMeter

Release 1.0 is out. [Download Codex TrayMeter for Windows](https://github.com/KevanMacGee/codex-traymeter/releases/latest/download/CodexTraymeter.exe)

Codex TrayMeter is a small Windows tray utility that makes your Codex usage limits easy to check.

It runs quietly in the Windows notification area. Hover over its icon to see your current **5-hour** and **7-day** Codex limits, including when they reset. No need to open Codex or click through its menus just to check your usage.

There is no main window, no dashboard, and no notifications. It is meant to be minimal and utilitarian.

## What it shows

Hover over the tray icon to see something like:

```text
Codex
5h: 66% left - 10:46pm 03:35 left
7d: 29% left - 10/13 5:58pm 1d 13h left
Banked: 3h, 1d 6h
```

By default, TrayMeter shows how much usage you have **remaining**. You can switch it to show how much has been **used** instead.

**Banked** shows time until the next two available banked resets expire, soonest first. It appears when usable, unexpired expiration data is available. Banked times use whole hours rounded down, with `<1h` for less than one hour. Only the 5-hour window countdown includes minutes. Dates use month/day format.

The native tooltip has a 127-character limit. If unusually large timestamps would exceed it, TrayMeter omits the window reset times and countdowns while keeping usage percentages and banked expirations.

The tray icon also changes color when your soonest-expiring available banked reset gets close to expiring:

- More than 12 hours remaining: normal icon
- 12 hours or less: green
- 3 hours or less: yellow
- 1 hour or less: red

Expired resets are ignored. If no available reset has a usable expiration time, TrayMeter uses the normal icon.

Right-click the tray icon for:

- **Display** → Remaining / Used
- **Start with Windows**
- **Refresh**
- **Exit**

![Screenshot](Screenshot%202026-09-17%20123118.png)

*Right click menu*

## Requirements

- Windows 11 x64
- Codex CLI 0.155.1 or newer
- Signed in to Codex (`codex login`)

TrayMeter uses your existing Codex sign-in. It does not read or store your authentication files.

Check your installed CLI version with:

```powershell
codex --version
```

Update it with:

```powershell
npm install -g @openai/codex@latest
```

Version 0.155.1 is the oldest version currently verified with TrayMeter's banked-reset expiration colors. Older versions may still provide the normal 5-hour and 7-day usage readings, but may not provide the expiration details needed to change the icon color.

## Install

You need the **.NET 8 SDK** to build TrayMeter.

1. Download the project from GitHub using **Code → Download ZIP**.
2. Extract the ZIP somewhere on your computer.
3. Open the extracted folder that contains `CodexTraymeter.csproj`.
4. Open PowerShell in that folder.

Then run:

```powershell
dotnet publish CodexTraymeter.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o publish
```

When it finishes, the app will be here:

```text
publish\CodexTraymeter.exe
```

❗Move `CodexTraymeter.exe` to a permanent folder before enabling **Start with Windows**, then double-click it to run.

The published app is self-contained, so .NET does not need to be installed on the computer where you run it. The Codex CLI is still required.

Windows may place the icon under the tray overflow arrow (`^`) the first time you run it. You can drag it into the visible notification area if you want it always available.

## Run from source

If you only want to build and run the normal development version:

```powershell
dotnet build CodexTraymeter.csproj -c Release
.\bin\Release\net8.0-windows\CodexTraymeter.exe
```

## Using TrayMeter

Once TrayMeter is running, there is nothing else you need to open.

Hover over its tray icon whenever you want to check your Codex limits.

Use **Refresh** from the right-click menu if you want to request a fresh reading immediately. Otherwise, TrayMeter refreshes automatically in the background.

If a refresh temporarily fails, TrayMeter keeps the last good reading instead of replacing it with bad data.

This was vibe coded to fill a need. It gives the basic info in a basic way. The 1.0 release might be the first and only release. I'd like to make a prettier display but have no plans to do so as of the moment. Initial build and tech were OAI Astra Light. The function, info included and other small finishing decisions were made by a human.

## Start with Windows

Right-click the tray icon and check **Start with Windows**.

TrayMeter adds itself to the current user's Windows startup list and does not require administrator privileges.

❗If you plan to move or delete `CodexTraymeter.exe`, turn **Start with Windows** off first.

## How it works

TrayMeter talks to Codex through the local `codex app-server` interface and reads the same rate-limit information Codex uses for your account.

It tracks the normal:

- **5-hour window**
- **7-day window**

It refreshes automatically every two minutes and also listens for Codex rate-limit updates. Reset countdowns are updated locally between refreshes.

Usage values are not saved to disk. The only saved setting is whether you prefer **Remaining** or **Used** display mode.

❗TrayMeter does not include analytics or telemetry.

## Development checks

Run the built-in checks with:

```powershell
dotnet run --project tests/CodexTraymeter.Checks.csproj
```

For checks against your live Codex sign-in:

```powershell
dotnet run --project tests/CodexTraymeter.Checks.csproj -- --live
```

The live check uses your existing Codex sign-in. It does not run a model or change your credentials.

## Codex protocol references

- [Official Codex app-server documentation](https://developers.openai.com/codex/app-server)
- [Official Codex protocol definitions](https://github.com/openai/codex/tree/main/codex-rs/app-server-protocol/schema/typescript/v2)
