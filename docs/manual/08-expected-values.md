# Expected values

The **response sheet** says what a good answer looks like. Each column is a check: its header names the step and the value, its cells hold what you expect for each data row.

## The header

`{verb}Step.path` for example `{eq}GetOrder.statusCode` or `{gte}GetOrder.lines.#count`.

| Part | Meaning |
|---|---|
| `{eq}` | The verb: how to compare. No verb means equals |
| `GetOrder` | The name of the step |
| `statusCode`, `status`, `customer.city` | The path into the answer. `statusCode` is the HTTP status |
| `#count` | The number of items in a list |

## The cell

The value you expect. A cell can have its own verb: `{contains}CREATED`. An empty cell means no check (or the column's default).

## Verbs

| Verb | Passes when |
|---|---|
| `eq`, `ne` | equal / not equal |
| `contains`, `notcontains` | text contains / does not contain |
| `startswith`, `endswith`, `regex` | text starts, ends, or matches a pattern |
| `gt`, `gte`, `lt`, `lte` | greater, at least, less, at most (numbers) |
| `in` | the value is one of a list |
| `exists`, `notexists`, `empty`, `notempty` | the value is there / not there / empty / not empty |
| `size` | the number of items |

## Several accepted values

`200 {or} 201`, or `{gt}10 {and} {lt}20`: see [OR and AND](or-and.md).

## Values from other steps

`<From_response_Fetch.id_r>` in a cell compares with a value an earlier step returned; `<From_request_orderid_r>` with a value of this row's request data.

> **Example:** In the *Tour* example (Tools ▾ › Example instances), row H1 of testcase Http has `{eq}GetOrder.status` = `CREATED` and `{gte}GetOrder.lines.#count` = `2`. The mock server answers with status CREATED and two lines, so both pass.

## Reading a failure

A failed check names what it expected and what it got: `Assertion failed: status eq 'CREATED', actual 'PAID'`. The cell is marked red in the grid; **Failed cells only** shows only those.
