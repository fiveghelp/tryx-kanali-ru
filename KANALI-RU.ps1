[CmdletBinding()]
param(
    [ValidateSet('Install','Restore')][string]$Action = 'Install',
    [string]$InstallDir = (Join-Path $env:ProgramFiles 'KANALI')
)
$ErrorActionPreference = 'Stop'
$original = '4A37478091CE1D28E98371649ED1A88142BEBF00DCBDB8DA202108352BDD43BF'
$localized = '511F4BE4507A19E7420FDA34D6441CFB48CA78BE0D804B368A6E4F9397E286EB'
$exe = Join-Path $InstallDir 'KANALI.exe'
$archive = Join-Path $InstallDir 'resources\app.asar'
$backup = "$archive.original-2.7.0"
$key = 'HKCU:\Software\KANALI'
function Get-Digest([string]$File) { (Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash }
function Close-Kanali {
    $instances = @(Get-Process -Name 'KANALI' -ErrorAction SilentlyContinue | Where-Object Path -eq $exe)
    foreach ($process in $instances) { if ($process.MainWindowHandle) { $null = $process.CloseMainWindow() } }
    Start-Sleep -Milliseconds 800
    Get-Process -Name 'KANALI' -ErrorAction SilentlyContinue | Where-Object Path -eq $exe | Stop-Process -Force -ErrorAction SilentlyContinue
    for ($i = 0; $i -lt 25; $i++) {
        if (-not (Get-Process -Name 'KANALI' -ErrorAction SilentlyContinue | Where-Object Path -eq $exe)) { return }
        Start-Sleep -Milliseconds 200
    }
    throw 'Закройте KANALI и повторите операцию.'
}
if (-not (Test-Path -LiteralPath $exe) -or -not (Test-Path -LiteralPath $archive)) { throw 'Укажите папку KANALI с помощью -InstallDir.' }
$before = Get-Digest $archive
if ($before -notin @($original,$localized)) { throw 'Этот пакет предназначен для исходной Windows-сборки KANALI 2.7.0 от 10 ноября 2026 г.' }
$priorLanguage = Get-ItemPropertyValue -LiteralPath $key -Name Language -ErrorAction SilentlyContinue
if ($Action -eq 'Restore' -and $before -eq $original) { Write-Output 'Исходная версия уже установлена.'; return }
if ($Action -eq 'Install' -and $before -eq $localized -and $priorLanguage -eq 'ru') { Write-Output 'Русский язык уже установлен.'; return }
$token = [Guid]::NewGuid().ToString('N')
$stage = "$archive.$token.tmp"
$undo = "$archive.$token.previous"
$swapped = $false
$closed = $false
$done = $false
try {
    if ($before -ne $localized -and $Action -eq 'Install') {
        $node = (Get-Command node.exe -ErrorAction Stop).Source
        & $node (Join-Path $PSScriptRoot 'localize.cjs') $archive $stage
        if ($LASTEXITCODE -ne 0 -or (Get-Digest $stage) -ne $localized) { throw 'Проверка подготовленного перевода не пройдена.' }
        if (Test-Path -LiteralPath $backup) {
            if ((Get-Digest $backup) -ne $original) { throw 'Обнаружена другая резервная копия.' }
        } else { [IO.File]::Copy($archive, $backup, $false) }
    } elseif ($Action -eq 'Restore') {
        if ((Get-Digest $backup) -ne $original) { throw 'Резервная копия не соответствует исходной версии.' }
        [IO.File]::Copy($backup, $stage, $false)
    }
    Close-Kanali
    $closed = $true
    if ((Get-Digest $archive) -ne $before) { throw 'Файлы KANALI изменились во время подготовки.' }
    if (Test-Path -LiteralPath $stage) {
        [IO.File]::Replace($stage, $archive, $undo)
        $swapped = $true
    }
    if ($Action -eq 'Install') { Set-ItemProperty -LiteralPath $key -Name Language -Value 'ru' }
    elseif ($priorLanguage -eq 'ru') { Set-ItemProperty -LiteralPath $key -Name Language -Value 'en' }
    Start-Process -FilePath $exe -WorkingDirectory $InstallDir
    $done = $true
    Write-Output $(if ($Action -eq 'Install') { 'Русский язык установлен.' } else { 'Исходная версия восстановлена.' })
} catch {
    if ($swapped) { [IO.File]::Copy($undo, $archive, $true) }
    if ($closed) {
        if ($null -ne $priorLanguage) { Set-ItemProperty -LiteralPath $key -Name Language -Value $priorLanguage }
        else { Remove-ItemProperty -LiteralPath $key -Name Language -ErrorAction SilentlyContinue }
        Start-Process -FilePath $exe -WorkingDirectory $InstallDir
    }
    throw
} finally {
    if ([IO.File]::Exists($stage)) { [IO.File]::Delete($stage) }
    if ($done -and [IO.File]::Exists($undo)) { [IO.File]::Delete($undo) }
}
