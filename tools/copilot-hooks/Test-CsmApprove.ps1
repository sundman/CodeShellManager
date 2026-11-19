<#
.SYNOPSIS
  Self-test for csm-approve.ps1: feeds it sample tool calls and checks each decision.
  Run: pwsh -NoProfile -File tools/copilot-hooks/Test-CsmApprove.ps1   (exit code 1 on a failure)
#>
$ErrorActionPreference = 'Stop'
$hook = Join-Path $PSScriptRoot 'csm-approve.ps1'
$work = Join-Path ([IO.Path]::GetTempPath()) ("csm-approve-test-" + [guid]::NewGuid())
New-Item -ItemType Directory -Path (Join-Path $work '.github/hooks') -Force | Out-Null
Copy-Item (Join-Path $PSScriptRoot 'csm-approve.rules.example.json') (Join-Path $work '.github/hooks/csm-approve.rules.json')

$failures = 0
function Check([string] $Name, $Call, [string] $Expected) {
    $Call.cwd = $script:work
    $json = $Call | ConvertTo-Json -Compress -Depth 5
    $out = & pwsh -NoProfile -File $script:hook -InputJson $json
    $got = if ([string]::IsNullOrWhiteSpace("$out")) { 'ask' } else { ("$out" | ConvertFrom-Json).permissionDecision }
    if ($got -ne $Expected) {
        Write-Host "FAIL  $Name : expected $Expected, got $got ($out)" -ForegroundColor Red
        $script:failures++
    } else {
        Write-Host "ok    $Name -> $got"
    }
}
function Shell([string] $Command) { @{ toolName = 'powershell'; toolArgs = (@{ command = $Command } | ConvertTo-Json -Compress) } }

try {
    Check 'exact allow'               (Shell 'git status')                        'allow'
    Check 'allow with args'           (Shell 'git diff --stat HEAD~1')            'allow'
    Check 'whitespace normalised'     (Shell '  git   status  ')                  'allow'
    Check 'prefix needs a word break' (Shell 'git difftool')                      'ask'
    Check 'unknown command asks'      (Shell 'python build.py')                   'ask'
    Check 'deny rule'                 (Shell 'git push origin main')              'deny'
    Check 'deny inside a chain'       (Shell 'git status && rm -rf ~')            'deny'
    Check 'deny after pwsh call op'   (Shell 'git status; & Remove-Item -r x')    'deny'
    Check 'chain never auto-allowed'  (Shell 'git status && git diff')            'ask'
    Check 'pipe never auto-allowed'   (Shell 'git log | Out-File x')              'ask'
    Check 'redirect never allowed'    (Shell 'git diff > patch.txt')              'ask'
    Check 'subshell never allowed'    (Shell 'git log $(evil)')                   'ask'
    Check 'bash tool, snake_case'     @{ tool_name = 'bash'; tool_input = @{ command = 'npm test' } } 'allow'
    Check 'read-only tool'            @{ toolName = 'view'; toolArgs = '{"path":"README.md"}' }      'allow'
    Check 'write under src'           @{ toolName = 'edit'; toolArgs = '{"path":"src/App.cs"}' }     'allow'
    Check 'write outside roots'       @{ toolName = 'edit'; toolArgs = '{"path":"README.md"}' }      'ask'
    Check 'write escaping with ..'    @{ toolName = 'create'; toolArgs = '{"path":"src/../../x.ps1"}' } 'ask'
    Check 'unknown tool asks'         @{ toolName = 'web_fetch'; toolArgs = '{"url":"https://x"}' }  'ask'
    Check 'garbage args ask'          @{ toolName = 'powershell'; toolArgs = 'not json' }            'ask'

    # No rules file anywhere: never a decision.
    Remove-Item (Join-Path $work '.github/hooks/csm-approve.rules.json')
    $saved = $env:CSM_COPILOT_RULES; $env:CSM_COPILOT_RULES = $null
    Check 'no rules file asks'        (Shell 'git status')                        'ask'
    $env:CSM_COPILOT_RULES = $saved
}
finally {
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}

if ($failures -gt 0) { Write-Host "$failures failure(s)" -ForegroundColor Red; exit 1 }
Write-Host 'all passed'
