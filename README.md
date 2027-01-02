![Screenshot](Screenshot%202026-12-14%20004259.png)

# Codex TrayMeter

[Download the latest published release for Windows](https://github.com/KevanMacGee/codex-traymeter/releases/latest/download/CodexTraymeter.exe). 

Codex TrayMeter is a small Windows tray utility that makes your Codex usage limits easy to check.

It runs quietly in the Windows notification area. Hover over its icon to see your current **5-hour** and **7-day** Codex limits, including when they reset. No need to open Codex or click through its menus just to check your usage.

There is also the option to have the app auto-claim banked resets 30 minutes before they expire. This is experimental and all tests pass but I have not gotten to a banked reset yet to see it in action live. 

It is meant to be minimal and utilitarian. There's no main window, no dashboard, no notifications, it's just what you see in the tray. 

![Screenshot](Screenshot%202026-12-14%20005041.png)

*Right-click menu*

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
- **Auto-use banked resets (30 min before expiry)** (off by default)
- **Start with Windows**
- **Refresh**
- **Exit**

## Auto-use banked resets

Update: The auto-reclaim function worked fine. I've only had the opportunity to test it once, but it worked as expected.

Right-click the tray icon and check **Auto-use banked resets (30 min before expiry)** to turn it on. This setting applies to the account signed in through the local Codex CLI. Uncheck it to stop future attempts. A request already sent to Codex cannot be recalled.

If a reset expires at 10 pm, TrayMeter checks at 9:30 pm. If you start TrayMeter or wake the PC at 9:48 pm, it checks then too. You can still use the reset yourself before that. TrayMeter needs to be running with the PC awake and online during some part of the final 30 minutes. It does not wake the PC.

TrayMeter requests a fresh reading and targets the earliest available Codex reset by ID. It skips expired resets and never buys one. It waits until at least one of the 5-hour or weekly allowances has **less than 80% left** and checks again on later refreshes until expiry. Codex decides whether to apply the reset. [OpenAI explains eligibility and how resets can change your next refresh time.](https://help.openai.com/en/articles/20001498-how-resets-work-in-codex)

Before sending a request, TrayMeter saves a record of the attempt. For 30 minutes after each attempt it will not automatically use a different reset, even if you restart TrayMeter or Codex loses the reply. Until Codex confirms success, TrayMeter can retry the same available reset with the same request key at most once every two minutes. After confirmation, it refreshes the display and pauses all auto-use for the rest of the hold. A second reset that expires during the hold may go unused.

The hold applies to this Windows user profile on this PC, including if you switch Codex accounts. It cannot coordinate with other PCs or prevent you from using a reset manually. If TrayMeter cannot read or save its guard file, it skips automatic redemption and continues showing usage. Hover over the menu item for status or check **Settings → Usage & billing → Usage limit resets → History** in the desktop app.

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

TrayMeter saves your display mode and auto-use preference locally. The file `%LOCALAPPDATA%\CodexTraymeter\reset-guard.json` holds the latest attempt time, a key derived from the reset ID and whether success was confirmed. TrayMeter keeps usage values and raw reset IDs in memory only.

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

The automated redemption checks use simulated responses. The live check only reads usage through your existing Codex sign-in. It never redeems a reset, runs a model or changes credentials.

## Codex protocol references

- [Official Codex app-server documentation](https://developers.openai.com/codex/app-server)
- [Official Codex protocol definitions](https://github.com/openai/codex/tree/main/codex-rs/app-server-protocol/schema/typescript/v2)
