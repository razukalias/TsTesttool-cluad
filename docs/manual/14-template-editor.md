# Template editor

Opens from **Edit template…** in the step form. It edits the request body files under the instance's `Templates` folder.

* Use relative paths such as `requests/create-user.json` or `sql/find-user.sql`.
* Templates use **underscore variables** only, for example `_userId_`, `_token_` or `_requestId_`. The values come from the request columns of the step's data row.
* JSON and XML are syntax-checked. SQL and GraphQL files get basic checks. C# script templates must have content and need trusted scripts at run time.

> **Example:** `Templates/order.json` holds `{"customer": "_customer_", "sku": "_sku_", "qty": _qty_}`. The request sheet has columns `customer`, `sku` and `qty` for that step; each data row sends its own values.

Copying a step to another instance can copy its template and query files with it.
