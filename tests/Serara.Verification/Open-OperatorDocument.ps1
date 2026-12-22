param([string] $Title, [string] $File)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
$form = New-Object Windows.Forms.Form
$form.Text = $Title
$form.Width = 900
$form.Height = 500
$text = New-Object Windows.Forms.TextBox
$text.Multiline = $true
$text.ReadOnly = $true
$text.ScrollBars = 'Both'
$text.Dock = 'Fill'
$text.Text = [IO.File]::ReadAllText($File)
$form.Controls.Add($text)
$receipt = Join-Path ([IO.Path]::GetDirectoryName($PSCommandPath)) "editor-$PID.receipt"
(Get-Process -Id $PID).StartTime.ToUniversalTime().Ticks | Set-Content -LiteralPath $receipt
try { [void] $form.ShowDialog() } finally { $form.Dispose() }
