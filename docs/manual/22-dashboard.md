# Dashboard

The dashboard shows the instances, lets you choose what to run, and shows a run as it goes and after it ended. Its tabs:

| Tab | What it shows |
|---|---|
| **Overview** | The selected instance and its latest run: counts, live status, failures |
| **Run Summary** | A preview of what the current selection would run (the plan): testcases, steps, environments, rows. It shows what `dontrun` skips |
| **Assertions** | Every check of the run with expected and actual value; filter and **Failed only** |
| **Environments** | The results per environment, side by side, and the rows that differ between environments |
| **Artifacts** | Files the run produced: history workbooks, logs |
| **Bugs** | Failures that carry a `<bug: …>` tag, counted separately from real failures |
| **Action Manual** | The question of each ActionManual step that waits for a person, with **Pass** and **Fail** |

* The **Run** drop-down chooses an earlier run to show in all tabs and in the editor's table (**Show the latest run** goes back).
* **Mock server…**, **History & logs…**, **Compare runs…** and **Storage & cleanup…** open from the editor's left panel too.
* **Re-run center** collects failed rows of all instances, see [Re-run](rerun.md).

```mock
title: Dashboard
tabs: *Overview | Run Summary | Assertions | Environments | Artifacts | Bugs (0) | Action Manual
~ Shop · latest run 20261129_1102 · qa
| Testcase | Passed | Failed | Skipped |
| 1 Http | ✓ 12 | 0 | 0 |
| 2 Chaining | ✓ 4 | ✗ 1 | 0 |
| 9 Loops | ✓ 21 | 0 | ⚠ 1 |
```
