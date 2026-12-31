# Reports, history and storage

## What a run leaves behind

| Output | Where | Use |
|---|---|---|
| Live events (`events_<id>.ndjson`) | the run's folder under `Results` | What the editor and dashboard show while a run goes on |
| **junit.xml** | the run's `Results` folder, or `--junit file` | One suite per testcase and environment, one test case per step. Publish it in your CI |
| **summary.json** | `Results`, or `--summary file` | Result, exit code, counts, duration, the failed steps. Used to compare runs |
| **report.md** | `Results`, or `--text file` | A readable report: counts, flaky rows, comparison, every failed step with expected and actual values |
| **History** | `History` folder: a workbook per testcase and run, and/or the SQLite database | Browsing, comparing and re-running old runs |
| **Internal log** | `Logs` | Every step's request, response and decisions, for finding why something failed |
| **Startup log** | `Logs\startup_failed_….log` | Only when a run stopped before its first testcase (the workbook could not be read, a setting is wrong): the reason |
| **Metrics** | `Results` | Timings per step |

Read [Running in a pipeline](ci-cd.md) for exit codes, `--fail-on`, retries, comparison with the previous run and webhooks.

## Report of chosen suites and runs

Press **Report…** in the editor's left panel (under *Storage & cleanup…*). The window lists all suites; tick the ones you want and narrow the runs with the filters, then press **Save HTML…** or **Save PDF…**.

| Filter | Meaning |
|---|---|
| Suite names | Words the suite name must contain (`&` = and, `|` or `,` = or); also narrows the list |
| Testcase / Environment | Only the steps of the matching testcases / environments; a run with none of them is left out |
| Results | All, passed runs only, failed runs only |
| From date / To date | Only runs that started inside the dates |
| Runs | The newest run of each suite, or every run inside the dates |

The report holds a summary (runs, steps, passed, failed, pass rate), a table of the runs (result, counts, duration, average and p95 time) and, for each run, the run issues (errors raised without a step, such as a startup problem) and the failed steps per testcase with their error text. *Every step* adds the passed ones; *Durations* shows or hides the times. A run is read from its saved event file, the same one the Overview replays, so the numbers match the Overview. The HTML file is one file with everything inside it; the PDF holds the same content on A4 pages with page numbers.

Not in the report yet: screenshots, request and response bodies, and the Actions list of a step (it lives in the step log, not in the event file).

## Choosing what is kept: History & logs…

Press **History & logs…** in the editor's left panel. Tick what a run writes:

| Setting | Meaning |
|---|---|
| Row history (one workbook per data row) | History workbooks per testcase |
| Aggregate history (one workbook for the whole run) | One workbook for the run |
| Internal log | Write the log files |
| Errors and warnings only | Keep the log short |
| Save request bodies / Save response bodies | Keep the bodies in history |
| Mask sensitive data | Hide secrets and `_NoLog` columns |
| ResolvedValues (always written) | The values a re-run with old data reads |

| Where history is kept | `HistoryStorage`: the history workbooks (`Files`, default), the database (`Database`), or both while you compare them |
| How much detail history keeps | `HistoryDetail`: *Full detail for every request* (`All`) or *Full detail for failed requests and a sample of passing ones* (`FailedAndSample`) |
| Sample: one passing request in | `HistorySampleEvery` (default 100): with the sample setting, every 100th passing request keeps its full detail; the others keep only their result and time |
| Sheets | `HistorySheets`: which sheets a history workbook gets — RunSummary, Metrics, TestcaseSummary, RequestHistory, RuntimeReferenceErrors, AssertionHistory, Variables, CorrelationHistory, DataEngineRequestRows, DataEngineConfig, Config, Request, Response |

The settings file names of the switches above: `GenerateRowHistory`, `GenerateAggregateHistory`, `InternalLoggingEnabled`, `InternalLogErrorsOnly`, `SaveRequestBodyToHistory`, `SaveResponseBodyToHistory`, `MaskSensitiveData`.

There are profiles for functional tests, debugging and load tests: a load test keeps full detail only for failed requests and a sample of the passing ones, writes no row history, keeps the internal log to warnings and errors, and writes only the RunSummary, Metrics, TestcaseSummary, RequestHistory, AssertionHistory and RuntimeReferenceErrors sheets. The window warns when a run is large (1000 or more row runs) and still keeps full detail.

## The database history

With `HistoryStorage` = `Database` (or both), every run is also stored in a SQLite file per suite: requests, compressed bodies, assertions, logs and a copy of the workbook as the run read it. Retention can be set by age (`HistoryRetentionDays`), count (`HistoryRetentionRuns`) and size (`HistoryRetentionMaxMb`). A run can be **exported to Excel** to share it.

Three more database settings: `HistoryLogsInDatabase` (on) copies each testcase's internal log into the database when the run ends, so View details can show it later; `HistoryDeleteLogFiles` (off) then deletes the log file; `HistorySnapshotWorkbook` (on) keeps a copy of the workbook as the run read it (a copy that did not change is stored once). With history workbooks the copy is kept too, in `History/_workbooks` (the newest 100 versions). The editor uses it to say [what changed in the workbook since a run](running-and-results.md#the-workbook-has-changed-since-a-run).

## History Explorer

The explorer lists the runs of all suites. Filters: **Search…** (suite, testcase, environment, file name, run ID), **Suite**, **Testcase**, **Environment**, **Status**, **From date**, **To date**, **Run ID**; **Clear filters** resets them. Switch between **Grouped runs** and **Individual files**.

* **Open** shows a run; **Open selected in viewer** / **Open selected in Excel** open the files.
* **Compare selected** compares two or more runs; **Compare runs…** in the editor does the same for the selected testcase. The comparison window lets you choose the sheets (**Reset to recommended sheets**) and open the result in **Excel** or in the **spreadsheet editor**.

```mock
title: OmniTestEngine • History Explorer
(Search: suite, testcase, environment, run ID…) (Status: Failed) [Clear filters] [Grouped runs] [Individual files]
| Run | Suite | Testcase | Env | Result |
| 20261129_1102 | Shop | Orders | qa | ✗ failed |
| 20261129_0950 | Shop | Orders | qa | ✓ passed |
| 20261128_2210 | Shop | Orders | qa | ✓ passed |
[Open] [Compare selected] [Open selected in Excel]
```

## Storage & cleanup

**Storage & cleanup…** previews and permanently deletes old workbook backups, logs, history, results and the pictures of failed runs (**Screenshots**). Read the preview first. A folder that becomes empty by the deletion goes too, and **Empty run folders** finds the ones left from before.

> **Warning:** Deleted files are gone for good; there is no recycle bin.

## Backups

**Backups…** lists the copies made before every save. Restore one to go back to an earlier workbook.
