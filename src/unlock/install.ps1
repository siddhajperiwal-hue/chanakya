param($Stage,$UserSid)
$ErrorActionPreference='Stop'; $o="$Stage\result.txt"
try {
  $dir="$env:ProgramFiles\ClapWakeUnlock"; New-Item -ItemType Directory -Force $dir | Out-Null
  icacls $dir /inheritance:r /grant '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-32-545:(OI)(CI)RX' | Out-Null
  Copy-Item "$Stage\unlock.exe","$Stage\uninstall.ps1" $dir -Force
  New-Item -ItemType File -Force "$dir\pin.dat" | Out-Null
  icacls "$dir\pin.dat" /inheritance:r /grant '*S-1-5-18:F' '*S-1-5-32-544:F' | Out-Null
  [IO.File]::WriteAllBytes("$dir\pin.dat",[IO.File]::ReadAllBytes("$Stage\pin.dat")); Remove-Item "$Stage\pin.dat" -Force
  $act=New-ScheduledTaskAction -Execute "$dir\unlock.exe" -Argument 'run'
  $pr=New-ScheduledTaskPrincipal -UserId 'S-1-5-18' -LogonType ServiceAccount -RunLevel Highest
  $set=New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Minutes 1) -Priority 4
  Register-ScheduledTask -TaskName 'ClapWakeUnlock' -Action $act -Principal $pr -Settings $set -Description 'Clap Wake: types the PIN on the lock screen when asked by voice' -Force | Out-Null
  $sv=New-Object -ComObject Schedule.Service; $sv.Connect(); $sv.GetFolder('\').GetTask('ClapWakeUnlock').SetSecurityDescriptor("D:(A;;FA;;;BA)(A;;FA;;;SY)(A;;GRGX;;;$UserSid)",0)
  'OK' | Out-File $o -Encoding ascii
} catch { "FAILED: $_" | Out-File $o -Encoding ascii }
