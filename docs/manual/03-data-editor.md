# Data editor

The editor opens the workbook of an instance as a tree, a grid and a step form. It writes back to the same Excel workbook, so you can still open it in Excel.

## What it looks like

```mock
title: Data editor — Shop
left:
▾ Shop   ✓
  ▾ 1 Http
    ▸ GetOrder   ✓ 2✓
    ▸ CreateOrder   ✗ 1✓ 1✗
  ▾ 9 Loops
    ▸ Count   ✓ 2✓ (2)
    ▸ Check   T
    ▸ Else   F
[Tools ▾]  opens: History & logs… · Compare runs… · Mock server… · Storage & cleanup… · Re-run center… · Re-run rules… · Refresh results · Theme: Dark / Light / Light grey
right:
tabs: *Table | Steps | Preview
[x] Show every column  [ ] Failed rows only  (Cell values: H1 & H2)
| dataid | Result | GetOrder.orderid | {eq}GetOrder.status |
| H1 | ✓ PASS | O1 | ✓ CREATED |
| H2 | ✗ FAIL | O2 | ✗ PAID |
[↶ Undo] [↷ Redo] [Save]
```

## The tree

Instances › testcases › steps. Click a testcase to see its data rows in the grid; click a step to see its form.

* A **status icon** and counts appear next to each step after a run (passed, failed, skipped).
* Loop steps show **(n)**, the round they are in or ended on; an If step shows **T** or **F**: the condition was true or false.
* A step that runs in the background shows `⇉ async`.
* Right-click for the menu of the item: rename, duplicate, delete, copy to instance, run only this.
* **＋** next to a testcase adds a step; the **▲ ▼** buttons move it.

## The grid

One row per data ID. The first columns are the request values (what each step sends), then the expected values (what each step should return).

* Click a cell and type. Typing in one cell is one Undo step.
* **＋ Rows…** adds rows, **＋ Columns…** adds columns; the row menu duplicates, removes or clears values.
* **Show every column** (a tick above the grid) shows all columns of all testcases instead of the ones of the selected testcase. It is on by default.
* Filters above the grid: type in **Cell values** (`value1 & value2` finds rows holding either), add a column filter, or tick **Failed rows only**, **Failed cells only**, **Passed rows only**, **Missing columns only**.
* **Find & replace** works on the whole sheet or only on the selection, optionally whole cell only and match case.
* A **Data ID** or **step name** is taken when you leave the cell, because it renames the row's or the step's columns.

> **Tip:** Press Ctrl+Space in a cell to see suggestions (variables, functions, verbs).

## The step form

```mock
title: Step form · OrderRow (SQL)
tabs: *Config | Template
~ STEP SETTINGS
~ Name: OrderRow        Type: SQL ⓘ      Inside (parent): Top level
~ Stage: Test    [x] Enabled    [ ] Run asynchronously    [x] Stop on failure
~ Template: orders.sql  [Browse…] [New…]
~ Timeout (s): 30      Wait before (ms or message): [ƒx] [▾]
~ Response check: Strict: every response field must have an expected column  ▾
~ SAVE VALUES AS VARIABLES   [＋ Add output variable]
~ STEP CONFIG   *Guided | Text
~ SQL SETTINGS   Database: SqlServer   Connection string: Server=db1;…Password={password};…
~ Password: •••••••• saved (encrypted for this computer and user)   [Change password…] [Remove]
[Data columns of this step →]
```

Selecting a step shows the settings of its type: URL, verb, template, expected status, timeout, **Stop on failure**, **Run asynchronously**, and the type's own Step config. The small **?** or ⓘ next to a step type explains the fields and gives a working example of the config. See [Step types](step-types.md).

* **Edit template…** opens the request body in the [template editor](template-editor.md).
* **Stop on failure** is ticked by default. A failed step then stops the row; for an ActionManual step this also holds when the person presses Fail or the time runs out. Untick it to carry on.

## Undo, redo, save

* **↶ Undo** and **↷ Redo** go through your changes; the tooltip names the change.
* **Save** writes the workbook (a backup is kept; **Backups…** lists them).
* If the workbook changed on disk while you edit, you can **Reload** (lose your edits) or **Overwrite with my edits**.

## Results in the grid

After a run each cell is marked: green passed, red failed, yellow warning. The table re-reads the latest run by itself every few seconds while a run writes; **Tools ▾ › Refresh results** does it at once (needed only for very large runs). It re-reads the latest run (see [Running and results](running-and-results.md)). **Failed columns only** hides the columns without a failure.

## Importing

The import window (**Import from Excel or CSV**) reads a file, shows a preview, and lets you tick the rows and columns to take in. The rows below the file's header row become data rows.

## Copying between instances

Right-click a testcase or step › **Copy to instance**. A testcase copies with its steps, data columns and data rows. A step copies **With values** or **Empty**, see [Instances](instances.md).
