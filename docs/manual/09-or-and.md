# OR / AND in expected values

An expected-value cell normally has one check (the column's verb, or `{verb}value` in the cell).

## In one cell, inline: `{or}` and `{and}`
Write the checks one after another in the cell, separated by `{or}` / `{and}`. Each part may start with its own `{verb}`; without one it uses the cell's verb. This is the easiest form, and the one to use for references, because a `<From_response_…>` cannot sit inside `<or: …>`.

| Cell | Passes when |
|---|---|
| `200 {or} 201` | equals 200 or 201 |
| `{gt}10 {and} {lt}20 {or} 99` | (more than 10 and less than 20) or equals 99 |
| `<From_response_A.id_r> {or} <From_response_B.id_r>` | equals the id of A or the id of B |
| `{empty} {or} {eq}5` | empty or equals 5 |

The **cell wizard** (+ OR / + AND) writes this inline form. A value that itself contains the text `{or}` or `{and}` has to use the tag form below, and the wizard then writes that one for it. Both forms can be mixed in one cell, and cells written earlier with tags keep working and are shown as before (the wizard rewrites a cell in the inline form the next time you change it).

## In one cell, as tags: `<or: …>` and `<and: …>`
After the value, add `<or: …>` or `<and: …>`. Each can start with its own `{verb}`; without one it uses the cell's verb.

| Cell | Passes when |
|---|---|
| `200 <or: 201>` | equals 200 or 201 |
| `{gte}10 <and: {lt}20>` | at least 10 and less than 20 |
| `{gt}10 <and: {lt}20> <or: 99>` | (more than 10 and less than 20) or equals 99 |
| `{empty} <or: {eq}5>` is written `{empty}<or: {eq}5>` | empty or equals 5 |

* AND binds tighter than OR.
* All verbs can be combined except `size`. `exists`, `notexists`, `empty`, `notempty` fit OR best; with AND they are rarely useful.
* A `>` in a value is stored as `&gt;` and `&` as `&amp;`. The editor does this for you when it has to write a tag.
* Failure text: `Assertion failed: status eq '200' or eq '201', actual '500'.`

## For the whole column (header)
`{eq|contains}Step.path` — the value passes when any listed verb accepts it. In the editor: the verb button under the column letter, "…or also accept". Only OR exists at header level (all cells share one value per row, so AND of different verbs on one value is rarely meaningful; use `<and:>` in the cell).

## Assign actual value
Replaces only the cell's own value; your `<or:>` / `<and:>` checks stay.
