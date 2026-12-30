# Suites

A **suite** is one folder with one test setup: the workbook (`Workbook.xlsx`) and the folders next to it. The tree on the left of the editor lists your suites; each holds testcases, and each testcase holds steps.

## Creating a suite

```mock
title: New suite
(Suite name: Shop)
~ Creates Suites\Shop
(First testcase: Login)
~ Steps: 1 Browser1 · Start address https://site/case · [x] record after   2 Request1 · GET · URL https://api/cases
~ Step types: HTTP / REST, GraphQL, SOAP (WCF), WebSocket / SignalR, Browser · SQL, File, SFTP / FTP / shared folder, Message queue, Desktop app, Program / PowerShell, Mail · If, While, For, For each, Poll, Call testcase, Transaction · Script, Manual check
[Cancel] [Create]
```

Press **＋** above the tree.

* **Suite name:** for example `Shop`; the folder gets this name (the line under the box shows it) and the workbook in it is `Workbook.xlsx`. A name that is taken is refused.
* **First testcase:** its name, for example `Login`.
* **Steps:** press a step type below the list to add a step of that type (hover a type for what it is for). Each step gets a suggested name you can change (`Browser1`, `Request1`, `Sql1`…), and ↑ ↓ ✕ to order or remove it. Some types have one quick field: the **URL** of an HTTP, SOAP, GraphQL or CaseQL step (needed: such a step cannot run without it; HTTP also gets its method), the **Start address** of a Browser step, the **Connection string** of a SQL step, the **Program to start** of a Desktop step. Everything else is set in the editor afterwards.
* **record after** (Browser and Desktop steps): the recorder opens on that step right after the suite is made (with the start address already in the script).

**Create** makes the folders (Templates, Queries, Scripts, Inputs, Artifacts, History, Logs, Results) and the workbook with this testcase and its steps, **one data row `R1`** and only the **Data ID** column: no example columns. REQUEST and EXPECTED columns come when you bind a recorded field to a column, add a check or press **+ column**. A Browser step with a start address gets the script `Templates/<step>.csx` that opens it; a Desktop step one that starts the program; an HTTP step the empty body `Templates/empty.json`.

**More testcases and steps:** the **＋** beside a suite opens **New testcase** (a name and its steps, the same way), the **＋** beside a testcase opens **Add step** (one step type, its name and quick field). Right-click on a step still offers *Add step ▸ type* after it or inside a control step.

## Example suites

```mock
title: Example suites
tabs: *By step type | Complete examples
[x] Poll   [x] Mail   [ ] SQL   [ ] Browser   [ ] Transaction …
~ Contains: 2 testcases, 5 steps, 4 data rows
~ Needs: a mock server (included)
(Suite name: examples)
[x] Start its mock server
[Close] [Add example]
```

**Tools ▾ › Example suites…** adds working examples to the tree. An example is a normal suite: run it, change it, copy from it or delete it. It runs on this PC without internet.

* **By step type:** tick one or more step types (**Tick all** takes all 18). They come together in **one** suite: a testcase per type (three for Call testcase) with a few steps and two data rows, and a note on every step that says what it shows.
* **Complete examples:** *Practice website for recording* (see below), *Tour* (step types working together, see below), *Shared browser* (a web page, a REST call, the same page again) and *Hybrid smart scenarios* (seven load cases; some rows **fail on purpose**, see [Local AI](local-ai.md)).
* **Browser** and the complete examples except Tour need Chrome. **Desktop app** needs Windows: it drives a small practice window of this program (`OmniTestEngine --practice-window`; you can also open it yourself to practise recording). **Manual check** waits until you press Pass or Fail, so it runs last.

**The mock server of an example.** Examples that call a server bring their own (`MockServer.json` in the suite folder), each on a free port, so several can run at the same time. **Start its mock server** starts it right away; it runs until you close the program. When you run the suite later and the server is not running, the program asks: **Start it and run**, **Run without it** or **Cancel**. Tick **From now on start it without asking** to skip the question. This works for any suite with a `MockServer.json` that its steps call. A run from the command line does not start it; use `--serve` ([Runner and CLI](runner-and-cli.md)).

**From a step:** the link **Open example** beside STEP SETTINGS in the step form opens this window with the type of that step ticked.

### The practice website

**Complete examples › Practice website for recording** adds a suite with a whole website to try the recorder on (`/testsite` on its own mock server): form fields, frames, popups, a sign-in (demo / demo), late elements, a table and a **Case card** with a disabled case number and a small window that uploads several files.

* **FillInForm** and **AttachFiles** are finished recordings that pass. Press **Edit recording** on their step to see the actions; AttachFiles shows a check on a disabled field, a popup and an upload of several files (`a.txt|b.txt` in one cell).
* **YourTurn** only opens the start page. Press **Edit recording** and record what you like. Nothing you type or upload there leaves this PC.

### What the Tour contains

| Testcase | Shows |
|---|---|
| 1 Http | GET and POST, request data, a body template, expected status and values, counting list items |
| 2 Chaining | Keeping a value of one response (`outputs`) and using it in the next step |
| 3 Wcf | A SOAP call, SOAPAction, a SOAP fault as an expected result |
| 4 GraphQl | A query file, variables, one `/graphql` path answering by operation |
| 5 Sql | The SQLite sample database, parameters, outputs, a database value used in an HTTP call |
| 6 File | Write, Append, Read, Json path, **Info** (file properties), Read a CSV as rows, Write an Excel file |
| 7 Script | A C# script whose returned object is the response |
| 8 If | The then and else branch |
| 9 Loops | For, ForEach over a response list and over a **data file** (`people.csv`), While |
| 10 Manual | ActionManual with a message (disabled, so unattended runs do not stop) |

Row H2 of testcase 1 also shows several accepted values in one cell (`PAID {or} CREATED`), see [OR and AND](or-and.md).

## Run settings: how many rows, how often, how fast

Every suite runs its data rows with the same few settings. Set them in the Data editor with **✎** next to the suite (the **✎** at the top sets them for all suites; an empty box means "use the setting of all suites", shown in grey). The Config tab of the dashboard shows the same values.

The popup is a small settings page: its title and a summary line (environments, rows) on top, a menu on the left (**Environments**, **Rows**, **Debug**, **Agents**, **Load**, **Git**) and the settings of the chosen one on the right.

| In the ✎ popup | Settings file key | Default | What it does |
|---|---|---|---|
| Rows run | `RowsExecutionMode` | `parallel` | `parallel`: several data rows (and iterations) run at the same time. `sequential`: one after another, in workbook order. |
| Max parallel rows | `MaxParallelRows` | 100 | How many rows run at the same time (1–100), in parallel mode only. It counts row runs, so 10 rows × 3 iterations with 5 here keeps 5 busy at a time. With agents it counts per agent. |
| Iterations | `Iterations` | 1 | How many times every chosen row runs. It adds work, not speed. Each iteration is its own result (and its own history), and random values are made again. |
| Row start interval (ms) | `ParallelRowStartIntervalMs` | 0 | Parallel only: the second row starts this long after the first, the third twice as long … so a load test ramps up instead of hitting the server all at once. |
| Iteration interval (ms) | `IterationIntervalMs` | 0 | Sequential only: a pause between the iterations of a row. |
| Testcase order (dashboard Config tab) | `RunEnvironmentsParallel` | false | With several environments: run them one after another (default) or at the same time. |
| Run safety (dashboard Config tab, this PC) | `RunSafety` (runner) | ask (app), auto (runner) | How the run is kept within what this PC can take; see [Running and results](running-and-results.md#run-safety). |
| – | `BrowserWindowLimit` | 4 | Visible browser windows working at the same time (0 = no limit). |

**Load profile (✎ › Load tab).** How a load test runs over time:

| In the Load tab | Settings file key | What it does |
|---|---|---|
| Ramp-up (seconds) | `RampUpSeconds` | The parallel rows start spread over this time instead of all at once: with 50 rows and 100 s, one more starts every 2 seconds. Replaces the row start interval. |
| Pacing (seconds) | `PacingSeconds` | One iteration of a row takes at least this long; the rest is waited. A user then does a fixed number of rounds per hour, however fast the system answers. |
| Run for (minutes) | `RunForMinutes` | The rows start new iterations until the time is up (Iterations, when above 1, is the most). For a soak or a timed load test. |
| Requests per second | `TargetRequestsPerSecond` | At most this many HTTP requests per second, all HTTP, WCF, GraphQL and WebFlow steps together, per testcase and environment. |

**Which rows, steps and environments.** The run buttons run what is chosen in the editor (a testcase, some rows, one step). The settings file keeps the last choice for a run without the UI: `TestcaseSelection` (`0` = all, or `1,3-5`), `StepSelection` (which steps, written by the editor), `EnvironmentSelection` (environment names) and `DataIdSelection` (`1:A1,A2;2:D1`: only these data rows). The dashboard shows them as *Testcases*, *Test steps*, *Environments* and *Data IDs*. `PromptForTestcaseSelection` = true makes the command-line runner ask which testcases to run when none are given.

**Memory and files of a big run.**

* **Spool completed rows to disk (NDJSON)** (`SpoolResultsToDisk`, on by default): each finished row is written to a file in the run's folder and let go from memory, so a run with many thousands of rows does not fill the memory. Turn it off only for small runs where you want everything kept in memory.
* **Generate technical Results artifacts** (`GenerateResults`, on): writes the Results folder of each run (live events, `summary.json`, `junit.xml`, metrics). Off: history and the live dashboard still work, but there are no run folders for CI tools.
* **Record action pictures** and **Action pictures…**: see [Action pictures](step-types.md#browser) (debugging hidden Browser and Desktop steps).
* **Authentication…** and **Pipeline help** open the suite's sign-in profiles and the CI/CD instructions.

> **Older settings files** may still use `ExecutionMode` (now `RowsExecutionMode`), `MaxConcurrentRows` (now `MaxParallelRows`), `ThreadIntervalMs` (now `ParallelRowStartIntervalMs`) and `Threads`. They are read and moved to the new names. `Threads` no longer changes anything (Max parallel rows does that job); it only appears in log file names (`_T1_`).

## The folders

| Folder | What goes there |
|---|---|
| `Templates` | Request bodies (`order.json`, `get-order.xml`, …) |
| `Files` | Data files for File and ForEach steps (CSV, Excel, JSON, the sample database) |
| `Inputs`, `Artifacts` | Files the runner reads and writes |
| `History`, `Logs`, `Results` | What runs leave behind |

## Tidy up names and folders

```mock
title: Tidy up names and folders
[x] Give every workbook the same name: (Workbook.xlsx)
[x] Take DataEngine_ off the folder names
[x] Rename the folder Instances to Suites
[x] Delete empty run folders in Logs, History and Results
~ 2 workbooks to rename · 1 suite folder to rename · Instances becomes Suites · 14 empty run folders to delete.
[x] DataEngine_Shop\DataEngine.xlsx  →  Shop\Workbook.xlsx
[x] Orders\Orders.xlsx  →  Orders\Workbook.xlsx
[Undo the last tidy-up] [Close] [Tidy up]
```

Earlier versions called a suite an *instance*: `Instances\DataEngine_Shop\DataEngine.xlsx`. Those names keep working. **Tools ▾ › Tidy up names and folders…** changes them for every suite at once.

* **Nothing changes until you press Tidy up.** The list shows each suite before and after; untick one to leave it as it is. When a folder has several Excel files, choose the one that is its workbook.
* **What moves along:** results, history and logs (they are in the suite folder), the suite's settings in `appsettings.json`, its backups, and what the editor remembers per workbook (hidden sheets, import choices). A backup of each workbook is made first.
* **What is left alone:** a workbook that is open in Excel, and a folder whose new name is already taken. The window says which and why. Save open changes and stop runs first.
* **Empty run folders** are folders under `Logs`, `History` and `Results` with no file in them at any depth. A folder that has a file is never deleted.
* **Undo the last tidy-up** puts the names back (deleted empty folders stay deleted).
* **Names an old folder:** when a workbook or a template mentions a folder that gets another name, the window lists it. Change those by hand, and also scripts of your own that use the old paths. The runner still accepts `--instance DataEngine_Shop`.

## Working with suites in the tree

Right-click a suite for its menu:

* **Rename** renames the suite folder and the file.
* **Delete** removes it permanently (you are asked first).
* **Duplicate** (the ⧉ button) copies workbook, templates and files, but not results or logs.
* ⟳ **Refresh suites** picks up suite folders added or removed outside the editor.
* **Filter**: type in the filter box above the tree. `&` between words means *any* of them, so `shop & demo` shows suites, testcases or steps matching either.
* **⊞ / ⊟** expands or collapses everything at once.

A step can be copied to a testcase of another suite: right-click the step › **Copy to suite** › suite › testcase, then choose click the testcase to copy the step with its values (the data goes to rows with the same data ID), or use **Without values** › testcase to copy the columns only.
