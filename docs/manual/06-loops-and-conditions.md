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

> **Example:** `from=1;to=5;stopwhen=i eq 3` with a child call to `/echo/count-_i_` sends three calls, `count-1` to `count-3`: **Stop when** is checked after each round.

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

## Poll: wait until

A **Poll** step repeats the steps inside it **until** its Condition holds: waiting for a job to finish, a record to appear, a mail to arrive. It is a While turned around: the steps run **at least once**, then the condition is checked; while it does not hold the step waits and tries again.

| Step config | Default | Meaning |
|---|---|---|
| `max` | 30 | Most tries. |
| `delayms` | 1000 | Wait between tries (ms). |
| `timeoutms` | – | Gives up when the whole wait took longer than this (checked between tries). |
| `onlimit` | fail | `fail` makes the step fail when it gives up; `continue` goes on with the next step. |
| `onfailure` | stop | What happens when a step inside fails: `stop`, `break` (ends the wait) or `continue` (tries again). |
| `rows` | yes | `no` writes no result row per try. |

Example: Condition `<From_response_Job.state_r> eq DONE`, `max=20;delayms=2000`, with the HTTP step `Job` inside, checks the job every 2 seconds, at most 20 times. The try number is `_round_` (from 1) and `<From_response_Wait.output_r>`. Put a Transaction around a Poll to time the whole wait.

## Transaction

Groups the steps inside it into **one named transaction with one time**, like a business action in a load test ("Open case", "Save case"). It sends nothing itself and runs its steps once, in order.

| Setting | Key | Meaning |
|---|---|---|
| Transaction name | `name` | What it is called in the report. Empty: the step's name. |
| Limit | `sla` | The longest time it may take: `2000` (ms) or `2 s`. When it takes longer the step fails ("Transaction 'Open case' took 2400 ms, more than its limit of 2000 ms"). Empty: no limit, the time is only reported. |
| When a step inside fails | `onfailure` | `stop` (default) ends the data row, `continue` goes on with the next step. |
| Result row | `rows` | `yes` (default): a small result row whose output is the time in milliseconds. |

The time runs from the first step inside starting to the last one ending (waits included). Every transaction of the run is summed per name in the run's `transactions_*.json` and the log: how many, the average, the 95th percentile, the maximum and how many went over the limit. A Browser step in Hybrid load and a Requests only step already make transactions of their own actions; a Transaction step does the same for any steps.

*Examples:* `name=Open case;sla=2000` around a Login step and a Search step; the response sheet column `{lt}Open.output` = `2000` checks the time too. Later steps can read it as `<From_response_Open.output_r>`.

## Call: one testcase inside another

A **Call** step runs the steps of **another testcase** here, one after the other, in the row's own session: the cookies, the values taken from answers and the browser are shared with the steps around it. Write a login once as its own testcase (`Login`) and call it from every testcase that needs it (Step config `testcase=Login`).

* The called steps take their request columns from the **calling row**: give it the columns the called steps use (`Login.user`, `Login.password`, or shared columns). Their expected values come from the called testcase's own response sheet, row with the same data id, when it has one.
* Later steps read what the called steps gave as `<From_response_Token.access_r>` (the called step's own name).
* A testcase may call another one, up to 8 levels deep. A Call to a testcase that is not there, or to itself, is an error (the validator says so before the run).
* The called testcase also runs on its own when the whole workbook runs: untick it in the run list if you do not want that.
* Control steps (If, For, Transaction …) inside the called testcase work as usual.

## The round number

Next to a loop step in the tree the editor shows **(n)**: the round it is in during a run, or the round it ended on. The output of a loop step is `<From_response_Loop.output_r>` (the counter value or the item) and `<From_response_Loop.index_r>` (the round from 0).

## When a step in a loop fails

What happens is set on the loop with **On failure**: stop (default), continue with the next round, or break out of the loop. The child step's own **Stop on failure** decides first whether the failure ends the row at all, so a step with **Stop on failure** unticked lets the loop go on.

> **Tip:** In a loop with an ActionManual child, untick **Stop on failure** on the ActionManual step if a person pressing Fail in round 3 should not end rounds 4 to 10.

Running only a loop (its ▶ button) also runs the steps inside it. For steps that run in the background see [Async steps](async-steps.md).
