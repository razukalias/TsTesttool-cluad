# Step types

Every row of the config sheet is a step with a **step type**. The step form shows the fields of its type; the ⓘ next to the type gives a short guide and a working example of the **Step config** (a small JSON text in the `stepconfig` column) with a **Use this example** button. The Complex instance template ([Instances](instances.md)) has a working step of every type.

Settings every step has: **Enabled**, **Stop on failure** (ticked by default), **Run asynchronously** ([Async steps](async-steps.md)), **Timeout**, **Wait (ms)**, **Authentication** ([Authentication](authentication.md)).

## HTTP

A normal web call.

| Setting | Meaning |
|---|---|
| Verb | GET, POST, PUT, PATCH or DELETE |
| Target URL | The full address. It may hold `_variable_` (a request column of this step) and `<From_response_Step.path_r>` (a value of an earlier step) |
| Template | The body file in `Templates`, e.g. `create.json`. Empty for GET and DELETE. Its `_name_` placeholders come from the data row |
| Expected status | The status the step must return, e.g. 201. Empty accepts any 2xx |

> **Example:** URL `http://127.0.0.1:8099/orders/<From_request_orderid_r>`, verb GET, expected status 200. The column `orderid` in the request sheet holds `O1` in row H1 and `O2` in row H2, so the step calls two different URLs.

Extra headers go in the Step config: `{"Headers": {"Authorization": "Bearer _token_"}}`.

## WCF (SOAP)

Target URL is the endpoint, the call is always POST. The template holds the operation element (for example `<GetOrder xmlns="http://tempuri.org/"><OrderId>_orderId_</OrderId></GetOrder>`); it is wrapped in a SOAP envelope for you.

* Step config: `{"SoapAction": "http://tempuri.org/IOrders/GetOrder", "SoapVersion": "1.1"}`.
* Expected values start at the body's first element: `GetOrderResponse.Status`. A fault is `Fault.faultstring`.
* A SOAP fault fails the step. For a negative test set **Expected status** to 500 and assert on `Fault.faultstring`.

## GraphQL

Target URL is the endpoint, verb normally POST. A **CaseQL** step works the same way (see CaseQL below). The query comes from a **Query file**, the **Template**, or the Query box (the file wins).

```
{
  "OperationName": "GetUser",
  "Inline": "query GetUser($id: ID!) { user(id: $id) { id name } }",
  "Variables": { "id": "_*userId*_" }
}
```

`_*column*_` reads a request column as a typed value (numbers stay numbers).

## CaseQL

Like a GraphQL step: Target URL is the endpoint, the query comes from the Template, a Query file or the Query box, Variables is a JSON object.

## SQL

| Setting | Meaning |
|---|---|
| Connection profile | A name defined under `Connections` in `appsettings.json` (SQL Server or SQLite) |
| Command | Text or a stored procedure; write parameters as `@name` |
| Parameters | A JSON object: `{"id": "_userId_"}` |
| Outputs | Copy values of the result into variables for later steps |

A select answers with its rows as a JSON array, so `OrdersOfCustomer.#count` counts them; an insert, update or delete answers `{"rowsAffected": n}`.

## File

Reads, writes and inspects files. See [File step](file-step.md) for every action and file type.

## Script

Runs a C# script (trusted scripts must be enabled in the instance settings). The returned value is the step's answer: `var qty = "_qty_"; return int.Parse(qty) * 2;` with `qty` = 21 gives `42`. A returned object can be read by path (`Calc.total`).

## If, For, ForEach, While

Control steps that run the steps inside them under a condition or repeatedly. See [Loops and conditions](loops-and-conditions.md).

## ActionManual

Pauses the row until a person presses **Pass** or **Fail** in the Action Manual tab of the Overview.

| Setting | Meaning |
|---|---|
| Message | The text the person sees. May hold `_column_` values and `<From_response_Step.path_r>` |
| Manual timeout (min) | How long to wait before the step fails (default 15) |
| Stop on failure | Ticked by default: a Fail, or the time running out, stops the row. Untick it to carry on |

> **Example:** `{"Message": "Open the order screen and check that order _orderId_ shows CREATED, then press Pass."}`

> **Warning:** A person has to answer, so unattended runs stall on this step. The Complex template keeps its ActionManual step disabled for that reason.
