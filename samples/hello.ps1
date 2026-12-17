# Script de exemplo para o ScriptDock (PowerShell).
param([string]$Nome = "mundo")
Write-Output "Olá, $Nome! Host: $env:COMPUTERNAME"
Get-Process | Sort-Object CPU -Descending | Select-Object -First 5 Name, CPU | Format-Table | Out-String | Write-Output
Write-Error "Exemplo de erro não fatal em stderr"
exit 0
