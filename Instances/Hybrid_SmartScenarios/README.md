# Hybrid smart scenarios

A mock server site (`MockServer.json`, port 8150, database `smartcases`) and a workbook of seven testcases, each one Web step with **How it runs = Hybrid load** and three rows. Row 1 is the browser user (it records); rows 2 and 3 replay its requests. Each testcase makes one smart part of the hybrid load work:

| Testcase | The site | What to look at |
|---|---|---|
| AI_ChooseValue | `/smart/ai` | The case page shows a colleague's newest case first, in the same table as yours. Tools → Local AI = Smart linking: every row saves its sub case under its own case (the request line says 'chosen by the local AI among 2 candidates'). Off: rows 2 and 3 fail at Save sub case ('not yours'), and Why rows failed says 'a save the server did not take' (your test). |
| Fail_SignIn | `/smart/fail` | Rows 2 and 3 get the sign-in page when they save. Expected: they fail; Run Summary → Why rows failed: 'the server answered with its sign-in page' (the server). |
| Fail_ServerError | `/smart/fail` | Rows 2 and 3 get a 500 when they save. Expected: they fail; Why rows failed: 'the server failed (500)' (the server). |
| Fail_Slow | `/smart/fail` | Rows 2 and 3 wait 4 s for the save; the step allows 2 s (RequestTimeoutSeconds). Expected: they fail; Why rows failed: 'no answer in time' (the server). |
| Suggestions | `/smart/stamps` | The form adds a time stamp, a date, a GUID used once, and who handles it. First run: rows 2 and 3 fail ('already sent'). The Web tab → Requests lists suggestions ts, stamp, token, user: Use them (not user when all rows run as you) and run again: all pass. |
| Noise | `/smart/noise` | Every page pulls a keep-alive, a tracking call, an empty frame, a style and a picture. After a run, the Web tab → Requests lists them as noise; Use all and run again: the load users no longer send them, and all pass. |
| MyChange | `/smart/check` | The sub case form sends check = parent × 7 + 3, made by script. First run: rows 2 and 3 fail ('check number is wrong'). View requests… → POST /smart/check/subcase_save.asp → in the body put check={{= (int.Parse(parentId) * 7 + 3).ToString() }} (use the name the body has for the parent, here parentId) → Save my change. Record again and run: all pass, and the change stays on every new recording. |

**Before you run:** editor → **Mock server…** → open `MockServer.json` from this folder → **Run**. Chrome must be installed. Tools → Local AI decides testcase AI_ChooseValue.

**Again from the start:** Mock server → Databases → `smartcases` → Reset (case numbers from 4711), and Record again (or delete `Templates/*.hybrid.json`).
