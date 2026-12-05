# Shared browser instance

One testcase, three steps, two data rows: **ReadOrder** (Browser, shares its browser) reads an order from a page, **Approve** (HTTP) sends it to the mock server and keeps the approval code, **UseApproval** (Browser, works in the browser of ReadOrder) enters the code on the same page and closes the browser.

Open the editor, press **Mock server…**, open `MockServer.json` from this folder and press Run, then run the instance.
