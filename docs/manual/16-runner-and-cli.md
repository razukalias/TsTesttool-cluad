# How the runner works (and running without the UI)

The **runner** is the program `OmniTestEngine.Runner` (`dotnet OmniTestEngine.Runner.dll`). The editor and dashboard only start it with the right arguments and show what it writes. Everything the UI can run, you can run from a command line or a pipeline with no window at all.

> **New name:** the tool is called **OmniTestEngine**. The runner was `LoadTestingTool.exe` and is now `OmniTestEngine.Runner.exe`; the editor was `LoadTestingTool.UI.exe` and is now `OmniTestEngine.exe`. Change your own shortcuts, pipelines and scripts that start them. Suites, settings, saved passwords and history stay as they are. An agent that starts at sign-in: run `--install-agent` once more; the old task is removed.

## The whole flow

```flow
#Start | dotnet OmniTestEngine.Runner.dll --config appsettings.json --suite Shop --testcases 1,2
Read appsettings.json | ${NAME} filled from --set or environment variables; path = --config, else ./appsettings.json, else next to the program
Find the suite | InstancesRoot / <suite> gives the folder, workbook, Templates, Logs, History, Results (command-line options win)
Read the workbook | sheets config, request, response; <From_..>, <guid>, <randomnumber>, dates are prepared; errors stop the run with exit code 1
Pick what to run | --testcases, --dataids, --steps, --environments, --rows-by-environment; the planner builds the work list
? One environment at a time, or all together? | RunEnvironmentsParallel / --environments-parallel
Per testcase and environment | rows run in parallel or in sequence (--rows-execution-mode)
Per data row | steps in config order; a step names a parent when it sits inside If / For / ForEach / While
~ for every step:
Prepare | wait, fill _variables_ and <From_response_..> references, render the template, apply authentication
Execute | HTTP, WCF, GraphQL, SQL, File, Mail, WebSocket, Program, FileServer, Queue, Script, ActionManual, or a control step
Keep values | outputs and response values for later steps; response headers; extractvariable
Check | expected status, then every expected column of the response sheet
? Failed and Stop on failure ticked? | yes: the row stops, no: the next step runs
~ after all rows:
Retry | --retry N runs the failed rows again; a row that passes is reported as flaky
Write results | events (ndjson), history (workbooks and/or database), junit.xml, summary.json, report.md, metrics
#End | exit code 0 passed, 1 workbook or settings unusable, 2 test failed, 3 cancelled, 4 timeout
```

## Which settings win

1. The workbook cell values are read after `${NAME}` is filled in everywhere.
2. **Command-line options** override `appsettings.json`.
3. A **suite** entry in `appsettings.json` (`Instances` › name) overrides the global keys of the same name for that suite.
4. Defaults of the program fill what nobody set.

## Where the runner looks for the suite

With `--suite Shop`, the folder is `InstancesRoot` (default `Suites`, relative to the settings file; `Instances` when only that folder exists) plus `Shop`. The workbook is `WorkbookName` (default `Workbook.xlsx`) in that folder; if it is missing, the first `*.xlsx` of the folder is used. `Templates`, `Logs`, `History` and `Results` are folders inside the suite folder unless the suite entry points elsewhere.

Without `--suite` the folders of the settings file itself are used and `--excel` (or `ExcelFilePath`) names the workbook.

## Running without the UI

> **Example:** Run testcases 1 and 3 of the suite `Shop`, only environment `qa`, rows one after the other, and write the reports into `out/`:
>
> `dotnet OmniTestEngine.Runner.dll --config appsettings.json --suite Shop --testcases 1,3 --environments qa --rows-execution-mode sequential --results out/Results --junit out/junit.xml`

> **Example:** Run only two data rows of testcase 2: `--dataids "2:D1,D7"`. Several testcases: `--dataids "1:A1;2:D1,D7"`.

> **Example:** Check a workbook without running it: `--validate-only --excel orders.xlsx --junit validation.xml` (exit code 1 when there are errors).

> **Example:** Start every enabled suite of the settings file at once: `--run-all` (one process per suite).

> **Example:** Start a mock server from its file: `--serve "MockServers/My server.json" --port 8123`. See [Mock server](mock-server.md).

## Command-line options

| Option | Meaning |
|---|---|
| `--config`, `--settings` | The settings file (default `appsettings.json`) |
| `--suite` (or `--instance`) | The suite: its key in `Instances` of the settings file |
| `--excel`, `--workbook` | The workbook, when no suite is used |
| `--testcases` | `0` = all, or `1,3`, or `2-5`, or `1,4-6` (testcase indexes) |
| `--dataids` | `1:A1,A2;2:D1`: only these data rows of these testcases |
| `--steps` | A JSON object with the steps to run (the editor writes it for "run this step") |
| `--environments` | The environment names to run, e.g. `qa,staging`; `--environments-parallel true` runs them at the same time (`--scenarios-parallel` is the older name) |
| `--environments-json` | The environments as a JSON list, `["qa","staging"]`; `""` in the list is the default environment (what the app sends when you choose environments) |
| `--max-parallel-rows N` | Max parallel rows for this run only (1–100) |
| `--rows-execution-mode`, `--execution-mode` | `parallel` (default) or `sequential` |
| `--safety ask\|auto\|off` | Run safety for this run (the runner cannot ask, so `ask` works as `auto`); see [Running and results](running-and-results.md#run-safety) |
| `--safe-rows N` | Rows at a time for the whole run, as chosen in the app's run check (`0` = no limit; the guard still watches) |
| `--window-limit N` | Visible browser windows working at the same time (`0` = no limit) |
| `--browser-window headless` | Every Browser step runs headless in this run, whatever its Window setting says |
| `--rows-by-environment` | `{"qa":["D2","D5"]}`: rows only in those environments (used by "re-run failed rows") |
| `--rerun`, `--rerun-steps`, `--rerun-of` | Reuse the generated values and responses of the last (or a given) run, see [Running and results](running-and-results.md) |
| `--retry N` | Run failed rows again, up to N more times (maximum 5) |
| `--fail-on` | `any` (default), `errors`, `bugs` or `new`: what makes the exit code 2 |
| `--timeout-minutes` | Stop the run after this long (exit code 4) |
| `--results`, `--history`, `--logs`, `--templates` | Folders |
| `--generate-results true\|false`, `--internal-log true\|false` | Switch result files and the internal log |
| `--junit`, `--summary`, `--text` | Where the reports go |
| `--set NAME=value` | A value for `${NAME}` in settings and workbook cells |
| `--notify-url`, `--notify-on`, `--notify-format` | Post the result to a webhook |
| `--compare-with` | The summary file to compare this run with |
| `--run-id`, `--instance-id` | Name this run / suite in the output |
| `--validate-only` | Check the workbook and exit |
| `--run-all` | One process per enabled suite |
| `--serve`, `--port` | Run a mock server instead of a test run |

The app also starts the runner with a few switches of its own; you do not need them: `--share-part` and `--share-by` (the part of a run an agent does), `--ui-launch-id` and `--ui-launch-at` (match the runner's log to the click in the app).

More about reports, retries, exit codes and secrets: [Running in a pipeline](ci-cd.md).

## appsettings.json

| Key | Default | Meaning |
|---|---|---|
| `InstancesRoot` | `Suites` | The folder that holds the suite folders |
| `WorkbookName` | `Workbook.xlsx` | The workbook file name inside a suite folder |
| `TemplatesFolder`, `LogsFolder`, `HistoryFolder`, `ResultsFolder` | `Templates`, `Logs`, `History`, `Results` | Relative to the suite folder |
| `RowsExecutionMode` | `parallel` | `parallel` or `sequential` |
| `MaxParallelRows` | 100 | How many rows run at the same time |
| `RunEnvironmentsParallel` | false | Run the environments at the same time |
| `TestcaseSelection` | `0` | Which testcases when `--testcases` is not given (`0` = all) |
| `StepSelection`, `EnvironmentSelection`, `DataIdSelection` | empty (all) | The steps, environments and data rows of the last choice (see [Run settings](instances.md#run-settings-how-many-rows-how-often-how-fast)) |
| `PromptForTestcaseSelection` | false | The command-line runner asks which testcases to run when none are given |
| `Iterations` | 1 | How many times every row runs |
| `ParallelRowStartIntervalMs`, `IterationIntervalMs` | 0 | Ramp-up between parallel rows; pause between iterations (sequential) |
| `WindowsSignInSites` | empty | Sites every browser of the program (recorders, Browser steps) may sign in to with the Windows account: `*.corp.local, intranet` |
| `RampUpSeconds`, `PacingSeconds`, `RunForMinutes`, `TargetRequestsPerSecond` | 0 (off) | The load profile, see [Suites](instances.md#run-settings-how-many-rows-how-often-how-fast) |
| `SpoolResultsToDisk` | true | Finished rows go to a file instead of staying in memory |
| `Threads` | 1 | Old; changes nothing (only log file names). Use `MaxParallelRows` |
| `RequestTimeoutSeconds` | 300 | The default timeout of a request |
| `GenerateResults` | true | Write the Results folder (events, reports) |
| `HistoryStorage` | `Files` | `Files`, `Database` or both |
| `HistoryRetentionDays`, `HistoryRetentionRuns`, `HistoryRetentionMaxMb` | 0 (keep all) | Database history: how much to keep |
| `SaveRequestBodyToHistory`, `SaveResponseBodyToHistory` | true | Keep request and response bodies in history |
| `MaskSensitiveData` | true | Hide values of columns marked `_NoLog` and secrets |
| `GenerateRowHistory`, `GenerateAggregateHistory` | true, false | History workbook per row / one for the whole run |
| `InternalLoggingEnabled`, `InternalLogErrorsOnly` | –, false | Write the internal log; only warnings and errors in it |
| `HistoryDetail`, `HistorySampleEvery`, `HistorySheets` | `All`, 100, all sheets | How much detail and which sheets history keeps, see [History & logs](history-reports-and-storage.md#choosing-what-is-kept-history-logs) |
| `HistoryLogsInDatabase`, `HistoryDeleteLogFiles`, `HistorySnapshotWorkbook` | true, false, true | Database history: copy logs in, delete the log files. The last one, for every kind of history: keep a copy of the workbook with each run (in `History/_workbooks` when there is no database; the newest 100 versions) |
| `DataEngineBackupFolder` | `backup` | Where a copy of a workbook goes before the Spreadsheet preview saves into it |
| `WorkspaceRoot` | the suite folder | The folder relative paths of steps start from (Files, Baselines, Screens.json …) |
| `InstanceId`, `RunId` | `default`, new | Names for this suite and run in the output (`--instance-id`, `--run-id`) |
| `AgentShare`, `Agents` | empty, this PC | The shared folder of the agents and how a run is shared out, see [Agents](agents.md#settings-file) |
| `Environments` | list | The environment names of the suites |
| `Connections` | – | SQL connection profiles (the older way). A SQL step can carry its own connection string and an encrypted password instead, see [SQL step](step-types.md#sql) |
| `Auth` | – | Authentication profiles, see [Authentication](authentication.md) |
| `Instances` | – | One entry per suite: `Enabled`, own `Auth`, own folders |

> **Tip:** Put secrets in `${NAME}` placeholders, never in the file: `"ConnectionString": "Server=db;Password=${DB_PASSWORD}"`. The value comes from `--set DB_PASSWORD=…` or the environment variable.

## What a run writes

| Where | What |
|---|---|
| `Results/` (a folder per run) | live events (`events_<id>.ndjson`), `junit.xml`, `summary.json`, `report.md`, metrics |
| `History/` | one workbook per testcase and run, and/or the SQLite history database |
| `Logs/` | the internal log of each testcase |
| the paths of your File steps (the sample uses `Artifacts/`) | files File steps wrote |
