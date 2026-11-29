# History and storage

* **History & logs…** chooses what a run writes to the history database and to the internal log, with profiles for functional tests, debugging and load tests.
* **Compare runs…** opens the run history of the selected testcase: tick two or more runs and compare them. The comparison opens in the data editor.
* **Storage & cleanup…** previews and permanently deletes old workbook backups, logs, history and results.
* **Backups…** lists the backups kept when you save, so you can go back to an earlier version of the workbook.

Every run is also stored in a small SQLite database per instance (requests, compressed bodies, assertions, logs). The dashboard's history views read it; you can export a run to Excel for sharing.

> **Warning:** Cleanup deletes files for good. Read the preview before you confirm.
