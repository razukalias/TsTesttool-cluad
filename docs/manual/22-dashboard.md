# Dashboard

The dashboard shows the instances, lets you choose what to run, and shows a run as it goes and after it ended. Its tabs:

| Tab | What it shows |
|---|---|
| **Overview** | The selected instance and its latest run: counts, live status, failures |
| **Run Summary** | First, whether the selection is ready to run (rows without assertions, rows skipped by `dontrun`, nothing to run), then the results in two columns, **Failed results** and **Passed results**, and a **Status summary** with Passed, Failed, Unexpected errors and Skipped by dontrun; open one to see its environments, testcases, steps, data IDs and error texts |
| **Assertions** | Every check of the run with expected and actual value; filter and **Failed only** |
| **Environments** | The results per environment, side by side, and the rows that differ between environments |
| **Artifacts** | Files the run produced: history workbooks, logs |
| **Bugs** | Failures that carry a `<bug: …>` tag, counted separately from real failures |
| **Action Manual** | (the second tab) The question of each ActionManual step that waits for a person, with **Pass** and **Fail** |

* The **Run** drop-down chooses an earlier run to show in all tabs and in the editor's table (**Show the latest run** goes back).
* **Mock server…**, **History & logs…**, **Compare runs…** and **Storage & cleanup…** open from the editor's left panel too, all in one **Tools ▾** menu. Example: press **Tools ▾**, then **Compare runs…**.
* **Re-run center** collects failed rows of all instances, see [Re-run](rerun.md). It opens from **Tools ▾ › Re-run center…** in the editor's left panel (it is no longer a button of the Artifacts tab). Example: after a nightly run press **Tools ▾**, then **Re-run center…**, tick the failed rows and press the run button.

```mock
title: Dashboard
tabs: *Overview | Action Manual | Run Summary | Assertions | Bugs (0) | Environments | Artifacts
~ Shop · latest run 20261129_1102 · qa
| Testcase | Passed | Failed | Skipped |
| 1 Http | ✓ 12 | 0 | 0 |
| 2 Chaining | ✓ 4 | ✗ 1 | 0 |
| 9 Loops | ✓ 21 | 0 | ⚠ 1 |
```

## Overview
The selected instance and its latest run: counts, live status and failures. **Copy overview** puts the text on the clipboard.

## Action Manual
Each ActionManual step that waits for a person shows its message here with **Pass** and **Fail**; the tab title counts how many wait.

## Run Summary
Whether the selection is ready, the failed and passed results, and the status summary (see the table above).

## Assertions
Every check of the run with its expected and actual value. Filter, or tick **Failed only**.

## Bugs
Failures that carry a `<bug: …>` tag, counted apart from real failures. See [Expected values](expected-values.md).

## Environments
The results per environment side by side, and the rows that differ between them.

## Artifacts
The files the run produced: history workbooks, logs, reports.
