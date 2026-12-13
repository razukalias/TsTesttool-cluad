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
   - **Max whole run**: at most this many rows at the same time over all agents together; each part gets an even share (10 over 3 agents: 3 each). Empty: **Max parallel rows** (Rows tab) counts per agent.
   - **Give again**: when an agent goes away, its part is given to another agent this many times (default 1, 0 = never).
   - **Copy passwords in the settings to the share**: off by default (see below).
5. To start an agent by itself on a VM: *Copy install command* in the Agents window, run it once there (`--install-agent`, remove with `--uninstall-agent`). It makes a Windows scheduled task that starts the agent when you sign in — not a service, because a service has no desktop for visible browsers and Desktop steps. Keep that VM signed in (and unlocked for visible browsers and Desktop steps).

## What happens when you press Run

The runner on this PC copies the instance folder (workbook, templates, files — not Results, Logs or History) and the settings into `runs\<run id>\` of the share and writes the parts (`jobs\part-NNN.json`). Each agent takes a part, runs it with its own runner and writes its events, results (report.md, junit.xml, summary.json, screenshots) and log into `runs\<run id>\results\<agent>\`. This PC copies the events into the run's own folder as they come (`Results\Run_<id>\agent_<name>\`), so the **Overview shows one run**, every step with "· on VM2" (type the agent's name in the filter to see only its steps). At the end the agents' results and logs are copied there too, with `agents.md` (steps and failures per agent).

- **Stop** stops every agent's part.
- An agent that goes away (its computer stops, the agent is closed) is noticed within about half a minute. Its part is given to another agent (Give again); the steps it had done are taken out of the run and shown once, from the new agent. When no other agent is there (or Give again is used up) the run issue says "part 3 of 6 did not finish" and the run is FAILED.
- A part that fails to start on an agent (a missing password variable, a missing browser) shows its error as a run issue here.
- History: each agent writes the history of its part into the share; at the end it is added to this PC's history (database rows into the database, history files next to the others), so the run is in the History like any other.
- Overview: an **Agent** filter appears next to Status, Environment, Testcase and Step when the run was done by agents. **Report…** gets an *Agents* table (steps, passed, failed, average per agent) and the agent next to each data row.

## Things to know

- Every VM needs what the steps need: browsers for Browser steps (Install browser), the programs of Desktop steps, network access to the tested sites, the same environment variables for `${NAME}` in the settings.
- The settings file is copied into the share **without** passwords, keys and tokens that are written in it as plain text: they become `${TST_SECRET_…}` placeholders, and the run says (as a warning) which names to set on every agent computer (environment variable, or `--set NAME=value`). Values that already are `${NAME}` stay as they are. Only when you tick *Copy passwords in the settings to the share* are they copied as written.
- Values that one iteration takes from another, or saved logins, stay on the computer that made them.
- Command line: the same settings work without the app (`--config … --instance …`); `--no-agents` runs everything on this PC once.

## Settings file

The Agents window and the ✎ Agents tab write these keys (`AgentShare` at the top of the settings file, `Agents` there for all instances or inside an instance for its own):

| Key | In the app | Default | Meaning |
|---|---|---|---|
| `AgentShare` | Tools → Agents… shared folder | empty | The folder the app and the agents meet in |
| `Agents.RunOn` | Run on | `this pc` | `this pc`, `all agents` or `chosen agents` |
| `Agents.Names` | the ticked agents | – | The agents of `chosen agents` |
| `Agents.Split` | Split | `shared queue` | `shared queue`, `by rows` or `by iterations` |
| `Agents.Parts` | Parts | 0 | Parts of the shared queue; 0 = twice the number of agents |
| `Agents.AlsoThisPc` | Also run rows on this PC | false | This PC takes parts too |
| `Agents.MaxTotalRows` | Max whole run | 0 | Rows at the same time over all agents together; 0 = Max parallel rows per agent |
| `Agents.Retries` | Give again | 1 | How often the part of an agent that went away is given to another one |
| `Agents.CopySecrets` | Copy passwords in the settings to the share | false | Off: passwords, keys and tokens in the settings file reach the share as `${TST_SECRET_…}` placeholders, and each agent needs them as environment variables (the run tells you which). On: they are copied as they are — only for a share nobody else can read |

An agent sets `TST_AGENT_NAME` for the runner it starts (that is how every step knows its agent); you do not set it yourself. Instead of `--share` you may set the environment variable `TST_AGENT_SHARE` on a VM, and instead of `--key` of a Desktop agent (`--desktop-agent`) the variable `TST_AGENT_KEY`, so the folder or the key is not on the command line.


## What is copied to the agents

The instance folder is copied to the shared folder before a run. Files that match the **ignore patterns** of the instance's **Git** tab (results, logs, history, temporary files, …) are not sent; the workbook always is. See *Git: keeping an instance in a repository*.
