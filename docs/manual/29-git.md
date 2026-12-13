# Git: keeping an instance in a repository (Azure DevOps, GitHub)

The **Git** tab connects the folder of one instance to a git repository, so the workbook, templates and files are kept in version control and shared with a team. It uses the **git** program that is installed on this PC (Git for Windows), so it works the same for **Azure DevOps**, **GitHub** and any other git server.

## Connect

1. In the Data editor press **✎** next to an instance and open the **Git** tab. (For *all instances* the tab only asks you to pick one: git is set up per instance.)
2. Paste the **repository address**: `https://dev.azure.com/org/project/_git/repo` for Azure DevOps, `https://github.com/you/repo.git` for GitHub (an `ssh` address works too). Set the **Branch** (default `main`) and press **Connect**.
3. Connect does `git init` when the folder is not a repository yet, sets the server as `origin` and fetches. If the server already has that branch and the folder has no history, the history is taken over **without touching your files**; differences then show up as changes you can commit.

**Signing in** is the one you already use with git: the first time git opens its own sign-in (Git Credential Manager: a browser sign-in with your Microsoft or GitHub account, or a personal access token), or an SSH key. This program never asks for or stores a password. If it fails, the message under the buttons says what to do (not signed in, no access, server not reachable, unknown repository).

## Every day

- **Refresh** reads the state and fetches what is new. The top line shows the branch, how many commits you are ahead or behind, and how many files changed. The box lists the changed files (`M` changed, `A`/`??` new, `D` removed).
- **Pull** takes what others pushed. It only goes when it can be added to your history without a merge; otherwise the message says to commit first or that the histories have split.
- Write a **commit message** and press **Commit** (every changed file that is not ignored) or **Commit and push**. **Push** sends your commits.
- **History** lists the last commits.

## Ignore patterns: what is left out

The box **Ignore patterns** holds one pattern per line, with the same syntax as `.gitignore`:

| Pattern | Means |
|---|---|
| `*.log` | every file ending in `.log`, in any folder |
| `Results/` | the folder `Results` and all inside it (the trailing `/` means folder) |
| `**/Screenshots/` | a folder `Screenshots` at any depth |
| `Files/*.tmp` | `.tmp` files directly in `Files` (a `/` inside the pattern ties it to the instance folder) |
| `?`, `[ab]` | one character, one of the listed characters |
| `!keep.log` | **except** this file: a later line wins over an earlier one |
| `# text` | a comment |

Upper and lower case do not matter. **Defaults** puts back the standard list: `Results/`, `Logs/`, `History/`, `backup/`, `.backup/`, `ActionPictures/`, `.runtime/`, `Traces/`, `Files/.used/`, `~$*`, `*.tmp`.

- **Preview** lists which files of the instance the patterns **ignore** and which they **keep**.
- **Save patterns** writes them into a block of the instance's `.gitignore` marked `TsTestTool ignore patterns`. Lines you add to that file by hand outside the block stay and count too. Commit also saves them first.
- A pattern does not remove a file git **already tracks**. When some are, the button **Stop tracking N ignored file(s)** appears: it removes them from git (the files stay on the disk); commit afterwards to record it.

**The same list decides what is not copied to the agents.** When a run goes to other computers (see *Agents*), the instance folder is copied to the shared folder; files that match the patterns are left out, and the run log says how many (`Not sent to the agents (N file(s))`). The workbook of the run is always sent. An instance without the Git tab's block sends everything, as before.

## Good to know

- The `.xlsx` workbook is a **binary** file: git can store and share it but cannot merge two people's changes to it. Pull before you start, push when you are done, and agree who edits the workbook (a text export that diffs is in the to-do list).
- Secrets: put files with passwords in the patterns (`*.secret`, `Files/keys/`) before the first commit.
- Needs the **git** program: if it is missing the tab says so; install Git for Windows and open the tab again.

## Troubleshooting

| Message | What to do |
|---|---|
| not signed in / authentication failed | sign in when git asks; in Azure DevOps use your account or a personal access token with *Code (read & write)* |
| repository not found | check the address and that your account has access |
| could not resolve host / unable to access | the server is not reachable (network, VPN, proxy) |
| rejected (non-fast-forward) / pull first | press **Pull**, then **Push** again |
| conflict | the same file changed on both sides; resolve it with git outside this program, then commit |
| `index.lock` exists | another git is running on the folder; close it, or delete the `.git/index.lock` file if none is |
| who are you / user.name | run `git config --global user.name "Your Name"` and `git config --global user.email you@example.com` |
