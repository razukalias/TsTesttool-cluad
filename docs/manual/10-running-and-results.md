# Running and results

## Running

* The ▶ button on a suite, testcase or step runs that part. Running a loop also runs the steps inside it.
* While a testcase or step runs, only that one shows as running, with its own ⏹ to stop the run. The rest of the tree looks as usual. Pressing ▶ on anything else shows a warning that names what is running, because one suite runs one thing at a time and the workbook is locked for edits until it finishes.
* **Run ticked** runs the data rows you ticked; **Run shown** runs the rows the filters show.
* Rows can run **sequentially** or in **parallel**; environments can run in parallel too (the tree's Environments tab).
* **Reuse last values** takes the values a step saw in the last run instead of calling it again, so you can test a later step alone.
* ⏹ stops a run. Running asynchronous steps are cancelled too. No new step or loop round starts after Stop (whatever **Stop on failure** says). A Browser step closes its browser at once, so the action it was waiting on ends right away instead of running until its time limit (Slow motion included); it shows **Stopped by the user during action "…"**, without a screenshot. The runner then still writes the results and history of what ran, which can take a moment for a large run.
* A run reads the **saved** workbook. With unsaved changes it refuses and says so.

## Run safety

Before a run starts, the **run check** looks at what the run will start and at this PC (cores, memory, how much is free):

| Steps | What they ask of the PC | How they run |
|---|---|---|
| Desktop on this PC | the mouse and keyboard | **one row at a time**: the other rows wait their turn, their other steps run in parallel |
| Browser with **Step through** (yes, asserts only) | you, pressing Next | **one row at a time**, the same way |
| Browser, Window = visible | a window each | **4 windows at a time** (`BrowserWindowLimit`); the next row's window opens when one finishes |
| Browser headless (lite browser) | about 250 (80) MB and half a core a row | as many rows as the PC can take |
| HTTP, SQL, File, Call, Poll, Mail, WebSocket, FileServer, Queue, manual | very little | never held back |

A waiting step's time is not part of its result time or its time limit.

**Safe rows.** The run check works out how many rows of the heaviest step fit: the free memory minus a quarter of all memory, divided by the memory a row needs, and no more rows than the cores can carry. After each run with browsers, the runner measures what a row really used on this PC and the next check uses that (kept in `%LOCALAPPDATA%\TSLoadTestingTool\pc-profile.json`).

**The setting** (dashboard Config tab › **Run safety**, for this PC):

| Setting | Before a run |
|---|---|
| **Ask before a heavy run** (default) | When the run wants more rows than are safe, or more than 4 browser windows, a question opens: **Use N rows at a time** (recommended) or **Keep all anyway**; for windows **Up to 4 at a time** (recommended), **Run headless** (this run only), **Run the rows one by one** or **Open all**. **Cancel** starts nothing. Tick **From now on pick the recommended choice** and it is Automatic from then on. |
| **Automatic** | The safe choice is made without asking. The Overview's Run issues say so (`Run safety: 12 row(s) at a time instead of 40 …`). |
| **Off** | No row limit, no guard and no window limit. Desktop and Step through still take turns (they cannot share the screen). |

The runner alone (command line, scheduled runs, `RunSafety` in the settings file) has no one to ask, so Ask works as Automatic there; see `--safety`, `--safe-rows`, `--window-limit` and `--browser-window` in [Runner and CLI](runner-and-cli.md).

**The run guard.** While a run goes on, the PC is measured every second. When free memory drops below 10 %, or the processors are busy above 95 % for 5 seconds, no new row starts until there is room again; the rows already running go on, and one row can always run. The first pause shows as a warning in Run issues, because response times measured then may show this PC's load and not the server's.

## Seeing results

```mock
title: Data editor — a run in progress
left:
▾ Shop   ⚠ running
  ▾ 9 Loops
    ▸ Count   ✓ 3✓ (3)
    ▸ Check   T
    ▸ Each   ✓ 2✓ (2)
right:
[x] Failed cells only  Run: (Showing run from 11:02, not the latest.)  [Show the latest run]
| dataid | Result | Count | Check |
| L1 | ✓ PASS | ✓ (3) | ✓ T |
| L2 | ✗ FAIL | ✗ (2) | ✗ F |
```

* **The marks next to a step in the tree:** first the icon of the worst result (✓ passed, ✗ assertion failed, ⚠ validation error, ◆ variable error, ‼ unexpected error), then the counts, then for a loop the round. `5✓ 1✗` means 5 passed and 1 failed. A count is one executed request, so it is rows × environments × loop rounds, not the number of data rows. With one result only the icon shows.
* **After a rerun the old results stay.** A run of only some rows, or of one environment, shows its own results and keeps the earlier results of everything it did not run, in the tree and in the table. Example: run `qa` and `staging` for rows D1 to D3 (`CreateOrder` shows `✓ 6✓`), then rerun only D2 in `qa` and it fails: the step now shows `✗ 5✓ 1✗`, the five others are the first run's results. Pick the earlier run in the **Run** drop-down to see exactly what it showed.
* The **Result** column, the cell colours and the status icons next to steps in the tree follow the run while it goes on. Loop steps show **(n)**, the round; If steps show **T** or **F**.
* **Tools ▾ › Refresh results** (in the editor's left panel) re-reads the latest run of every suite (the editor does this by itself every few seconds while a run writes, except for very large runs).
* The **Run** drop-down above the grid shows an earlier run instead of the latest. The dashboard follows the same choice.
* **＋ New run** (beside the Run drop-down) hides the results of this suite, as if it never ran: the Result column shows `—`, and the marks in the tree and the Overview are empty. Nothing is deleted. The drop-down says **New run (empty)** until you run; that run gets the date and time of now. Rows you do not run stay `—`, and later runs of other rows add to it, but never results from before **＋ New run**. It stays empty when you close and open the tool. Example: 50 rows have old results; press **＋ New run** and run 3 rows: 3 results, 47 times `—`. To go back before you run, choose an earlier run in the drop-down. After you ran, choosing an earlier run only shows it.
* The **dashboard** shows overview, per-request details, assertions and environments.

## The workbook has changed since a run

You run a test, change the workbook, and look at the old run again. The results are the old ones, but the data beside them is the data of today: a step can show ✗ although its value is right now. The tool says so:

```
⚠ The workbook has changed since this run (30 Dec 14:02): 2 cells · 1 new or changed column · 1 new row
   [What changed?]  [Show as it was]  [▴]
```

* **What changed?** lists every change: `D2 · {eq}total: 350 → 300`, new and removed rows and columns, and steps that were added, removed or set up in another way. Values of columns with a password, secret or token in their name are hidden.
* **✎** marks a cell that is not what it was in the run; point at it for both values. **＋** marks a value in a column that the run did not have. A row that was added later says **— not in this run**.
* **Show as it was** shows the workbook of that run with its results, only to look at. **Back to today's workbook** ends it.
* **▴** makes the line a small label beside the **Run** list (`⚠ 5 changes ▾`); click the label to open it again. It stays the way you left it.
* A **⚠** behind a run in the **Run** list: that run used another version of the workbook.

With the latest run there is no line, only the marks: they show what you changed since the result beside it. The old result itself never changes; only a new run gives a new one.

Colours, column widths, the order of rows and a column without values do not count. A renamed column or Data ID is shown as one removed and one new. Changes in template files are not seen. For this every run keeps a copy of the workbook (the same workbook is stored once), so a run from before 31 December 2026 says that its workbook was not kept.

## Stop on failure

Every step has **Stop on failure**, ticked by default. When a step fails:

| Stop on failure | What happens |
|---|---|
| ticked | The row stops. In a loop, the loop's **On failure** setting then decides how the loop ends |
| unticked | The row carries on with the next step (or the next loop round) |

This holds for every step type, ActionManual included: a person pressing **Fail**, or the manual timeout running out, stops the row only when **Stop on failure** is ticked.

## Manual steps

An ActionManual step shows its message in the **Action Manual** tab of the Overview. Press **Pass** or **Fail** (and add a comment). In a loop, each round asks again.

## Mock server

Runs against the offline templates need the mock server running first, see [Mock server](mock-server.md).
