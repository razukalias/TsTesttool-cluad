# WebFlow portal site

A small mock web site and a workbook of three **WebFlow** steps (protocol-level replay, one session per data row).

**Site (port 8140, `MockServer.json`):** sign-in form with a hidden csrf value → `302` to home with a session cookie → home page
(needs JavaScript; "Open the card app" uses `window.open`) → card app whose script loads `/portal/api/cards?stamp=…`
(`stamp` is computed by the page's script) → three cards, each an iframe page with its own token and an "open" call.

**Before you run:** editor → Mock server… → open `MockServer.json` → Run (or `OmniTestEngine.Runner --serve MockServer.json`).
Then open `Workbook.xlsx` and run it. Four data rows (eva, adam, lena, omar) each get their own session; every card page shows
the same session id as the home page (`owner`), so a mix-up between rows would show.

**Recording check:** `portal-recording.har` is a recording of the same flow. In the WebFlow recorder use *Import HAR*; the
`stamp` value in the card list URL gets the ⚠ "made up by the page" mark, because no earlier answer holds it.

**Not covered here (test on your PC):** real Windows sign-in (Kerberos/NTLM; the mock uses a plain form with password `demo`),
and recording in a live Edge/Chrome. The steps use `WindowsSignIn: no` – set it to `yes` against a real site.
