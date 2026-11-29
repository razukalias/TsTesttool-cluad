# Loops and conditions

Control steps contain other steps. A step is *inside* a control step when its **parent** is that step's name. In the tree the children are drawn below their control step.

## If

Runs the steps inside it only when the **condition** holds. Steps with the parent `Check:else` run when it does not.

| Condition | Meaning |
|---|---|
| `_status_ eq 200` | The request column `status` of this row is 200 |
| `<From_response_Fetch.count_r> gt 2` | The earlier step `Fetch` returned a count above 2 |
| `_country_ eq SE and not _skip_ eq yes` | Several comparisons combined |
| `cs: <From_response_Login.statusCode_r> == "200"` | Start with `cs:` for full C# |

The tree shows **T** or **F** next to the If step after a run. Its output is `<From_response_Gate.output_r>` (true or false).

### If: use cases

* **Branch on a response:** `<From_response_Fetch.count_r> gt 0`: process the items only when there are some.
* **Branch on data:** `_country_ eq SE`: Swedish rows call the Swedish service, others the default (put those steps under `Check:else`).

## For

Repeats with a counter. `from=1;to=5` runs 1 to 5, `step=-3` counts down, `var=i` names the counter (`_i_`). `stopwhen=_i_ eq 3` stops like a break; `skipwhen` skips a round like a continue. The default maximum is 10,000 rounds.

> **Tip:** the loop panel of the step form has a **Stop when…** and a **Skip when…** button (the condition builder) and, for ForEach, an **Insert value from a step…** button next to **Items**; there is no separate Step config box any more (use **Text** in the Step config area to see the raw text).

> **Tip:** in **Stop when** and **Skip a round when** write the loop's variable by its plain name (`i gte 3`, `item eq STOP`, `item.email empty`, `index gt 0`); `_i_` works too. In URLs, bodies and headers keep the underscores (`/orders/_i_`). The same works in the Condition of an If or While step inside the loop, for the innermost loop's variable (a While's counter is `round`). Put a word in quotes (`"i"`) when you mean the letter itself.

> **Example:** `from=1;to=5;stopwhen=i eq 3` with a child call to `/echo/count-_i_` sends two calls: `count-1` and `count-2`.

### For: use cases

* **Repeat a call 100 times** (`from=1;to=100`) to see that nothing leaks; the child uses `_i_` in a URL or body.
* **Retry until it works:** `from=1;to=5;stopwhen=<From_response_Check.statusCode_r> eq 200`.

## ForEach

Repeats once per item. The items can be a comma list (`items=a,b,c`), a JSON array, a list of an earlier response (`items=<From_response_Fetch.items_r>`), or the rows of a **data file** (`file=people.csv`), see [ForEach data sources](foreach-data-sources.md).

### ForEach: use cases

* **One call per item** the search returned: `items=<From_response_Search.ids_r>`, the child URL `/orders/_item_`.
* **One call per row of a file:** `file=people.csv`, the child body uses `_item.name_` and `_item.email_`.

## While

Repeats while the condition holds, checked before every round: `max=10;delayms=2000` polls every 2 seconds, at most 10 times. When the limit is reached the step fails (or continues, as you choose).

### While: use cases

* **Wait for a job:** poll `/jobs/42` while `"<From_response_Poll.state_r>" ne DONE`, `max=10;delayms=2000`.
* **Page through results:** loop while the answer holds a `next` link.

## The round number

Next to a loop step in the tree the editor shows **(n)**: the round it is in during a run, or the round it ended on. The output of a loop step is `<From_response_Loop.output_r>` (the counter value or the item) and `<From_response_Loop.index_r>` (the round from 0).

## When a step in a loop fails

What happens is set on the loop with **On failure**: stop (default), continue with the next round, or break out of the loop. The child step's own **Stop on failure** decides first whether the failure ends the row at all, so a step with **Stop on failure** unticked lets the loop go on.

> **Tip:** In a loop with an ActionManual child, untick **Stop on failure** on the ActionManual step if a person pressing Fail in round 3 should not end rounds 4 to 10.

Running only a loop (its ▶ button) also runs the steps inside it. For steps that run in the background see [Async steps](async-steps.md).
