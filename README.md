# OmniTestEngine

An Excel-driven API test and load tool. A workbook describes the steps (`config`), the input data (`request`) and the
expected results (`response`); the runner executes it and writes results; an Avalonia desktop app manages suites,
runs them and — new in this copy — **edits the workbook directly in a data editor**.

The code keeps its earlier names (`LoadTestingTool.sln`, namespaces, project folders); the programs are `OmniTestEngine` (editor) and `OmniTestEngine.Runner`.

Derived from [TSLoadTestingTool](https://github.com/razukalias/TSLoadTestingTool), which is kept unchanged.

## Layout

| Path | What it is |
|---|---|
| `src/LoadTestingTool` | The runner (.NET 10): reads the workbook (ClosedXML), executes HTTP / GraphQL / CaseQL / SQL / File / Script / manual steps, writes history, NDJSON events and metrics |
| `src/LoadTestingTool.UI` | The Avalonia 11 app: dashboard (suites, run selection, live status) and the data editor |
| `Suites/` | Sample suites (workbook + templates) |
| `samples/` | More small sample setups |
| `tests/UiTests` | Headless Avalonia and view-model tests for the data editor |
| `tests/WorkbookEditTests` | Tests for the workbook edit layer (`Editing/`) |
| `tests/LiveConnectionTests` | The WebSocket step against a real ASP.NET Core SignalR hub |
| `docs/` | Reports and background notes carried over from the original |

## Build and test

```
dotnet build LoadTestingTool.sln
dotnet test
```

## Workbook model

- `config`: one row per step — `testcaseindex`, `testcase`, `stepname`, `steptype`, `stage`, `templetsource`, `targetUrl`, `verb`, `header_*`, …
- `request`: one row per data ID; columns are `StepName.variable` and fill `_variable_` placeholders in the step's template.
- `response`: the same data IDs; columns are `{verb}StepName.path` and hold the expected values (`eq`, `contains`, `regex`, `exists`, `size`, …).

## The data editor

The app starts in this editor (the old dashboard window is gone from the UI; it only remains as a hidden host for the run engine). Running tests, results and history work from the editor itself. Every suite is a parent node with its testcases beneath it.

- **Edit:** a grid of request and expected-value columns per testcase; add, duplicate, remove rows; add columns; edit steps on the Steps tab; Excel-style copy/paste, fill down, find & replace; undo/redo.
- **Safe saving:** backup before every save, atomic replace, detection of changes made elsewhere, validation that mirrors what the runner requires. Rows never move, so absolute-row references in formulas stay valid.
- **Results:** PASS/FAIL per row from the latest run (auto-refreshing), failed-rows-only filter, the failures behind a row.
- **Preview request:** the URL, headers and body a step would send for the selected row, with values filled in. Selecting a failure opens it on the failing step.
- **Run from the editor:** selected row, this testcase, chosen testcases or the whole suite; testcases one after another or at the same time; rows parallel or sequential. Selection is passed for that run only.
- **CSV:** import into / export from the selected testcase (columns matched by title; existing Data IDs updated, new ones added).
- **Lazy loading:** optionally read a suite's workbook only when it is opened.

## Running

### Build into one folder (UI, Runner, Suites)

```powershell
.\publish.ps1                       # -> publish\UI, publish\Runner, publish\Suites, publish\appsettings.json
.\publish.ps1 -WithSampleSuites     # also copy the repo's sample suites (never over existing ones)
.\publish.ps1 -Output D:\OmniTestEngine   # another folder
.\publish.ps1 -SelfContained        # bundle the .NET runtime
```

Run it again after changes: `UI` and `Runner` are replaced, `Suites` and `appsettings.json` are kept. Start with `publish\Start.cmd`.

The dashboard starts the runner for you. Directly:

```
dotnet bin/Debug/net10.0/OmniTestEngine.Runner.dll --config <settings.json> --suite <name> --testcases 1,2 --rows-execution-mode sequential
```

Other flags: `--steps`, `--environments`, `--dataids testcase:id1,id2`, `--scenarios-parallel true|false`.

## Attribution

Parts of this repository were written with Claude (Anthropic); see the commit trailers.
