# Serara verification

Run from the repository root on Windows x64, Windows build 17763 or later, with the .NET 10 SDK and runtime. Use a local NTFS output directory for the oplock scenarios. Run `dotnet tool restore` if CSharpier is missing.

```powershell
dotnet run --project tests/Serara.Verification -- doctor
dotnet run --project tests/Serara.Verification -- run --scenario EXP-001
dotnet run --project tests/Serara.Verification -- run --profile all
dotnet run --project tests/Serara.Verification -- controls
```

| Profile | What it runs |
| --- | --- |
| `smoke` | Launch, search, filter and confirm exit. |
| `full` | Search limits, history, restart, failed searches, retention, Explorer and Activity workflows, forms, credentials, resizing, redirected startup, shutdown and parent shell restoration. |
| `stress` | Five capped searches over a 1,200-file fixture, repeated full scans with one or zero matches, filtering a large Explorer listing, three seven-file dispatch batches and three searches cancelled with retained partial results. |
| `all` | Smoke, full and stress. Run controls with their own command. |

Hex1b 0.176.0 supplies the out-of-process Windows ConPTY host, terminal snapshots, input encoding and Asciinema recording. Each scenario gets a private Release app copy, config, user-profile directories, history, cache and fixture tree. Network fallbacks target loopback. The test credentials are synthetic. The recorder uses Windows PowerShell to capture structured launch arguments on local dispatch tests.

Pass `--executable C:\absolute\path\to\Serara.exe` to use an existing build. Keep its dependencies and runtime metadata beside it. The verifier retains a private build copy, records its hashes and marks source provenance as unknown. Use `--seed <integer>` for reproducible fixture content, `--output <directory>` for a custom parent and `--zip` for a portable sibling archive.

Exit 0 means the selected checks passed. Exit 1 means a failure. Exit 2 means a blocked run or a command error. For `controls`, exit 0 means all fourteen intentional failures were detected for their assigned reasons. Reproduce a raw failure with `run --scenario CTL-001` through `CTL-014`.

## Read, replay and clean up a run

Open `report.html` under the printed run directory. It links to coverage, build identity, checkpoints, configurations and diagnostics. Click a timestamp to seek within reconstructed terminal playback. Use play, pause, speed and seek controls for longer journeys. Checkpoint SVGs reconstruct terminal state. The raw `terminal.cast` records timed output without recording input. Separate recordings and checklists cover restarts in SRCH-003 and FRM-004.

Successful scenarios retain logs, recording-editor receipts and relevant persisted files when present. Failures retain their fixture and last checkpoint. A run never retries a failed assertion. Keep the original report if rerunning the same build, environment, seed and scenario. Differing outcomes in that comparison are flaky until explained.

EXP-006 starts a separate managed contract host in ConPTY with the retained application assemblies. It uses the production hosting registrations and substitutes a scoped file enumerator that pauses after the first entry. The checkpoints verify the wrapped destination in Explorer. The enumerator records the actual destination at entry and again when cancellation reaches it. The standalone tests also cancel the real filesystem enumerator between entries. The pause is controlled by the fixture because a directory oplock did not stall NTFS enumeration on this machine.

Before declaring a scenario PASS, the verifier checks its required evidence. Restart scenarios require the second process checks, replay, raw cast and snapshots. Dispatch scenarios require the expected individual receipts and summaries where applicable. Stress scenarios require iteration measurements and applicable receipts. CTL-007 removes a restart replay, CTL-008 corrupts a dispatch receipt and CTL-009 replaces the cancellation measurements with an incomplete sample. CTL-006 rejects an import without a launch record. CTL-010 uses a synthetic launch record to verify rejection of observations reused across steps. CTL-011 truncates a cast at a complete event, CTL-012 substitutes a valid receipt for the wrong file, and CTL-013 changes a distribution while leaving its samples intact.

EXP-001 checks the details and Escape screen text against the matching recorded playback frames and verifies the expected Explorer state. CTL-014 substitutes the application picker for the Escape screen.

`STR-001/measurements.json` records startup, idle samples, first visible result, limit stop, per-iteration process resources, filtering and shutdown. The first visible result can arrive in the final frame for fast workloads. It records min, median and max and uses the first iteration as the within-run reference. `STR-002/measurements.json` records concurrency saturation and queue drain. `STR-003/measurements.json` records cancellation with default Alt+J and the Help action. Activity uses Alt+J for one operation and Alt+Shift+J for the highlighted batch. Q84 approves these defaults after the pinned Hex1b interpreted Alt+C as RIS in ConPTY. Use Alt+H and F6 to reach the same cancellation actions in Help. KEY-03 requires separate Windows Terminal evidence. Compare runs with the same workload, seed, executable and environment. Timing values are observations with no performance thresholds.

Remove a run with `dotnet run --project tests/Serara.Verification -- cleanup <run-directory>`. Cleanup verifies the ownership marker and rejects reparse points in the run path or inside the run. Remove any sibling ZIP separately.

To check the CLI exit codes and cleanup boundary, run `pwsh -File tests/Serara.Verification/Test-VerificationCli.ps1 -Exe <absolute-retained-executable> -Output <new-empty-absolute-directory> -Verifier <absolute-verifier-dll>` against an existing empty output directory. The script leaves the raw failure, the successful run's ZIP and the synthetic cleanup fixtures for review.

STR-004 and STR-005 each record three scans with 1,206 work items and one or zero matches. For an offline baseline, run `run --profile stress --seed <seed> --executable <absolute-retained-executable> --output <directory>` after the all run on the same host and with the same seed. Run `pwsh -File tests/Serara.Verification/Compare-StressRuns.ps1 -Baseline <all-run> -Current <stress-run> > stress-comparison.json` to check comparability and record sample distributions and median deltas. Submit both runs' measurements and the comparison for VER-03.

FRM-011 through FRM-013 record Search form and picker layouts at 80 × 24, 100 × 30 and 230 × 50. They check that form validation and changing match counts leave the pane anchors in place. FRM-012 sends repeated BS bytes through ConPTY, waits for the first returning match at `de`, then continues backspacing and enters a new filter. The synthetic Hex1b key encoder sends DEL by default, which did not delete characters in this ConPTY setup.

## Opt-in operator profiles

Desktop and live need separate explicit authorization. The launcher creates a uniquely titled Windows Terminal window, records its identity and prints a run directory with the checklist. The launch exits 2 while operator observations are pending.

```powershell
dotnet run --project tests/Serara.Verification -- run --profile desktop --authorize-desktop
dotnet run --project tests/Serara.Verification -- run --profile live --authorize-live --approved-config C:\absolute\approved-test-config.json
```

Desktop uses synthetic data and an owned, read-only fixture editor. It verifies document display for that configured editor. The operator drives the actual keys and window sizes. If Windows Terminal intercepts a binding, record the interception and exercise the alternative from Help or the workspace controls.

Use `external-capture <run-directory> <step> <capture>` at the checkpoints below. The verifier captures the recorded terminal window or the owned fixture editor directly. Capture PNGs and their receipts go under `operator-evidence/<step>/`. Inspect the PNGs before import. Windows can produce blank captures even when the capture API reports success.

| Step | Capture names | Observation |
| --- | --- | --- |
| `keys` | `keys` | Default forwarding and any intercepted binding and alternative. Save an owned-window recording as `operator-evidence/keys/journey.mp4`. |
| `resize` | `expanded`, `compact` | Rendering and reachable controls at the recorded sizes. |
| `editor` | `document` | The fixture editor shows the selected document contents. |
| `restoration` | `normal`, `cancelled`, `failed`, `forced` | Shell contents, cursor, styles, input, mouse reporting, subsequent input and output, and process exit. Save a representative owned-window recording as `operator-evidence/restoration/journey.mp4`. |

On a failed desktop step, capture the terminal with the name `failure` and record what went wrong. For video, select only the owned window and inspect the saved recording. In the parent shell, rerun `operator.cmd` for another restoration case. Run a distinct shell command after each case so the captures show subsequent input and output. Finish with `external-close <run-directory>` to request closure of the recorded terminal and fixture editor. Handle any resulting confirmation in the owned window.

Live requires the configuration and credentials for a dataset already approved for the test and an identity limited to reads. Supply explicit test roots and HTTPS metadata endpoint in the config. The launcher disables debug metadata and history. Exercise metadata, search and Explorer reads only. Keep secrets and corporate contents outside the evidence.

For each live PASS or FAIL step, save a distinct `operator-evidence/<step>/observation.json` with `RunId`, `Step` and `Evidence`. Copy the run ID and step ID from the checklist. In `Evidence`, describe the independent expectation and what you observed without including sensitive data.

Create an observations JSON object with `RunId`, `ExecutableHash`, `ConfigurationHash` and an `Observations` array. Copy the values from the run's `results.json`. Use the executable's entry in `Build.BinaryHashes` and the value of `Build.ConfigurationHash`. Include one entry per checklist step. Each object has `Id`, `Verdict`, `Expected` and `Observed`. Use the step ID from the checklist and write a distinct expectation and observation for each PASS or FAIL. Use BLOCKED or NOT RUN with a reason for unavailable steps. Then import the observations.

```powershell
dotnet run --project tests/Serara.Verification -- external-review <run-directory> <observations.json>
```

Import requires a recorded launch and the original run workspace so the verifier can check the copied binary hashes and configuration. The verifier checks the required evidence for each reported PASS or FAIL. The result records operator-reported findings and requires independent review of the build, captures and observations. Exit 2 means review or prerequisites remain outstanding. A reported failure exits 1.

## Assess complete acceptance offline

Produce the original local and control runs with `--zip`. Use the local run's retained `build/Serara.exe` as the absolute `--executable` for the controls and for any separately authorized operator runs. Keep their original directories and reports. The assessor checks the exact retained binary file set and hashes. Configuration hashes identify the operator settings for their own run, since live, desktop and loopback settings differ.

```powershell
dotnet run --project tests/Serara.Verification -- assess C:\evidence\assessment.json C:\evidence\assessment-result
dotnet run --project tests/Serara.Verification -- assessment-controls C:\evidence\synthetic-control-result
```

Put the manifest beside its evidence and use relative paths within that directory. Both commands require a new output directory. Omit a source while it is missing. A minimal manifest can combine just the local and control runs.

```json
{
  "Local": "run-local",
  "Controls": "run-controls",
  "Submissions": [],
  "Desktop": null,
  "Live": null
}
```

Each `Submissions` entry has `Path` and `Sha256` for a JSON submission. A submission has `Kind` (`contract`, `inspection` or `review`), `Author`, the application `BinaryHashes` map and `Claims`. Each claim has `Id`, `Verdict`, `Reason` and `Artifacts`, an array of `Path` and uppercase `Sha256` pairs. Use `Get-FileHash` to compute each digest. Include the exact command, output and product assembly comparison in contract evidence. For VER-05 supply both original ZIPs and the inspection record for the extracted report, links, replay and failures. The verifier compares ZIP entries with the original files. For VER-08 supply the independent review record with reviewed build, diff, findings, reproductions and final gates. Record incomplete claims with the missing condition and its reason.

Each operator source has `Run` and an optional `Review` object. After independent inspection, record `Reviewer`, `Verdict`, `Reason` and `Artifacts` using the same path and digest pairs. For PASS include the original `results.json`, `operator-launch.json`, desktop PNGs and their JSON capture receipts and MP4s, or the live step notes. The assessor revalidates the launch, build, configuration and original observations. Use additional `Claims` inside `Review` for any other requirement scoped to that operator profile, with its own evidence. A PASS on the core checklist establishes VER-06 or VER-07 only. To also claim VER-02, submit the mapped local checks and put the VER-02 claim in the live review with the original `operator-evidence/dataset/observation.json`. An operator report awaiting review leaves its gate BLOCKED.

Assessment exits 0 for PASS, 1 for FAIL and 2 for INCOMPLETE or a command error. Open its `report.html` or `results.json` to see the original reports, recorded provenance, missing evidence and all submitted findings. The synthetic controls exercise verdict aggregation and CLI rejection paths with isolated inputs. Their PASS records verifier behavior only.
## Add a scenario

Register a `Scenario` in `VerificationRunner.cs`. Use `Prepare` for fixture changes and `StartDependency` for an owned disposable service. Send keys through `TerminalSession`, then wait for an observable state before taking the next action. Give checks unique names within a scenario unless the check deliberately repeats the same condition. Add catalog references only for conditions the checkpoints establish.

Use `ScenarioContext.Check` for expected and observed outcomes. Use a bounded wait for prerequisites. Preserve test data and diagnostics when a check fails.


