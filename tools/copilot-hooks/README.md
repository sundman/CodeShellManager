# Copilot CLI auto-approve hook (`csm-approve`)

A `preToolUse` hook for the GitHub Copilot CLI (`copilot`). It answers Copilot's
"Do you want to run this command?" for you on the calls you list as safe. It refuses the
ones you list as dangerous, and leaves everything else to the normal prompt.

It is independent of CodeShellManager. It works the same in Windows Terminal. In CSM the
saved prompts show up as fewer orange "needs permission" dots.

> **Status: verify before relying on `allow`.** Copilot's hook reference documents
> `permissionDecision` values `allow`, `deny` and `ask`. A `deny` is certainly honoured.
> Whether an `allow` skips the interactive prompt in your Copilot CLI version still needs
> checking. Register the hook, run `copilot -p "run git status"` in a test repo, and see
> whether you are asked. If you are still asked, the hook can still deny, and the
> `--allow-tool` flags below cover the allow side.

## Files

| File | What it is |
|---|---|
| `csm-approve.ps1` | The hook. PowerShell 7 (`pwsh`), Windows, macOS or Linux. |
| `csm-approve.rules.example.json` | Example rules. Copy it and edit it. |
| `csm-approve.hooks.json` | Copilot hook registration that runs the script. |
| `Test-CsmApprove.ps1` | Self-test: `pwsh -NoProfile -File tools/copilot-hooks/Test-CsmApprove.ps1` |

## Install (per repository)

1. Copy `csm-approve.ps1` and `csm-approve.hooks.json` into the repo's `.github/hooks/`.
2. Copy `csm-approve.rules.example.json` to `.github/hooks/csm-approve.rules.json` and edit it.
3. Start `copilot` in that repo. Set `CSM_COPILOT_HOOK_LOG` to a file path to see each decision.

The hook registration format (`version`, `hooks.preToolUse[]`, `bash` / `powershell`,
`timeoutSec`) follows GitHub's hooks reference. Check it against the current docs if
Copilot does not pick the hook up.

The rules file is looked up in this order, and the first one found wins:

1. `$env:CSM_COPILOT_RULES`
2. `<cwd>/.github/hooks/csm-approve.rules.json`
3. `~/.copilot/csm-approve.rules.json`

With no rules file, the hook makes no decisions.

## Rules

```json
{
  "allowShell": ["git status *", "git diff *", "dotnet test *"],
  "denyShell":  ["git push *", "rm *", "Remove-Item *"],
  "allowTools": ["view", "glob", "grep"],
  "denyTools":  [],
  "allowWritesUnder": ["src", "tests"],
  "shellTools": ["bash", "powershell", "shell"],
  "writeTools": ["edit", "create", "write", "str_replace_editor"]
}
```

- **Shell patterns** match whole commands, case-insensitively, with whitespace normalised.
  `git status` matches only that command. `git diff *` matches `git diff` and
  `git diff <anything>`, but never `git difftool`.
- **Chained commands are never auto-allowed.** A command containing `&&`, `||`, `;`, `|`,
  `&`, a backtick, `$(`, `>`, `<` or a newline goes to the prompt. Each part is still
  checked against `denyShell`, so `git status && rm -rf ~` is denied.
- **Writes** are allowed only when the target resolves inside one of `allowWritesUnder`,
  taken relative to the session folder. `src/../../x` does not count.
- `shellTools` and `writeTools` name Copilot's tools. Adjust them if your Copilot version
  names them differently. The log shows each tool name the hook was asked about.
- **Order:** `denyTools`, then `denyShell`, then the allow rules, then no decision.

## Safety

- The hook **fails closed**. Unreadable input, an unknown tool, a broken rules file or any
  exception produces no output, so Copilot asks as usual. It never allows by default.
- `denyShell` is best-effort. A determined command can avoid a pattern, for example
  `sudo rm` against `rm *`. Keep `allowShell` short and exact: the allow rules are the real
  guard.
- An allowed `dotnet test` or `npm test` runs whatever code is in the repo. Allow build and
  test commands only in repositories you trust.
- Deny is enforced by Copilot even under `--allow-all-tools`.

## Without a hook: launch flags

For static rules the Copilot CLI flags are enough. Put them in the session's command in
CodeShellManager:

```bash
copilot --continue --allow-tool 'shell(git status)' --allow-tool 'shell(git diff)' --deny-tool 'shell(git push)'
```
