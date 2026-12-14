# References and functions

Cells, URLs, templates and conditions can hold small expressions that the runner fills in. This page lists every kind, what it looks like, when it is filled in, and an example.

| You write | Means | Filled in |
|---|---|---|
| `_name_` | A request column of this step | when the step runs |
| `_*name*_` | The same, as a typed value (numbers stay numbers) | when the step runs |
| `<From_request_name_r>` | The cell `name` of the request sheet, same data row | when the workbook is read |
| `<From_response_Step.path_r>` | A value an earlier step returned | when the step runs |
| `<From_sheet_header_5>` | Row 5 of the column `header` of a sheet | when the workbook is read |
| `<guid>`, `<randomnumber>`, `<datum>` … | Generated values | when the step runs |
| `<from_filepath>name` … | The content of a file | when the step runs |
| `<if(cond; then; else)>` | A value chosen by a condition | when the step runs |
| `<runscript(template:x)>` | The result of a C# script | when the step runs |
| `${NAME}` | A secret or setting from `--set` or the environment | when the workbook or settings are read |
| `<bug: dev; text>` | Marks a known bug in an expected-value cell | when the response is checked |

## `_name_`: request values

The request sheet has a column per variable, named `StepName.variable` (a column without the step prefix is shared by every step of the row). A template or URL writes it between underscores.

> **Example:** Request sheet columns `CreateOrder.customer` = `C1` and `CreateOrder.qty` = `2`. Template `{"customer": "_customer_", "qty": _qty_}` sends `{"customer": "C1", "qty": 2}`.

* A variable with an **empty value** removes its property from a JSON body (and its element from an XML body), so optional fields need no second template.
* A variable that has no column at all stops the step with `Missing request variable 'name'`.
* A column named `password_NoLog` is hidden in logs and history (`secret_Log` shows it); the variable's name is `password`. Columns that begin with `fileData` are always hidden.
* `_*name*_` is for places that take typed values: GraphQL variables, SQL parameters and step config. There a number stays a number (`"id": "_*userId*_"` sends `7`, not `"7"`). In a normal body template both forms put the plain text in.

## `<From_request_name_r>` and `<From_sheet_header_N>`: other cells of the workbook

`<From_request_orderid_r>` is the cell of the column `orderid` in the **request** sheet on the row with the same testcase index and data ID. `<From_sheet_header_N>` is the cell in row N, the same for any sheet. They are replaced when the workbook is read, so the value counts as part of the cell. The header name cannot contain an underscore (`_`).

> **Example:** In the config sheet, the URL `http://host/orders/<From_request_orderid_r>` calls `/orders/O1` for data row H1 and `/orders/O2` for H2.

In a condition or a loop setting that sits in the config sheet, a `<From_request_…_r>` stays in the text and is read from the data row that is running.

## `<From_response_Step.path_r>`: what an earlier step returned

The path is the same you would write as an expected-value column: `statusCode`, `customer.city`, `items[0].sku`, `lines.#count`, `responseHeader.Content-Type`.

> **Example:** Step `Login` returns `{"token": "abc"}`. The next step has the header cell `Authorization: Bearer <From_response_Login.token_r>`.

| Path | Value |
|---|---|
| `Step.statusCode` | The HTTP status of the answer |
| `Step.field.sub[0].x` | A value of a JSON or XML answer (arrays count from 0) |
| `Step.list.#count` | How many items a list holds |
| `Step.responseHeader.Name` | A response header |
| `Step.output` | What File, Script and control steps return (see their pages) |
| `Step.index` | The round of a loop (from 0) |

**Relative references** point at a step by position instead of by name:

* `<From_response_@prev.path_r>` is the response of the step right before this one that sent a request.
* `<From_response_@lastround.Step.path_r>` is the value `Step` had at the end of the **previous round** of the loop this step is in. In round 1 it is empty and gives an error message that says so.

## `<if(condition; then; else)>`: a value chosen by a condition

Any cell, URL, header, template or expected value can pick its text with an **if**. Write the condition, then the value for *true*, and more conditions with their values for *else if*; a last value without a condition is the *else*.

```text
<if(condition; value)>
<if(condition; value; else value)>
<if(condition1; value1; condition2; value2; else value)>
```

* The **condition** is the one of the If step: `left verb right` with the verbs of [Expected values](expected-values.md) (`eq`, `ne`, `gt`, `lt`, `gte`, `lte`, `contains`, `empty`, `notempty`…), combined with `and`, `or`, `not` and brackets. References, `_name_` variables and `_env_` can be used in it: `<From_response_Login.role_r> eq admin`, `_env_ eq prod`, `<From_request_qty_r> gt 5 and _env_ ne prod`.
* The **first true** condition gives its value. With no true condition the else value is used; with no else value the result is empty.
* **Only the chosen value is used.** A reference in a value that is not chosen is never read, so it may point at a step that did not run.
* A value that contains a `;` must be written in double quotes (`"a;b"`; the quotes are not part of the value). Brackets must be balanced. Ifs can be nested: `<if(a eq 1; <if(b eq 2; X; Y)>; Z)>`.
* A broken if (unknown verb, missing `)>`) stops the step and says which if.

| Cell | Gives |
|---|---|
| `<if(_env_ eq prod; https://live.example.com; https://test.example.com)>` | the live host in `prod`, the test host elsewhere |
| `<if(<From_response_Login.role_r> eq admin; /admin/orders; <From_response_Login.role_r> eq user; /orders; /denied)>` | one of three paths |
| `<if(<From_request_qty_r> gt 100; "bulk;priority"; standard)>` | `bulk;priority` or `standard` |

> **Example:** In the request sheet, `CreateOrder.priority` = `<if(<From_response_Customer.tier_r> eq gold; HIGH; <From_response_Customer.tier_r> eq silver; MEDIUM; LOW)>`. A gold customer's order is sent with `HIGH`, silver with `MEDIUM`, everyone else `LOW`.

### The If wizard and the Variable menu

Clicking an **If** chip in a wizard line opens the If wizard on that part straight away. A check that needs no value (such as *is empty* or *exists*) shows a note instead of the ＋ button; pick another condition to add a value.

In the **cell wizard** (the ✦ button of a cell, or the Record view) the **＋** menu has **If… then… else…**. The wizard shows *If / Else if* rows with a condition (type it or press **Build…** for the condition wizard), the value to use, and an *Else* value. It writes the `<if(…)>` text for you and shows it, and **Edit if…** on its chip opens it again.

Every value box of the wizard, and the cell wizard itself, has a **＋** menu with everything a cell can read:

| Menu | Gives |
|---|---|
| From | a cell of the request, response or config sheet |
| Variable › Environment name | `_env_` |
| Variable › Shared request values | `_name_` of a request column without a step prefix (shared by every step of the row) |
| Variable › Request values of a step | `_name_` of a `Step.name` column |
| Variable › Loop variables | `_i_`, `_item_`, `_index_`, `_round_` or the names you chose with `var=` |
| Variable › Secret or setting | `${NAME}`: pick one the workbook already uses, or **Another name…** |
| Random number, GUID, Date and time, File, Script | generated values, files and scripts |

**Try it.** Under the rows the wizard lists every reference and variable the conditions and values read (`<From_response_…>`, `_env_`…). Type a sample value for each and the wizard shows the value the cell would get (`→ HIGH`), so you can test each branch before closing it.

**In the step form** every value field with an **ƒx** button also has an **𝑥** button next to it: the same Variable menu, inserted at the cursor. The condition wizard's **Insert** menu has **Secret or setting ${NAME}…**, and its variable list includes the shared request columns.

> **Example:** Open the wizard of a URL cell, press **＋ If… then… else…**. In the first row press **Build…** and choose `_env_` `eq` `prod`; for the value press **＋ › From › response** and pick a step's result, or type `https://live.example.com`. Put the test host in **Else**. The cell now reads `<if(_env_ eq prod; https://live.example.com; https://test.example.com)>`.

## Generated values

| Token | Gives | Example |
|---|---|---|
| `<guid>` | A new GUID (`D` format). Formats `N`, `D`, `B`, `P`: `<guid:N>` | `3f2504e0-4f89-11d3-9a0c-0305e82c3301` |
| `<randomnumber>` | A number from 0 to 999999 | `482910` |
| `<randomnumber:000000>` | A number with that many digits, with leading zeros | `004821` |
| `<randomnumber:100-200>` | A whole number in the range | `137` |
| `<randomnumber_8>` | 8 digits | `04829107` |
| `<datum>`, `<currentdatum>` | Today as `yyyy-MM-dd` | `2026-11-29` |
| `<currenttime>` | The time as `HH:mm:ss` | `11:14:03` |
| `<currentdatetime>` | `yyyy-MM-dd HH:mm:ss` | `2026-11-29 11:14:03` |
| `<currenttimestamp>` | Unix time in milliseconds | `1796037243000` |
| `<datum:dd.MM.yyyy>` | Any .NET date format after the colon | `29.11.2026` |

* Each cell, each token in it and each loop round gets its **own** value. A reference to a cell (`<From_request_id_r>`) gets the value that cell produced for this row, so the same GUID can be used in two places.
* **Re-run** with "reuse last values" gives the same generated values as the last run, see [Running and results](running-and-results.md).

> **Example:** Request column `CreateOrder.requestId` = `REQ-<randomnumber:000000>`. Every data row sends a different request ID. A later step asserting `{eq}Create.requestId` with `<From_request_CreateOrder.requestId_r>` compares with the exact same value.


**In a WebFlow request** the same kinds of values are written `{{$guid}}`, `{{$timestamp}}` (milliseconds since 1970), `{{$unixtime}}` (seconds), `{{$now}}` (ISO 8601, UTC), `{{$now:yyyyMMddHHmmss}}` (local time, any .NET format; `{{$utcnow:…}}` in UTC), `{{$today}}`, `{{$random}}` (6 digits), `{{$random:1000-9999}}` (a number in that range), `{{= int.Parse(parentId) * 7 }}` (a C# expression over the values taken and the row's columns; helpers Md5, Sha256, Base64, Now) and `{{$unique:customers}}` (the next unused value of a file in Files, see [WebFlow](step-types.md#webflow)).
## Files: `<from_filepath…>`

In a request cell write one of these as the **whole** cell value:

| Token | Gives |
|---|---|
| `<from_filepath>data.txt` | The text of the file |
| `<from_filepath_base64>logo.png` | The file as Base64 text |
| `<from_filepath_binary>report.pdf` | The file, streamed (nothing is loaded into memory) |
| `<from_filepath_json>data.json\|$.user.id` | One value of a JSON file by JSONPath |

A bare name is looked up in the instance's `Files` folder. For all file actions use the [File step](file-step.md).

## Inline scripts: `<runscript(…)>`

`<runscript(template:name, parameter:value, other:<From_request_header_r>)>` runs the C# script `name.csx` (from the Templates or script folders), hands it the parameters and puts its result in the cell. Parameters may hold other references.

> **Example:** `<runscript(template:sign, body:_payload_)>` calls `sign.csx` with the request body and puts the signature in the header cell.

## `${NAME}`: secrets and settings

`${API_TOKEN}` in `appsettings.json` or in **any** workbook cell is replaced by the value from `--set API_TOKEN=…`, else the environment variable `API_TOKEN`; `${NAME:-default}` uses `default` when neither exists. A missing value without default stops the run before it starts and names the cell. The filled-in value shows as `***` in logs, reports and history. See [Running in a pipeline](ci-cd.md).

## `<bug: …>`: known bugs

In an expected-value cell: `<bug: dev,test; ticket 4711>`. A failing check in a listed environment (or `all`) is then counted as a **known bug** instead of a failure; elsewhere the tag does nothing. The editor's cell wizard writes it for you.

## Conditions and loop settings

A condition is `left verb right` using the verbs of [Expected values](expected-values.md): `_status_ eq 200`, `"<From_response_Login.role_r>" ne admin`, `_name_ notempty`. For full C# start with `cs:`. Loop settings use `key=value;key=value` or JSON. See [Loops and conditions](loops-and-conditions.md).

## Loop variables

Inside loops: `_i_`, `_item_`, `_index_`, `_round_` (or the names you chose with `var=`) exist only inside the loop.

### Cells that refer to each other

If two cells of a data sheet use each other (or a cell uses itself) through `<From_…>`, the workbook cannot be read. The editor lists it under Problems as an error naming the cells in the circle; remove one of the references.
