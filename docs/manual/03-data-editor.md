# Data editor

The editor opens the workbook of a suite as a tree, a grid and a step form. It writes back to the same Excel workbook, so you can still open it in Excel.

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
[Tools ▾]  opens: History & logs… · Compare runs… · Mock server… · Example suites… · Tidy up names and folders… · Storage & cleanup… · Re-run center… · Re-run rules… · Refresh results · Theme: Dark / Light / Light grey
right:
tabs: *Table | Steps | Preview
[x] Show every column  [ ] Failed rows only  (Cell values: H1 & H2)
| dataid | Result | GetOrder.orderid | {eq}GetOrder.status |
| H1 | ✓ PASS | O1 | ✓ CREATED |
| H2 | ✗ FAIL | O2 | ✗ PAID |
[↶ Undo] [↷ Redo] [Save]
```

## The tree

Suites › testcases › steps. Click a testcase to see its data rows in the grid; click a step to see its form.

* A **status icon** and counts appear next to each step after a run (passed, failed, skipped).
* Loop steps show **(n)**, the round they are in or ended on; an If step shows **T** or **F**: the condition was true or false.
* A step that runs in the background shows `⇉ async`.
* A step with [notes](data-editor.md#step-notes) shows 📝.
* Right-click for the menu of the item: rename, duplicate, delete, copy to suite, run only this.
* **＋** next to a testcase adds a step; the **▲ ▼** buttons move it.

## The grid

One row per data ID. The first columns are the request values (what each step sends), then the expected values (what each step should return).

* Click a cell and type. Typing in one cell is one Undo step.
* The line above the grid holds what changes the table: **+ Row** (an empty row at the end), **+ Column** (a request or expected-value column for a step), **Import… / Export ▶** and **Find & replace**. The row menu (right-click) adds several rows, inserts above or below, duplicates, removes or clears values.
* **Only the data is shown.** The workbook's other sheets (config, README and any of your own) are not tabs by default: the steps are edited in the tree and the step form. To see them, tick **Show the workbook's sheets** in the settings menu; the tabs, the sheet list **▾** and **＋** (add a sheet) appear above the grid. Hiding them changes only the view: the workbook keeps every sheet.
* **Show every column** (a tick above the grid) shows all columns of all testcases instead of the ones of the selected testcase. It is on by default.
* Filters above the grid: type in **Cell values** (`value1 & value2` finds rows holding either), add a column filter, or tick **Failed rows only**, **Failed cells only**, **Passed rows only**, **Missing columns only**.
* The title bar holds **Row contains…** (rows with a cell holding the text) and **Filters ▾**: a popup with the column filters by **header** and by **cell value**, and **Only these rows** (`1,2,5-9`). The button counts the filters that are on, for example **Filters (2) ▾**. Undo, Redo, Reload, Backups and **Save** sit on the title line, next to the saved/unsaved mark.
* **Find & replace** (above the grid) works on the whole sheet or only on the selection, optionally whole cell only and match case.
* A **Data ID** or **step name** is taken when you leave the cell, because it renames the row's or the step's columns.

> **Tip:** Press Ctrl+Space in a cell to see suggestions (variables, functions, verbs).

## Four ways to see a testcase

Right-click a testcase › **View mode**, or the view box above the grid, switches how its rows are shown. All four edit the same workbook, and Undo works in all of them.

The view is chosen with the **view droplist** at the top left of the editor: **▦ Table view · ⚙ Config edit mode · ☰ Record view · { } JSON view**. A testcase opens in Table view; change that with **Default view** in the settings menu (Table view, Config edit mode, Record view, JSON view, or Last used, which opens in the view you left). Switching with the droplist changes only what is shown, not the setting.

| View | Best for |
|---|---|
| **▦ Table view** | The grid: many rows at once, filters, copy and paste |
| **⚙ Config edit mode** | The steps of the testcase as forms, one under the other (the ⚙ next to a step in the tree opens this with only that step in view) |
| **☰ Record view** | One data row at a time, one line per column, easy to read and to fill |
| **{ } JSON view** | The response fields of a step as a tree, with what every row expects and what the run got |

**Record view.** A bar on top has one button per row shown in Table view (its position and Data ID; a failed row is red); ← and → move to the previous and next row. Every column is a line: its name on the left, the value as coloured chips on the right (text, a variable, a reference, a function, an If), with a **＋** menu after the last chip to add a part, and the raw text with an example below. Two buttons help with whole rows:

* **Choose steps ▾** on the `dontrun` line: tick the steps this row skips instead of typing their names.
* **Copy to rows ▾**: writes this value into the same column of *all other rows of this testcase*, *all rows shown in Table view* or *all rows of the suite*. A random number, GUID or date still gives every row its own value when the test runs.

**JSON view.** Choose the step and one of three tabs: **Response** (the fields of its answer), **Template** (the variables of its template) or **Config** (the other request columns). Pick an item in the tree on the left: the right side shows that item for every row shown, as its table cell would be — the value with its ✦ wizard, and what each environment got. Click a result for its detail:

* **Assign the value the run got** writes the actual value into the expected cell of this row (an ordinary edit; Undo takes it back). Handy after a change in the system under test.
* **Show the row in Table view** jumps to the row; **Show the response** opens the raw answer of that row.
* **‹/› Raw** shows the raw response text of a row. You can paste or edit a response there: it becomes the response of the selected row, and the tree shows what it brought. **＋ Add N columns** adds the fields under an item as columns, with the same fill choice as the Template and response window.

**The ✦ cell wizard** (on a table cell, a JSON view line or an entry of *Failed cells only*) shows the Record view line of that cell in a popup; when several rows are selected the result goes to all of them. On an expected-value cell it also has **⚑ Tag as known bug** (all environments or one) and **Remove tag**; a tagged cell that fails shows a bar with the bug's comment (**Save comment**, **Remove the bug tag**). A known bug is reported apart from new failures, see [CI/CD](ci-cd.md).

**Set value in column.** Right-click selected rows › **Values of this row** (or *Values of N rows*) › **Set value in column** › a column (marked *request ·* or *expected ·*): type one value and it goes into that column of every selected row. *Clear request values* and *Clear expected values* empty them.

## The step form

```mock
title: Step form · OrderRow (SQL)
tabs: *Config | Template | Notes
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

## Step notes

Every step has a **Notes** tab next to Config and Template. Use it for what you know about the step: a bug you found, why a value is what it is, something still to do, a question for the developers. A step that has notes shows 📝 in the tree.

```mock
title: Step form · Verify — Notes
tabs: Config | Template | *Notes
~ NOTES   [＋ New note]   2 notes, 1 open
~ [Bug ▾]  Status is PAID, should be CREATED   [ ] Done   [Delete]
~ [A] [A] [A] [A] [A] [A+] [A−] [Clear format]
~ Seen on qa only. The service sets PAID too early - [red]ticket SHOP-142[/red]
~ [Add file or image…]
~ log-qa.txt   [Open] [Remove]
~ Written 2026-11-30 18:40 by anna
```

* **＋ New note** adds a note. Each note has a **kind** (Info, Bug, To do, Question; its frame colour follows it), a **title**, a **Done** tick (a done note is dimmed and no longer counted as open) and its text. It also records the date and the Windows user name that wrote it.
* **Colour and size:** select part of the text and press a coloured **A** to colour it, **A+** to make it larger (press again for larger still) or **A−** to make it smaller; **Clear format** removes the marks from the selection (or from everything when nothing is selected). The text is written with small marks such as `[c=#E5484D]…[/c]`, `[big]…[/big]` and `[small]…[/small]`; the **preview** under the text shows the result, so you never have to read the marks.
* **Add file or image…** copies the chosen files into the note. Images also show a small picture. **Open** opens a file with the program your computer uses for it; **Remove** deletes the note's copy.
* Notes are saved as you type, **beside the workbook** in a `StepNotes` folder (`notes.json` and the attached files). The workbook and the runner never see them; copy or zip the suite folder and the notes come along. A step that is renamed keeps its notes.

> **Example:** `Verify` fails on `qa` only. Open its Notes tab, press **＋ New note**, choose **Bug**, write the title *Status is PAID, should be CREATED*, select `ticket SHOP-142` in the text and press the red **A**, then **Add file or image…** and pick the log. Tomorrow the 📝 beside `Verify` in the tree tells you (and a colleague who got the folder) that there is something to read before changing the step.

## Undo, redo, save

* **↶ Undo** and **↷ Redo** go through your changes; the tooltip names the change.
* **Save** (Ctrl+S) writes everything you changed in one go: the workbook (a backup is kept; **Backups…** lists them) **and every template you edited**, in the step form or in the Template editor window. The status says what was written, for example *Saved DataEngine.xlsx and the template login.json*.
* **Template edits are unsaved changes** like edited cells: the status shows *Unsaved: table, template login.json*, a step whose template has unsaved edits shows **● template** in the step list, and closing the editor asks to save or discard them.
* An edited template is kept while you move to other steps and back. Two steps that use the same file, and the Template editor window, show the same text; it is written once.
* Text written for a step with no template becomes a new file named after the step (`Login.json`), created by Save, and the step's **Template** field gets its name. A name typed in the Template field for a file that does not exist yet takes the text with it.
* A template that does not pass its check (for example JSON with a missing bracket) stops the Save and the bar says which: **Go to it** opens that step's Template tab, **Save anyway** writes it as it is. An empty template is allowed.
* **Run** with unsaved changes (cells or templates) shows **Save and run**: a run reads the saved workbook and template files.
* **Reload** takes the workbook and the templates from disk again (your edits are lost).
* **Templates changed on disk** (re-recorded, edited in another program or another editor window) are noticed by themselves: a template with no unsaved edits here is reloaded at once (the status says so); one you have edited shows a bar with **Reload theirs** (take the file, lose your edits) or **Keep mine** (the next Save writes yours over it). Until you choose, Save leaves that file alone.
* After a crash, unsaved template edits come back beside their file in the Templates folder as *login (recovered 20261221-1830).json*; the template itself is not changed.
* If the workbook changed on disk while you edit, you can **Reload** (lose your edits) or **Overwrite with my edits**.

## Results in the grid

After a run each cell is marked: green passed, red failed, yellow warning. The table re-reads the latest run by itself every few seconds while a run writes; **Tools ▾ › Refresh results** does it at once (needed only for very large runs). It re-reads the latest run (see [Running and results](running-and-results.md)). **Failed columns only** hides the columns without a failure.

## Importing

The import window (**Import from Excel or CSV**) reads a file, shows a preview, and lets you tick the rows and columns to take in. The rows below the file's header row become data rows.

## Copying between suites

Right-click a testcase or step › **Copy to suite**. A testcase copies with its steps, data columns and data rows. A step copies with its values (click the testcase) or **Without values** (columns only), see [Suites](instances.md).
