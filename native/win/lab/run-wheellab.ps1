# Build and run the Windows wheel / touchpad lab (WheelLab.exe) on an invisible desktop.
# Usage: powershell -File native/win/lab/run-lab.ps1 [-Chrome <path to chrome.exe>]
param([string]$Chrome = '')
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not $Chrome) {
  $Chrome = Get-ChildItem "$env:LOCALAPPDATA\ms-playwright" -Directory -Filter 'chromium-*' -ErrorAction SilentlyContinue |
    ForEach-Object { Join-Path $_.FullName 'chrome-win64\chrome.exe' } | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $Chrome) { throw 'No Chromium found. Pass -Chrome <path>, or run: npx playwright install chromium' }
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"; $wpf = "$fw\WPF"
& "$fw\csc.exe" /nologo /codepage:65001 "/out:$here\WheelLab.exe" "/r:$wpf\UIAutomationClient.dll" "/r:$wpf\UIAutomationTypes.dll" `
  "/r:$wpf\WindowsBase.dll" /r:System.Windows.Forms.dll /r:Accessibility.dll "$here\WheelLab.cs"
if ($LASTEXITCODE -ne 0) { throw 'compile failed' }
& "$here\WheelLab.exe" $Chrome

