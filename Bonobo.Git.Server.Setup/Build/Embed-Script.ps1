# Build step: writes a WiX include defining PrepareScript as the base64 of a PowerShell script (its
# UTF-8 bytes), for a custom action that runs it before the MSI's files are on disk.
param([Parameter(Mandatory = $true)][string]$Script, [Parameter(Mandatory = $true)][string]$Out)
$ErrorActionPreference = 'Stop'
$bytes = [IO.File]::ReadAllBytes($Script)
if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) { $bytes = $bytes[3..($bytes.Length - 1)] }
$base64 = [Convert]::ToBase64String($bytes)
# The whole command line must stay under Windows' 32,767 characters.
if ($base64.Length -gt 24000) { throw "$Script is too long to embed ($($base64.Length) base64 characters; at most 24000)." }
New-Item -ItemType Directory -Force (Split-Path -Parent $Out) | Out-Null
$xml = "<?xml version=`"1.0`" encoding=`"utf-8`"?>`r`n<Include>`r`n  <?define PrepareScript = `"$base64`" ?>`r`n</Include>`r`n"
[IO.File]::WriteAllText($Out, $xml, (New-Object Text.UTF8Encoding($false)))
Write-Host "Embedded $Script ($($bytes.Length) bytes, $($base64.Length) base64 characters)"
