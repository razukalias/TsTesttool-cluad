# Agents: running a run's rows on other computers

An **agent** is this program on another computer (a VM, a test PC) that takes parts of a run and runs them. The app and the agents meet in a **shared folder** (for example `\\server\tst-share`); nothing else needs to be open between them.

## Set up

1. Make a shared folder that this PC and every VM can read and write.
2. **Tools → Agents…**: enter the shared folder and press **Save**. *Copy start command* gives the line to run on a VM.
3. On each VM, in a folder with the **same version** of this program, start: `LoadTestingTool.exe --agent --share "\\server\tst-share" --name VM1 --max-jobs 1`. It says every few seconds that it is alive; the Agents window lists it (online, busy, offline, version, what it runs now). An agent of another version takes no part.
4. In the Data editor, **✎** next to an instance (or the global ✎ for all) → **Agents** tab:
   - **Run on**: *this pc* (default), *all agents* (every agent that is online), *chosen agents* (tick them).
   - **Split**: *shared queue* — the run is cut into **Parts** (empty: twice the number of agents) and a free agent takes the next one; *by rows* — each agent its own rows with all their iterations; *by iterations* — each agent its own iterations of every row. In **sequential** mode the iterations of one row always stay together (with their wait).
   - **Also run rows on this PC**: this PC takes parts too.
   - **Max parallel rows** (Rows tab) counts per agent.

## What happens when you press Run

The runner on this PC copies the instance folder (workbook, templates, files — not Results, Logs or History) and the settings into `runs\<run id>\` of the share and writes the parts (`jobs\part-NNN.json`). Each agent takes a part, runs it with its own runner and writes its events, results (report.md, junit.xml, summary.json, screenshots) and log into `runs\<run id>\results\<agent>\`. This PC copies the events into the run's own folder as they come (`Results\Run_<id>\agent_<name>\`), so the **Overview shows one run**, every step with "· on VM2" (type the agent's name in the filter to see only its steps). At the end the agents' results and logs are copied there too, with `agents.md` (steps and failures per agent).

- **Stop** stops every agent's part.
- An agent that goes away (its computer stops, the agent is closed) is reported as a run issue: "Agent VM2 went away: part 3 of 6 did not finish". The run is then FAILED.
- History: each agent keeps the history of its part on its own computer; the run's events, results and logs are on this PC.

## Things to know

- Every VM needs what the steps need: browsers for Browser steps (Install browser), the programs of Desktop steps, network access to the tested sites, the same environment variables for `${NAME}` in the settings.
- The settings file is copied into the share: do not keep passwords in it as plain text, use `${NAME}` and set the variables on the VMs.
- Values that one iteration takes from another, or saved logins, stay on the computer that made them.
- Command line: the same settings work without the app (`--config … --instance …`); `--no-agents` runs everything on this PC once.
