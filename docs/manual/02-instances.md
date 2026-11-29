# Instances

An **instance** is one folder with one test setup: the workbook (`DataEngine.xlsx`) and the folders next to it. The tree on the left of the editor lists your instances; each holds testcases, and each testcase holds steps.

## Creating an instance

```mock
title: Create DataEngine instance
(Instance name: Shop_Simple)
(Template: Simple: one HTTP step against a mock server (runs offline))
~ Other choice: Complex: every step type, with files and a mock server (runs offline)
~ Generated: DataEngine.xlsx (config, request, response, README), MockServer.json, folders Templates, Files, Queries, Scripts, Inputs, Artifacts, History, Logs, Results
[Cancel] [Create instance]
```

Press **＋** above the tree. Give the instance a name and choose a template:

| Template | What you get | Use it when |
|---|---|---|
| **Simple: one HTTP step against a mock server** | One testcase `FirstTest` with one HTTP step and two data rows. A `MockServer.json` with the route it calls. | You start a new test and want an empty, working frame |
| **Complex: every step type, with files and a mock server** | Ten testcases, one per step type, each step explained in its `note` column; example files; a SQLite sample database and a `MockServer.json` with every route the steps call | You want to learn the tool, or copy a working example of a step type |

Both run **offline**: start the mock server first (**Mock server…** › open `MockServer.json` › **Run**), then run the instance.

> **Example:** Create `Shop_Simple` with the Simple template. Run the mock server, run the instance: two rows, both green. Now add a second step in the editor and copy the URL pattern of **GetUser**.

### What the Complex template contains

| Testcase | Shows |
|---|---|
| 1 Http | GET and POST, request data, a body template, expected status and values, counting list items |
| 2 Chaining | Keeping a value of one response (`outputs`) and using it in the next step |
| 3 Wcf | A SOAP call, SOAPAction, a SOAP fault as an expected result |
| 4 GraphQl | A query file, variables, one `/graphql` path answering by operation |
| 5 Sql | The SQLite sample database, parameters, outputs, a database value used in an HTTP call |
| 6 File | Write, Append, Read, Json path, **Info** (file properties), Read a CSV as rows, Write an Excel file |
| 7 Script | A C# script whose returned object is the response |
| 8 If | The then and else branch |
| 9 Loops | For, ForEach over a response list and over a **data file** (`people.csv`), While |
| 10 Manual | ActionManual with a message (disabled, so unattended runs do not stop) |

Row H2 of testcase 1 also shows several accepted values in one cell (`PAID {or} CREATED`), see [OR and AND](or-and.md).

## The folders

| Folder | What goes there |
|---|---|
| `Templates` | Request bodies (`order.json`, `get-order.xml`, …) |
| `Queries` | GraphQL and SQL text files |
| `Scripts` | C# scripts |
| `Files` | Data files for File and ForEach steps (CSV, Excel, JSON, the sample database) |
| `Inputs`, `Artifacts` | Files the runner reads and writes |
| `History`, `Logs`, `Results` | What runs leave behind |

## Working with instances in the tree

Right-click an instance for its menu:

* **Rename** renames the instance folder and the file.
* **Delete** removes it permanently (you are asked first).
* **Duplicate** (the ⧉ button) copies workbook, templates and files, but not results or logs.
* ⟳ **Refresh instances** picks up instance folders added or removed outside the editor.
* **Filter**: type in the filter box above the tree. `&` between words means *any* of them, so `shop & demo` shows instances, testcases or steps matching either.
* **⊞ / ⊟** expands or collapses everything at once.

A step can be copied to a testcase of another instance: right-click the step › **Copy to instance** › instance › testcase, then choose **With values** (the step's data goes to rows with the same data ID) or **Empty** (columns only, no values).
