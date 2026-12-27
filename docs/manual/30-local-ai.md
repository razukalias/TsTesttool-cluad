# Local AI: linking values, explaining failures, learning noise (optional, off by default)

**Tools → Local AI…** turns on a small model that runs on this PC and helps a **hybrid load** or a **WebFlow** step link its values; it can also explain failed rows in words with a language model in your own network, and it learns from your choices on noise suggestions. Nothing leaves your network, and the setting is per PC: agents and other PCs stay off until it is turned on there.

## What it does

A load user takes each value it must send on (a new case number, a document reference …) from an answer, with a pattern made from the browser's recording. Sometimes a page holds a value of that kind at **several places**, for example a *Recently opened* link with another case before the case's own frame. The pattern then finds the wrong one first.

With **Smart linking** on, the tool collects every candidate (each match of the pattern, and each place whose surroundings are those of the browser's value) and a classifier judges each by:

- whether the pattern found it, and whether it is the pattern's first match;
- whether it is the same kind as the browser's value (a number for a number) and about as long;
- whether the text just before and after it is the same as around the browser's value (any number may differ);
- whether it is at about the same place in the page, and has the same field name before it (`CASEREF=`);
- whether it shows up as often as the browser's value did (the user's own case number is in the table **and** in the link, like the browser's; a colleague's newest case shown at the top only once);
- whether the page further around it (about 24 words and signs on each side) is the same as around the browser's value: a page that repeats the same small table for another case differs a little further away.

A model trained before the last two were added uses their starting weights until it is trained again (Train on my runs).

It takes the candidate it is most sure of (above 0.5). The request's line then says **"chosen by the local AI among N candidates (sure 0.97)"**. The rest works as without it: the value must still pass the page checks, and when nothing fits the request fails as before.

## Settings

| Choice | Means |
|---|---|
| **Off** (default) | The tool works exactly as without it: patterns, the same place, checks. |
| **Smart linking** | The classifier picks when a value has several candidates. |
| **Smart linking + explanations** | Also **Explain in words** in the Run Summary's *Why rows failed* (see below). |
| **Keep the choices … as examples** | A run that went right keeps its choices among several candidates in the instance's `LocalAI/link-examples.jsonl`. |
| **Learn from Use / Keep on the noise suggestions** | On by default. See *Noise: learning from your choices*. |
| **Language model** | Built into the app (Install / Install from a folder / Uninstall, default) or a model server (Address, Model). **Test** checks it. |

The setting is kept in `local-ai.json` in the program's settings folder (`%AppData%\TSLoadTestingTool`).

## Train on my runs

The classifier starts with sensible weights. **Train on my runs** teaches it from each instance's own examples, so it learns how *your* site writes its values. It takes seconds; the model is a small file, `LocalAI/link-model.json`, in the instance folder. The window shows per instance how many examples there are, what it was trained on, and after training how many of the examples it now picks right.

## Why rows failed (Run Summary)

After a run with failed rows, the **Run Summary** has a section **Why rows failed**: the failed rows grouped by the same cause, each with how many rows, the step and request, the cause in words, **whose problem it probably is** (*your test*, *the server*, *not sure*), a suggestion, the rows, and **Open comparison** for one of them. It works by rules on the error texts and comparison files, always on, with nothing leaving this PC. Example:

> **170 rows · Cases · request 81 POST /FileUploadApplication/Upload** · *not sure*
> the server refused an upload (400)
> → Uploads are replayed as real multipart bodies … delete the .hybrid.json and record again, or give each row its own file in the column UploadFile.
>
> **10 rows · Cases · request 52 GET /ASP/StandardMandatoryCaseForm.asp** · *the server*
> the server answered with its sign-in page: the user's session was lost (often a sign-in that times out under load)

**Failed checks** are grouped too: a page check of a Browser step or an expected value of a response column that failed is a cause of its own, *check Status*, grouped by how it failed (the element was not there; the value differs only in its numbers, so the expected value needs a column per row; another colour; a picture that changed; another value). The card shows what the check expected and what the page had for the first rows.

### Explain in words (Smart linking + explanations)

With **Smart linking + explanations** on, each group has an **Explain in words** button. It asks a small language model (Microsoft **Phi-4-mini**, MIT license) why these rows failed. The tool finds the text the users' page showed where the browser's page differed and shows it word for word (*The users' page said: "Felaktigt kontrollnummer för överordnat ärende"*); the model gets that text, the rules' finding and the error, and answers **Why:** and **Try:**. The rules' finding stays above it; the model never changes a result.

### The built-in model (default)

The model runs inside the program; there is nothing else to install or start. In **Tools → Local AI**, under *Language model for Explain in words*:

- **Install** downloads it once: about **4.9 GB** from Hugging Face (Microsoft's published ONNX files for the CPU, one pinned version). Every file is checked against its published size and SHA-256 before it is used. A stopped download (Cancel, closing the window, a dropped connection) goes on where it stopped: the button then says **Continue install**. It needs a little more free disk space than that.
- **Install from a folder…** is for a PC without internet: copy the model's folder from a PC that has it, or the files downloaded elsewhere, and choose it. The files are checked the same way.
- **Uninstall** deletes the model and frees its space (click it twice: the first click asks). **Delete the partial download** does the same for a download that was not finished.
- **Test** loads the model and asks it a short question, so you see how long it takes on this PC.

The model is kept in **`Models\phi-4-mini`** in the tool's folder, beside `Instances\` and `appsettings.json` (for example `D:\TestTool\Models\phi-4-mini`). Like `Instances\`, `publish.ps1` leaves it alone, so updating the tool does not remove it, and copying the whole tool folder to another PC brings the model along. **Open folder** shows it. If the tool's folder cannot be written to (a read-only share), the window says so and the model goes to `%LocalAppData%\TSLoadTestingTool\Models\phi-4-mini` instead. A model installed there by an earlier version is moved to the tool's folder by itself when you open Tools → Local AI (no second download). While it answers it needs about **5 GB of free memory**; it is loaded on the first question (some seconds) and stays loaded until the program ends or you uninstall it. On a two-core test machine it took about a minute per answer; a normal PC is faster. Only the model is downloaded: the pages of your runs never leave the PC.

### A model server instead

Choose **A model server on this PC or in your own network** to use Ollama (`ollama pull phi4-mini`, address `http://localhost:11434/v1`), Foundry Local or LM Studio, for example one model server for the team. Paste its address (ending in `/v1`) and the model's name; **Test** asks the server which models it has. Only this PC and private network addresses are allowed (`localhost`, `10.…`, `172.16–31.…`, `192.168.…`, a machine name without dots or ending in `.local`/`.lan`/`.internal`). A public address is refused before anything is sent, and the request never goes through a proxy.

The causes it knows: a sign-in page instead of the page (session lost), 401/407 (sign-in), 403 (not allowed), 5xx (server error), an upload refused, a value not in the answer, a save the server did not take, another page than the browser's, no answer in time, another 4xx, the browser waiting in vain for an element, and load users without requests. Anything else is shown with its own text. An explanation in free words is **Explain in words** below.

## Suggestions after a recording (Browser step)

When you press **Stop** in *Record a Browser step*, the recorder reads the last page (with the text of every frame) and shows, under the status line:

- **Suggested checks**: lines the last page shows that the first page did not (menus, help texts, error texts and what you typed are left out; numbers and dates are cut away so the check holds for every row), a confirmation or status first, plus the last page's title and address. With **Smart linking + explanations** on, the language model chooses the one or two lines that show that what you did worked; it is given the page's lines numbered and answers with numbers, so it can only pick text that is really on the page. Example: on *Underärendet är sparat / Status: Öppen / Handläggare: anna / Hjälp om formuläret* it picks the first two. It takes some seconds (the rules' suggestions show at once and are replaced when it answers).
- **Sturdier locators**: an element found by its place in the page (*td:nth-of-type(3) > input*, number 3 of several alike) or by an id that looks made up (*#ctl00_main_txt_4711*) gets the sturdiest way the recorder found that matches only that element (a label, a role and name, a placeholder, a name). These are rules: they are instant while you record.

**Use** adds the check or changes the locator; **Use all** adds every suggested check. Nothing changes without it, and the script that runs needs no AI.

## Suggestions after a hybrid recording

After the browser user has recorded, the Browser step's **Load: run mode** section (Hybrid load) shows **Suggestions from the last recording**: request fields that still carry the browser's own value but look like something each user should make for itself. These come from rules, with or without the local AI turned on:

| Recorded value | Suggestion |
|---|---|
| `1765800000` (seconds since 1970, around the recording) | `ts = {{$unixtime}}` |
| `1765800000123` (milliseconds) | `{{$timestamp}}` |
| `20261215123000`, `2026-12-15T12:30:00`, `2026-12-15` (the recording's date) | `{{$now:yyyyMMddHHmmss}}` (the same format) |
| a GUID no answer gave | `{{$guid}}` |
| your Windows user name (`rael02`, `TSNET\rael02`) | `{{WindowsUser}}`: give each row its own in a `WindowsUser` column |

**Use** adds the line to **Formulas for values the page makes**; the suggestion then disappears.

The same panel lists **requests that look like noise** for the load users, grouped by path with how many there were: style, script, picture and font files, empty pages (frame placeholders such as `/asp/emptypage.asp`), and background calls (keep-alive, polling, analytics). A request a value is taken from is never listed. **Use** (or **Use all**) adds the path to **Leave out these requests** (`HybridLeaveOut`): the load users no longer send it (only GET requests: a save or upload is never left out), so their load is the case flow and a failing keep-alive no longer marks a row red. Keep them when you want the browser's full traffic. The browser user is not affected. Nothing changes until you press Use. **Keep** says a request is not noise. The suggestions are kept in the `.hybrid.json`.

### Noise: learning from your choices

Use and Keep are remembered per instance (`LocalAI/noise-choices.json`) and change the next suggestions:

- A path you **kept** is not suggested again. A kind of suggestion (style and picture files, background calls, empty pages) you kept three times and never used is no longer made.
- A path you **used** teaches the tool other requests like it, even when no rule knows them: the same file with other numbers (`/asp/status_9.asp` → `/asp/status_12.asp`), and a word that is in the file names of two or more paths you used (`refreshstatus`). They show *"like … which you left out before"*.
- The rules still decide what is never suggested: a request a value is taken from, and anything but a GET.

Turn it off with **Learn from Use / Keep** in Tools → Local AI; **Forget noise choices** there clears an instance's choices.

## Trying it on a test site

**In the program:** with the **Hybrid smart scenarios** example instance (the examples will come back with the mock server), start its mock server (Tools ▾ › Mock server… › `MockServer.json` › Run) and run it; or add the routes to your own mock server with the route wizard → **Smart scenarios**. The table below says what each testcase shows.

The tests `SmartScenarioTests` and `SmartInstanceTests` run a hybrid load with real Chrome against a small case site that makes each part work, and show what to expect:

| Scenario | The site | Without | With |
|---|---|---|---|
| Choosing the value | the case page shows a colleague's newest case first, in the same table as the user's own | the load users send the colleague's number: "not yours", rows red | Smart linking picks each user's own case; the line says "chosen by the local AI among 2 candidates" |
| Why rows failed | the server fails the load users: its sign-in page, a 500, a 4 s answer, a refused save | — | one group per cause: session lost / server failed (500) / no answer in time → *the server*; a save the server did not take → *your test* |
| Suggestions | the page adds a time stamp, a date and time, a GUID used once; the person types the Windows user | the GUID is sent again: refused | ts, stamp, token and user are suggested; with Use all the load users pass |
| Noise | keep-alive, tracking, an empty frame | the load users send them | listed as noise; with Use all they are no longer sent, the sub cases still saved |
| My changes | the sub case form sends the parent's number backwards, made by script | refused: "the check number is wrong" | a change in View requests (`check={{= new string(parentId.Reverse().ToArray()) }}`) is put on a new recording, and every load user passes |

## What it does not do

- It never overrules a check: a wrong pick fails like any wrong value.
- It does not make values the page's script computes: use **Formulas** or **Browser users** (see *Hybrid load*).
- It needs the browser's recorded answer: record again (delete the `.hybrid.json`) after updating, so the recording keeps it.
