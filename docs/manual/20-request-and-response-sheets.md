# Request and response sheets

The **request** sheet holds the data a step sends; the **response** sheet holds what you expect back. Both have one row per **data ID** and a testcase index, and the runner matches them to the config sheet by `testcaseindex` and `dataid`.

```flow
#Config sheet | one row per step (what to do)
Request sheet | one row per data ID: the values for _name_ placeholders
Response sheet | one row per data ID: the expected answers per step and path
~ The runner runs each data row through all steps of its testcase
```

## Request sheet

| Column | Meaning |
|---|---|
| `testcaseindex`, `testcase` | Which testcase the row belongs to |
| `dataid` | A name for this row (`H1`, `Customer001`). Unique within the testcase |
| `StepName.variable` | A value for the placeholder `_variable_` of that step |
| `variable` (no step name) | A value every step of the row can use |
| `variable_NoLog` / `variable_Log` | Hide / show the value in logs and history (the variable is still just `variable`) |
| `dontrun` | Step names the row skips (comma or `\|` separated) |

> **Example (use case: one testcase, three customers):**
>
> | testcaseindex | testcase | dataid | CreateCustomer.name | CreateCustomer.country | CreateCustomer.vat |
> |---|---|---|---|---|---|
> | 1 | Customers | DE1 | Ann Weber | DE | DE123 |
> | 1 | Customers | SE1 | Bo Berg | SE | |
> | 1 | Customers | NO1 | Cy Dahl | NO | |
>
> The step runs three times. The empty `vat` cells remove that property from the body, so no second template is needed.

> **Example (use case: skip a step for one row):** `dontrun` = `SendMail` on row `SE1` keeps the mail step from running for that customer.

The data ID is the key everywhere: the grid, the run selection (`--dataids 1:DE1`), the history and the response sheet use it.

## Response sheet

| Column | Meaning |
|---|---|
| `testcaseindex`, `testcase`, `dataid` | Which request row this answers |
| `{verb}Step.path` | An expected value: header says which step and path, the cell says the value |
| `extractvariable` | `Step.path:alias` pairs separated by `\|` to keep values for later steps |

### Paths

| Path | Reads |
|---|---|
| `statusCode` | The HTTP status |
| `customer.name` | A JSON field (nested with dots) |
| `items[0].sku` | The first element of a list |
| `items.#count` | How many elements a list has (also for objects) |
| `responseHeader.Content-Type` | A response header |
| `Fault.faultstring` | The text of a SOAP fault |
| `GetOrderResponse.Status` | An XML or SOAP element (path from the first body element) |

### Every returned field must be listed (unless you say otherwise)

By default the runner is strict: when an answer holds a field that has **no column** in the response sheet, the step fails with *Unexpected response path*. This catches fields that appear unexpectedly. A field that **has** a column is never unexpected: a blank cell in that row (any verb) means "not checked in this row", so nothing is reported for it.

* To check only some fields, set **assertonlyresponse** = `true` on the step.
* To ignore fields that came back empty and are not listed, set **ignoreempty** = `true`.
* To switch all checks off for a step set **assert** = `false`.

> **Example (use case: a big response, one check):** `GetOrder` returns 40 fields. Step `assertonlyresponse` = `true`, response column `{eq}GetOrder.status`, cell `CREATED`. Nothing else is compared.

### Optional fields

An **empty** cell in an equality column means "optional": when the answer does not contain that path, no check is made (the editor marks the cell as *not in the response*). A cell with a value is strict: a missing path fails.

### Using a response value later: extractvariable

`CreateOrder.id:orderId` in `extractvariable` keeps the field `id` of the answer of `CreateOrder` under the name `orderId` for the testcase run. Another way without a column: write `<From_response_CreateOrder.id_r>` where you need it (see [References and functions](references-and-functions.md)).

> **Example (use case: create, then read):** `CreateOrder` returns `{"id":"O-77"}`. `GetOrder` has the URL `http://host/orders/<From_response_CreateOrder.id_r>` and the expected column `{eq}GetOrder.id` = `<From_response_CreateOrder.id_r>`: the order read back must be the order created.

### Expected values that are not constants

The cell may hold references and generated values, several accepted values (`200 {or} 201`, see [OR and AND](or-and.md)), a verb of its own (`{contains}ok`) and a known-bug tag (`<bug: qa; ticket 4711>`). The **cell wizard** in the editor builds these for you.

### Use cases

* **Negative test:** `expectedstatus` 400 on the step, response column `{eq}Create.error.code` = `E_VALIDATION`.
* **List size:** `{eq}Search.results.#count` = `10`.
* **Header check:** `{contains}Download.responseHeader.Content-Type` = `pdf`.
* **Value from the database:** a SQL step `OrderRow` keeps `status`; the HTTP step asserts `{eq}GetOrder.status` = `<From_response_OrderRow.status_r>`.
