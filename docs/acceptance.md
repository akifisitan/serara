# Acceptance and coverage

[acceptance.json](../tests/Serara.Verification/acceptance.json) defines requirement IDs, pass conditions, expected profiles and the scenario checkpoints that support each claim. The report embeds the catalog and records its evaluation in `results.json`. Update the catalog whenever the evidence boundary changes.

- **PASS** requires all mapped checks with available evidence and no declared gap for the requirement.
- **FAIL** records a failed check or missing required evidence from an executed scenario.
- **BLOCKED** means a required scenario could not run or produce the check because of a prerequisite or infrastructure problem.
- **NOT RUN** means the run did not exercise the requirement or part of its stated pass condition has no mapped evidence.

The selected verdict describes this command. Local PASS requires a passing `all` run. A passing scenario or narrower profile leaves the overall local verdict NOT RUN. Controls have their own verdict and must detect every intentional failure for its assigned reason. Desktop and live each record operator-reported observations. A successful import leaves the profile BLOCKED for independent review. A reported failure records FAIL.

Use the offline assessment to combine original all, controls, contract, inspection, independent review, and reviewed desktop and live evidence for the same retained binary set. Complete acceptance stays INCOMPLETE while a gate or requirement lacks a pass. A failed required check or invalid submitted evidence yields FAIL. Original run verdicts and provenance remain in the assessment. Independent review must inspect the identified build, the baseline and current diff, representative recordings, all failure controls, and outstanding catalog gaps.

Contract execution through `Serara.Tests` can establish exact state transitions and limits. ConPTY evidence establishes workflows, application output and observable terminal state. Desktop observations establish actual Windows Terminal key forwarding and rendering. A dispatch checkpoint establishes accepted launch and arguments. Document display requires its own observation. An approved live run establishes interoperability for that test environment.

The assessor accepts contract submissions for SRCH-05, SRCH-10, SRCH-11, SRCH-13, SEL-03, KEY-02, OPEN-05, OPEN-06 and OPEN-08. It accepts inspection submissions for SHELL-01, AUTH-03, VER-01, VER-03 and VER-05. VER-08 requires a review submission. Any mapped local checks are prerequisites for supplemental credit. VER-02 requires its mapped local checks and a claim from the independently reviewed, build-matched live source. The desktop and live gates require their respective reviewed operator sources.

The standalone contract executable covers search limits, uniqueness, ZIP identities, partial outcomes, table selection and completed-session trimming in `SearchTests.cs`. It covers individual and batch cancellation, resubmission, active-row retention, deduplication and shutdown in `ActivityTests.cs`. `WinServerTests.cs` checks the Explorer root boundary and masked Unicode password edits. `Program.cs` checks refresh, removal of the rerun shortcut and overlapping binding rejection. The catalog records the corresponding workflow checks and their remaining gaps. A standalone execution has its own build. The assessment can use it when its evidence ties the exercised assemblies to the local application build. SRCH-05 defines discovery order at admission across concurrent search workers. File enumeration order supplies work to those workers. The held-file contract checks streaming past an earlier file and stable publication at the result limit and on user cancellation.

