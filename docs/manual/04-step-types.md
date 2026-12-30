# Step types

Every row of the config sheet is a step with a **step type**. The step form shows the fields of its type; the ⓘ next to the type gives a short guide and a working example of the **Step config** (a small JSON text in the `stepconfig` column) with a **Use this example** button. **Tools ▾ › Example suites…** ([Example suites](instances.md#example-suites)) adds a small working example of any type.

Settings every step has: **Enabled**, **Stop on failure** (ticked by default), **Run asynchronously** ([Async steps](async-steps.md)), **Timeout**, **Wait (ms)**, **Authentication** ([Authentication](authentication.md)).

> **Tip:** the **Step config** area of the step form has two views. **Guided** shows the fields of the step type; **Text** shows the StepConfig text itself. Both edit the same cell. Next to many fields the **ƒx** button inserts a value from an earlier step, a data column or a generated value, and **▾** offers ready-made values (status codes, waits).


> Every setting of every step type, with its StepConfig name and default, is listed in [Step settings](step-settings.md).

## HTTP

A normal web call.

| Setting | Meaning |
|---|---|
| Verb | GET, POST, PUT, PATCH or DELETE |
| Target URL | The full address. It may hold `_variable_` (a request column of this step) and `<From_response_Step.path_r>` (a value of an earlier step) |
| Template | The body file in `Templates`, e.g. `create.json`. Empty for GET and DELETE. Its `_name_` placeholders come from the data row |
| Expected status | The status the step must return, e.g. 201. Empty accepts any 2xx |

> **Example:** URL `http://127.0.0.1:8099/orders/<From_request_orderid_r>`, verb GET, expected status 200. The column `orderid` in the request sheet holds `O1` in row H1 and `O2` in row H2, so the step calls two different URLs.

Extra headers go under **Headers** in the step form, which are the `header_…` columns of the config sheet: `header_Authorization` = `Bearer _token_`.

### Use cases

* **Smoke test:** GET `/health`, expected status `200`, response column `{eq}Health.status` = `UP`.
* **Create and read back:** `Create` (POST, template `order.json`) then `Get` with the URL `/orders/<From_response_Create.id_r>`; the expected `{eq}Get.customer` = the customer you sent.
* **Negative test:** POST an empty body, `expectedstatus` = `400`, `{eq}Create.error` = `customer is required`.
* **Same call for many data rows:** one step, ten data rows with different `orderid` values.
* **Login once, call many:** a `Login` step, then every later step with `header_Authorization` = `Bearer <From_response_Login.token_r>` (or use an [authentication profile](authentication.md)).

## WCF (SOAP)

Target URL is the endpoint, the call is always POST. The template holds the operation element (for example `<GetOrder xmlns="http://tempuri.org/"><OrderId>_orderId_</OrderId></GetOrder>`); it is wrapped in a SOAP envelope for you.

* Step config: `{"SoapAction": "http://tempuri.org/IOrders/GetOrder", "SoapVersion": "1.1"}`.
* **User name** and **WS-Security password** add a WS-Security UsernameToken to the header. The password is never shown: press **Set password…**, type it once, and it is saved encrypted (`enc:v1:…`, bound to this computer and user, exactly like the SQL password, see [SQL](#sql)); the runner decrypts it in memory when the call is made and the logs show `***`. A `_password_` column placeholder still works and is taken from the data row.
* Expected values start at the body's first element: `GetOrderResponse.Status`. A fault is `Fault.faultstring`.
* A SOAP fault fails the step. For a negative test set **Expected status** to 500 and assert on `Fault.faultstring`.

### Use cases

* **Call a legacy service:** template with the operation element, `SoapAction` in the step config; assert `{eq}GetOrder.GetOrderResponse.Status` = `SHIPPED`.
* **Call a service that needs a login:** `User name` = `svc_orders`, press **Set password…** and type the password. The envelope sent gets `<wsse:Username>svc_orders</wsse:Username>` and the decrypted password; the log shows `<wsse:Password …>***</wsse:Password>`.
* **Expected fault:** a missing order returns a SOAP fault; set `expectedstatus` = `500` and assert `{eq}GetMissing.Fault.faultstring` = `Order NOPE not found`.

## GraphQL

Target URL is the endpoint, verb normally POST. A **CaseQL** step works the same way (see CaseQL below). The query is the **Template** (the Template tab of the step form). Older workbooks may still use a query file or an inline query: the runner keeps reading them, and the form shows them while a step has them.

```
{
  "OperationName": "GetUser",
  "Variables": { "id": "_*userId*_" }
}
```

`_*column*_` reads a request column as a typed value (numbers stay numbers).

### Use cases

* **Query by variable:** `Variables` = `{"id": "_*orderId*_"}`, assert `{eq}GetOrder.data.order.status` = `PAID`.
* **Query in a template:** `Templates/get-order.graphql` holds `query GetOrder($id: ID!) { order(id: $id) { id status } }`; the step's template is that file, so several steps can share it.

In the form **Variables** are rows of a name and a value. The **ƒx** button next to a value inserts a value from an earlier step or a data column.

## CaseQL

Like a GraphQL step: Target URL is the endpoint, the query comes from the Template, a Query file or the Query box, Variables is a JSON object.

### Use case

Use it exactly like GraphQL when the service calls its endpoint CaseQL.

## SQL

| Setting | Meaning |
|---|---|
| Database | `SqlServer`, `PostgreSQL`, `Oracle`, `MySQL` (MariaDB too) or `Sqlite` |
| Connection string | The whole connection string, with `{password}` where the password goes |
| Password | **Set password…** saves it encrypted; see below |
| (older workbooks) Connection profile | A name under `Connections` in `appsettings.json`. Still works; the form shows it only while a step has it |
| Command | The Template (the SQL text, with parameters as `@name`; Oracle: `:name`), or for a stored procedure its name in **Procedure** |
| Parameters | Rows of a name and a value (`id` = `_userId_`); the value may be a number, text, `_column_` or a `<From_response…>` reference |
| Outputs | Copy values of the result into variables for later steps |

### Connection string and password

The step carries its own connection. Nothing has to be added to `appsettings.json`.

```mock
title: SQL settings · OrderRow
~ Database: SqlServer
~ Connection string: Server=db1;Database=Shop;User Id=app;Password={password};TrustServerCertificate=true
~ Password: •••••••• saved (encrypted for this computer and user)   [Change password…] [Remove]
~ Command type: Text
| Parameters | id | <From_response_Create.id_r> |
```

1. Pick the database. Nothing has to be installed on this computer for any of them.
2. Write the connection string and put `{password}` where the password belongs (`Password={password}`). Leave the marker out when there is no password; a SQLite file needs none: `Data Source=Files/sample.db`.
3. Press **Set password…**, type it once. It is encrypted (AES-256) before it is written, and the workbook cell holds only `enc:v1:…`. The runner decrypts it in memory when the step runs; the logs show the connection string with the password hidden.

> **Example:** `Server=db1;Database=Shop;User Id=app;Password={password};TrustServerCertificate=true` with the saved password `S3cret;pw` connects as `app`. The password may contain `;` or quotes; it is quoted for you.

> **Warning:** The key that decrypts the password is a file that stays on **this computer, for this user** (`secret.key` in your application-data folder `DataEngine`). A workbook that is copied to another computer or opened by another user cannot read the password: the step fails with "set the password again with Set password…". On a CI machine open the suite once under the CI account and press **Set password…**, or keep using a profile in `appsettings.json` with `${DB_PASSWORD}` (see [Runner and CLI](runner-and-cli.md)).

> **Tip:** Never type the password into the connection string itself: it would be saved in clear text in the workbook. The logs hide any `Password=` or `Pwd=` value of the connection string, but the workbook cell would still show it.

**A connection string for each database:**

| Database | Connection string |
|---|---|
| `SqlServer` | `Server=db1;Database=Shop;User Id=app;Password={password};TrustServerCertificate=true` |
| `PostgreSQL` | `Host=db1;Port=5432;Database=shop;Username=app;Password={password}` |
| `Oracle` | `Data Source=db1:1521/SHOPSERVICE;User Id=app;Password={password}` |
| `MySQL` | `Server=db1;Port=3306;Database=shop;User ID=app;Password={password}` |
| `Sqlite` | `Data Source=Files/sample.db` |

**What is different per database:**

* **Oracle:** parameters are written `:id` in the SQL (the name under Parameters is `id`), one statement per step (a block `begin … end;` is one), and column names come back in capitals: `{eq}OrderRow.STATUS`. Upper and lower case do not matter when a later step reads them.
* **PostgreSQL:** a parameter from the data is text; the database turns it into a number or a date where the column needs one. Where it cannot know, write the type: `@day::date`. A function is called with `select * from my_function(@id)`; Command type `StoredProcedure` is for a real procedure (`CALL`).
* An array column is a list in the answer; the databases' own types (an interval, an IP address) are text.

A select answers with its rows as a JSON array, so `OrdersOfCustomer.#count` counts them; an insert, update or delete answers `{"rowsAffected": n}`.

### Use cases

* **Check the database after an API call:** `select status from orders where id = @id` with `Parameters` = `{"id": "<From_response_Create.id_r>"}`; assert `{eq}OrderRow.status` = `CREATED`.
* **Prepare data:** an `insert` step before the test (`rowsAffected` = 1) and a `delete` step with `stoponfailure` unticked as cleanup.
* **Use a database value in a call:** `Outputs` = `{"firstOrder": "id"}`, then the URL `/orders/_firstOrder_`.

## File

Reads, writes and inspects files. See [File step](file-step.md) for every action and file type.

### Use cases

* **Data from a file:** `Read` `Files/people.csv` as rows, then loop over `<From_response_ReadCsv.rows_r>`.
* **Check an upload:** `Info` of the downloaded `report.pdf`: assert `{gte}Report.sizeBytes` = `1000` and `{eq}Report.pages` = `3`.
* **Produce a file:** `Write` an `.xlsx` from rows, hand it to another system.

## Script

Runs a C# script on the computer of the runner, with your rights (only use suites from people you trust). The code is the **Template** of the step (a `.csx` file in Templates); **Edit script…** opens it with C# suggestions, Validate and Add variable. The returned value is the step's answer: `var qty = "_qty_"; return int.Parse(qty) * 2;` with `qty` = 21 gives `42`. A returned object can be read by path (`Calc.total`).

### Use cases

* **Calculate a signature** for a header: return the HMAC of the body.
* **Prepare a value** (`DateTime.Today.AddDays(30).ToString("yyyy-MM-dd")`) that no token gives.
* **Compare two responses** in code and return `{ equal = true }`; assert `{eq}Compare.equal` = `True`.

## Web (Browser and WebFlow in one)

The step type list has one entry, **Web**, for a web page or flow. At the top of its settings, **How it runs** chooses the mode; each mode shows only its own tabs and settings, and a badge says it (Web · Hybrid load).

| How it runs | What runs | Stored in the workbook as | Tabs |
|---|---|---|---|
| Real browser | every row runs the script in its own browser | Browser | Script, Browser, Debug |
| Lite browser | every row runs the script, many rows share one hidden Chrome | Browser + `LiteBrowser` | Script, Browser, Debug |
| Hybrid load | row 1 a real browser that records, the next rows lite browsers, the rest send its requests | Browser + `HybridLoad` | Script, Requests, Browser, Timing and checks, Debug |
| One user only | the first row that gets here runs it, the others skip it | Browser + `OneUserOnly` | Script, Browser, Debug |
| Record requests | the browser runs and what it sends is saved as a requests file | Browser + `SaveAsWebFlow` | Script, Requests, Browser, Debug |
| Requests only | no browser: every row sends the recorded requests | WebFlow | Recording, Requests, Timing and checks |

The runner is the same as before: a Browser or WebFlow step in an older workbook opens as Web with its mode read from its settings. Choosing **Requests only** makes the step a WebFlow step whose Template is the recorded requests (the Record requests file, else the hybrid recording); the script is kept (`WebScript`) and comes back when a browser mode is chosen again (the requests file is then kept in `WebRequests`).

**Timing and checks** of a hybrid load: the load users now use the same pauses and sending again as a Requests only step (`Think`, `WaitBetweenMs`, `RetryCount` …).

### Recorded requests: date, Record again, which recording the load users use

The Requests tab shows the recorded requests: when they were recorded, how many, and how many of my changes. The browser user (row 1) records again every run and writes the file. **Start load users with** decides what the load users use meanwhile: *last run* (they start at once with last run's requests when the script is the same) or *new recording* (they wait for this run's). **Keep this recording** freezes the file: row 1 only measures. **Record again** deletes the file, so the next run makes a new one (use it after the site or this program changed).

### View requests: a list with a filter, and my changes

**View requests…** opens the recorded requests as a list: a find box (address, body, value names and patterns) and chips **Pages · Background · Noise · Linked · Failed · Changed**. Marks: 🔗 a linked value, ⚠ failed in the last run (with **Open comparison**), ✎ my change, ✂ left out. A request shows its address, body, the values it takes from its answer (from and pattern), its checks (page title, status) and its headers.

In Hybrid load and Requests only a request can be changed: **Leave out this request**, another address or body (`{{name}}`, `{{= … }}` formulas), another pattern for a value, other checks. **Save my change** keeps the change in the step (`RequestChanges`), not in the file: a new recording writes a new file, and the changes are put on it again, matched by method, path and which one with that path it is (the first, the second …). A change whose request is no longer in the recording is reported in the step's checks. **Undo my change** takes it back. In Record requests the list is read only.

### Uploading a file in Hybrid load and Requests only

A file the browser sent (a *Choose file* field or a script that sets the file) is kept in the recording as a real **multipart** upload: each field and each file (up to 5 MB) with its name, file name and type. The load users send it as a proper multipart body, byte for byte, and the fields can hold `{{name}}` like any other request.

To let each row send a file of its own, give the data row a column **`UploadFile`** (or **`UploadFile_<field>`** for one field when the form has several files) with a path under the workbook folder, for example `Files/case42.pdf`. The file name and type follow that file. A file bigger than 5 MB is not kept in the recording: the rows must then name one in `UploadFile`. **View requests…** shows the parts of an upload. A recording made before this version has no file in it: delete the `.hybrid.json` (or press **Record again**).

## Browser

Drives a real browser (Chromium, Firefox or WebKit) with a Playwright C# script, for flows that need a page: log in, fill a form, check what the page shows. The script is the **Template** of the step.

The settings of a Browser step are in the **Browser** tab at the top of the step form (next to Config, Template and Notes; it only shows for Browser steps), with the inner tabs *Recording*, *Browser* and *Debug*.

**Record…** opens a browser. Do the flow by hand: every click, typed text, tick and choice is listed as an action you can reorder, delete or give a **request column** (the typed value then comes from the data row). **Add check** adds a check that the page shows some text or the address or title contains it. **Use this script** writes the script as the step's template. A password is never written into the script: it is read from a request column named `password`.

| Setting | Meaning |
|---|---|
| Browser | default (Edge, else Chrome, else Chromium), msedge, chrome, chromium, firefox or webkit |
| Window | headless (default) or visible |
| Browser | `default` (new steps, the recorder and an empty value): the browser installed on this computer, **Edge first**, then Chrome, then the Chromium that Playwright installs; the log names the one that was used. Or write `msedge`, `chrome` (the installed browser; sites trust it more than Playwright's own Chromium), `chromium`, `firefox` or `webkit`: a browser that is written down is used as it is and the step fails if it is missing. To put another browser first on one computer (a build machine without Edge, say) set the environment variable `TST_DEFAULT_BROWSER`. There is no separate channel setting (an older `Channel` key in StepConfig still works and wins). |
| `NaturalBrowser` (StepConfig) | `true` by default: the browser starts without the flags that announce "automated browser" |
| Timeout (seconds) | Limit for each page action, default 60 |
| Screenshot | onfailure (default), always or never; saved in the Screenshots folder |
| Viewport width / height | Page size, default 1280 x 720 |

In the script `page`, `context`, `browser` and `Runtime` are ready; `_column_` reads a request column. A returned value is `<Step>.output`; the page address, title and visible text (`url`, `title`, `text`) are also outputs. Assertions on the step's response check the returned value, or the page text when the script returns nothing, so `{contains}Welcome` works.

In the recorder, **Add check** adds a check by hand; in the browser, select some text and press **Alt+A** to add a check that the page shows it. A link or button is found by its whole name, and when the page has several identical ones the recorder adds its position (`.Nth(2)`). Sites with strong bot protection (CAPTCHAs, Cloudflare) can still block an automated browser: use the installed Chrome or Edge as the channel, or ask for the test computer to be allowed in the site's settings.

**The bar in the recorded page.** A small bar at the top of the recorded page (⇅ moves it to the bottom) has four modes:

- **Record** is the normal mode: clicks and typing become actions.
- **Assert**: hover shows an outline and a label; click an element (it is not clicked on the page) and a popup offers the checks that fit it, with the current value filled in and editable before you press **Add**: a text field (value, empty, editable or read-only, placeholder), a dropdown (selected value, number of options), a checkbox or radio (ticked or not), a button (enabled or disabled, text), a link (text, target), an image (alt text, source) and any other element (exact text, contains text, visible). When an item was clicked but you want the list, choose **Select the parent element** in the popup (then *Number of items* is offered for a list or *Number of rows* for a table). A check is added to the action list and the bar returns to Record. **Esc** leaves the mode.
- **Pick locator**: click an element to copy the C# that finds it to the clipboard (shown in the recorder's status line). Nothing is added to the script.
- **Page**: address contains or equals, title contains or equals.

Every check is an `Assertions.Expect(...)` line. When it fails, the step fails and the message says what was expected and what was found. Put a request column name next to a check value in the action list to compare with the data row instead of the recorded text. The bar returns to Record when a new page loads.

**Waiting for slow pages.** Playwright already waits for an element to exist, be visible and stand still before it clicks or types, and a check (`Assertions.Expect`) retries until it is true or the timeout ends. What it cannot know is whether the page is *ready*: a button can be visible before its code is attached, a list can arrive after the page, a redirect can come a second after a click, and the page text that becomes the step's result is read right after the script. For those cases:

- **Wait** on the bar in the recorded page: click an element and choose *Wait until it is visible* or *Wait until it is gone* (a "Loading…" text or a spinner). **Page** on the bar offers *Wait until the address contains…*, *Wait until the network is quiet* (up to N seconds, then the script carries on) and *Pause (milliseconds)*.
- **＋ Add** in the recorder window adds the same waits by hand (*Wait: address contains*, *Wait: network quiet (seconds)*, *Pause (milliseconds)*). A pause can take its value from a request column, so one workbook can run slow and fast.
- **Pause between actions (ms)** in the step settings waits that long between every action of the script: a first aid when you don't yet know where the page is slow. Better to insert a wait where it matters.
- **Settle before reading the page (s)** waits up to that long for the network to go quiet before the page text is read for the step's result.

The mock server's wizard has **A slow website** to try all of this against (see the Mock server chapter).

**New tabs and popup windows.** A link with `target="_blank"` or a script that opens a window (also a popup without an address bar, as used by sign-in and payment pages) is recorded: the action list shows *A new tab opened*, the actions in it belong to that tab, and the script becomes `var page2 = await page.RunAndWaitForPopupAsync(async () => { …the click… });` followed by `page2.…` lines. Tabs are numbered in the order they open (`page`, `page2`, `page3`). A tab that opens without a click or key press is picked up by its position (`context.Pages[n]`). The bar is shown in every tab.

**Small popup windows.** Many sites open a popup with a fixed small size (often an upload or picker window). In a small window, buttons can be hidden (the page shows its narrow layout) or out of reach, so a click waits until its time limit and fails, while it works once you make the window bigger. The recorder and visible runs therefore make such a popup at least as big as the window that opened it, and ignore the page's own `resizeTo`. To keep the size the site asks for, set **Popup windows** to *as opened*. Headless runs and a fixed **Page size** give every page the full size anyway.

**Addresses you type.** An address typed into the address bar of the recorded browser, and going back or forward, are recorded as an "Open …" action in the tab where it happened (`await page2.GotoAsync(…)` for the second tab). What your own recorded actions cause is left out: a click that loads a page, a redirect right after it, a change of only the `#fragment`, and the first page of a popup that a page opened (the "new tab opened" action covers it). The window for "caused by an action" is 2.5 s after the last recorded action.

**Cutting a recording into steps.** Every action in the recorder has a **✂** button: *start a new step after this action*. A divider with a name appears (change the name as you like; ✕ takes the split away). When you press **Use script**, the part above the first divider stays in the step you opened the recorder for, and each part after a divider becomes a new Browser step right behind it, with its own script file (`<name>-recorded.csx`). The browser is shared for you: the first step shares it, each later step works in the browser of the one before it and shares it on, and the last one closes it (a step that already shared or borrowed keeps that choice at the ends). The settings of the step (browser, window, pause, …) are copied. A part that goes on starts with the tabs the step before opened (`var page2 = Tab(1);`) if it uses them. A tab keeps the number it got when it opened, also after other tabs were closed (`Tab(n)` is the n-th tab the browser opened; the first page is 0). Asserts judged by a response column get that column in the step they ended up in: a column this recording made moves with its action (its expected values, also ones built in the cell wizard, stay), and a column that was there before is left alone and the new step gets one of its own. Values typed from request columns work in every part, because the request columns belong to the data row. Works in new recordings and in **✎ Edit recording…** of an old one. Limit: undoing a split means undoing each new step (one Undo per step).

**Page checks in the response sheet.** "The page shows …", "The address contains …" and "The title contains …" write their text into a response column of the step at once (`page text`, `address`, `title`; a second one gets a number): the column header is `contains` + `Step.name`, the first data row holds the recorded text, and the script only reads the page into it. Untick *Page checks (text, address, title) get a response column* in the recorder window to keep them in the script, or switch one action back with its *judge* box.

**Expected value with the cell wizard.** Every value check in the action list has a **✦** button. On a check the script judges, **✦ expected value…** moves the expected value into a response column and opens the cell wizard on it: verbs (`{eq}`, `{contains}`, …), `{or}` lists, `<from …>` references to earlier steps and a value per data row. On a check a column already judges, **✦** opens the wizard on that column.

**Choosing how an element is found.** The recorder picks the best locator itself (test id, then a stable id, then role and name, label, placeholder, text, CSS path; an id with a run of three or more digits looks generated and is not preferred), but under each action that has more than one way a **Find by** list shows every attribute that finds the element: `id`, `name`, `type`, `title`, `alt`, `aria-label`, `href`, `placeholder`, `data-*`, the classes, the text, and combinations such as `name + type`. Each line says how many elements on the page it matches: **1 match, unique** is safe; *2 matches, number 2 used* means the script adds a position (`.Nth(1)`). The unique ones are listed first. Choosing a line changes the action and the script at once; the frames and tab of the action are kept. The list is saved with the script. In **Pick locator** mode the same list appears under the status line of the recorder window: choosing a line copies that locator.

**Judged by a response column.** A value assert (*value equals*, *text equals/contains*, an attribute, a count, the address or title) has a choice in the recorder window: **the script judges it** (as before) or **a response column judges it**. With a column, the script only reports what the page shows (`Capture("Total", …)`) and the response sheet judges it: the column `{eq}Step.Total` is added to the response sheet if it is not there (or pick one the sheet has), with the recorded value as the expected value in the **first data row**. The **✦** button opens the cell wizard on that cell, with every function of the table view (verbs, `{or}`, `<From_response_…>`, a different value per data row). A row whose cell is empty is not checked. The verb of a new column follows the assert (`eq`, or `contains` for *contains*).

**✦ in the Assert panel: straight to a column.** While you record, every check in the panel on the page has a **✦**. It opens a small form there: the **column** (a name is suggested from the field's id; ▾ lists the columns the step has), the **rule** (equals, contains, is one of, …), the **expected value** and **Put it in every row** (off: only the first data row; a cell that has a value keeps it). **Add to column** makes the response column, and the *Added* list says where the check went. A column that exists keeps its own rule. **✕** takes the check back, and with it the column it made. **Add** beside it works as before: the script judges.

**Assert all fields of a form.** In Assert mode, click a field and choose **Assert all fields of this form (with their values now)**: a list of every field with the value it has now opens in the page; untick the ones that should not be checked and press **Add N checks**. Passwords, hidden fields and buttons are left out. Up to **Form fields get a response column each up to [15]** fields, each field gets a response column of its own (named after its label); a bigger form keeps the values in the script. The limit is a field in the recorder window. **✦ Put them in columns…** shows a column name beside each field first: change the names, untick what you do not want, then **Add N to columns** (no limit).

**Counting what a container holds.** In Assert mode, click an element that contains other things (for example the `div` around a list of links, or press *Select the parent element*): the popup offers **Number of links inside**, **buttons**, **images**, **fields**, **list items**, **rows**, **headings** (only the ones that are there), **Number of items directly inside**, and **Number of matches of a selector inside** where you type a CSS selector (`.card`, `a.menu`). The number found now is the expected one; edit it before pressing Add. Like other value checks it can be judged by a response column.

**Lists: names, values, selected.** For a drop-down, a list (`ul`/`ol`), a listbox, a menu, a radio group, a tab list or a table, the Assert popup also offers **Item names (all, in order)**, **Item values (all, in order)** and **Selected item(s)**; the expected text is the items joined with `|` (for example `Apple|Banana|Cherry`; spaces around the bars do not matter). **All of the above** adds names, values, selected and the number in one click. For a table, click a cell and press **Select the whole table**: the popup then offers **Column titles** and one **Column "Name": all cells** entry per column. Click an item of a list and press *Select the parent element* to reach the list itself. Like every value check, the expected text can be edited before adding, taken from a request column, or judged by a response column (✦ wizard); the check waits up to 5 seconds for the list to look as expected and then fails with what was expected and what was found. Not covered: lists loaded in pieces while you scroll (only the items in the page are read) and an item's own attributes other than its value.

**Letting the page settle.** Playwright waits for the element an action needs (there, visible, still, enabled, not covered), but not for what a page does in the background after a click: a list filled a moment later, a value checked by the server, a frame that reloads. With **Wait for the page to settle after each action** = *on* (new recordings start with it on), the step waits after each action until the page is quiet: no request of its own open, no change to its elements for 300 ms, frames loaded. It waits only as long as the page is busy (a quiet page not at all), at most **Settle at most (ms)** (3000); a page that never goes quiet (a clock, a ticker) waits that long and goes on, and the result's *notSettled* says where. Requests of analytics, chat and monitoring services, event streams and requests open longer than 5 s do not count. In a script, `SettleMaxMs` is the limit and `SettleNotes` the lines about actions that did not settle.

**An action's own wait and retry.** Every row of the action list has two small boxes. **Wait (ms)** is the wait after that action; empty (it shows the step's value in grey) means the step's *Pause between actions*, a number **replaces** it for that action only, and `0` means no wait. **Retry** (↻) is how many more times the action is tried when it fails before it did anything (the element is not there, covered or not ready yet, or a check does not hold yet); empty means the step's *Retry a failed action*, a number replaces it, `0` means never for this action. An action that may already have acted (Playwright says it performed the click, or it was waiting for the popup or download the click should cause) is never tried again, so *Save* is not clicked twice. Both are kept in the script as a comment above the action (`// tst-action: wait=200 retry=0`) and come back when the recording is opened again; the runner does the waiting, also headless and in the Runner. The step's result says which actions needed more tries (*actionRetries*: "Action 5 passed on try 2 of 3"). For a pause from a request column, use the Pause action. In a script written by hand the same is available: `await Try(4, 2, async () => { await page.ClickAsync("#save"); });` tries the action up to 2 more times (−1: the step's setting), `await After(4, 500);` waits 500 ms (−1: the step's `ActionPauseMs`); `RetryActions` and `RetryActionWaitMs` hold the step's retry settings and `RetryNotes` the lines about extra tries.

**Naming actions.** Every row of the action list has a **name** box; the name shows first in the list ("Start the order · Click button 'Go'"), is saved as a comment above the line (`// tst-name: Start the order`, kept when the recording is edited later), and a run that fails at that line says so: `Action "Start the order": …`. To name while recording tick **✎ Name each** on the toolbar in the page: a click on an item then waits (nothing happens on the page), a box offers a name made from the item ("Click Create account", "Fill Full name", "Tick Subscribe"), and **Save** (or Enter) makes the click for real and records it with the name; **No name, just do the click** records it unnamed and Esc cancels the click. Because the name is asked before the click happens, a button that opens a new page or a list that closes when the focus moves cannot get in the way. A click into a field is named too, and the name goes to what is typed there; a native drop-down opens after Save and the chosen item is recorded with the name. In **Assert** mode the popup of checks has a "Name for the check you add" box (with the box ticked). Untick the box and recording is fast again. The name also leads the action's title in the step-through and progress panel.

**How the recorder chooses how to find an element.** In this order, the first way that finds exactly this one element is used: a test attribute (`data-testid` …), an id that does not look generated, the name of a button or link, the label or placeholder of a field, then an attribute that is meant to stay (the field's `name`, `aria-label`, `formcontrolname` or an application `data-*`), the shown text, and last the position in the page. Two things make it more careful on real sites: an id, class or attribute value that looks made up by a framework (a run of three or more digits, a hash such as `css-1x9f3a`, a uuid, `:r1:`) is not trusted; and a button or link whose name contains a number (a counter such as "Cart (3)", a date) is found by a stable attribute first, when it has one, and by its name only after that. The **Find by** list under each action still shows every other way, and your choice there always wins.

**Notes and manual checks.** In the recorder's **Assert** mode, click an element: besides the checks, the popup offers **Note on this element** and **Manual check**. Type the text and press Add. A note is a label for whoever runs the step; a manual check is a question a person answers (*Is the total right?*). While you record, the text stays drawn next to the element. They are saved in the script as `await Note(locator, "text");` and `await Manual(locator, "text");`.

When the step runs with **Window = visible** (with or without Step through): at a note the page draws the text next to the element, which is framed; at a manual check a form opens next to the element with the question, a comment box and **✓ Pass / ✗ Fail**; the run waits for the answer (the step's time limit does not cut you off; stopping the run does). After it, the element carries a green ✓ or red ✗ mark, and so does every automatic check (a recorded assert) once it has run. The answers go into the response as rows (Response path = the text; verb `manual`; PASS or FAIL, your comment as the actual value). In a hidden-window run (Window not visible), a note does nothing and a manual check is reported as **NOT_ANSWERED**; it does not fail the test.

**Inside a container.** The **Find by** list also offers the containers the element sits in: the nearest ancestors that have a stable id, a test attribute or a name, then the element below them (`inside #toolbar: a[alt="Sök"]`, `#toolbar a.img_search16`, `directly inside #toolbar: a`). Use one when the element has nothing unique itself, or when the same control exists in several places and you want the one in a known container.

**Asserts become pass/fail rows.** In the recorder, the checks you add with the bar (**Assert**) or the **＋ Add** row are written as `await Check("name", async () => …)`. A failing check no longer stops the script: it is reported as a **FAIL** row of the step's response (Response path = the check's name, Expected = what it wanted, Actual = what the page had) and the script goes on to the next action; a passing check is a **PASS** row. Any failed check makes the test fail as an assertion does. A hand-written script can use the same `Check("name", async () => …)`.

**Edit recording.** Press **✎ Edit recording…** on a Browser step to open its script in the same window as a new recording, with the same lines: *Click link 'Körkort'* instead of its code. Values can come from a request column, checks can go to a response column, and the filters work. It works for recordings made before, too.

* **Nothing is rewritten by opening it.** A line you do not change stays exactly as it was. A line written by hand that the recorder would not write itself stays code, in a box where you can change it.
* **Change the code of a line:** double-click it. When you click elsewhere it becomes readable again, if it can (Esc: leave it as it was).
* **Move a line:** drag it by **⠿** or by its text; a blue line shows where it lands. **✕** deletes it, **✂** starts a new step after it.
* **Record in the middle:** tick one action and press **Start recording**. The browser first does the actions up to that one (not recorded), so the page is where that point leaves it, and what you do next is put in there. With nothing ticked, or several, recording goes on at the end.

**Use this script** saves the result back to the step's own template file. **Cancel** changes nothing: the columns that were added while the window was open go again too. If the replay fails, the message tells you which action to fix first.

**Binding values to columns, selecting and filtering actions (recorder window).**
* **Request column ▾.** An action that types, chooses or asserts a value has a *request column* box and a **▾** button. **▾ › New column “name”** adds a request column to the step (the name comes from the field, never one that is taken; the recorded value goes into the first data row) and binds the action to it. **▾ › an existing column** (the step's own and the shared ones) binds or *rebinds* it; **Use the recorded text** unbinds it. Typing a name that does not exist yet in the box also creates the column. The script then reads `_name_`, so each data row gives its own value, for inputs and for asserts alike.
* **Tick and delete.** Every action has a tick box (the number). One ticked action is also where **Start recording** goes on. Tick several (Shift-click ticks a range), then **Delete selected (N)**. **Select shown** ticks everything the filter shows; **Clear selection** unticks.
* **Filters.** The drop-down shows *all*, *with an input or assert value*, *inputs only*, *asserts only*, *bound to a column* or *not bound*. The text box shows the actions that contain every term; separate terms with `&` (`login & password`); it looks in the action text, name, value and column. Numbers stay the action's real position.

**Step through (debugging a recorded step).** Set the step's **Step through (debug)** to `yes` and **Window** to `visible`, then run the step. Instead of running all actions at once, the browser opens and a panel appears at the bottom right of the page with the actions of the script (every top-level statement is one action, also your own lines):

* **▶ Next** runs the marked action, **Run to end** runs the rest without stopping, **Skip** leaves the action out, **■ Stop** ends the step, **Close** ends it after the last action. The variables of the script live on from action to action.
* Before an action runs, the panel's log says which element it will use: `Finds 1 element: <button id="go" …> "Go"`, a warning when it finds 0 (the action will wait for it) or several (it will fail: choose a more exact locator), and the element is framed in orange in the page and scrolled into view.
* When an action fails, the run stops there with the error in the log. Edit the code in the panel and press **Apply code**, or press **⌖ Pick element** and click the right element in the page: the panel lists the ways to find it (the same list as in the recorder) and choosing one replaces the locator in the code. Then **▶ Try again**.
* **Apply code** and a picked locator change only the copy that is running. To keep them, press **💾 Save N changed to the Template** (it shows when something was changed; also at the end, before **Close**): each changed action is written into the statement at the same place in the template file, and nothing else in the file moves. An action whose text in the file is not the one the run used (for example a `{{variable}}` or `_column_` was filled in) is not saved; the log says which, and you copy that code by hand. A script that is inline in the step (not a template file) cannot be saved either.
* The panel stays on after a page change, and also shows in new tabs. The step ignores its timeout while you step, but ends after 10 minutes without a button press or when the browser is closed.
* Step through is for you at the keyboard: set it back to `no` before an unattended run. With *All environments* the step opens one window per environment; use one environment and one row while stepping.

**Frames and web components.** Actions and checks inside iframes (also nested ones) and inside *open* shadow roots are recorded and played back. A *closed* shadow root cannot be looked into by any tool, so only the component itself can be clicked there. An iframe with neither a name nor an address is found as plain `iframe`, which fails when the page has several of those.

Browsers must be installed on each computer that runs the step: **Install browsers…** in the step, **Install browser…** in the recorder, or `playwright install chromium` on a build machine. Elements inside iframes are recorded through the frame (found by its name or address) and open shadow DOM works; recorded selectors can still need a touch-up when the page changes.

### Use cases

* **Log in through the page** and assert `{contains}Login.url` = `/home`.
* **Data-driven form fill:** record once, give each typed value a request column, and run it for every data row.

## Desktop

Drives a Windows program through Windows UI Automation with a C# script (the Template). It runs on Windows only; on another system the step fails with a message that says so. WPF, WinForms and Win32 programs expose their controls well; Electron needs accessibility turned on, Qt needs its accessibility plug-in, and custom-drawn or game windows are not supported.

```csharp
Launch(@"C:\Windows\System32\calc.exe");
await Window("Calculator");
await Click("id=num5Button");
await Click("name=Plus");
await Click("id=num3Button");
await Click("id=equalButton");
await ExpectText("id=CalculatorResults", "Display is 8", contains: true);
```

- **Finding a control:** `id=` (automation id), `name=`, `name~=` (name contains), `class=`, `type=` (Button, Edit, …) and `index=` (the third match is `index=2`). Several parts are separated by `;`. A text without `=` is a name.
- **Actions:** `Click` (uses the control's own Invoke when it has one, so the mouse is not moved; `MouseClick` is a real click), `DoubleClick`, `RightClick`, `Fill` (sets the text without the keyboard), `Type` (the keyboard), `Select` (item of a list or drop-down), `Tick`.
- **Waiting:** nothing sleeps a fixed time. Every action waits for its window or control (and for it to be enabled), looking again every 100 ms, and fails after **Wait for a window or control (s)** (default 15) with what it waited for and, if it can, what the window does contain. `WaitGone` waits until a control has disappeared.
- **Checks:** `ExpectText`, `ExpectEnabled`, `ExpectChecked` and `ExpectGone` are pass/FAIL rows (expected, found) and the script goes on. `Capture("name", value)` keeps a value that a response column `{eq}Step.name` can judge.
- **Picture checks** (for custom-drawn programs and anything UI Automation cannot read):
  - `await ExpectImage("home")` checks that the window (or `ExpectImage("logo", "id=picLogo")` a control, or the screen when there is no window) looks like the saved picture *home.png* in the **Baselines** folder next to the workbook. The first run saves the picture and passes; later runs compare, wait up to Wait (s) for the program to finish drawing, and on a difference give a FAIL row with the share of different pixels and save *home.actual.png* and *home.diff.png* (differences in red) next to the saved one. `tolerance:` is the share of pixels that may differ (default 0.01 = 1 %). Delete the saved picture to make a new one. Run the step at the same viewport size every time (Viewport: frame), and on the same Windows theme and scaling.
  - `await FindImage("save-icon.png")` waits until that picture (a part of the screen, saved as PNG in Baselines or with a full path) is on the screen and returns where (`X`, `Y`, `Score`); `await ClickImage("save-icon.png")` also clicks its middle with the real mouse; `await ExpectImageOnScreen(...)` is the check. `threshold:` is how alike it must be (default 0.95).
  - `await ExpectImageAnywhere("customer", "id=pnlCustomer")` is the smart picture check (as the Browser's ExpectImage, see *Smart picture check*): the first run saves the picture of the control (a panel, a group; no selector = the whole window) with the program's input fields, texts that are a value of the data row and texts with digits left out and checked as text instead (found again by their id, or type and name); the next run learns what still changes, grown to the whole control; later runs search the whole window for it (it may have moved, `scale` 0.8–1.25) and fail below `score` (0.9), on parts that look different or on wrong values. The pictures show in **Pictures…** like the Browser's.
  - `await ReadText()` / `ReadText("id=lblTotal")` reads text out of the window, a control or the screen with OCR (Tesseract) and `await ExpectOcr("Total 42")` checks that it contains the text (case and spacing ignored). To read only a part of the picture give a region (pixels from the top left of the window, control or screen): `await ExpectOcr("42", region: new DesktopGlobals.DesktopRegion(10, 10, 200, 40))`.
  - A picture file works the same way: `await ReadImageText("invoice.png")`, `await ExpectOcrInImage("invoice.png", "Total 42", region)` (the file is looked for in Baselines, or give the full path).
  - Text on the screen: `await FindText("Save as")` waits until the words stand next to each other on one line and returns where (`X`, `Y`, `Width`, `Height`); `await ClickText("Save as")` clicks its middle with the real mouse; `await ExpectTextOnScreen("Save as")` is the check. A `region` limits the search and makes it faster. A failure shows what the screen did read, so you can see what the OCR misread.
  OCR needs the language file `eng.traineddata` in a folder named *tessdata* next to the program (or the folder in TESSDATA_PREFIX); download it from github.com/tesseract-ocr/tessdata_fast. OCR is the last resort: it is slow and misreads small or low-contrast text, so prefer UI Automation text where the program offers it.
- **Failures:** a step that fails keeps a screenshot of the window (Screenshot: on failure, always, never) and closes the programs it started (setting Close started programs at the end).
- **Record…:** start the program (or leave the path empty to use one that is open), click through it, press Stop. Every click on a control becomes a line: the best selector (id, else type and name, with `index=` when several match), a `Window` line when the window changes, and one `Fill` for text typed into a text box once you click on. Edit the lines, then **Use script**. It watches the left mouse button of this PC, so it records on Windows only; typing is seen as the text of the box, not as key presses, and right clicks, double clicks and drags are not recorded yet.
- **Bar over the program:** **📌 Bar over the program** (it also opens when you press Start or Step through) puts a thin always-on-top bar right above the program window. It follows the program when you move or resize it and hides while the program is minimized or closed. It has **⏺ Record**, **■ Stop**, **⌖ Pick**, **▶ Next**, **⏩ Run all**, **📋 Actions** (brings the recorder window forward) and a status line. When the program is at the top of the screen (no room above) the bar sits inside its top edge. The program it follows is the one of the last *Window* action, else the top window of another program. Clicks on the bar are not recorded.
- **Pick on screen:** press **⌖ Pick on screen** (works before Start too). A see-through layer covers the screen; the field under the pointer is framed, a **left click** picks it (the program gets no click), **A** outlines every field, **Esc** cancels. The picked field is offered the same checks as below. The program window is the one of the last *Window* action, else the top window of another program. Controls Windows UI Automation does not show cannot be framed (the nearest parent is picked); use *Text on screen (OCR)* there. The ◎ on an action row re-picks its control the same way.
- **Name a field and choose where its check lives:** after you click a field (Pick on screen, or the Pick key) you can **name** it (default: its id or name; **▾** lists the response columns the step already has) and edit the text to check. The checks come in three groups: *In the script* (fixed `ExpectText` … lines), *Judged by a response column* (the script keeps the text with `Capture("name", await Text(selector))` and the response sheet gets a column `name` with the check *equals* or *contains* and the picked text as its expected value; change it per data row there) and *Picture* (`ExpectImage("name", selector)`: the first run saves the picture of the field in the Baselines folder, later runs compare with it; themes, fonts and display scaling can change a picture, so use it for icons and drawn controls, not for text).
- **Check a control while recording:** press the **Pick key** (tap it once; default **Right Ctrl**; Right Shift, Pause, Scroll Lock, F9 and F12 can be chosen). It opens the same see-through layer as **Pick on screen**: click the field, then choose the check next to it. Press the key again or Esc to leave. The old way (read the control under the pointer without a layer) is **Pick now (3 s)**.
- **Which program is recorded:** when you start the program from the recorder with its path, the recorder locks onto that process. Only clicks in its windows are recorded (clicks on other programs, the desktop and the taskbar are ignored), the bar follows its window whatever its title does, and Pick reads its fields. The bar shows *Following: title (process id)*. If the program is already running (no path), the first click in it locks the recorder to that program. Each pick writes a few lines to `desktop-recorder.log` in the temp folder (fields found, overlay shown, field clicked) to trace a pick that does nothing.
- **Which action failed (Browser, Desktop and WebFlow steps):** a run keeps a list of the script's actions with ✓ passed, ✗ failed or ○ not run, how long each took and, for the failed one, its error. The step's card in the overview names the failed action at the start of the error (`Action 3 of 7 (page.WaitForPopupAsync();): …`, or `Action "Login button": …` when the action has a name). **View details → Actions** lists every action with its script line, its name when it has one, and the error. In a WebFlow step every recorded request is an action (its name, `GET url → status`, time). Steps that run with the progress panel (Window = visible) or in step-through keep it too: there an action that failed and then passed with **Retry** counts as passed, a skipped one shows **↷ skipped**, and one changed with Edit or Pick shows its new code with *// changed while stepping*. The list is missing only for a step that stopped before its first action (it did not compile, the browser did not start); see Errors.
- **The Actions tab:** the recorder window lists the script as one row per action (the **Script** tab still shows the code and can be edited by hand; switching back re-reads it). On a row you can change the selector and the text in place, flip *equals ⇄ contains* or *ticked ⇄ not ticked* with the kind button, move it **↑ ↓**, delete it **✕**, add an action after it **＋**, pick its control again **◎** (press, then point at the control within 3 s) and **●** record new actions right after it. Tick the number boxes (Shift+click ticks a range) and press **Delete selected** to remove several. The filter box shows only actions that contain every term (`save & id=btn`, `&` = and) and the list narrows by kind: with a value or a check, inputs only, checks only, bound, not bound.
- **Values from request columns:** a typed text can come from a request column of the step instead of the recorded text. In the column box of a row type a name (a name that does not exist yet adds the column, with the recorded text in the first data row) or use **▾** for *New column "<control name>"*, an existing column, or *Use the recorded text* to unbind. The action then reads `Runtime.Text("column")`.
- **Step through:** **▶ Step through** starts the program and does the actions one at a time in the real program. A small window stays on top: **Next** does the next action, **Run all** does the rest and stops at the first one that fails, **Retry** and **Skip** deal with a failed one, **● Record from here** records new actions before the action it stands at (you click through the program yourself), **● Record here, delete the rest** does the same after removing that action and all after it, and **🗑 Delete the rest** (press twice) just removes them. Rows show ✓ done, ✗ failed, ▶ next. Closing the window closes the program the step-through started.
- **Viewport:** *frame* puts every window the script picks at the same place and size (Viewport width/height, default 1024×768). When the step runs from the editor a frame window is shown and the program is put exactly over its client area; run without the editor the same place and size are used without the frame. This is managed positioning: the program is a normal window, so it still shares the PC's mouse and keyboard.
- **Run on:** *this pc* is the runner's own desktop, sharing its mouse, keyboard and screen. An **agent** name runs the script on another computer (a VM or a test PC) that has its own mouse, keyboard and screen, so nothing of yours is disturbed and the step can run while you work. Set it up once:
  1. On the VM or test PC (Windows, logged in, screen not locked), start the agent with the same program: `OmniTestEngine.Runner --desktop-agent --port 7710 --key SECRET` (the first time as administrator, or run `netsh http add urlacl url=http://+:7710/ user=Everyone`; allow the port in the firewall). Without `--key` it makes one and prints it.
  2. On the runner, put an `agents.json` next to the workbook (or next to the program): `[{"name":"vm1","url":"http://10.0.0.5:7710","key":"SECRET"}]`.
  3. In the step, choose the name under **Run on**.

  The script, the step settings and the variables of the run are sent to the agent; it answers with the result, the checks, the Captured values and the screenshot, which is saved in the Screenshots folder here. The agent runs one script at a time. Needs: the key travels in plain HTTP, so use a trusted network or a VPN; a locked screen or a disconnected remote-desktop session stops UI Automation, so keep the VM's session open (a console session or a VM viewer, not a minimised RDP window).

## WebFlow

Replays the requests of a web site as one user, without a browser: for load tests of web sites. The requests are recorded from a real browser, so the site's pages, forms and API calls are replayed the way the browser sent them.

- **Where the settings are (WebFlow, Desktop, Browser):** these three steps have a tab of their own in the step form (named after the step type), with tabs inside it. WebFlow: *Recording* (Record…, Edit requests…), *Requests* (time-out, stop at the first failure, redirects, Windows sign-in, names like _x_) and *Timing* (recorded pauses, wait between requests, send again). Desktop: *Recording*, *Program* (run on, waits, close at the end, names like _x_) and *Screenshot* (screenshot, viewport). Browser: *Recording*, *Browser*, *Debug*. A WebFlow step no longer shows the HTTP fields it does not use (Verb, Target URL, Content type, Expected status, Response timeout, headers): each recorded request holds its own.
- **Uploading a file (Browser recorder):** when the page asks for a file (a *Choose file* button, or a script that clicks the field), the recorder shows its own file box instead of the browser's (the browser would not tell the path). Pick the file; it is put in the field and recorded as the action *Upload the file …*. The action's value is the path and can be edited or bound to a request column (a different file per row). The script line is `SetInputFilesAsync(path)`; a replay sets the file directly (also headless) and does not open the browser's file box. The path must exist on the computer that runs the step.
  **Several files:** when the field takes several files (`<input type=file multiple>`), the box lets you choose several (Ctrl+click or Shift+click). They are recorded as **one** action, *Upload the files 'a.pdf', 'b.png' …*, with the paths separated by `|` in its value (`C:\Files\a.pdf|C:\Files\b.png`), and the line is `SetInputFilesAsync(new[] { "…a.pdf", "…b.png" })`. Bound to a request column, the cell can hold several paths the same way (`Files/a.pdf|Files/b.png`; a path that is not full is looked for in the workbook folder), and the line is `SetInputFilesAsync(Files(Runtime.Text("files")))`. A field without `multiple` gets only the first file, as the browser would. A drop zone that takes files only by drag and drop (no file field at all) cannot be recorded this way; a script can still set the files on its hidden file field.
- **Seeing why a request failed:** a request that got a wrong answer, or whose value could not be taken out, shows the first 200 characters of the answer in its action ("The answer began: …"): often a sign-in page or an error text instead of what was expected.
- **Step through (in the recorder):** *Step through…* opens the window "Step through the requests" and sends the ticked requests one by one (the button reads *All requests sent* at the end). After each one the window shows what was sent (with the values filled in and the cookies), what came back (status, headers, body) and which values were taken out (✓ name = value, ✗ not found). *Send next request* goes on, *Send all the rest* runs to the end (it still stops at the first problem).
- **Actions in the recorder:** while you record, every click on a link or button, every form you send and every page you open is an *action*. The list shows the requests under the action that caused them ("Action 3: Click button “Sign in” · 5 requests"). Requests of a HAR file have no actions, so they are listed in one piece.
- **The page after an action:** once an action has settled, the recorder keeps the page as it looked. *Save page after this action…* (on the action's line) saves it as an .html file; *Save the pages…* saves one file per action in a folder. The file is the page's html at that moment with a base address, so its styles and pictures are loaded from the site when you open it (you need to be able to reach the site); it is a look at the page, not a working copy of it.
- **Also show left-out requests:** the recorder leaves out what a flow rarely needs (pictures, fonts, style files, tracking). Tick this box to see them too, with the reason in brackets, and tick the ones you want to keep.
- **Waiting between requests:** *Wait between requests (ms)* is a pause before every request except the first; with *… up to (ms)* it is a random time between the two, so many users do not send in step. When it is set it is used instead of *Keep the recorded pauses*.
- **Sending a failed request again:** *Send a failed request again (times)* sends a request again after *Wait before sending again (ms)* (default 1000) when it fails; *Send again when*: `errors` (default) – a connection error, a time-out, 408, 429 or a 5xx answer; `any failure` – also an answer that is not the expected one. The request's action in View details → Actions says how many times it was sent. Careful with requests that change something (POST, PUT, DELETE): one that reached the server but got a 5xx answer may already have been done, and is then done twice.
- **Message boxes of the page:** while you record, a JavaScript box of the page (alert, "Do you want to…?", a text prompt, "leave this page?") is shown to you in a small window on top: answer OK or Cancel and the page continues as in a normal browser. What you answer decides which requests the page sends, so answer as the user in your test would.
- **Text with underscores (`_name_`):** recorded pages and forms are full of names like `__VIEWSTATE`, `_values_` or `_ctl00_main_`. The step setting **Names like _x_ in the template** (`UnderscoreVariables`) decides what happens to them in a WebFlow, Browser, Desktop or Script step: `auto` (default) – a WebFlow replaces none (only its `{{name}}` places are filled, from the request columns and from values taken out of earlier answers); Browser, Desktop and Script replace `_name_` by the request column of that name and leave every other `_name_` as text. `replace` – the names that are request columns are replaced (WebFlow too). `ignore` – nothing is replaced. An HTTP step always needs its variables.
- **Record…** opens a browser (the one you choose in the recorder; *msedge* or *chrome* use the one installed on the PC, which signs in with your Windows account as usual). Click through the site, then press **Stop** in the recorder window. The window lists every request the browser sent. No proxy and no certificate are needed.
- **What is hidden:** pictures, fonts, style sheets, script files, analytics calls, preflight requests and the Windows sign-in (the runner does that handshake itself). Tick **Show hidden** to see them with their reason, and tick any you want to keep. A text filter takes `a & b` terms.
- **Values that travel:** **Find values** (it also runs after Stop) looks for a value a later request sends (a token, an id) that was in the answer of an earlier request. That answer then *takes the value out* (JSON path or a pattern; you see the value it finds in the recording) and the later request uses it as `{{name}}`. Click a request to see, change or add these. A new record's id that the server only names in the redirect after saving (`Location: case.asp?id=4711`) is taken from that header (`From: header`, `Pattern: Location:id=([^&]+)`), and a field whose name ends in *id* is connected even when the number is short (`812`). Spacing in a pattern may differ between pages. A value in an address on the page (`…&CASEREF=210429&DOCUMENTREF=890505`, also one a script builds) is found by its field name (`DOCUMENTREF=`), and other numbers in the text before a value may differ between users.
- **Values from request columns:** click a request and give a value in it (query, form or JSON field) a request column: type a name (a new column is added, with the recorded text in the first data row) or use **▾**. The request then contains `{{column}}`.
- **The recorder window** ("Record a web site") lists the requests on the left and the chosen request on the right: what it sends, its answer, and *Values taken out of this answer* (later requests use them as `{{name}}`); **＋ Take a value out of this answer** adds one by hand (a JSON path or a pattern). **Use as the step's requests** writes the ticked requests as the step's template and closes the window.
- **Try one run** sends the ticked requests once, as one user, with the first data row, and shows the answer of each. **Import HAR…** reads a file saved from a browser's developer tools instead of recording.
- **One session per data row:** each data row is one user with its own cookies. All requests of the row, on every address, share the session, so a login is done once per row. Another row never shares cookies. The runner's Windows account signs in when the site asks (Negotiate/NTLM; Windows only, signed in to the domain). Everyone runs as that one account.
- **Closing the gap to the browser:** a browser recording holds every redirect hop, so the replay sends the hops as recorded (setting *Follow redirects*: no). Cookies the recording had that no answer set (page scripts made them) are put into the session. Values that look made up by the page (long, letters and digits mixed, not in an earlier answer) are marked ⚠ in the list: a replay cannot send those. **Try one run** compares every answer with the recording (status and size) and says which requests differ, which is where the replay is missing something the browser had.
- **Results:** every request is a pass/fail row (status below 400, or the status it must have). The response sheet can judge `status` (the last status), `requests[0].status`, and every value taken out of an answer by its name.
- **Settings:** each request within (s), stop at the first failure, Windows sign-in, keep the recorded pauses (up to a limit).
- **Limits:** values the page's scripts compute (signed or encrypted fields), captchas and MFA cannot be replayed. Requests are replayed as recorded, so a site that needs a fresh value in every request needs it taken out of an answer.


### Smarter WebFlow steps: compare, checks, transactions, resources, signing in again, unique data

**Record twice and compare.** After the first recording, press **Record again to compare** and do the same once more (another user is fine), or **Compare with a HAR…** for a second recording saved as a HAR file. Every value that differs between the two recordings would make a replay fail if it were sent as recorded:

- found in an earlier answer → that request takes it out and the later one sends `{{name}}` (what **Find values** does);
- a kind the replay can make itself → made fresh at every run: `{{$guid}}`, `{{$timestamp}}` (milliseconds), `{{$unixtime}}` (seconds), `{{$now}}`, `{{$now:yyyyMMddHHmmss}}` (local time in any .NET format; `{{$utcnow:…}}` in UTC), `{{$random}}`, `{{$random:1000-9999}}` (a whole number in that range), `{{= C# expression }}` (see *Formulas* under the hybrid load test);
- anything else → listed: the page's scripts make it, so give it a request column or ask the developers how it is made.

Values that are the same in both recordings stay as recorded. A page title that differs (it holds the user's name) is not used as a check. A title that differs from the recorded one **only in numbers** still counts as the right page: each user's own case has its own numbers (recorded `TSTRKK 2026/7937 Ärende`, replayed `TSTRKK 2026/7938 Ärende`). A title that is only a number is still compared exactly.

**Checks for free (Requests tab › Check the page like the recording, on by default).** A saved recording keeps, for each request, the status, the address and the start of the answer it got, and the page's title. A replayed page must show that title, and must not end on a sign-in page that the recording did not, so a sign-in or error page that comes back with *200 OK* still fails.

**The recording next to the replay.** When a request fails, an HTML file shows what the recording got and what the replay got side by side, the lines that differ marked red (Logs/WebFlow). The overview offers **Open comparison**.

**Transactions and limits (Timing tab › Transaction limits).** Every action of the recording ("Click button “Sign in”") is a transaction: the requests it sent, timed together (with the page resources when those are fetched). Each gets an output `tx.Sign in.ms`. A line such as `Sign in < 2000` (or `2 s`; `* 5000` for every other transaction) makes a PASS/FAIL row. At the end of a run the times of all rows go to `transactions_….json` and the log, and **Report…** shows a *Transactions* table: count, average, 95th percentile, maximum, the limit and how often it was over it.

**Page resources (Timing tab › Fetch the page's pictures, scripts and styles).** After each page, what it names (`img`, `script`, stylesheets) is fetched too, six at a time and each only once per user, as a browser with its cache does. The server gets the real load, and a resource that fails is a FAIL row.

**Signing in again (Requests tab).** **Requests that sign in** (`1-3`) and **The session has run out when** (default `401, 440, login, signin`: statuses, or words of an address the answer ends on). When a request finds the session gone, the sign-in requests are sent again and the request once more. The output `signedInAgain` counts how often that happened. A long load test then goes on past the session's lifetime.

**Unique test data.** `{{$unique:customers}}` in a request is the next value of `Files/customers.csv` (or `.txt`; the first column, a header line is skipped) that no other user has had. Parallel rows and several runners on this computer never get the same one; the whole data row keeps its value. `Files/.used/customers.csv.pos` remembers how far the runs have come: delete it to start from the first value again. When all values are used, the step says so.

**From a Browser step.** A Browser step with **Save what the browser sends as a WebFlow** (`SaveAsWebFlow: checkout-load.json`) writes everything the browser sent while it ran to Templates as WebFlow requests, noise left out and values that travel already connected. Record a flow once, test it with a real browser, and use the same flow for a load test.

**Hybrid load in one Browser step (Browser tab › Hybrid load: yes).** You only make the Browser step. The first data row runs the real browser every round (it measures and checks); every other row sends the same requests the browser sent, without a browser:

- **What they send.** In its first round the browser records what it sends. That becomes the load users' requests: noise left out, values that travel from answer to request connected, and the browser user's row values replaced by their columns. If the browser typed `anna` from the column `user`, row 2 sends its own user. The same goes for a page title that holds the value: "Orders of anna" becomes "Orders of {{user}}".
- **When they start.** On the first run of a script the load rows wait until the browser has done one round. The requests are saved next to the template (`shop.hybrid.json`), so later runs start the load at once, until the script changes.
- **Transactions.** Each request belongs to the action that sent it: its name in the recording (`Sign in`), or "Open /orders" for a page the script opens. **Transaction limits** (`Sign in < 2000`, `* 5000`) give every load user PASS/FAIL rows, and Report… shows count, average and p95.
- **Checks.** The browser row runs your checks; the load users check that each page shows the title it had in the browser and does not end on a sign-in page. **Load users fetch pictures, scripts and styles** adds the page resources.
- **Results.** The step's output `hybrid` says `browser user` or `load user`.

Values a page's own JavaScript calculates (a signature) and live connections (WebSockets) cannot be sent by the load users; a value like that is listed in a row of the browser user.

**Windows sign-in (integrated authentication).** WebFlow steps and the load users of a hybrid load sign in with the Windows account that runs the test (Kerberos or NTLM), as long as **Windows sign-in** is on (default). For one account per user, give the data rows the columns **WindowsUser** (`CORP\tester7`) and **WindowsPassword** (a secret, `${NAME}`). A browser started by the program signs in by itself only on sites your company's policy names. **Sites that sign in with Windows** (Browser tab, `*.corp.local, intranet`) or the settings-file key `WindowsSignInSites` (for every browser, the recorders too) adds sites; Firefox gets the same through its trusted-sites settings. If the browser shows a sign-in box or a 401 page, the site is missing from that list.

**New numbers in the hybrid load.** A new record's number (a case saved, then a sub case under it) is taken from where the server gave it: the redirect after saving, the page, or the answer of a save done by script. The browser user's answers to the page's own calls (fetch, XMLHttpRequest) are taken as they come, because the browser's recording loses one when the page goes on at once; when the site needs a Windows sign-in for such a call the browser sends it itself. A page that shows the new number ("Case 4711") is expected to show each user's own. Values of the browser user's row (user name, owner) always come from each row's own column, even when a page shows them. Try it on the mock server's **Case cards** site.

**When a pattern finds nothing: the same place.** Each value a load user takes from an answer has a pattern made from the browser's recording. When a pattern finds nothing in a user's answer (the page writes the value in a way the pattern did not foresee), the user's answer is lined up with the browser's answer around the place where the browser's value stood, and what stands there is the user's value, if it looks like the recorded one (a number for a number, about as long). The request's line says *found at the same place*, a new pattern is made from that answer, and in a hybrid load it is written into the `.hybrid.json` (output `hybridRepaired`), so the next users and runs find it by pattern again. This needs the browser's whole answer, which is kept for every page a value comes from. It does not help with a value the page's script makes (use **Formulas** or **Browser users**) or with a page that is built differently for each user.

**A save that did not take.** When the recording was sent on to the next page after a POST (302) and the replay stays on the page (200), the request fails: the server did not accept what was sent (a missing parent id, a field it refused), even though the page itself loaded.

**Hybrid load test.** The easiest way is one Browser step with **Hybrid load** (`HybridLoad: yes`): the first data row runs the real browser and measures, every other row sends the same requests without a browser, with its own row values. The older way still works: a WebFlow step plus a Browser step with **One user only** (`OneUserOnly: yes`) and **Measure page speed at the end** in the same testcase; every row runs the WebFlow step, one row runs the browser. Either way, the load profile of the suite (ramp-up, pacing, run for, requests per second) shapes the load.

**When the page's scripts matter: browser users and lite browsers.** The load users of a hybrid load do not run the page's JavaScript: they send what the browser sent, and take every value the server gives from their own answers. A value the script makes itself (a timestamp, a checksum, a random token), or a request the script only sends on some answers, is not made fresh. Two ways out:

- **Browser users** (`HybridBrowserUsers`, for example `5`): the first row plus 4 more rows run the script in a **lite browser** (below); the rest are load users. Real behaviour where it matters, volume from the load users. Each row's `hybrid` output says `browser user`, `lite browser user` or `load user`.
- **Formulas for values the page makes** (`HybridFormulas`): one line per field, `field = formula`. Every load user works the formula out for itself:

  ```
  ts = {{$now:yyyyMMddHHmmss}}
  nr = {{$random:1000-9999}}
  check = {{= Md5(parentId + owner) }}
  ```

  A formula replaces the browser's value in every request field of that name (also in a `.hybrid.json` of an earlier run). `{{= … }}` is a C# expression: values taken from earlier answers and the row's columns are used by name (`parentId`, `owner`), or `V("case no")` for a name with spaces; helpers `Md5`, `Sha256`, `Base64`, `Now("yyyyMMdd")`. A wrong formula fails the request and says what is wrong.

**Lite browser** (`LiteBrowser: yes`, a mode of its own): every row runs the script in a real browser, so everything the page's scripts do happens (AJAX, values they make, popups, decisions), but many rows share one headless Chrome (**Users per browser**, default 25; each row is its own user with its own cookies and sign-in), pictures, fonts, styles and media are not loaded (**Load pictures and styles** `yes` loads them), and there are no action pictures or traces per row (a screenshot only when a row fails). A browser process with no rows left closes after 20 seconds, so the next round reuses it. Count on 20–50 users on one PC; spread more over agents. A lite browser runs headless and cannot be stepped through or shared with later steps (those steps then use a normal browser, and the `liteBrowser` output says so).

## If, For, ForEach, While

Control steps that run the steps inside them under a condition or repeatedly. See [Loops and conditions](loops-and-conditions.md).

### Use case

A testcase that must only continue when the service is up: an `If` on the health check with the real steps inside it. See [Loops and conditions](loops-and-conditions.md) for all four.

## Mail

Waits for a mail in a **test mailbox** and gives the later steps what is in it: a **code** (a sign-in or sign-up code) and a **link** (to confirm an address or reset a password). Only a mail that came **after the step started** counts (a code of an earlier run is not taken).

```
Step type  Mail
Step config  server=http://mail.test:8025;to=_email_;subject=Welcome
```

Later steps read it as `<From_response_Mail.code_r>`, `<From_response_Mail.link_r>`, `<From_response_Mail.subject_r>` and `<From_response_Mail.text_r>`. Use the link in a following HTTP or Web step, the code in a form or a request body.

* **Test mail server:** give the web address of Mailpit or MailHog (`server=http://mail.test:8025`). Nothing else is needed.
* **Microsoft 365 (Graph):** `provider=Graph;tenant=contoso.onmicrosoft.com;clientId=<application id>;mailbox=<address>` and the **client secret** as the password (Set password…). It is an app registration in Entra ID with the application permission **Mail.Read**; an administrator should limit it to the test mailbox. It reads that one mailbox (`mailbox`, or the `to` address) and takes the newest mail that fits.
* **Built-in receiver (SMTP):** `server=smtp://0.0.0.0:2525` starts a small receiving mail server in this program when the run starts. Point the system under test at this PC and port as its SMTP server (plain SMTP, no login; a firewall rule may be needed) and the Mail step picks up what it sends. Nothing is stored on disk.
* **Real mailbox (IMAP):** give the host (`server=imap.example.com`), `user` and the password (Set password… in the form; port 993 with SSL, change it with `port`).
* `to`, `from` and `subject` narrow the mail down (the mail's address or subject contains the text). `to` is usually the data row's address: `to=_email_`.
* `pattern` is a regular expression for the code (default six digits, `\b\d{6}\b`; when it has a group, the group is taken: `code is (\w+)`). `linkPattern` takes the first link that matches (`verify|confirm`); empty = the first link.
* `waitSeconds` (default 60): the step fails when no mail comes in time. `requireCode=true` fails the step when the mail has no code.

## SFTP, FTP and shared folder

Works with files on a **file server**: put one there, wait until your system has made one, read or fetch it, and clean up. The step type is `FileServer`; its **Kind** says what the server is:

| Kind | What it is |
|---|---|
| `SFTP` | Files over SSH (port 22). A user with a password, or a private key file |
| `FTP` | The old FTP, without encryption (port 21). No user = anonymous |
| `FTPS` / `FTPS implicit` | FTP with TLS (port 21), and the older way (port 990) |
| `Folder` | A shared Windows folder (`\\\\server\\share\\drop`), opened with your own Windows rights |

| Action | What it does |
|---|---|
| `upload` | Sends the **Local file**; with no local file, the **Template** is the content (with the `_column_` values filled in) |
| `wait` | Waits until the file is there and no longer grows |
| `read` | Waits, and gives its text: `{contains}Get.text`; when it is JSON also its values: `{eq}Get.json.status` |
| `download` | Waits, and puts it in the suite's `Files` folder (or where **Local file** says). `<From_response_Get.local_r>` is its place, for a following [File step](file-step.md) that reads Excel, PDF and so on |
| `list` | All that fit: `{eq}Get.count`, `Get.files[0].name` |
| `move` | To another folder (`done/`) or name |
| `delete` | All that fit; none is fine, so it can be the first step of a test |

**The path** is on the server: `out/order.xml`. The name (not the folder) may have `*` and `?`: `out/order_*.xml`. When more than one fits, the **newest** is taken, so put something of the row in it, such as the order number: `out/*_order_*.xml`.

Every answer about one file has `name`, `path`, `size` and `modified`.

```
1  Clean     FileServer   delete   out/*_order_*.json
2  Order     HTTP         POST …/orders
3  Exported  FileServer   read     out/*_order_*.json   wait 60 s        {eq}Exported.json.status = NEW
```

**Is it the right server?** The step's log shows the server's **host key** (`SHA256:…`). Copy it to **Host key** and the step refuses any other server. FTPS checks the server's certificate; set **Certificate** to `any` only for a test server with a certificate of its own.

**Send under a temporary name first** sends the file as `name.part` and renames it when it is whole, so a program that watches the folder never takes half a file.

## Message queues

Sends a message to a queue, or waits for the message your system sends. The step type is `Queue`; its **Kind** says which server it is:

| Kind | Server | Sign-in |
|---|---|---|
| `RabbitMQ` | `mq.example.com:5672` | User and password. No user = `guest`, which only works on the server itself |
| `Service Bus` | The connection string with `{password}` in place of the key: `Endpoint=sb://shop.servicebus.windows.net/;SharedAccessKeyName=test;SharedAccessKey={password}` | The key goes in **Set password…**. Or give only `shop.servicebus.windows.net`: with a User (the name of the key) and the key as password, or with no user and the Azure sign-in of this computer |
| `Kafka` | `kafka1:9092,kafka2:9092` | None, or User and password with the **Sign-in** the server wants |
| `MSMQ` | Empty = this computer, or the name of another | Your own Windows rights. Only when the runner is on Windows |
| `Example` | – | A queue in the memory of the runner, to try the step |

| Action | What it does |
|---|---|
| `send` | Sends the **Template**, with the `_column_` values filled in |
| `wait` | Waits for a message that fits, and gives it. **Expect** = `no message` turns it round |
| `listen` | Keeps the messages from now on, for a later `wait` step of the row: for a RabbitMQ exchange, and Kafka |
| `count` | How many messages there are: `{eq}Left.count` |
| `clear` | Throws all messages away. Never on a queue that others use |

**Say which message.** Rows run at the same time and others use the queue too, so tell what your message has: **Message must have** `order.id` = `_order_`. The path is looked for in the message (JSON or XML), then in the message's own data: `headers.tenant`, `key`, `correlationId`, `subject`.

**The answer** has the message as `body` and what came with it:

```
{eq}Got.body.order.status = NEW        {eq}Got.headers.tenant = north        {contains}Got.text = 7001
```

XML is read by its names too: `<Order><Id>5</Id></Order>` is `{eq}Got.body.Order.Id`.

**What happens to the other messages?** They stay for whoever they are for:

* MSMQ is only looked through; nothing but your message is touched.
* RabbitMQ and Service Bus lend their messages to the step while it waits, and get them back when it stops. Until then your own programs do not see them, and it counts as one delivery. A server that moves a message to the dead letters after some deliveries counts these too. So the best test has a queue (or subscription) of its own.
* **Take it off the queue** = `no` leaves your message there as well. With Service Bus that only looks, and lends nothing.
* Kafka keeps every message, whatever is read. The step reads without a consumer group, so your own programs notice nothing.

**When is the message lost?** A queue keeps it, so the `wait` step can come after the step that causes it. Kafka keeps it too: the step reads what came since the data row started (**Read from** = `start` reads everything). An **exchange** of RabbitMQ keeps nothing, so listen first:

```
1  Listen   Queue   listen   exchange shop.events   routing key order.*
2  Order    HTTP    POST …/orders
3  Event    Queue   wait     exchange shop.events   routing key order.*   order.id = _order_
```

## Program and PowerShell

Runs something on the computer of the runner, waits until it is ready and checks its **exit code** and what it wrote. Use it to start a batch job, call an existing tool, prepare or clean test data, or check a service. The step type is `Program`; its **Kind** says what is run:

| Kind | What it runs |
|---|---|
| `Program` | One program with arguments: a full path, a path in the suite folder (`Tools/import.exe`) or a name in the PATH (`git`) |
| `PowerShell` | The **Template** is a `.ps1` script. Windows PowerShell 5.1, or PowerShell 7 when you choose it |
| `Command` | The **Template** is what you would type in a command window (`cmd`); on Linux a shell script |

It runs **without a window** and **with your rights**, so only use suites from people you trust. A program with windows of its own is tested with a [Desktop step](#desktop).

```
Import   Program   File Tools/import.exe   Arguments (one per line): --file, Inputs/_file_   Good exit codes 0,1
```

**Good or not:** the step passes when the exit code is `0`, or one of **Good exit codes** (`0,1`, or `any`). In PowerShell a command that fails ends the script and fails the step; `exit 3` ends it with code 3. After **Stop it after (s)** the program and everything it started is stopped and the step fails.

**What later steps and checks can use:**

| Name | Gives |
|---|---|
| `Import.exitCode` | The exit code: `{eq}Import.exitCode` = `0` |
| `Import.output` | What it wrote: `{contains}Import.output` = `12 rows` |
| `Import.error` | What it wrote as an error |
| `Import.json…` | When the output is JSON, its values: `{eq}Import.json.count`. In PowerShell: `… | ConvertTo-Json` |

**Values from the data:** `_column_` in the arguments and in the script. On **one line** the arguments are written as in a command window, with quotes around a value with spaces. On **several lines** every line is one argument exactly as it is, which is the safe way when a value can have spaces or quotes. In a script, a value becomes part of the script text: put it in single quotes (`'_name_'`), or give it as an environment variable and read `$env:NAME`, which is safe for any value.

**A password:** press **Set password…** and write `{password}` in the arguments, the script, the input or an environment variable. It is saved encrypted and shown as `***` in the log.

## WebSocket and SignalR

A **live connection**: the server can send messages by itself, without being asked. Use this step to test chat, notifications, live prices or a page that changes when somebody else does something. The step type is `WebSocket`; its **Kind** says whether the server is a plain **WebSocket** or a **SignalR** hub (ASP.NET Core).

**The connection stays open until the data row ends.** One step opens it, ordinary steps do something, and a later step waits for the message. Everything that comes in between is kept, so a fast message is not missed. Every data row has its own connections.

| Action | What it does |
|---|---|
| `send and wait` | The default. Sends the Template (when there is one) and waits for a message that came **after** it |
| `open` | Only connects |
| `send` | Sends the Template, waits for nothing |
| `wait` | Waits for a message the server sends by itself; also one that came earlier in this row and that no step has taken |
| `close` | Closes the connection now (otherwise the end of the row does) |

Every action except `close` connects first when the connection is not open and the step has a **Target URL** (`ws://…`, `wss://…`; `http(s)://…` works too). A later step leaves the Target URL empty and uses the open one.

### Ask and answer

```
Ping   WebSocket   wss://shop.test/live   Template ping.json: { "type": "ping", "text": "_word_" }
```

The answer is checked like any JSON answer: `{eq}Ping.text`, `<From_response_Ping.text_r>`. An answer that is not JSON is `{eq}Ping.text`; binary data is given as Base64 text.

### Wait for a message the server pushes

```
1  JoinShop      WebSocket   https://shop.test/hubs/orders   Kind SignalR, Hub method JoinShop, Template [ "_shop_" ]
2  CreateOrder   HTTP        POST https://shop.test/orders
3  OrderCreated  WebSocket   (no Target URL)                 Kind SignalR, Action wait, Event OrderCreated, Message must have orderId = _order_
```

**Message must have** says which message it is: a path and its value. Other messages are left for later steps. When nothing fits within **Wait at most (s)** the step fails and shows what came instead. **Expect** = `no message` turns it around: the step passes when nothing that fits comes, for example to check that another customer is **not** told.

### SignalR

* **Hub method to call** with the arguments as a JSON list in the Template: `[ "north", 5 ]`. One plain value is one argument; empty is none. What the method returns is `<Step>.result`; an error in the hub fails the step with its text.
* **Wait for event**: the name the hub sends. The answer has `event` and `arguments`: `{eq}OrderCreated.arguments[0].status`. In **Message must have** a path is looked for in the first argument, so `status` is enough.
* It needs a hub that offers WebSockets (the default). A hub behind Azure SignalR Service works too. The older ASP.NET SignalR (not Core), MessagePack-only hubs and streaming methods are not supported.

### Two users at once

Give the connections names with **Connection name**: `anna` and `bertil`. A step with the name `bertil` uses that connection. Without a name it is `main`.

**Signing in:** the step uses the suite's [Authentication](authentication.md) like an HTTP step does, and extra headers (`Authorization`, `Origin`, `Cookie`) go under Headers.

**Try it:** Tools ▾ › Example suites has a finished example, which runs on the [Mock server](mock-server.md).

## ActionManual

Pauses the row until a person presses **Pass** or **Fail** in the Action Manual tab of the Overview.

| Setting | Meaning |
|---|---|
| Message | The text the person sees. May hold `_column_` values and `<From_response_Step.path_r>`. The **Column** button gives the step its own request column `Step.message`, so every data row can ask something different |
| Manual timeout (min) | How long to wait before the step fails (default 15) |
| Stop on failure | Ticked by default: a Fail, or the time running out, stops the row. Untick it to carry on |

> **Example:** the step's Message is `_message_` and the request column `AskPerson.message` holds `Open the order screen and check that order O1 shows CREATED, then press Pass.` in one row and another text in the next.

> **Warning:** A person has to answer, so unattended runs stall on this step. The *Tour* example keeps its ActionManual step disabled for that reason.

### Use cases

* **Approval in another system:** the person approves a payment in the bank portal and presses **Pass**.
* **Visual check:** "Does the invoice PDF look right?" with a screenshot or file path in the message.
* **In a loop:** one question per round, with `Stop on failure` unticked so a Fail in round 3 does not end rounds 4 to 10.

### Diagnostic snapshot (when something fails and you want help)

A snapshot is everything the browser shows at one action, saved so you can send it to someone who was not there: the action and its locator, the error, every page and frame (address, visible text, HTML), the browser console, the requests that failed (or answered 400 and up) and a screenshot of each page. Values of password fields are left out and the HTML and text are cut to a sensible size.

- **Step through**: a failing action takes a snapshot by itself. The panel also has **📸 Snapshot** (any time the run waits) and **📋 Copy snapshot** (puts the text on the clipboard, ready to paste into a message).
- **Unattended runs**: set **Diagnostic log** on the Browser step to `on failure` (default `no`); a failed run then saves a snapshot and names its folder in the error message and in the step's `diagnostics` output.

Snapshots go to `Logs/<step>-<date>-<time>-<n>/` next to the workbook: `snapshot.txt` (the short text), `page1-frame1.html` … and `page1.png`. Zip that folder and send it.

### Adding several asserts and taking one back

The assert popup stays open after you choose an option, so you can add more checks to the same element (value, visible, a note…). Below the options it lists **Added (n)**: everything added in this page, each with a ✕. The ✕ removes that action from the recorder window's list (a response column that was made for it stays in the table; delete it there if you do not want it). Esc, or choosing Record, leaves assert mode.

### Editing a recording: saved ways to find the element, and a replay that stops

- **Saved ways to find an element.** When a recording is saved, each action keeps the list of other ways to find its element (id, role, label, text, CSS…) as a `// tst-choices:` comment line above the statement. When you press **✎ Edit recording**, the list is back: choose another way and the line is rewritten (every place the old locator stands in it). Recordings made before this have no list; save them once and they get one the next time you record or re-record them.
- **The replay stops where an action does not work.** Edit recording first does the earlier actions again, one by one, with the step's **Pause between actions** between them (300 ms when it is 0). If one fails, or you press **⏸ Stop replay** while it waits, the replay stops at that action: its row shows what happened and its list of ways to find the element. Choose another and press **↻ Retry this action** (the replay goes on from there), or **Skip it**. Nothing of the replay is recorded; recording begins when it has done all the actions before the point you record from.
- **The panel in the browser.** While a recording is replayed (and while you record) the page shows a panel at the bottom right, the same list as in the recorder window with ✓ done, ▶ where the replay is, ✗ the action that failed and ○ the actions to come; drag it by its title, fold it with ▾. When an action does not work the panel says why and offers **↻ Retry**, **Skip** and **● Record from here**. On every row: **✎** renames the action or changes its value, **⌖** lets you click the right element on the page (that becomes how the action finds its element, then Retry), **✕** removes the action. **● Record from here** hands the page over at the action where the replay stopped: what you click is recorded before that action; **▶ Replay the rest** then does the actions that come after, in the same page. The panel and the recorder window are two views of one list: a change in either shows in both. Limit: a tab that you opened while recording from here is not known to the replay of the rest (record the rest again, or replay from the beginning).

### Watching the checks in a visible run: "asserts only" and the marks

- **Step through = asserts only** (Window must be visible): the actions run at their own speed; at every check (assert, value read for a response column, note, manual check) the run stops and waits for **Next**. **Run to end** stops the pausing. A failing action still stops, as in a full step-through.
- **The marks** next to the element, drawn in any visible run: **✓** with the check's name when it held; **✗** with what was expected and what the page had; a check that a response column judges gets the same green ✓ or red ✗, judged at once by the cell of the row that runs (with its rule, `{or}` and references). Blue **ⓘ** means nothing failed or passed: *read: value* when the cell is empty, so nothing is checked, and *known bug* when the cell carries a `<bug: …>` tag. The panel's log repeats the same lines.

The Browser step's settings are in three tabs: **Recording** (Record…, Edit recording, Edit script, Install browsers), **Browser** (browser, window, channel, timeout, pause between actions, settle, viewport) and **Debug** (step through, diagnostic log, screenshot).

### The recorder bar and the assert options float over the whole window

The bar and the popups of the recorder are drawn by the top page, over every frame, so a small frame (a narrow menu, a thin strip) can no longer cut them off. Drag the bar by its **⠿** grip and a popup by its title line; they stay where you put them. An element in a frame, also one inside a frame inside a frame, gets its options in the top page, next to where the element is. If a frameset page cannot show anything of its own, the biggest frame carries the bar as before (and the bar wraps to fit that frame).

### The smarter picker (check, wait and pick modes)

- **While hovering**, the label over the element shows the locator the recorder would use and whether it finds only this element (**✓ unique**) or **matches N**. Its colour says how well it will hold: **green** a test id, a stable id or a role with its name; **amber** a label, placeholder, text or attribute; **red** a position in the page or a number in a list.
- **Keyboard**: ↑ the element around it, ↓ the first one inside, ← → the one before / after. **Enter** or **P** takes the framed element without clicking, so a menu that opens on hover stays open.
- **Labels**: over a label the field it belongs to is meant. Hold **Ctrl** to take the label itself.
- **Several at once** (check mode): **Shift+click** elements (cyan frames), then **Enter**: one popup lists them all, untick what you don't want, and each gets a check of how it is now (a field its value, other elements their text).
- **An area** (check mode): drag a rectangle and choose **Find it anywhere** (the smart picture check, `ExpectImage`, see *Smart picture check* below) or **Same place, same pixels**. The strict one compares that part of the page with a saved picture (`ExpectArea`); the first run saves it in the workspace's **Baselines** folder, later runs fail when it differs (an `.actual` and a `.diff` picture are saved next to it). **Alt+drag** inside the rectangle marks parts that change by themselves (a clock) and are left out.
- **Search**: press **/**, type a word: the elements whose text, value, id, name, label or placeholder hold it light up; **Enter** opens the checks of the first one.
- **Patterns**: for a text with digits (an order number, an amount) the checks include **Looks like it (any digits)**: `Order ORD-12345` becomes `^Order ORD-\d{5}$`, so the next order number passes too; you can change the pattern before Add. A text that is only a number also gets **Is a number**.

### The step-through panel: moving it and the help

Drag the panel by its title bar to move it out of the way. The **?** next to the title shows what every button does. Buttons that cannot work right now are hidden (Snapshot and Copy snapshot when the diagnostic log is off; Pick element and Apply code in the pause after a check in "asserts only").

### Browser step: how the settings are laid out

The **Web** tab of a Web step in a browser mode has the tabs **Script** (record, edit, install), **Browser** and **Debug**, plus **Requests** and **Timing and checks** in the modes that send requests (see Web above). The Browser tab is in sections; a closed section shows a summary line, and a section with settings changed from the default opens by itself (a yellow dot marks each changed setting):

- **Browser and window**: browser, window, timeout, pauses, page speed, accessibility.
- The load modes are no longer a section here: **How it runs** at the top chooses Real browser, Lite browser, Hybrid load, One user only, Record requests or Requests only. The chosen mode shows its own settings (Hybrid: in Requests; Lite: users per browser, pictures and styles, in Browser; Record requests: the file name, in Requests). Choosing a mode writes the keys `HybridLoad`, `LiteBrowser`, `OneUserOnly` and `SaveAsWebFlow` for you.
- **Sharing, logins and Windows sign-in**, and **Page size, devices and other browsers**.

In every step type a yes/no setting is a switch, and an empty box shows its default (`default 60`); the full explanation of a setting is behind its ⓘ.

### Browser step: page size

**Page size** (Browser tab): *fill the window* makes the page follow the browser window (a visible Chrome or Edge opens maximized), *fixed size* uses Viewport width and height, and *auto* (default) uses the window for visible runs unless you set a size other than 1280 x 720. Headless runs always have a fixed size.

### `_name_` in Browser and script code

`_name_` reads the variable (or data column) `name`, but only where it is code. Inside an ordinary string, a character or a comment it is plain text, so ids and attributes of real pages such as `"#_ctl00_main_"` or `[id='_ngcontent_abc_']` are left alone. A string that is exactly `"_name_"` (what *Add variable…* writes: `var user = "_user_";`) is a variable: its value, or the text itself when there is none. A name that is no variable in a Browser or script step is never an error.

### Load-time checks (how slow was it?)

A plain wait or assert only fails with a timeout when something never comes. To see *how long* a slow frame or a slow response took, add a **load-time check** with the Browser recorder:

- On an element in wait mode: **Must be visible within (milliseconds)** or **Must be gone within (milliseconds)**.
- In the *Page* popup (or the recorder window's list): **Network must be quiet within (milliseconds)**.

The check waits for the element (or the network) and measures. It is a result row that says *took 640 ms* against *within 2000 ms*, a PASS when it is in time and a FAIL, with the real time, when it is late or never comes; the script goes on. An element inside a frame says so in its name ("… (in frame pay)"). Together with a response time on the mock server's routes (one route per frame, each with its own *Response time from / to*) this shows how nested frames and popups behave on a slow site. The mock server wizard's *Frameset website* has **Frame response time up to (ms)** to give every frame page a random delay at once.

### When the chosen locator finds nothing (saved fallbacks)

The recorder saves, for every element, the other ways to find it (role, label, text, id…) in a comment line above the action (`// tst-choices:`). When a run reaches an action and the chosen way finds nothing for about 2.5 seconds (real sites change ids and texts), it tries the other saved ways that matched exactly one element when they were recorded and look in the same frame, and uses the first that finds the element. The response then has a row *The chosen locator found nothing, another saved way was used* with both ways, so you notice and can pick the better one in the recorder. If nothing is found, the action waits and fails as before. Waits for an element to go away and element counts are left alone, because finding nothing is their right answer. While stepping through, the log of the action says when another saved way finds the element.

### Reusing a login between steps and rows

Logging in on every row is slow. In the **Browser** tab, *Browser* inner tab:

- **Save the login as** (a name): when the script has run, the browser's cookies and local storage are kept in memory under that name (never written to a file) while the program is open.
- **Start with the login saved as** (the same name): the browser starts with that login, so the script of this step does not log in again. If nothing is saved under the name, the browser starts clean and the result's `login` output says so.

The names may use `_column_`, so each user gets a login of their own (`login_user_`). Put the login in its own Browser step (with *Save the login as*), and let the steps after it start with it.

### Yes/no checks judged by a response column

The yes/no checks (visible, not visible, enabled, disabled, editable, read-only, ticked, not ticked, empty) can be judged by a response column like the value checks: the script reports `true` or `false`, the column `{eq}Step.name` holds `true` as the expected value. The recorder window has **Put the expected value in every data row**: ticked, a new response column gets the recorded value in every data row of the testcase that has an empty cell there (rows that already have a value keep it); not ticked, only the first row gets it.

### Stepping through: waiting for an element

While stepping through, an action waits for its element only **Wait for an element while stepping (s)** (default 10; 0 = the Timeout of the step, never longer than it), so a wrong locator fails soon and you can Retry, Edit or Pick. The panel's log shows *Working on it… N s* while an action is under way, and an element that was not there when the action came up (a slow frame) is looked for again every moment while the run waits for you: the log changes to *Finds 1 element* when it arrives.

### Sharing one browser between Browser steps

Case: step 1 (Browser) reads values from a page, step 2 (REST) uses them, step 3 (Browser) carries on in the same page. In the **Browser** tab, *Browser* inner tab:

- Step 1: **Share this browser with later steps** = `yes`. When the script has run, its browser, window, page and everything in the page (typed text, open dialogs, script variables, session storage) stay open. If step 1 fails, its browser is closed.
- Step 3: **Work in the browser of step** = step 1 (the list holds the earlier Browser steps of this testcase that share). Step 3 starts no browser of its own: `page`, `context` and `browser` of its script are the shared ones, so it continues on the page step 1 left (or the page the last step that used it ended on). The browser settings of step 3 do not apply. If the browser is not open (step 1 did not run, failed, was closed, or was idle too long), step 3 fails with a message that says so; it never starts another browser by itself.
- **Close that browser after this step** = `yes` on the last step that needs it closes it right away.

A shared browser belongs to one testcase row (one data row, one iteration, one environment): rows that run side by side each have their own. It is closed when the row ends (also when the run is stopped or a step fails), when a step closes it, or when nobody used it for **Close it when idle for (minutes)** (default 10), for example while a slow REST step runs. A step that runs again in a loop replaces its own shared browser. *Save the login* (above) only carries the cookies and storage into a new browser; a shared browser carries the whole page.

**Tools ▾ › Example suites…** has a ready-made example of this case, the shared browser example (it runs offline). It comes with its own mock server (the order page and an approval route): *ReadOrder* (Browser, shares its browser) reads the order id and total from the page and types a note, *Approve* (HTTP) sends them and keeps the approval code, *UseApproval* (Browser, works in the browser of ReadOrder) enters the code on the same page and closes the browser. The note typed in step 1 is still in the field in step 3, which shows it is the same page.

**The panel without stepping.** A Browser step with a visible window and *Step through* `no` runs on its own but still shows a small panel in the page: the step, the testcase and data row it runs for, and its actions with ○ (waiting), ✓ (done) and ✗ (failed or a check that did not hold). It has no buttons and never waits. A failing action fails the step as it always did. A headless run shows nothing.

**Checks on the page.** In a visible window every check (assert, timing) first draws a dashed blue placeholder with its name on its element, right before it runs. The result replaces it: a green outline and ✓ when it held, a red outline and ✗ with what was expected and found when it did not. The marks stay until the step ends; a step that hands its browser on leaves a clean page.

**Going on from a sharing step.** When a stepped step shares its browser (or works in one and does not close it), the finished panel has **Go to next step** next to **Close browser**. *Go to next step* keeps the browser for the next step. *Close browser* closes it: the later steps that want it report that it is not open. A step that does not share has the usual **Close**.

**A chain of steps.** A step that works in a shared browser can share it on as well (*Work in the browser of step* and *Share this browser* both set). The next step then names that step, and it is the same browser and the same page all the way. *Close that browser after this step* closes it for every step of the chain.

**Stepping through shared browsers.** *Step through* shows the actions in the page, so it needs a window: a step that starts its own browser opens it visible whatever *Window* says. A step that works in a shared browser can only be stepped through when the browser is visible, and that is decided by the step that started it: set *Window* to `visible` (or turn *Step through* on) there; otherwise the message names that step.

When several steps of a testcase are stepped through in the same shared browser, the panel on the page that is already open belongs to the step that runs now: its title, its buttons and its picked elements follow the step, not the one that started the browser.

Under every check in the action list a drop-down says where its expected value lives: **the script judges it**, **a new response column judges it** (a column is added to the response sheet with the recorded value), or **an existing response column judges it** (pick one the sheet already has from the list; nothing is added).

### Checks and actions, and the column choice in the browser panel

In the panel inside the browser (while recording and in Edit recording) and in the recorder window every action carries a mark: **✓ check** (green) for an assertion, **note** (amber) for a note or manual check, **action** (grey) for everything else. A check judged by a response column also shows **▦ the column's name**. Press **✎** on a check in the browser panel to choose who judges its expected value: *the script*, *a new response column*, or *an existing response column* (pick one from the list or type its name), then Save; the recorder window follows.

### Closing a stepped-through step as passed or failed

When every action of a step-through run has finished, the panel offers **Close · passed** and **Close · failed** (for a step that shares its browser: **Close browser · passed / failed**). The first ends the step as passed. The second ends it as failed, with the reason "marked as failed in the step-through panel". Stop in the middle of the actions still ends the step as stopped.

### Saved logins

A Browser step can keep its login for later steps: **Save the login as** (Browser tab) stores the browser's cookies and local storage in memory under that name when the script has run, and a later step's **Start with the login saved as** starts logged in with it, so the script does not log in again. The "Start with" field is a list of the names that other Browser steps of the suite save; pick one or type a name. A name may contain `_column_` parts (one login per user). Logins live only while the program is open and are never written to a file. A name nobody saved starts the browser clean, and the step's result says so.

### Pause, step by step and snapshot while recording

- **⏸ Pause** in the browser toolbar: click around, open things and check something in the page without recording any of it. Press **● Record** to go on. A page that opens or loads while paused starts paused too.
- **Step by step** (box in the recorder window): when Edit recording does the recorded actions, it stops before each one. **Next ▶** does that action and waits again, **Run all** does the rest. The browser panel has the same buttons.
- **Delete the rest.** When Edit recording stops at an action (step by step or a failure), the browser panel has **● Record from here** (new actions go in before the stopped action) and **● Record here, delete the rest** (the stopped action and everything after it are removed first, so the recording goes on from that point). While you record from an action, the panel shows **🗑 Delete the rest (N)**; press it twice to remove the N actions after the point. Cancel in the recorder window brings the old script back.
- **📷 Snapshot** (recorder window and browser panel): saves everything the browser shows now (every page and frame with text and HTML, the console, failed requests, screenshots) in a Logs folder, and says where.

### Pop-ups (alert, confirm, prompt)

A page that asks "Are you sure?" opens a browser pop-up. While recording, OK is pressed for you and the pop-up becomes an action "OK the pop-up '…'" placed before the click that opened it; change it to **press Cancel** in the action's drop-down if the test should cancel. In the script it is the line `AnswerDialog(true);` (or `false` for Cancel), which answers the next pop-up. A pop-up with no such line is answered OK, so a script written by hand also gets through confirm questions.

### Dragging

While recording, pressing the mouse on one element, moving it and releasing it on another is recorded as one action, "Drag A to B". This covers moving a node on a canvas and drawing a line from one connection point to the next in a flow editor. The script finds both ends with the same locators as a click (and the "Find by" list works for the start). A connection point (a dot that looks like all the others) is found by what makes it that one: all its own identifying attributes together (for React Flow the node id and the handle id: `data-nodeid` + `data-handleid`), or the same attribute inside the node that owns it (`[data-id="start"] div[data-handleid="out"]`), never by "the third dot on the page", which changes when the editor reorders its nodes. The "Find by" list shows these choices for the start of the drag. Where inside the element the mouse was is remembered like this: the **middle** of a small element (up to 30 px: a dot is grabbed in its middle, not where the mouse happened to be), **pixels from the top left corner** of a big one (400 px or more: a canvas, so a drop lands on the same place also when the window has another size), a fraction of the element for the rest. In the script a spot up to 1 is a fraction and a bigger number is pixels (`await Drag(from, to, 0.5, 0.5, 600, 450)`); the drop is exactly on the spot. When the step runs, the mouse moves in small steps and rests a moment over the target before it is released, so editors that follow the pointer notice it. The click the browser would send after the drag is not recorded. Editors that give every node and port a new id at each start (Blazor.Diagrams does: a new GUID every time) are handled too: the recorder never uses a generated id; it finds a port by the title the node shows and the classes of the port inside it, for example `.diagram-node.default-node:has(:text-is("Start")) div.diagram-port.right`, which still finds the same port when the page is started again or the editor puts the nodes in another order. The drag is seen through the page's pointer events, so it is also recorded when the editor cancels the press (an editor that does that gets no mouse events from the browser). Items that use the browser's own drag and drop (a palette on the side whose items have `draggable="true"`, dragged onto the canvas) are recorded too: the browser sends no mouse-up for those, so the recorder listens to the page's drag-start and drop and writes the same one action. Pause after the action and names work as for any action; check the result with a count (for example the number of line elements) or a text check.


### Functions in a Browser script

Besides Playwright itself (`page`, `context`, `browser`), a Browser script has these. The recorder writes most of them for you; you need them when you edit a script by hand.

| Function | What it does |
|---|---|
| `Runtime` | The run's values: `Runtime.Get("name")`, `Runtime.Set("name", value)`, the log |
| `Tabs`, `Tab(n)` | Every tab the browser opened (0 is the first page); `Tab(1)` is the second tab, also in a later step that shares the browser |
| `AnswerDialog(true)` / `AnswerDialog(false, "text")` | How the next pop-up (alert, confirm, prompt) is answered; put it before the action that opens it |
| `await Drag(from, to)` | Press on one element, move, release on another (the recorder's drag) |
| `await Capture("name", value)` | Report a value under a name; a response column `Step.name` judges it |
| `await Check("name", async () => …)` | One check: a failure becomes a FAIL row and the script goes on |
| `await Timed("name", 2000, async () => …)` | A load-time check: waits and measures; PASS with the time within the limit, FAIL with the time when late |
| `await Items(list, "li", "names")` / `await ExpectItems(list, "li", "names", "a\|b\|c")` | Read the items of a list (`names`: what they show, `values`, `selected`: the chosen ones) as `a\|b\|c`; the check waits until the list reads as expected |
| `await ExpectColour(page.Locator(".status"), "green")` / `await Colour(element)` | Colour check: a family word (`green`, `red`, `orange`, `yellow`, `cyan`, `blue`, `purple`, `pink`, `brown`, `black`, `white`, `grey`; any shade of it), a CSS colour (`#2e7d32`, `rgb(46,125,50)`; within `tolerance`, default 24) or several (`green\|cyan`). The third argument is what is coloured: `"background-color"` (default; a see-through element shows the background behind it), `"color"` (the text), `"border-color"`, `"fill"`. When the locator finds several elements, every one must have the colour, and the failure names the ones that do not ("'Mail' is red (#c62828)"). `Colour` reads it as "green #2e7d32". `ExpectColor` / `Color` are the same. In the picker's check mode, an element offers **Background is …** and **Text colour is …** |
| `await ExpectArea(page, "name", "x,y,w,h\|ignore")` | Picture check of a part of the page (the picker's dragged area), against *name.png* in **Baselines** |
| `await ExpectImage(page, "name", area, within, score, scale, learn, frame: "main")` | Smart picture check: finds the saved picture anywhere, at any size, with the values that change left out and checked as text (see *Smart picture check*) |
| `await Pick(chosen, other1, other2)` | The chosen locator, or a saved other way when it finds nothing for `FallbackWaitMs` (default 2500 ms) |
| `Found(locator)` | The locator as it is (lets a line start with a locator) |
| `await Note(element, "text")`, `await Manual(element, "text")` | A note shown next to the element while stepping through; a pass/fail question to a person |
| `At("name")`, `Mark(n)`, `await Picture(n)` | Written by the run: the name of the action (`CurrentAction`, used in error messages), which action starts (kept in `Marks`, for the ✓/✗ list of actions), and the action picture (taken by `PictureHook` when action pictures are on) |
| `await ExpectResponse(url, status, method, action)`, `await TakeFromResponse(name, url, path)`, `await FakeResponse(url, status, body)`, `await FakeNoAnswer(url)` | The page's API calls (see above; `Network` keeps them) |
| `await PageSpeed("name")`, `await CheckAccessibility("name")` | Speed and accessibility of the page in view |
| `Totp(secret)`, `await CodeFromMail(…)`, `await CodeFromTestMail(…)`, `FindCode(text, pattern)` | One-time codes for signing in (`Started`: when the step began) |
| `Healed` | The locators that found nothing and the ways that worked (self-healing) |
| `Visual`, `Cancel`, `Captured`, `Checks`, `BaselineFolder` | Is the window visible; the run's stop signal; the values and checks so far; where the saved pictures are |

### Smart picture check (ExpectImage)

Checks that a part of a page **looks right**, wherever it is now and at another size, while the values in it may change from row to row. Drag a rectangle in check mode and choose **Find it anywhere**, or write it:

```
await ExpectImage(page, "customer-form", within: "#customerForm");
```

* **The first run** takes the picture (the dragged area, else the element `within`, else the window) and saves it in **Baselines** as *name.png*, with *name.json* (what is left out and checked) and *name.preview.png* (the picture with the left-out parts shaded: blue from the page, orange learned).
* **Left out by itself**, because the page says what they are: what is typed in fields, texts that are a value of the data row, and texts with digits (dates, times, order numbers, amounts). They are **checked as text** instead: a value of the row must be the current row's value of that column (`Name` is `_customer_`), a text with digits must look the same with other digits (`Order 4711` → `Order 98` passes, `Invoice 98` does not). In a script, `ShapeOf("Order 4711")` gives that pattern (`Order\s+\d+`).
* **Learning** (`learn`, default 1): the next run after the picture is taken also leaves out what still changed by itself (a greeting, a banner), grown to the whole text that is there, and checks it as text when it has digits or is a row value. From then on it only checks. When too much changed (over 30 %) it does not learn and fails. `learn: 0` turns it off.
* **One click:** in Assert mode, click an element (a field, or the empty part of a panel for the whole panel; *Select the parent element* goes one up) and use **Picture of this element**: give it a name and press **Add**. The label at the mouse reminds you: *click: checks · drag: picture of an area*.
* **The picture is gone or hidden:** in a visible run a red dashed rectangle shows the place where it was last seen, with *The picture 'name' is not shown here*, and the window stays three seconds more when that was the last thing the step did. *name.actual.png* keeps the window with the rectangle, also from a hidden run. Other checks do the same when their element is not there: round what the hidden element sits in, or as a red line at the top of the page.
* **In the Overview** a failed picture check has buttons: **Open picture now** (the page with the place framed), **Open differences** (what differs, in red) and **Open saved picture**. Every failed row keeps its own pictures, in the suite's **Screenshots** folder.
* **Marks stay out:** the ✓ and ✗ marks, notes and the list panel that this program draws in a visible run are hidden while a picture is taken.
* **From the picker**, Find it anywhere also writes the element round the dragged area (the form or panel, in its frame) as `within`, and the area relative to that element: `await ExpectImage(page, "area", "10,10,100,60", page.Locator("#panel"));`. When both an area and `within` are given, the area is counted from the top left corner of `within`.
* **Where it searches**: in `within` (a locator text such as `#customerForm`; faster and no look-alikes elsewhere), else the window, then the whole page. **At which sizes**: `scale` (default `"0.8-1.25"`; `"1"` = only the same size); this covers zoom and Windows display scaling.
* **When it passes**: the best place is at least `score` alike (default 0.9: the shapes and the colours), nothing in it looks different (a button of another colour, a border, a changed word; small anti-aliasing and the few pixels a line moves at another size do not count), and the left-out values check out.
* **When it fails** it says the best place, size and score, the parts that look different, or the values that are wrong; *name.actual.png* shows the searched picture with the best place framed and *name.diff.png* what differs (red). Delete *name.png* and *name.json* to take the picture again.
* **Pictures…** (in the Data editor's side bar) shows the smart pictures of the workbook with their left-out parts (blue from the page, orange learned, grey by hand) and the values checked as text. Drag on a picture to leave out another part, click a part and **Remove part** to compare it again, **Remove** a value check, **Learn again on the next run**, or **Take the picture again**; **Save** writes *name.json* and *name.preview.png*.
* **Frames**: fields and texts in every frame (a frameset, iframes) are left out and checked in their own frame. For `within` in a frame, name the frame: `frame: "main"` (its name, or a part of its address).
* Only in a real browser (Real browser, stepping through, row 1 of Hybrid load); a run without a browser draws no page.

### Smarter Browser steps: trace, page errors, healing, API calls, speed, accessibility, codes, screens

**Trace (Debug tab › Trace: on failure / always).** The step records a Playwright trace: every action with the page before and after it, the network, the console and the timing, as a .zip in the **Traces** folder. A failed step gets **Open trace** in the overview, which opens Playwright's trace viewer. If the viewer does not start (it needs the browser Playwright installs), drop the file on trace.playwright.dev. A stepped-through run takes no trace.

**Errors in the page (Debug tab).** While the step runs, JavaScript errors, errors in the browser console, answers with status 400 or more and requests that got no answer are collected. `report` (default) lists them in a row that passes, `fail` makes that row fail the step, `ignore` does not look. **Page errors that do not count** takes one part of a text or `/a pattern/` per line (a tracking service, a known warning); a missing favicon never counts.

**Self-healing you approve (Debug tab › When another saved way found the element).** When the chosen locator found nothing and another way saved with the recording worked, the step passes with a *Locator healed* row. With `suggest` (default) the script with that way is written next to the template (`login.healed.cs`) and the overview shows **Update the script** and **Open healed script**: one click and the template uses the way that worked (the old one goes to the `.backup` folder next to it). `update` changes the template at once; `no` writes nothing. The script functions behind it: `Pick(chosen, "chosen as text", ("other as text", other) …)` and the list `Healed`.

**The page's API calls.** All answers the page gets while the step runs are kept (`Network`):

```csharp
await ExpectResponse("api/orders", 201, "POST", async () => await page.Locator("#buy").ClickAsync());   // the click must send POST …/api/orders and get 201
await TakeFromResponse("orderId", "api/orders", "data.id");   // the value for later steps: Web.orderId
await FakeResponse("api/stock", 500, "{\"error\":\"down\"}");   // from now on the page gets this answer (how does it show an error?)
await FakeNoAnswer("api/recommendations");                    // … or no answer at all
```

**Page speed.** `await PageSpeed("home", maxLoadMs: 3000, maxLcpMs: 2500, maxCls: 0.1)` measures the page in view: first byte, first paint, page ready, page loaded, largest paint (when the main content shows, LCP) and layout shift (how much the page jumps, CLS). It reports them as `home.loadMs`, `home.lcpMs`, `home.cls` … and makes a PASS/FAIL row for each limit you give. **Measure page speed at the end** (Browser tab) does the same for the last page, as `speed.…`.

**Accessibility.** `await CheckAccessibility("checkout")` checks the page (or `within: "#form"`) with axe-core by the WCAG 2.1 A and AA rules: missing labels and alternative texts, too little contrast, headings out of order … Every problem at `serious` or worse (the `level` argument; `skip:` leaves rules out) is a FAIL row naming the rule, how many elements have it and the first one. **Check accessibility at the end** (Browser tab) does it for the last page.

**One-time codes for signing in.** `Totp("${MFA_SECRET}")` gives the code an authenticator app shows now for a test account's secret. `await CodeFromMail("imap.example.com", "test@example.com", "${MAIL_PW}")` waits for a mail that came after the step started and returns the first 6-digit number in it (or `pattern:`, `from:`, `subject:`). `await CodeFromTestMail("http://mail.test:8025", "anna@test")` does the same with a Mailpit or MailHog test mail server. `FindCode(text, pattern)` is the search they use; `Started` is when the step began.

**Screens and browsers (Browser tab).** **Pretend to be a device** (`Device`: iPhone 13, Pixel 7, iPad Mini …) gives the page that device's screen, touch and user agent. **Run on these screens** (`Sizes`: `1366x768, 390x844, iPhone 13`) and **Run in these browsers** (`Browsers`: `chrome, msedge, firefox`) run the script once per combination. Every row and the error name it (`[firefox · iPhone 13] …`), the outputs are kept per combination (`iPhone 13.width`), and the step passes when all pass.

> **Tip:** a phone lays out a page without `<meta name="viewport" content="width=device-width">` at 980 pixels, like a real phone does. If a size looks wrong on a device, that tag is usually what the site is missing.

### Failure pictures, default browser and action pictures

**Failure pictures in the Overview.** When a Browser step fails, the Overview shows "Open screenshot" (the window where the failed action ran), "Open main page screenshot" (only when that was another window) and "Open snapshot folder" under the error; each opens the file with the program your computer uses for it.

The failure screenshot of a Browser step has a **red border** round the element the failed action worked on (scrolled into view). It is drawn when the action names an element (Locator, GetByRole …) and that element is on the page; if it is not on the page there is no border, which tells you the element was never there.

**Default browser.** With Browser "default", a visible window uses Edge, then Chrome, then Chromium; a **headless** (hidden) run uses Chrome first, then Edge, then Chromium, because a company policy can forbid headless Edge. `TST_DEFAULT_BROWSER` or a written-down Browser still wins.

**Action pictures (debug).** In the Data editor, click the ✎ next to the suite, open the **Debug** tab (next to Environments and Rows) and tick *Debug: record a picture of every Browser action* (the suite Config tab in the main window has the same tick); it lasts until the app is closed. When you press Run, a window **Action pictures** opens first, then the run starts. Before every action of a **hidden** (headless, also lite browser) Browser step the run saves a picture of the window the action works in, with a red border round the action's element, and one more at the end of the step (or where it failed). The window has one coloured button per row (amber running, green passed, red failed), **◀ Previous / Next ▶**, **Current (follow the run)** that jumps to the newest picture, **Delete this row's pictures**, **Delete all pictures** and **Open folder**. The pictures are in `Logs/ActionPictures/<run id>/<row>/` (the run is another process, the window reads that folder); **Action pictures…** next to the tick opens the window again for the running or newest recorded run. It is for debugging only: a picture per action slows the run and fills the disk, so use few rows. A visible or stepped run is not recorded (you see it live). **Show actions now:** while a suite runs, the Config tab has **📷 Show actions now**: pictures start at the next action of every running row (also lite browser rows and Desktop steps) and the window opens, even when the tick was off when the run started; actions before that have no pictures. The window of a running run has **Pause pictures / Resume pictures** and **Stop pictures** (from the next action on; the pictures taken stay). The tick still decides what the next runs do.

**Desktop step: Window "hidden desktop".** In the Program tab, *Window: hidden desktop* opens the program on a second, invisible Windows desktop so you can keep working. The runner starts a local agent there once (`--desktop-agent --hidden-desktop`, only reachable from this PC) and sends the step to it; it is stopped when the run ends. Click, Fill, Select, Tick, reading text and the checks work there (UI Automation); MouseClick, DoubleClick, RightClick, Type and searching a picture or text on the screen cannot — the step says so before it starts. Pictures are taken of the window itself (PrintWindow); a few programs (DirectX, some old ones) give a black picture. Steps on the hidden desktop run one after another.
