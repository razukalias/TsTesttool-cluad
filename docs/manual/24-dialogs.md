# Dialogs: import, columns, conditions, authentication

The smaller windows of the editor, drawn as mock-ups, with what each part is for.

## Import rows or columns

Opens from the grid menu **Import rows or columns from Excel / CSV…**. Use it to bring test data from a spreadsheet someone else maintains.

```mock
title: Import into Shop › 1 Http
(File: people.xlsx)  [Choose file…]
~ WHAT TO DO: tick the rows and columns to take in the preview. Rows of the file below the header row are the data rows.
[x] Create columns that match nothing as new columns
[ ] An empty file cell clears the existing value
| row | dataid | orderid | customer | email |
| [x] 1 | H1 | O1 | Ann | ann@example.com |
| [x] 2 | H2 | O2 | Bo | bo@example.com |
| [ ] 3 | H3 | O3 | Cy | cy@example.com |
[Close] [Import]
```

* The preview shows the file; tick the rows and columns you want.
* A file column goes to the column of the testcase with the same name.
* **Create columns that match nothing as new columns** adds them instead of dropping them.
* **An empty file cell clears the existing value**: leave it unticked to keep what is already in the sheet.
* Example: a tester keeps 40 customers in `people.xlsx`; import them once, then the testcase runs 40 rows.

## Template and response (Add columns)

Opens from the step menu **Open template and response body…**. It has three tabs: **Request** (the placeholders of the template), **Response** (the fields of a sample response) and **Response header** (the headers). Tick what you want and add the matching columns, so nobody types `Create.customer.name` by hand.

```mock
title: Template and response · Create
tabs: *Request | Response | Response header
~ Placeholders found in the template: tick the ones to add as request columns
[x] _customer_
[x] _amount_
~ Response header tab: Step, Verb for the headers, a list of headers, and
[x] Fill the expected values for this row from the response
[Choose a sample file…] [Help] [Close] [Add ticked columns]
```

**The Response tab** shows a step's response as a tree. Pick the **Step** and the **Row** (◀ ▶ move between rows; each row shows its own last response), or bring a sample: **Paste a response…** (paste the text, then **Use this response**) or **Pick a file…**. **‹/› Raw response** shows the text as the server sent it.

* Tick a field to make it one column. On an array or object, tick to check its count, or right-click for more: *Flatten this array / object* to a depth (every field below becomes a column, using the first element of each array), *Flatten, taking more array elements* (the first 2, 3, 5 … elements of every array), *Remove the choice*, *Untick everything below* and *Copy the path*.
* The right side lists the columns this gives, each with its verb (`eq`, `contains`, `count` …). A name with a dot or a bracket in it is marked: the runner cannot tell it from a nested path.
* **Cells of the new columns:** *Leave the cells empty*, *Fill the row shown* (the expected values of this row come from its response) or *Fill every row from its own response* (each row gets the values of its own last run).

* Ticked request fields become `Create.customer` columns of the request sheet; ticked response fields become expected columns of the response sheet.
* **Fill the expected values for this row from the response** copies the sample's values into the expected cells, a quick start for a new step.

## Condition builder

Opens from the **Condition** field of a step, or its **Insert value from a step…** helper. It builds the text of a condition without typing the syntax.

```mock
title: Condition
tabs: *Wizard | C# script
| ( | Value | Verb | Value | ) | and/or |
|   | <From_response_Fetch.count_r> | gt | 0 |   | and |
|   | _country_ | eq | SE |   |   |
~ THE CONDITION: <From_response_Fetch.count_r> gt 0 and _country_ eq SE
~ ✓ Well formed. It reads values from the run, so it is evaluated when the step runs.
[＋ Add condition] [Cancel] [Use this condition]
```

* Rows are joined with `and`, `or`, `xor`; `not` binds tightest, then `and`, `xor`, `or`. Bracket boxes group rows.
* **C# script** is for what rows cannot say: write code that ends with true or false. The window tells you at once if it does not compile.
* Example: run the Swedish steps only for Swedish rows, and only when the search found something.

## Authentication

Opens from the instance menu **Authentication…**. A profile says how to log in once (type `bearer`, `oauth2`, `basic`, `apikey`, `headers`, `cookie` or `certificate`); steps that use it get the token without a login step of their own.

```mock
title: Authentication – Shop
left:
Profiles
▸ main (default)
▸ admin
right:
~ Scope: This instance only
~ Type: oauth2 · Grant: password
~ Token URL, user name and password (use ${ADMIN_PASSWORD} for secrets)
[Add profile] [Remove] [Test login] [Save] [Close]
```

* **Test login** sends the login now and shows what came back, before any run.
* Secrets: write `${NAME}` and keep the value in the environment or the secrets file, never in the workbook.
* A step picks a profile with its **Authentication** drop-down: `default`, `none`, or a profile name. See [Authentication](authentication.md) for every type.
