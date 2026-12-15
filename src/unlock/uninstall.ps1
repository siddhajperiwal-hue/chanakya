# Right-click > Run with PowerShell, then accept the admin prompt. Removes the unlock helper and the stored PIN.
if(-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(544)){ Start-Process powershell -Verb RunAs -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`""; exit }
Unregister-ScheduledTask -TaskName 'ClapWakeUnlock' -Confirm:$false -ErrorAction SilentlyContinue
Remove-Item "$env:ProgramFiles\ClapWakeUnlock" -Recurse -Force
