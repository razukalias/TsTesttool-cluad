# Re-run

A **re-run** repeats a run so that you can see whether a fix worked, without the random numbers, GUIDs, dates and earlier responses changing underneath you. The runner remembers what the last run generated (per data row) and can hand the same values to the next run.

```flow
#Run 1 | values are generated: <guid>, <randomnumber>, dates, script results, extracted response values
Saved with the run | in the history (workbook or database), per data row and iteration
Re-run | --rerun (all steps) or --rerun-steps {"1":["StepB"]} (only some)
? Which steps reuse old values? | ticked steps and every step before the lowest ticked one in the same testcase
Reuse | those steps get the same generated values and responses as in run 1
Fresh | the steps after them generate new values
#Run 2 | records which run it repeats (--rerun-of)
```

## Three ways to re-run

| Way | Where | What it does |
|---|---|---|
| **Re-run…** | Right-click a testcase, instance or step › **Re-run…** | Opens **Re-run from history** for the selected testcase |
| **Re-run center** | **Tools ▾ › Re-run center…** in the editor's left panel | Collects the failed rows of every instance and re-runs the ones you tick, all at once |
| **Reuse last values** | The box in the editor's run options (and a box per step) | The **next** run only uses the last run's values; the box clears itself when that run starts |

### Re-run from history

A window for one testcase (it does not block the editor):

1. Pick an **earlier run** by date and time (**Load older runs** reads further back).
2. The **failed rows** of that run are listed and ticked; change the ticks (**Tick all**, **Tick none**). Rows of environments you untick at the top are not listed.
3. **Each row has its own steps**, set by your [Re-run rules](#re-run-rules) from the step that failed in *that* row. Click a step chip to cycle it: **not run → old data → fresh data**. A ✕ marks the step that failed. **Steps by the rules** sets every row again from the rules.
4. Press **Re-run**. The new run records which run it repeats. Rows whose steps differ cannot share one run, so they run **one group after another** on the instance (the status line says *group 1 of 2*, …).

```mock
title: Re-run from history — Order
Earlier run: [2026-11-29 14:02:11  40 rows, 3 failed ▾]
[Tick all] [Tick none] [Steps by the rules] [Re-run rules…]   2 of 3 ticked
---
[x] FAILED  D2  iteration 1  qa
  Create · not run    ✕ Check · old data    Cleanup · fresh data
[x] FAILED  D3  iteration 1  qa
  ✕ Create · old data    Check · fresh data    Cleanup · fresh data
---
[Re-run] [Cancel]
```

> **Example:** `D2` failed at `Check`, `D3` failed at `Create`. With the built-in rules `D2` runs `Check` (old data) and `Cleanup` (fresh); `D3` runs all three steps. Click `Create` on `D2` once to run it too with its old data. Because the two rows have different steps, the window starts two runs, one after the other.

## Why the steps before are included

If step 2 compares a value with a random number step 1 sent, step 2 must see the same number again. So when you tick step 2, step 1 reuses its old values too, even if you did not tick it.

> **Example:** Step `Create` sends `<randomnumber:000000>` as an order number; step `Verify` expects it back (`<From_request_Create.orderNo_r>`). `Verify` failed because of a bug in the service. After the fix, tick only `Verify` in **Re-run…**: `Create` is repeated with the **same** order number, `Verify` checks it again.

## The re-run center

The center lists every **failed row** (data ID × environment) of all instances as a card: what failed, where and why, and the row's steps as small chips.

* Each card has a tick for the row. **Tick all shown**, **Untick all shown** and **Untick everything** work on the filtered list; **Read again** re-reads the results.
* By default the step that failed runs again **with its old data**, the steps **after** it run with **fresh data**, and the steps **before** it do not run (their old values are put back for the later steps). Every step chip can be changed by hand: tick it to run it, and choose old or fresh data.
* A ticked row needs at least one ticked step (*Tick at least one step of a ticked row.*).
* **Re-run ticked rows** starts one runner per instance, all at the same time, and compares the result with the state before.
* When the batch ends, **Report ready** gives **Open the HTML report**, **Open the Excel report** and **Open the report folder**.

```mock
title: Re-run center — failed rows of all instances
[Tick all shown] [Untick all shown] [Untick everything] [Read again]
---
[x] Shop · Orders · qa · D7   ✗ Verify: expected CREATED, actual PAID
  ~ Create (old data)    ▸ Verify (old data)    ▸ Close (fresh data)
[ ] Shop · Orders · qa · D9   ✗ Create: HTTP 500
  ~ Create (old data)    ▸ Verify (fresh data)
---
[Re-run ticked rows]
```

## Re-run rules

**Tools ▾ › Re-run rules…** sets the **starting choice** for every failed row, in the Re-run center and in the **Re-run…** window. They are saved **per user** (on this computer) and you can still change every step of every row by hand.

| Rule | Choices | Built-in |
|---|---|---|
| The step that failed | Old data · Fresh data | **Old data** |
| Steps after the failed step | Fresh data · Old data · Do not run | **Fresh data** |
| Steps before the failed step | Do not run (old values put back) · Run with old data · Run with fresh data | **Do not run** |
| A row where the failed step is unknown | Run every step with fresh data · with old data | **Fresh data** |

```mock
title: Re-run rules
The step that failed: [Old data (same values as the failed run) ▾]
Steps after the failed step: [Fresh data ▾]
Steps before the failed step: [Do not run — old values are put back ▾]
A row where the failed step is unknown: [Run every step with fresh data ▾]
---
[Save] [Use the defaults] [Close]
```

> **Example:** Your service creates an order in `Create` and `Verify` fails because of a bug. You want to re-run `Verify` against a brand-new order, so set **The step that failed** to *Fresh data* and **Steps before** to *Run with fresh data*. Now every row re-runs from `Login` with new values. Press **Save**; the next time you open the center its cards use it. **Use the defaults** shows the built-in choices again (press **Save** to keep them).

The command line is not affected: `--rerun-steps` still means exactly what you list.

## From the command line

* `--rerun` reuses the old values of every step; `--rerun false` is the same as not giving it.
* `--rerun-steps '{"1":["Verify"]}'` reuses them for the listed steps of testcase 1 (and the steps before them).
* `--rerun-of <runId>` uses the data of that run instead of the newest one, and the history records the link.
* `--rows-by-environment '{"qa":["D7"],"":["D9"]}'` limits the data rows per environment (`""` is the default environment).

> **Example:** `dotnet LoadTestingTool.dll --instance Shop --testcases 1 --rerun-steps '{"1":["Verify"]}' --rows-by-environment '{"qa":["D7"]}'`

Cells you edited since the run still get new values; only unchanged generated cells are put back.
