# Every menu, button and tab (reference)

A list of what the editor offers and where. Use the search box to find a word; each entry says what it does.

## The left panel

| Control | What it does |
|---|---|
| **＋** (New suite…) | Create a suite: its name, the first testcase and its steps |
| **⟳** | Refresh suites: pick up folders added or removed outside the editor and create missing standard folders |
| **⧉** | Duplicate the selected suite (workbook, templates and files; no results or logs) |
| **Tools ▾** | One menu with the entries below |
| **Tools ▾ › Re-run center…** | Failed rows of all suites, to run again ([Re-run](rerun.md)) |
| **Tools ▾ › Re-run rules…** | Which steps a failed row runs again and with which data, saved per user ([Re-run](rerun.md#re-run-rules)) |
| **Tools ▾ › Theme** | **Dark**, **Light** or **Light grey** for all windows, remembered |
| **Tools ▾ › Refresh results** | Re-read the latest run of every suite now (the editor also does it by itself every few seconds, except for very large runs) |
| **⊞** | Expand or collapse everything |
| **ⓘ** (on a suite) | Its details in a popup: testcases, last run, environments, rows and the workbook file. The tree itself shows only the name |
| **✎** (run settings) | Environments and rows settings of a suite or of all |
| **Environments** tab | Tick the environments to run; **Run environments in parallel**; **＋ Add**, **✕** remove |
| **Rows** tab | Rows run in parallel or sequentially, how many at a time |
| **Tools ▾ › Mock server…** | The [mock server](mock-server.md) window |
| **Tools ▾ › Tidy up names and folders…** | One [name for every workbook and folder](instances.md#tidy-up-names-and-folders), and no empty run folders |
| **Tools ▾ › Example suites…** | Add [working examples](instances.md#example-suites) to the tree: per step type, or complete ones |
| **Tools ▾ › History & logs…** | What a run writes, see [Reports, history and storage](history-reports-and-storage.md) |
| **Tools ▾ › Compare runs…** | Compare runs of the selected testcase |
| **Tools ▾ › Storage & cleanup…** | Delete old backups, logs, history and results |
| **Load suites only when opened** | Do not read every workbook at start |

## The tree: menu of a suite, testcase and step

| Item | What it does |
|---|---|
| New suite…, Duplicate suite…, Rename suite…, Delete suite… | Manage suites |
| Add testcase, Duplicate testcase…, Delete testcase… | Manage testcases |
| Add step (above, below, top level, **Put inside** a control step) | New step with its columns |
| Rename, Duplicate step… | Rename (columns follow) or copy a step in its testcase |
| Copy to suite › suite › testcase (with values) or **Without values** › testcase | Copy a step or testcase to another suite |
| ⚙ Open step settings | The step form |
| Open template and response body… | The template file and a sample response |
| Authentication… | The suite's [authentication](authentication.md) profiles |
| View mode | How the testcase is shown in the editor |
| Re-run… | [Re-run from history](rerun.md) |
| Compare runs… | Compare runs of this testcase |
| ▶ / ⏹ | Run / stop this item. A loop runs its steps too |

## The grid: row menu

| Item | What it does |
|---|---|
| ▶ Run this row | Run only this data row |
| Copy row(s), Paste row(s) below, Duplicate (copies at the end) | Copy rows |
| Insert above / below, Add rows at the end, Remove row | Change rows |
| Move up / Move down (also the ▲ ▼ buttons and Alt+Up / Alt+Down) | Move the selected row, or all selected rows together, one place inside its testcase. The request and response sheets are rearranged when you save, and every `<From_…_N>` reference is renumbered so it still points at the same data. Undo works |
| Fix duplicate Data IDs | Give duplicates new IDs |
| Highlight row, Clear highlight | Colour a row |
| Clear request values, Clear expected values | Empty the cells of the row |
| Export selected cells / the table to CSV or Excel… | Save what you see |
| Import rows or columns from Excel / CSV… | Read a file into the testcase |

## The grid: cell and column menu

| Item | What it does |
|---|---|
| Copy, Paste, Clear, Fill down (first row's value) | Work on the selected cells or columns |
| Assign actual value (failed cells) | Put the value the run got into the expected cell (OR / AND tags are kept) |
| Insert columns to the left / right | New columns next to this one |
| Rename column…, Remove column…, Delete column | Change columns; references follow a rename |
| Wrap text in column, No wrap in column, Highlight column | Look of a column |
| Verb button under the column letter | The comparison of the column (`eq`, `contains`, …) and extra accepted verbs |
| Cell wizard | Build a cell with a verb, a value from a step, **+ OR / + AND**, a bug tag |
| Find & replace | Whole cell or part, match case, only the selection |
| Bug columns only / Failed rows only / Failed cells only / Passed rows only / Missing columns only / Differing columns (selected rows) / Rows that differ between environments | Filters of the grid |

## The step form

All the fields of [Config sheet columns](config-columns.md) plus the step type's own **Step config**. The ⓘ next to the step type gives the short guide with an example; **Open in the manual** shows the long one.

## Windows

| Window | Opened from | Manual page |
|---|---|---|
| Data editor | start | [Data editor](data-editor.md) |
| Dashboard | the dashboard | [Dashboard](dashboard.md) |
| Create suite | ＋ | [Suites](instances.md) |
| Mock server (Routes, Databases, Monitor) | Mock server… | [Mock server](mock-server.md) |
| Tidy up names and folders | Tidy up names and folders… | [Suites](instances.md#tidy-up-names-and-folders) |
| Example suites | Example suites… | [Suites](instances.md#example-suites) |
| Template editor | Edit template… | [Template editor](template-editor.md) |
| Authentication | Authentication… | [Authentication](authentication.md) |
| Re-run from history | Re-run… | [Re-run](rerun.md) |
| Re-run center | Tools ▾ › Re-run center… | [Re-run](rerun.md) |
| Re-run rules | Tools ▾ › Re-run rules… | [Re-run](rerun.md#re-run-rules) |
| If wizard | ＋ menu of a cell's wizard › **If… then… else…** | [References](references-and-functions.md#if-condition-then-else-a-value-chosen-by-a-condition) |
| Step notes | A step's **Notes** tab (📝 in the tree) | [Data editor](data-editor.md#step-notes) |
| Import, Template and response, Condition builder, Authentication (drawn) | grid and step menus | [Dialogs](dialogs.md) |
| History Explorer, Comparison | Compare runs… | [Reports, history and storage](history-reports-and-storage.md) |
| History & logs, Storage & cleanup, Backups | the left panel | [Reports, history and storage](history-reports-and-storage.md) |
| History Explorer, History comparison, Storage & Cleanup, Backups, WSDL import, Script template, Script part | various | [More windows](more-windows.md) |
