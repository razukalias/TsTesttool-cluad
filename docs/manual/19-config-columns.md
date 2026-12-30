# Config sheet columns

The **config** sheet has one row per step. Every column is one setting; in the editor each has a field in the step form (with a ⓘ that opens its part of this page). Columns a step does not need can stay empty. A missing column simply means its default.

| Column | Default | In one line |
|---|---|---|
| [testcaseindex](#testcaseindex-and-testcase) | row number | The number of the testcase this step belongs to |
| [testcase](#testcaseindex-and-testcase) | – | The testcase's name |
| [stepname](#stepname) | – | The unique name of the step |
| [steptype](#steptype) | HTTP | What kind of step this is |
| [stage](#stage) | Test | Setup, Test or Teardown label |
| [enabled](#enabled) | true | Skip the step when false |
| [parent](#parent) | empty | The control step this step runs inside |
| [condition](#condition) | empty | The condition of an If or While step |
| [stepconfig](#stepconfig) | `{}` | The step type's own settings (JSON or `key=value;key=value`) |
| [templetsource](#templetsource) | empty | The body or query file |
| [targeturl](#targeturl) | empty | The address to call |
| [verb](#verb) | POST | The HTTP method |
| [contenttype](#contenttype) | from the template | json or xml |
| [header_*](#header) | – | A request header per column |
| [expectedstatus](#expectedstatus) | any 2xx | The status the answer must have |
| [wait](#wait) | 0 | Pause before the step |
| [timeout](#timeout) | the application timeout | The step's time limit in seconds |
| [responsetimeout](#responsetimeout) | empty | How long to wait for an answer, in ms |
| [async](#async) | false | Run in the background |
| [stoponfailure](#stoponfailure) | true | A failed step stops the row |
| [assert](#assert-assertenabled) | true | Check the response sheet at all |
| [assertonlyresponse](#assertonlyresponse) | false | Only the listed columns count |
| [ignoreempty](#ignoreempty) | false | Ignore empty unlisted fields |
| [manualtimeoutminutes](#manualtimeoutminutes) | 15 | How long an ActionManual step waits |

## testcaseindex and testcase

`testcaseindex` groups the rows of a testcase and links them to the request and response rows with the same index. `testcase` is its readable name.

**Use case:** Three steps `Login`, `CreateOrder`, `GetOrder` all have `testcaseindex` 1 and `testcase` `OrderFlow`. A second testcase `Refund` has index 2. Run only the refund with `--testcases 2`.

## stepname

The name other cells use: `Login.token`, `<From_response_Login.token_r>`, request columns `Login.user`. Names must be unique in the suite. Renaming a step in the editor renames its columns and references too.

**Use case:** Rename `Step1` to `Login`: the request column `Step1.user` becomes `Login.user` and `<From_response_Step1.token_r>` in later steps follows.

## steptype

`HTTP` (also `REST`), `WCF` (`SOAP`), `GraphQL`, `CaseQL`, `SQL`, `File`, `Script`, `Web` (`Browser`, `WebFlow`), `Desktop`, `Mail`, `WebSocket` (`SignalR`), `Program` (`PowerShell`), `FileServer` (`SFTP`, `FTP`), `Queue` (`RabbitMQ`, `Kafka`, `ServiceBus`, `MSMQ`), `ActionManual`, `If`, `While`, `For`, `ForEach`, `Transaction`, `Call`, `Poll`. See [Step types](step-types.md).

## stage

`Setup`, `Test` or `Teardown` (also `measure` and `cleanup`). It labels the step. The runner keeps the value, but it runs the steps in the order of the sheet: it does not move a `Setup` step first or run a `Teardown` step after a failure.

**Use case:** Label the login `Setup` and the logout `Teardown` so a reader sees the purpose at a glance.

## enabled

`false` skips the step (it is reported as skipped). Use it to park a step without deleting it.

**Use case:** The ActionManual step of the *Tour* example is disabled so unattended runs do not wait for a person; tick **Enabled** to try it.

## parent

The control step this step runs inside. In the step form it is a **drop-list**: *Top level*, then every If, For, ForEach and While of the testcase (a step cannot be put inside itself or inside its own children, so those are not offered). An If is offered twice: **then branch** (saved as `Name`) and **else branch** (saved as `Name:else`). In the cell it is the name, or `Name:else`. See [Loops and conditions](loops-and-conditions.md).

```mock
title: Step form · Inside (parent)
~ Inside (parent): Check  (If, else branch)  ▾
  Top level (not inside another step)
  Count  (For)
  Check  (If, then branch)
* Check  (If, else branch)
```

**Example:** an If step `Check` with a `Call` step in its then branch and a `Report` step that should run only when the check fails: choose `Check (If, then branch)` for `Call` and `Check (If, else branch)` for `Report`.

**Use case:** A `For` step `Count` and a step `Call` with parent `Count` repeat the call once per round.

## condition

The condition of an **If** or **While** step, for example `<From_response_Fetch.count_r> gt 2`.

**Use case (If):** Only create the order when the stock check said there is stock: `<From_response_Stock.available_r> eq true`.

**Use case (While):** Poll until the job is done: `"<From_response_Poll.state_r>" ne DONE` with `max=10;delayms=2000`.

## stepconfig

The settings that belong to the step type, as JSON (`{"outputs":"id=id"}`) or `key=value;key=value` (`from=1;to=5`). Each type's keys are in [Step types](step-types.md); the ⓘ next to the field gives an example you can use with one click.

## templetsource

The file with the request body (HTTP, WCF), the query (GraphQL, SQL) or the script. A relative path inside `Templates` (`requests/create.json`). **Edit template…** opens it. Placeholders `_name_` are filled from the data row.

**Use case:** `create-order.json` with `{"customer":"_customer_","sku":"_sku_"}` is shared by the steps `CreateOrderA` and `CreateOrderB`, each with its own request columns.

## targeturl

The address. May hold `_name_` and `<From_response_…>`; the **ƒx** button next to the field inserts a value from an earlier step. For GraphQL it is the endpoint; for SQL it is empty.

**Use case:** `https://api.test/customers/<From_response_Create.id_r>` calls the customer the previous step created.

## verb

`GET`, `POST`, `PUT`, `PATCH`, `DELETE`. Empty means POST.

## contenttype

`json` or `xml` (or a full media type such as `application/json`). Decides how the answer is read for the expected columns and how empty variables are removed from the body. Empty: taken from the template's extension.

## header_*

One column per request header; the part after `header_` is the header name: `header_Authorization`, `header_Content-Type`, `header_X-Request-Id`. The cell is the value and may hold `_name_`, `<From_response_…>` and `<guid>`.

In the form the header name box suggests common headers (Authorization, Accept, X-Request-Id, …) and every value has the **ƒx** button.

**Use case:** `header_Authorization` = `Bearer <From_response_Login.token_r>` and `header_X-Request-Id` = `<guid>` (a new ID per row).

## expectedstatus

A status `201`, a range `200-299` or a family `2xx`. The **▾** next to the field lists the usual ones. Empty accepts any 2xx. A status that does not fit makes the step fail even when the body is right.

**Use case:** A negative test expects `404` for a missing order, with `{eq}GetOrder.error` = `not found` in the response sheet.

## wait

Milliseconds to pause **before** the step: `500`. The **▾** next to the field offers no wait, 500 ms, 1 s, 5 s or asking a person. Use it to let a system settle. A text (not a number) makes the run pause for a person to confirm that message.

**Use case:** After `CreateOrder` give the backend time: `wait` = `2000` on the `GetOrder` step.

## timeout

The whole step's limit in seconds. Empty uses `RequestTimeoutSeconds` (300 by default).

## responsetimeout

How long to wait for the **answer** in milliseconds. When it takes longer the runner closes the connection and fails the step. Wins over `timeout`.

**Use case:** A health check must answer within a second: `responsetimeout` = `1000`.

## async

`true` runs the step in the background. The row ends when all background steps ended. See [Async steps](async-steps.md).

## stoponfailure

Ticked (default): when the step fails, the row stops (inside a loop, the loop's **On failure** decides how the loop ends). Unticked: the row carries on. Works for every step type, ActionManual included.

**Use case:** A cleanup step that may legitimately fail (`DeleteTempUser`) gets `stoponfailure` = `false`, so the rest of the row still runs.

## assert (assertenabled)

`false` skips all expected-value checks of this step (it is only counted as passed when it ran and had the right status).

## responsecheck

In the step form the three columns `assert`, `assertonlyresponse` and `ignoreempty` are **one drop-list, Response check**. The choice writes all three columns, so old workbooks and the runner are unchanged:

| Choice | `assert` | `assertonlyresponse` | `ignoreempty` |
|---|---|---|---|
| Strict: every response field must have an expected column (default) | True | False | False |
| Strict, but unlisted empty fields are fine | True | False | True |
| Only the fields I list (other response fields are ignored) | True | True | False |
| No checks (only the status is checked) | False | False | False |

**Example:** a response has 40 fields and you only care about `status`: choose *Only the fields I list* and keep one column `{eq}Step.status` in the response sheet. A response that sometimes returns empty optional fields you did not list (`"note": ""`): choose *Strict, but unlisted empty fields are fine*.

## assertonlyresponse

`false` (default): **every** field the response returns must be covered by a column in the response sheet, otherwise the step fails with `Unexpected response path`. `true`: only the columns you list are checked, other fields are ignored.

**Use case:** A response has 40 fields but you only care about `status`: set `assertonlyresponse` = `true` and keep one column `{eq}Step.status`.

## ignoreempty

With the strict default, fields that come back empty and are not listed are ignored when this is `true`.

## manualtimeoutminutes

For ActionManual steps: how long to wait for a person before the step fails (default 15).
