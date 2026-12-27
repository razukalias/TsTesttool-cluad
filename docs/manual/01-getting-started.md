# Getting started

This tool runs tests that you describe in an Excel workbook. Each row of the workbook is a step (a web call, a database query, a file action, a loop …) with its data and the values you expect back. The **editor** is where you build and change that workbook without opening Excel; the **dashboard** shows what a run did.

## What is where

| You want to … | Go to | Page |
|---|---|---|
| Make a new test setup | **＋** above the instance tree (Create instance) | [Instances](instances.md) |
| Add or change steps, data and expected values | The editor: tree on the left, grid or step form on the right | [Data editor](data-editor.md) |
| Know what a step type needs | The step form, or the manual | [Step types](step-types.md) |
| Repeat things or branch | If, For, ForEach, While steps | [Loops and conditions](loops-and-conditions.md) |
| Look up one setting of a step (its StepConfig name and default) | The step form | [Step settings](step-settings.md) |
| Choose how many rows run at once, iterations, ramp-up | **✎** next to an instance | [Instances](instances.md#run-settings-how-many-rows-how-often-how-fast) |
| Say what a good answer looks like | Response sheet columns | [Expected values](expected-values.md) |
| Run, stop, see results | Run buttons, the Result column, the dashboard | [Running and results](running-and-results.md) |
| Fake a service | **Tools ▾ › Mock server…** | [Mock server](mock-server.md) |
| See a working example of a step type | **Tools ▾ › Example instances…** | [Example instances](instances.md#example-instances) |
| Repeat failed rows | **Tools ▾ › Re-run center…** | [Re-run](rerun.md) |
| Change the colours | **Tools ▾ › Theme** | [Themes](#good-to-know) |
| Look at old runs | **Tools ▾ › History & logs…**, **Tools ▾ › Compare runs…** | [Reports, history and storage](history-reports-and-storage.md) |

## Your first run in five minutes

**Just want to see it work?** **Tools ▾ › Example instances…**, tick **HTTP / REST**, press **Add example**, then run the new instance (▶). It needs no internet. For your own system:

1. Press **＋** above the instance tree. Type a name, for example `first` (it becomes `DataEngine_first`), and a testcase name, for example `Login`.
2. Press the step type you need, for example **HTTP / REST**, and type its **URL**; or **Browser** with the **Start address** of your site and **record after** ticked. Press **Create**.
3. The editor opens on the new step. For a Browser step the recorder opens: click through your site, add checks, press Stop.
4. Select the instance and press the run button (▶). Results appear in the Result column as it runs; green is a pass, red a failure.

> **Tip:** Add more steps with the **＋** beside the testcase, and more testcases with the **＋** beside the instance. Data columns come when you need them: bind a recorded field to a column, or press **+ column** in the table.

## Good to know

* Everything you change is kept in the editor until you press **Save**. **Undo** and **Redo** (the buttons, or Ctrl+Z / Ctrl+Y) go back and forward through your changes.
* A run reads the **saved** workbook. If something is unsaved the run says so and does not start.
* **Theme:** **Tools ▾ › Theme** switches every window (editor, step form, mock server, dialogs and this manual) between **Dark** (the default), **Light** (white background, black text) and **Light grey** (soft grey background, black text). It changes at once in all open windows and is remembered for your Windows user. Example: working in a bright room, choose **Light**; for a screen share on a projector choose **Light grey**. The colours you give to cells (fill, text colour) and to environment chips are your data and do not change with the theme.
* Open this manual with the round blue **?** icon at the top right of any window (it opens the page of that window). Example: in the Mock server window press **?** and the Mock server page opens. Use the search box on the left to find any word; click a result to jump to its section.
