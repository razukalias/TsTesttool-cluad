# Desktop step: smarter finding, waits, dialogs, grids and checks

Everything here is in the Desktop step's script (the Template) and works with the recorder and the actions panel. It runs on Windows.

## What kind of program is it? — Inspector…

**Inspector…** (Desktop step → Recording tab) shows what Windows sees of a program: pick the window (or press *Pick (3 s)* and point at a control).
- At the top: the **kind** of program and what works with it — WinForms, WPF, UWP/WinUI, Win32/MFC, **Java** (Swing/AWT), Electron/Chromium, Qt, Delphi, VB6, SAP GUI, **Citrix**, **Remote Desktop**, or *drawn by the program itself*. It is told from the window class, the framework Windows reports, the files the program has loaded and how many controls Windows sees.
- The controls as a tree; for the selected one its type, name, id, class, text, **label**, place and what it can do (Invoke, Value, Toggle, ExpandCollapse, Grid …).
- **Selector**: tick id, name, type, class, label; an index is added when the ticks name several controls. **Test** says how many controls each way finds (✓ = exactly one). *Show on screen* draws a red frame round it for 2 s. *Copy*.
- **Save to screen**: saves the selector as `Screen.Control` (see Named screens).

| Kind | What works |
|---|---|
| WinForms, WPF, UWP, Win32 | everything |
| Qt, Electron, Delphi, VB6 | most; controls without a name: `label=`, `type=…; index=`, `ocr=` |
| **Java** | after `jabswitch -enable` (in the bin folder of the Java the program uses, then restart the program) the step reads Java windows through the **Java Access Bridge**: Click, Fill, Select, Tick, text, grids (tables), trees, menus. Needs a 64-bit Java 8 or newer on the computer. |
| SAP GUI | partly; SAP GUI Scripting gives more (not built in) |
| **Citrix, Remote Desktop, games, DirectX** | only the picture: `ocr=` and `image=`, picture checks |

## Several ways to find a control

`await Click("id=btnSave || type=Button; name=Save || ocr=Save");` — the ways are tried in order. When a later way finds the control, the step still passes and its result says *"id=btnSave did not find the control; type=Button; name=Save did"* (output `fallbacksUsed`): update the selector. The **recorder** writes up to three ways for each control when they each name exactly that control (id, type + name, label).

New parts of a way:
- `label=Customer no.` — the input a person reads next to that text: Windows' own link (LabeledBy) first, else the nearest input to the right on the same line, else just below. `type=Edit; label=City` narrows it.
- **A control seen from another one:** `rightof=Name`, `leftof=Name`, `below=Name`, `above=Name`, `near=Name` and `row=Anna` name a control by what stands beside it, the way a person says it. The other parts of the selector still apply, and the nearest control comes first (`index=1` is the second nearest):
  - `type=Button; name=Delete; row=Anna` — the Delete button on the line of Anna in a list or grid (not the one of another line).
  - `below=Password` — the input under the text *Password*; `rightof=Customer no.` — the input to its right.
  - Without `type=`, `name=` or `id=` a text box, list, button and the like is meant. `label=` is the shortest way for a form (Windows' own link first); the parts above are for everything else: grids, buttons without a name, two inputs with the same label.
- **The recorder writes this for you:** a button, tick box or input in a list or grid gets the text at the start of its line as one more way (`type=Button; name=Delete; row=Anna`) when that names exactly this control. When the control could only be named by `index=` (the same Delete button in every row), the row way is written *first* and the index stays as a fallback. A line whose text has `;` or `||` in it is left out.
- `ocr=Save` — that word on the screen (OCR). `image=save.png` — that picture on the screen (Baselines). Clicked with the real mouse; for Citrix and remote desktops. The recorder writes them by itself in such windows (the word under the pointer and a small picture of it).

## A selector that repairs itself

Programs change: a button is renamed from *Log in* to *Login*, an id from `btnSave` to `btnSaveData`. The Desktop step then repairs the selector instead of failing, in two steps (step settings **Repair a control that looks changed** = `yes` and **Save a repaired selector** = `suggest`, both in the Program tab):

1. **Another saved way works** (`id=btnSave || type=Button; name=Save`): used as before, and now also offered for saving (below).
2. **No way works:** after a short wait (2.5 s, so a control that is only slow is not mistaken for a missing one) the step compares the names, ids and labels of the selector with every control of the window, ignoring case, spaces and punctuation. A control is taken only when it is **the same kind** (a Button for a Button), **alike enough** (80 % or more) and **clearly the best** (10 points ahead of the next). *Log in* and *Login* are the same; *Save* and two buttons *Save All* and *Save Data* are not guessed, and the error names the closest controls (`Closest: Button 'Save All' id=a (83% alike)`). Set **Repair a control that looks changed** to `no` to never guess.

A repaired or fallback selector gives the step a **Locator healed** row (passed) that shows `old → new (why)`. **Save a repaired selector:**
- `suggest` (default): the script with the better selector is written next to the template as *name.healed.cs*; the result's *Update the script* button replaces the template (the old one is kept in the *.backup* folder) and *Open healed script* shows it. Comment lines are left alone.
- `update`: the template is changed at once. A selector from *Screens.json* (`@Login.User`) is changed there.
- `no`: nothing is written (the step still passes with the row).

The new selector is the repaired control's id when it has a unique one, else its type and name, else its type and label, followed by the old ways. Nothing is written for an Inline script. A step that runs on an agent or a hidden desktop heals there and hands the changed selectors back; this PC, which has the template, writes the healed script, so *Update the script* works the same. Look at the *Locator healed* rows now and then: a repair is a guess that was clearly the best one, and the row is how you check it.

## Named screens

`Screens.json` next to the workbook names the controls of a window once:
```json
{ "Login": { "Window": "Sign in", "Controls": { "User": "id=txtUser || label=User name", "OK": "id=btnOk" } } }
```
Steps use `await Window("@Login");` and `await Fill("@Login.User", "anna");`. When the program changes, fix it there once. The inspector's *Save to screen* writes it.

## Waits

`WaitIdle()` (the program answers and used no processor for 0.5 s), `WaitProgress("id=bar")` (full or gone), `WaitChange("id=status")` (returns the new text), `WaitEnabled(…)`, `WaitWindowGone("Saving")`.

## Dialog rules and crashes

Program tab → **Dialog rules**, one per line, or in the script:
- `Are you sure => Yes` — whenever such a window appears it is answered (output `dialogsAnswered`). `OnDialog("Are you sure", "Yes")`.
- `Error => fail` — the step fails with what the window says and a picture of it. `FailOnDialog("Error")`.
- `/regex/ => …` works too. A **crash box** of the program ("has stopped working", "is not responding", WerFault) always fails the step, with its picture and the program's error from the Windows event log.

## Menus, trees, tabs, keys

`Menu("File > Save as")`, `TreeItem("Customers > 2024 > Anna", "id=tree")`, `Tab("Settings")`, `Keys("Ctrl+S")` / `Keys("Alt+F4")` / `Keys("F5")`. The recorder records Ctrl/Alt combinations and F-keys you press as Keys actions.

## Grids

`Table("id=grid")` (rows of column → text), `Cell("id=grid", "Name=Anna", "Status")`, `SelectRow("id=grid", "Name=Anna")`, `ExpectCell("id=grid", "Name=Anna", "Status", "Paid")`, `ExpectRowCount("id=grid", 3)`, `ExpectTable("id=grid", "Name;Status\nAnna;Paid\nBert;Open")` (CSV: only those columns, rows in order). A row is chosen by `Name=Anna`, `Name~=An` (contains), `Name!=Bert`, several with `&`, or `#3` (the third row).

## A clean start and the system

Program tab → **System changes: allowed** lets these change the computer (otherwise they refuse): `CloseRunning("myprogram")`, `CopyFile("test.db", @"C:\ProgramData\My\data.db")`, `ResetFolder(@"%APPDATA%\MyProgram")` (never a drive, Windows, Program Files or your profile folder itself), `SetRegistry(@"HKCU\Software\My", "Server", "test01")`, `DeleteRegistry(…)`. `Attach("myprogram")` works with a program that is already running.

## Checks outside the window

`ExpectFile(path, contains)`, `ExpectNoFile(path)`, `ExpectRegistry(key, name, value)`, `ExpectEventLog(source, contains)` (since the step started), `ExpectClipboard(text)`, `ExpectExitCode(0)` (of the program the step started).

## Time and resources

`StartTimer("login")` … `ExpectTime("login", 2000)` (kept as `login_ms`), `ExpectWindowWithin("Main", 2000)`, `MemoryMb()`, `await CpuPercent()`, `ExpectMemoryBelow(500)` (kept as `memory_mb`).

## Pictures

`ExpectImage("main", ignore: "700,5,90,20")` leaves areas that change every run (a clock) out of the comparison. **Action pictures** (Data editor → ✎ → Debug) now record Desktop steps too: a picture of the window before every action with a red frame round its control.

## What a field holds: patterns, numbers, dates, an area

The picker offers these checks when a field's text fits; you can also write them:

| Function | What it checks |
|---|---|
| `await ExpectMatch("id=txtOrder", @"^ORD-\d{5}$")` | The text matches the pattern (a regular expression), so `ORD-12345` and `ORD-67890` both pass |
| `await ExpectNumber("id=lblTotal", min: 0, max: 1000)` | The text is a number (`1 234,50` and `1,234.50` are read too), between min and max when given; kept as `<selector>_number` |
| `await ExpectDate("id=txtDate")` | The text is a date (this computer's format, or yyyy-MM-dd) |
| `ReadNumber("Total: 1 234,50 kr")` | The number in a text (1234.5), or null; for your own calculations |
| `await ExpectImageArea("logo", 10, 10, 200, 60, ignore: "150,0,50,20")` | A rectangle of the window (pixels from its top left) looks like *logo.png* in **Baselines**; the first run saves it |
| `AppType()` | What kind of program the window belongs to (WPF, WinForms, Win32, Java, Electron, Citrix/RDP, SAP, picture-only …) with advice: what the Inspector shows as *kind* |

Two settings a script can change: `TimeoutMs` (how long a wait looks, default from *Wait for a window or control*, 15000) and `PollMs` (how often it looks again, 100). `Exists("id=btnSave")` is true when the control is there now, without waiting or failing (for an `if` in the script). The step's outputs also list `dialogsAnswered` (what the dialog rules pressed, from `DialogsHandled`) and `fallbacksUsed` (the other ways that found a control, from `FallbacksUsed`). `Marks` and `PictureHook` are filled by the run (which action is running, and the action picture).

Behind the picture checks: OCR results come as words with their place (`OcrWord`, `OcrResult`), and `FindPhrase` finds words that stand next to each other; `ReadText`, `FindText` and `ClickText` use them. `BaselineFolder` and `ScreensFolder` are where *Baselines* and *Screens.json* are (the workbook folder); `SystemChangesAllowed` is the step's *System changes* setting. A dialog rule that says `fail` stops the step with a `DesktopDialogException` that names the window and its text.

## SAP GUI for Windows (SAP GUI Scripting)

SAP GUI is driven through **SAP GUI Scripting**, SAP's own automation interface. It must be switched on:
1. On the SAP server: profile parameter `sapgui/user_scripting = TRUE` (transaction RZ11, by the Basis admins; often only in test systems).
2. In SAP GUI: Options → Accessibility & Scripting → Scripting → *Enable scripting*; untick *Notify when a script attaches to SAP GUI* and *Notify when a script opens a connection*, or SAP GUI asks every time.

In the script:
- `await SapConnect();` — the running SAP GUI (first connection and session); `SapConnect("ERP Test")` opens that SAP Logon entry when it is not open. The first `sap=` selector connects by itself too.
- `sap=wnd[0]/usr/ctxtVBAK-AUART` — a control by its SAP id; Fill, Click (presses buttons, selects tabs and radio buttons), Tick, Select (combo box by key or text), ExpectText and the grid actions work on it. ALV grids (`…/shellcont/shell`) and table controls are read by `Table`, `Cell`, `SelectRow`, `ExpectCell`.
- `await SapTransaction("VA01");`, `await SapKey(0);` (0 Enter, 3 Back, 11 Save …), `Keys("F8")` / `Keys("Ctrl+S")` become SAP keys while SAP is used.
- `SapStatus()` and `ExpectSapStatus("has been saved", "S")` check the status bar (S success, E error, W warning); a number in it (the new order) is kept as `sap_number`.

**Import SAP recording…** (Desktop step → Recording tab): record with SAP GUI's own *Script Recording and Playback* (Alt+F12 → Script Recording and Playback), then import the .vbs: it becomes actions (`SapTransaction`, `Fill("sap=…")`, `Click`, `Tick`, `Select`, `SapKey`) and opens in the recorder to check and use. The **Inspector** shows a SAP window's controls with their SAP ids.

## Java: where the bridge is found

The step loads `WindowsAccessBridge-64.dll` from Windows (a 64-bit Java installs it), next to this program, `JAVA_HOME\bin`, the usual Java folders (Oracle, Adoptium, Microsoft, Zulu, Corretto, BellSoft …) or the Java program's own runtime (`jre\bin`, `runtime\bin`). The 64-bit bridge also reaches programs that run on a **32-bit Java**. When only a 32-bit Java is on the computer, install any 64-bit Java 8+ just for its bridge (the program keeps its own Java), or copy `WindowsAccessBridge-64.dll` next to this program; then `jabswitch -enable` and restart the Java program.

## Recording menus, tabs and trees

A click on a menu item, tab or tree item is recorded as `Menu("File > Save as")`, `Tab("Settings")` or `TreeItem("Customers > 2024 > Anna")` — one line for the whole way down (the clicks that only opened the menu or the tree are not written separately).

## The picker (⌖ Pick on screen)

- **While you hover** the frame shows the selector it would write, how many controls it names (✓ unique / matches 3) and how well it will hold: **green** id or SAP id, **amber** name, label or class, **red** an index, only the type, a word on the screen, or not exactly one control.
- **↑** the field around (the whole row, grid or group), **↓** the first field inside, **← →** the neighbours, **Tab** everything under the pointer in turn.
- Over a **label** the input next to it is framed in blue and a click picks the input; **Ctrl+click** picks the label itself.
- **Shift+click** several fields, then **Enter**: check what they all show, keep them all in response columns, or fill them all from request columns.
- **Drag** a rectangle: a picture check of that area (*ExpectImageArea*, in the window's pixels) or the text OCR reads there; **Alt+drag** inside it marks parts to ignore (a clock).
- **F2** shows the screen as it was when the picker opened. **❄ Pick frozen (3 s)**: open the drop-down or tooltip that vanishes on a mouse move, and within 3 s the screen is taken and you pick on that picture.
- **/** searches the fields by name, id or text. **A** frames every field. **Esc** cancels.
- In a program Windows sees no controls in (Citrix, remote desktop, drawn), the words OCR reads become fields: a pick writes `ocr=Word`.
- After a pick the choices fit the control: a grid (row count, the row under the pointer cell by cell, the whole table as CSV), a progress bar (wait until full), a status bar or SAP message, a window (appears within 2 s), a number (is a number, is this number), a date, a pattern (`ORD-12345` → `^ORD-\d{5}$`); and **actions**: Click, Type, Fill from a request column, Wait until it is there, Save as `@Screen.Control`, Copy the selector.
- **↶ Undo the last pick** takes back what the last pick wrote.
