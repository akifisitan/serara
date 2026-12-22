# Serara

Serara is a Hex1b terminal application for searching Windows Server logs, browsing directories and opening matching files in an external editor.

## Run

Use an interactive Windows terminal with the .NET 10 SDK specified in [global.json](global.json). Serara requires terminal input and output. Redirecting either stream prevents startup.

```powershell
Set-Location src/Serara.ConsoleApp
dotnet run -c Release
```

Start in the directory containing [config.json](src/Serara.ConsoleApp/config.json). Configure server paths under `WinServerModuleOptions` and your metadata source under `ConfluenceOptions`. A local `config.debug.json` overrides matching settings when present. For local development, enable `Debug:IsEnabled` and supply `local-metadata.json` in the working directory.

### Local fixtures

From the repository root, run:

```powershell
pwsh -NoProfile -File scripts/Initialize-LocalFixtures.ps1
Set-Location src/Serara.ConsoleApp
dotnet run
```

The setup writes dated synthetic logs and ZIPs under `%LOCALAPPDATA%\serara\live` and `%LOCALAPPDATA%\serara\archive`. If you use a different Windows account, point the roots in `config.debug.json` to those directories for your account. Running setup again on the same date fills in missing fixture files and preserves existing files. Run it on a later date to add another set.

Use **Local debug app** for local fixtures including **LOCALHOST**, or filter applications with `Payments` and servers with `web-0`. The default last-hour preset includes newly generated fixtures. For older fixtures, choose a window that includes their log timestamps. Search for `fixture-heartbeat` in either source, `fixture-retry` in Live, or `fixture-archive` in Archive. In Explorer, look under `serara-fixtures` in the archive directory for the dated ZIP. Its match is in `worker/archived.log`.

## Workspaces

| Default shortcut | Workspace | Actions |
| --- | --- | --- |
| Alt+1 | Search | Start a search, edit a history entry or revisit a result set. |
| Alt+2 | Explorer | Browse directories. Alt+R refreshes the current directory. |
| Alt+3 | Activity | Inspect pending file operations, successes and errors. |

Use Alt+Left or Alt+Right to cycle workspaces, Alt+N for a new search, Alt+D for details and Alt+H for contextual help. F6 and Shift+F6 move between controls, including the Rerun search button below a table. Alt+J cancels work in the current workspace, and Alt+Shift+J cancels the highlighted batch in Activity. When cancellation is available, open Help and use F6 to reach its cancellation buttons. These buttons also work when the cancellation shortcuts are unbound. F10 and Ctrl+C open the exit confirmation with Stay focused.

Hex1b 0.176.0 interprets Alt+C as RIS (Reset to Initial State) in the ConPTY replay. Remove old Alt+C and Alt+Shift+C overrides for `Ui.Bindings.Cancel` and `Ui.Bindings.CancelBatch` to use the defaults. The Help buttons provide a keyboard fallback if the host intercepts a shortcut.

Type to filter results. Tab toggles the highlighted row and advances. Shift+Tab moves back after toggling. Alt+A toggles all current matches. Hidden selections stay selected, and new matches arrive unselected. Alt+X clears the entire selection.

Enter opens selected files, including hidden selections. With no selection, it opens the highlighted file. Successful opens clear their selection. If an operation fails, check Activity and submit the file again manually.

Use **Rerun search** on a completed search to run it again. There is no rerun shortcut. The default history file is `search-history-v2.json`. Serara starts fresh and leaves the old `search-history.json` untouched. Completed result sets last only until you close them, they exceed retention limits, or you exit.

## UI settings

The `Ui` section in `config.json` controls mouse reporting, session retention and file operations. Defaults keep mouse reporting off, retain five completed sessions, allow five concurrent file operations and ask for confirmation when opening ten or more files. Activity retains active rows and the newest 1,000 finished rows.

Each search returns at most 50 actionable matches by default. Set `SearchOptions.SearchExecutionOptions.MaxSearchResults` to a positive integer (use `1` for first-match behavior). `Ui.CompletedSessionLimit` controls retention by session count.

Move shortcut overrides from the old `KeyBindings` section to `Ui.Bindings`. Use a command name and a key combination. An empty string disables an optional binding. For example, this changes the new-search shortcut and disables the details shortcut.

```json
{
  "Ui": {
    "Theme": {
      "Accent": "#56D6DC",
      "Success": "#93CE98"
    },
    "Bindings": {
      "NewSearch": "Alt+S",
      "Details": ""
    }
  }
}
```

Configure editor and archive launches with a separate executable path and argument array. Serara substitutes the selected file path for `{file}`. When omitted, the editor uses Notepad++ or Notepad and the archive viewer uses 7-Zip discovery.

```json
{
  "FileOpening": {
    "Editor": {
      "Executable": "C:\\Program Files\\Notepad++\\notepad++.exe",
      "Arguments": ["{file}"]
    },
    "ArchiveViewer": {
      "Executable": "C:\\Program Files\\7-Zip\\7zFM.exe",
      "Arguments": ["{file}"]
    }
  }
}
```

## Build and verify

Run `dotnet build` and `dotnet run --no-build --project tests/Serara.Tests` from the repository root. See [verification](docs/verification.md) for the Release executable profiles and [acceptance](docs/acceptance.md) for evidence and verdicts.

## Publish

From the repository root, with the Windows Native AOT build tools installed, run

```powershell
dotnet publish src/Serara.ConsoleApp -c Release -r win-x64
```

Run `Serara.exe` from `src/Serara.ConsoleApp/bin/Release/net10.0/win-x64/publish` with your configuration in that directory. The build uses invariant globalization and optimizes for size. It excludes Hex1b’s native terminal-hosting helpers.
