# Running in a pipeline (Azure DevOps, Windows agent)

A sample pipeline is in `ci/azure-pipelines.yml`. Everything below works from any CI system.

## Exit codes
| Code | Meaning |
|---|---|
| 0 | Passed (a known bug counts as passed) |
| 1 | The workbook or settings could not be used (also `--validate-only` with errors) |
| 2 | A test failed or a step had an error (see `--fail-on`) |
| 3 | Cancelled |
| 4 | Stopped by `--timeout-minutes` |

`--fail-on any` (default) fails on any failed test or error · `errors` fails only on runtime errors (connection, script) · `bugs` also fails on known bugs · `new` fails only on steps that did not fail in the previous run (see "Compare with the previous run").

## Reports (written to `Results/Run_<id>/`)
* `junit.xml` – one suite per testcase and environment, one test case per step (loop rounds get their own) with the failure text. Use `PublishTestResults@2`.
* `summary.json` – result, exit code, counts, duration and the failed steps.
* `--junit <file>` and `--summary <file>` write them somewhere else, e.g. into the pipeline's artifact folder.

## Secrets and settings from the pipeline
Write `${NAME}` in `appsettings.json` or in any workbook cell, for example the header cell `Authorization: Bearer ${API_TOKEN}` or a URL `${BASE_URL}/orders`.
The value comes from `--set NAME=value` first, then from the environment variable `NAME`. `${NAME:-default}` uses `default` when neither exists; a missing value without default stops the run before it starts and names the cell.
Every value that was filled in is shown as `***` in the internal log, the reports and the history.

## SQL passwords on a CI machine

A SQL step's saved password is encrypted for one computer and user, so it cannot be read on the CI server. Either open the suite on the CI machine under the CI account once and press **Set password…** on the step, or use a connection profile in `appsettings.json` with `"Password=${DB_PASSWORD}"` and pass the value with `--set DB_PASSWORD=…` (see [SQL step](step-types.md#sql)).

## Check the workbook without running it
`dotnet OmniTestEngine.Runner.dll --validate-only --excel orders.xlsx --junit validation.xml` prints every problem (the same checks as the editor) and exits 1 when there are errors.

## Example
```
dotnet OmniTestEngine.Runner.dll --suite Shop --environments qa --fail-on any --timeout-minutes 30 \
  --results out/Results --junit out/junit.xml --summary out/summary.json \
  --set API_TOKEN=$TOKEN --set BASE_URL=https://qa.example.com
```
Started from another folder, the runner looks for `appsettings.json` next to the program when there is none in the current folder.

## Retry failed rows
`--retry 2` runs the rows that failed again, up to 2 more times (maximum 5). A row that passes on a retry replaces its failed result and is listed as *flaky* in `summary.json`, `report.md` and the console; it does not fail the pipeline. Rows that still fail after the last retry stay failed.

## Compare with the previous run
After every run the newest other `Run_*/summary.json` in the results folder (or the file given with `--compare-with previous/summary.json`) is compared with this run: newly failing steps, fixed steps, new steps and steps that became more than twice as slow (and over 500 ms). The result is in `summary.json` (`comparison`), `report.md` and the console. `--fail-on new` then fails the pipeline only for newly failing steps, so failures that are already known do not block it. Without a previous run, `new` behaves like `any`. On an agent that starts empty, download the previous `summary.json` artifact and pass it with `--compare-with`.

## Text report
`report.md` in `Results/Run_<id>/` (or `--text <file>`): result, counts, flaky rows, comparison and every failed step with expected and actual values. On Azure DevOps (`TF_BUILD` is set) it is attached to the run page automatically.

## Webhook
`--notify-url '${TEAMS_WEBHOOK}'` posts the result when the run ends (the URL is filled in like any `${NAME}` and never printed). `--notify-format json` (default) sends `summary.json`; `--notify-format text` sends `{"text": "<report.md>"}` which Slack and Teams incoming webhooks show as a message. `--notify-on failure` posts only when the exit code is not 0. A webhook that cannot be reached is a warning and does not change the exit code.
