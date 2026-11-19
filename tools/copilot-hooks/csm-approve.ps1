<#
.SYNOPSIS
  GitHub Copilot CLI preToolUse hook: auto-approves or denies tool calls from a rules file,
  and leaves everything else to Copilot's normal approval prompt.

.DESCRIPTION
  Copilot CLI runs this before each tool call, with the call as JSON on stdin. The script
  prints one decision object on stdout, or nothing:

    {"permissionDecision":"deny", "permissionDecisionReason":"..."}   a deny rule matched
    {"permissionDecision":"allow","permissionDecisionReason":"..."}   an allow rule matched
    (no output)                                                       ask the user as usual

  Order: deny rules, then allow rules, then nothing. Anything unexpected — no rules file,
  unreadable input, an unknown tool, an exception — prints NOTHING, so the user is asked.
  This script never allows by default.

  Shell commands are matched as whole commands. A command that chains or redirects
  (&&, ||, ;, |, &, `, $(, >, <, a newline) is never auto-allowed, because
  "git status && rm -rf ~" must not pass a "git status" rule; each of its parts is still
  checked against the deny rules.

  Rules file, first found wins:
    $env:CSM_COPILOT_RULES
    <cwd>/.github/hooks/csm-approve.rules.json
    ~/.copilot/csm-approve.rules.json

  See README.md next to this script for the rules format and how to register the hook.
#>
[CmdletBinding()]
param(
    # For tests: read the tool call from this string instead of stdin.
    [string] $InputJson
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Write-Log([string] $Message) {
    if ($env:CSM_COPILOT_HOOK_LOG) {
        try {
            $line = '{0:o} {1}' -f (Get-Date), $Message
            Add-Content -LiteralPath $env:CSM_COPILOT_HOOK_LOG -Value $line -Encoding utf8
        } catch { }
    }
}

function Get-Prop($Object, [string[]] $Names) {
    if ($null -eq $Object) { return $null }
    foreach ($n in $Names) {
        $p = $Object.PSObject.Properties[$n]
        if ($p -and $null -ne $p.Value -and "$($p.Value)" -ne '') { return $p.Value }
    }
    return $null
}

# Always a [string[]], even for zero or one entries — PowerShell would otherwise unroll the
# array on return, and .Count / -icontains on the result would misbehave under StrictMode.
function Get-List($Rules, [string] $Name) {
    $v = Get-Prop $Rules @($Name)
    if ($null -eq $v) { return , [string[]]@() }
    return , [string[]]@($v | ForEach-Object { "$_" } | Where-Object { $_.Trim() -ne '' })
}

# "git status"  matches exactly that command (whitespace-normalised, case-insensitive).
# "git diff *"  matches "git diff" followed by anything: the star must follow a space, so
#               "git diff*" is read the same way and never matches "git difftool".
function Test-CommandPattern([string] $Command, [string] $Pattern) {
    $cmd = ($Command.Trim() -replace '\s+', ' ')
    $pat = ($Pattern.Trim() -replace '\s+', ' ')
    if ($pat.EndsWith('*')) {
        $prefix = $pat.TrimEnd('*').TrimEnd()
        if ($prefix -eq '') { return $true }
        return ($cmd -ieq $prefix) -or $cmd.StartsWith("$prefix ", [StringComparison]::OrdinalIgnoreCase)
    }
    return $cmd -ieq $pat
}

$script:ChainPattern = '&&|\|\||[;|&`<>\r\n]|\$\('

function Split-CommandParts([string] $Command) {
    return , [string[]]@([regex]::Split($Command, $script:ChainPattern) |
        ForEach-Object { $_.Trim() } | Where-Object { $_ -ne '' })
}

function Write-Decision([string] $Decision, [string] $Reason) {
    Write-Log "$Decision : $Reason"
    [pscustomobject]@{ permissionDecision = $Decision; permissionDecisionReason = $Reason } |
        ConvertTo-Json -Compress
}

try {
    $raw = if ($PSBoundParameters.ContainsKey('InputJson')) { $InputJson } else { [Console]::In.ReadToEnd() }
    if ([string]::IsNullOrWhiteSpace($raw)) { exit 0 }
    $call = $raw | ConvertFrom-Json

    # camelCase for the preToolUse event, snake_case for the PreToolUse (VS Code-style) one.
    $tool = "$(Get-Prop $call @('toolName', 'tool_name'))"
    $toolArgs = Get-Prop $call @('toolArgs', 'tool_input', 'toolInput')
    if ($toolArgs -is [string]) {
        try { $toolArgs = $toolArgs | ConvertFrom-Json } catch { $toolArgs = $null }
    }
    $cwd = "$(Get-Prop $call @('cwd'))"
    if ($cwd -eq '') { $cwd = (Get-Location).Path }
    if ($tool -eq '') { exit 0 }

    $rulesPath = @(
        $env:CSM_COPILOT_RULES,
        (Join-Path $cwd '.github/hooks/csm-approve.rules.json'),
        (Join-Path $HOME '.copilot/csm-approve.rules.json')
    ) | Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) } | Select-Object -First 1
    if (-not $rulesPath) { exit 0 }
    $rules = Get-Content -LiteralPath $rulesPath -Raw -Encoding utf8 | ConvertFrom-Json

    $shellTools = Get-List $rules 'shellTools'
    if ($shellTools.Count -eq 0) { $shellTools = @('bash', 'powershell', 'shell') }
    $writeTools = Get-List $rules 'writeTools'
    if ($writeTools.Count -eq 0) { $writeTools = @('edit', 'create', 'write', 'str_replace_editor') }

    # ── Whole tools ──────────────────────────────────────────────────────────
    if ((Get-List $rules 'denyTools') -icontains $tool) {
        Write-Decision 'deny' "csm-approve: tool '$tool' is denied"; exit 0
    }

    # ── Shell commands ───────────────────────────────────────────────────────
    if ($shellTools -icontains $tool) {
        $command = "$(Get-Prop $toolArgs @('command', 'cmd', 'script'))"
        if ($command.Trim() -eq '') { exit 0 }

        foreach ($part in (Split-CommandParts $command)) {
            foreach ($p in (Get-List $rules 'denyShell')) {
                if (Test-CommandPattern $part $p) {
                    Write-Decision 'deny' "csm-approve: '$part' matches deny rule '$p'"; exit 0
                }
            }
        }

        if ($command -match $script:ChainPattern) {
            Write-Log "ask : chained command '$command'"; exit 0
        }
        foreach ($p in (Get-List $rules 'allowShell')) {
            if (Test-CommandPattern $command $p) {
                Write-Decision 'allow' "csm-approve: matches allow rule '$p'"; exit 0
            }
        }
        exit 0
    }

    # ── File writes ──────────────────────────────────────────────────────────
    if ($writeTools -icontains $tool) {
        $path = "$(Get-Prop $toolArgs @('path', 'file_path', 'filePath', 'file'))"
        $roots = Get-List $rules 'allowWritesUnder'
        if ($path -eq '' -or $roots.Count -eq 0) { exit 0 }

        $full = [IO.Path]::GetFullPath($(if ([IO.Path]::IsPathRooted($path)) { $path } else { Join-Path $cwd $path }))
        $sep = [IO.Path]::DirectorySeparatorChar
        foreach ($r in $roots) {
            $root = [IO.Path]::GetFullPath($(if ([IO.Path]::IsPathRooted($r)) { $r } else { Join-Path $cwd $r })).TrimEnd('\', '/')
            if ($full.StartsWith("$root$sep", [StringComparison]::OrdinalIgnoreCase) -or
                $full.StartsWith("$root/", [StringComparison]::OrdinalIgnoreCase)) {
                Write-Decision 'allow' "csm-approve: write under '$r'"; exit 0
            }
        }
        exit 0
    }

    # ── Other tools (read-only viewers, search, …) ───────────────────────────
    if ((Get-List $rules 'allowTools') -icontains $tool) {
        Write-Decision 'allow' "csm-approve: tool '$tool' is allowed"; exit 0
    }
    exit 0
}
catch {
    # Never allow on a failure: say nothing, and Copilot asks the user.
    Write-Log "error : $($_.Exception.Message)"
    exit 0
}
