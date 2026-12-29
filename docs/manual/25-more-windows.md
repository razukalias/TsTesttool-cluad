# More windows

Smaller windows, each with a drawn mock-up, what it is for and an example. Every window has the ? icon on top that opens this part of the manual.

## History Explorer

Opens from **Compare runs…** or the dashboard. Lists the history files of finished runs so you can open or compare them.

```mock
title: LoadTestingTool • History Explorer
(Search suite, testcase, environment, filename, run ID…)
(Suite) (Testcase) (Environment) (Run ID) (Status) (From date) (To date)
tabs: *Results
| Suite | Run | Status | Environment |
| Shop | 20261129_1102 | Failed | qa |
| Shop | 20261128_0915 | Passed | qa |
~ Select at least two history files to compare.
```

* Example: find the last passed run of testcase `1 Http` in `qa` by typing `qa & Http` in the search box.
* Select two files, then compare: the [comparison](history-reports-and-storage.md#history-explorer) opens with the sheets to choose.

## History comparison

Opens from the History Explorer after you selected two or more files. It shows the same sheet of each run side by side and marks the cells that differ. If no sheet is ticked it says **Select at least one sheet.**

## Storage & Cleanup

Opens from the left panel. First **Preview** shows what would be deleted, then you type `DELETE` to confirm; nothing is removed before that.

```mock
title: Storage & Cleanup
(Filename / suite / testcase / environment: term1 & term2…)  (From date YYYY-MM-DD)  (To date YYYY-MM-DD)
[ ] Duplicates only (keep newest)
~ Filters changed. Click Preview to scan files.
| File | Size | Date |
| Shop_20261101.xlsx | 120 KB | 2026-11-01 |
(Type DELETE to confirm)  [Cancel]
~ Permanent deletion is disabled until a preview is generated.
```

* Example: delete all history of the `qa` environment older than `2026-10-01`: put `qa` in the search, `2026-10-01` in **To date**, Preview, type `DELETE`.
* **Duplicates only (keep newest)** removes older copies of the same file and keeps the newest.
* **Screenshots** lists the pictures runs keep of failures (the *Open screenshot* and *Open picture now* buttons of the Overview open them; after deleting, an older run has no buttons for them). **Duplicates only** keeps the newest of each step or picture. The saved pictures in **Baselines**, and a picture of your own without a date and time in its name, are never listed.
* **Empty run folders** lists folders without any file under Logs, History and Results, left by earlier cleanups or by runs that stopped at once. A folder that a deletion here empties is removed at the same time.
* Click a file line first (or double-click it), then **Open selected** to look at it. **Restore** brings back a backup.

## Backups

Opens from the editor. Every save keeps the previous workbook; **Backups** lists them.

```mock
title: Backups — Shop.xlsx
(From  yyyy-MM-dd HH:mm)  (To  yyyy-MM-dd HH:mm)
| Taken | Size |
| 2026-11-29 10:58 | 118 KB |
| 2026-11-29 10:41 | 117 KB |
[Open a copy] [Restore selected] [Close]
```

* **Open a copy** shows the old workbook without changing anything. Use it to look before you decide.
* **Restore selected** puts the backup in place of the current workbook (the current one is kept as a backup first).

## The Step config area

At the bottom of the step form. **Guided** shows the settings of the step type field by field; **Text** shows the StepConfig text itself. Both edit the same cell, so a change in one appears in the other.

```mock
title: Step form · Create (HTTP)
tabs: *Config | Template | Notes
~ STEP SETTINGS   Name: Create      Type: HTTP ⓘ      Inside (parent): Top level
~ Verb: POST      Target URL: https://api.test/orders [ƒx]      Content type: application/json
~ Template: create.json [Browse…] [New…]      Expected status: 201 ▾
~ Timeout (s): 30     Response timeout (ms): 30000     Wait before (ms or message): [ƒx] [▾]
~ Response check: Strict: every response field must have an expected column  ▾
~ HEADERS   Header name | Value   [＋ Add]
~ SAVE VALUES AS VARIABLES   [＋ Add output variable]
~ STEP CONFIG   *Guided | Text
[Data columns of this step →]
```

* Use **Text** for experts, or when the text cannot be shown as fields (older `key=value` text on a step that expects JSON opens in Text).
* For, ForEach and While show their loop panel in Guided; an If has no step config.

## WSDL import

Opens from a WCF step's **Load WSDL…** button. Give a URL (`https://host/Service.svc?wsdl`) or a file path, press **Load**, choose the operation; the SOAP action and a request body are filled in. It shows the **Request body that will be used** before you accept.

```mock
title: Choose a WSDL file
(https://host/Service.svc?wsdl   or a file path)  [Browse…]
~ Operations: GetOrder, CreateOrder
~ Request body that will be used:
~ <GetOrder xmlns="http://tempuri.org/"><id>_orderId_</id></GetOrder>
[Cancel] [Load]
```

## Script template

Opens from a script step's **New template…** or **Edit template…**. A template is a `.csx` file in the Templates folder.

```mock
title: Script template: env_status
(template name, e.g. env_status)  .csx in the Templates folder
~ Help and examples · Insert (double-click, or press Ctrl+Space in the code)
~ var orderId = "_orderId_";
~ return orderId.Length > 0;
~ Press Validate to compile the script without running it.
[Add variable…] [Validate] [Save] [Close]
```

* **Add variable…** puts a line such as `var orderId = "_orderId_";` at the top, filled from a request column or an earlier step. See below.
* **Validate** compiles without running and shows the first error with its line.

## Add variable to the script

```mock
title: Add variable to the script
(C# name, e.g. orderId)  Name in the script
Value from: (Filter)
~ Request columns and values of earlier steps
[Cancel] [Add]
```

One line is added at the top of the script. Example: pick `Create.id` from an earlier step as `orderId`.

## Script part (a script inside a cell)

Opens from the cell wizard, **Run a script and use what it returns**. The cell stores `<runscript(template:name; parameters…)>`.

```mock
title: Script
Run a script and use what it returns
Template: (Type to filter…)  [New template…] [Edit template…]
Parameters (name and value)
| (name) | (value, or a reference like <From_request_header_r>) | ✕ |
[＋ Parameter] [＋ From…]
~ Stored in the cell as: <runscript(template:env_status; id=_orderId_)>
[Cancel] [OK]
```

* A parameter needs a name as well as a value; otherwise the window says "A parameter has a value but no name."
* Example: a template `sign` takes `body`, returns the HMAC; the header cell holds the `<runscript(...)>` text.
