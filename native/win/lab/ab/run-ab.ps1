# A/B lab: Sidelane vs DeepSeek Harness computer use, on an invisible desktop.
# Same Chromium page (the FocusLab detector page), same actions; counts how often each tool ACTIVATES the
# target window. Nothing runs on the user's desktop; the launcher reports whether its foreground changed.
# Needs: a built sidelane-windows (npm run build), `npm i -g @deepseek-ai/dsh` (>= 0.3.0-rc.3), Playwright's
# Chromium (npx playwright install chromium). Usage: powershell -File native/win/lab/ab/run-ab.ps1
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$work = Join-Path $env:TEMP 'sidelane-ab'; New-Item -ItemType Directory -Force $work | Out-Null
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
& "$fw\csc.exe" /nologo "/out:$work\HiddenRun.exe" "$here\HiddenRun.cs"; if ($LASTEXITCODE) { throw 'compile failed' }
$src = Get-Content (Join-Path $here '..\FocusLab.cs') -Raw
$page = [regex]::Match($src, 'const string PAGE = @"(.*?)";\s*\r?\n\s*static int Main', 'Singleline').Groups[1].Value.Replace('""', '"')
Set-Content "$work\page.html" $page -Encoding utf8
$env:AB_DIR = $work
$env:AB_CHROME = Get-ChildItem "$env:LOCALAPPDATA\ms-playwright" -Directory -Filter 'chromium-*' | ForEach-Object { Join-Path $_.FullName 'chrome-win64\chrome.exe' } | Where-Object { Test-Path $_ } | Select-Object -First 1
$env:DSH_JS = Join-Path (npm root -g) '@deepseek-ai\dsh\lib\bin.js'
& "$work\HiddenRun.exe" 600 (Get-Command node).Source "$here\ab-probe.mjs"
Get-Content "$work\ab-results.jsonl"

