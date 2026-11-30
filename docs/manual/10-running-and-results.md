# Running and results

## Running

* The ▶ button on an instance, testcase or step runs that part. Running a loop also runs the steps inside it.
* While a testcase or step runs, only that one shows as running, with its own ⏹ to stop the run. The rest of the tree looks as usual. Pressing ▶ on anything else shows a warning that names what is running, because one instance runs one thing at a time and the workbook is locked for edits until it finishes.
* **Run ticked** runs the data rows you ticked; **Run shown** runs the rows the filters show.
* Rows can run **sequentially** or in **parallel**; environments can run in parallel too (the tree's Environments tab).
* **Reuse last values** takes the values a step saw in the last run instead of calling it again, so you can test a later step alone.
* ⏹ stops a run. Running asynchronous steps are cancelled too.
* A run reads the **saved** workbook. With unsaved changes it refuses and says so.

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
* **Tools ▾ › Refresh results** (in the editor's left panel) re-reads the latest run of every instance (the editor does this by itself every few seconds while a run writes, except for very large runs).
* The **Run** drop-down above the grid shows an earlier run instead of the latest. The dashboard follows the same choice.
* The **dashboard** shows overview, per-request details, assertions and environments.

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
