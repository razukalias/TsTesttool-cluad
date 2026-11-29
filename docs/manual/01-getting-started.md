# Getting started

This tool runs tests that you describe in an Excel workbook. Each row of the workbook is a step (a web call, a database query, a file action, a loop …) with its data and the values you expect back. The **editor** is where you build and change that workbook without opening Excel; the **dashboard** shows what a run did.

## What is where

| You want to … | Go to | Page |
|---|---|---|
| Make a new test setup | **＋** above the instance tree (Create instance) | [Instances](instances.md) |
| Add or change steps, data and expected values | The editor: tree on the left, grid or step form on the right | [Data editor](data-editor.md) |
| Know what a step type needs | The step form, or the manual | [Step types](step-types.md) |
| Repeat things or branch | If, For, ForEach, While steps | [Loops and conditions](loops-and-conditions.md) |
| Say what a good answer looks like | Response sheet columns | [Expected values](expected-values.md) |
| Run, stop, see results | Run buttons, the Result column, the dashboard | [Running and results](running-and-results.md) |
| Fake a service | **Tools ▾ › Mock server…** | [Mock server](mock-server.md) |
| Look at old runs | **Tools ▾ › History & logs…**, **Tools ▾ › Compare runs…** | [Reports, history and storage](history-reports-and-storage.md) |

## Your first run in five minutes

1. Press **＋** above the instance tree. Choose the template **Simple: one HTTP step against a mock server** and press **Create instance**.
2. Press **Tools ▾ › Mock server…**, open `MockServer.json` from the new instance folder and press **Run**. The light turns green.
3. In the tree open the instance, then the testcase **FirstTest**. You see the step **GetUser** and two data rows (U1, U2).
4. Select the instance and press the run button (▶). Results appear in the Result column as it runs; green is a pass, red a failure.

> **Tip:** Want to see every step type working? Create an instance with the **Complex** template instead. Every testcase there shows one step type, and the `note` column of the config sheet explains each step.

## Good to know

* Everything you change is kept in the editor until you press **Save**. **Undo** and **Redo** (the buttons, or Ctrl+Z / Ctrl+Y) go back and forward through your changes.
* A run reads the **saved** workbook. If something is unsaved the run says so and does not start.
* Open this manual with the round blue **?** icon at the top right of any window (it opens the page of that window). Example: in the Mock server window press **?** and the Mock server page opens. Use the search box on the left to find any word; click a result to jump to its section.
