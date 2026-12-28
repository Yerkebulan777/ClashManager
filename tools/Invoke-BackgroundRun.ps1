# Фоновый запуск проверок ClashManager без бота. Перезаписывает рабочий NWF и отчёты проекта!
param(
    [Parameter(Mandatory)][string]$ProjectPath,
    [string[]]$ModelNames,
    [string]$NavisworksDir,
    [int]$TimeoutMinutes = 60
)
$ErrorActionPreference = 'Stop'
if (-not $NavisworksDir) {
    foreach ($year in 2026, 2027) {
        $candidate = "$env:ProgramW6432\Autodesk\Navisworks Manage $year"
        if (Test-Path -LiteralPath (Join-Path $candidate 'Roamer.exe')) {
            $NavisworksDir = $candidate
            break
        }
    }
    if (-not $NavisworksDir) { throw 'Укажите каталог Navisworks Manage 2026 или 2027 в -NavisworksDir.' }
}
$work = Join-Path $env:TEMP ('ClashRun-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
$task = Join-Path $work 'task.xml'
$result = Join-Path $work 'result.xml'
$escape = { [System.Security.SecurityElement]::Escape($args[0]) }
$options = if ($PSBoundParameters.ContainsKey('ModelNames')) { "<options><modelNames>$(-join ($ModelNames | ForEach-Object { "<modelName>$(& $escape $_)</modelName>" }))</modelNames></options>" }
[System.IO.File]::WriteAllText($task, "<taskFile><commandText>CLASH</commandText><filePath>$(& $escape $ProjectPath)</filePath><resultFilePath>$(& $escape $result)</resultFilePath>$options</taskFile>")

$info = New-Object System.Diagnostics.ProcessStartInfo (Join-Path $NavisworksDir 'Roamer.exe'), '-ExecuteAddInPlugin ClashManager.BackgroundRunAddin.IBIM -Exit'
$info.UseShellExecute = $false
$info.CreateNoWindow = $true
$info.WindowStyle = [System.Diagnostics.ProcessWindowStyle]::Hidden
$info.EnvironmentVariables['CLASHMANAGER_TASK_FILE'] = $task
$watch = [System.Diagnostics.Stopwatch]::StartNew()
$process = [System.Diagnostics.Process]::Start($info)
if (-not $process.WaitForExit($TimeoutMinutes * 60000)) {
    $process.Kill()
    throw "Navisworks не завершился за $TimeoutMinutes мин. Файлы: $work"
}
"Код выхода: $($process.ExitCode), секунд: $([int]$watch.Elapsed.TotalSeconds)"
if (Test-Path -LiteralPath $result) { Get-Content -LiteralPath $result -Encoding UTF8 } else { "ResultFile не создан. Файлы: $work" }
