# Проба: может ли Navisworks Manage 2026 выполнить проверку коллизий без окна.
# Исходный NWF только читается, вся работа идёт с копией во временной папке.
param(
    [string]$Nwf,
    [string]$NavisworksDir,
    [int]$TimeoutMinutes = 15
)
$ErrorActionPreference = 'Stop'

$desktop = [Environment]::GetFolderPath('Desktop')
if (-not $desktop) { $desktop = $env:TEMP }
$report = Join-Path $desktop 'ClashProbe-report.txt'
[System.IO.File]::WriteAllText($report, '', (New-Object System.Text.UTF8Encoding($true)))

function Say([string]$text) {
    Write-Host $text
    Add-Content -LiteralPath $report -Value $text -Encoding UTF8
}

$work = Join-Path $env:TEMP ('ClashProbe-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
$bundle = Join-Path $env:APPDATA 'Autodesk\ApplicationPlugins\ClashProbe.bundle'
$noVariableLog = Join-Path $env:TEMP 'ClashProbe-no-variable.log'

$source = @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using Autodesk.Navisworks.Api.Plugins;
using ClashManager.Helpers;
using NavisApplication = Autodesk.Navisworks.Api.Application;

namespace ClashProbe
{
    [Plugin("ClashProbe.Run", "IBIM", DisplayName = "ClashProbe", ToolTip = "ClashProbe")]
    [AddInPlugin(AddInLocation.None)]
    public class ProbeAddin : AddInPlugin
    {
        private static string logPath;

        private static void Log(string text)
        {
            File.AppendAllText(logPath, DateTime.Now.ToString("HH:mm:ss") + " " + text + Environment.NewLine, new UTF8Encoding(false));
        }

        public override int Execute(params string[] parameters)
        {
            string folder = Environment.GetEnvironmentVariable("CLASHPROBE_DIR");
            bool hasVariable = !string.IsNullOrEmpty(folder);
            logPath = hasVariable
                ? Path.Combine(folder, "probe.log")
                : Path.Combine(Path.GetTempPath(), "ClashProbe-no-variable.log");
            try
            {
                Log("PLUGIN_STARTED");
                Log("ENV_VARIABLE=" + hasVariable);
                Log("IsAutomated=" + NavisApplication.IsAutomated);
                Log("GuiAvailable=" + (NavisApplication.Gui != null));
                if (!hasVariable)
                {
                    return 2;
                }

                Document document = NavisApplication.ActiveDocument;
                Log("ActiveDocument=" + (document != null));
                bool opened = document.TryOpenFile(Path.Combine(folder, "input.nwf"));
                Log("OPENED=" + opened + ", models=" + document.Models.Count);
                if (!opened || document.Models.Count == 0)
                {
                    return 3;
                }

                DocumentClashTests clash = document.GetClash().TestsData;
                Log("Tests=" + clash.RootTests().Count);
                if (clash.RootTests().Count == 0)
                {
                    List<ModelItem> roots = document.Models.Select(model => model.RootItem).Take(2).ToList();
                    using (ClashTest created = new ClashTest())
                    {
                        created.DisplayName = "ClashProbe";
                        created.TestType = ClashTestType.Hard;
                        created.SelectionA.Selection.CopyFrom(new[] { roots[0] });
                        created.SelectionB.Selection.CopyFrom(new[] { roots[roots.Count - 1] });
                        clash.AddRootTestCopy(created);
                    }
                    Log("TEST_CREATED");
                }

                Progress progress = NavisApplication.BeginProgress("ClashProbe", "ClashProbe");
                Log("PROGRESS_STARTED, canceled=" + progress.IsCanceled);
                try
                {
                    Log("Running first test");
                    clash.TestsRunTest((ClashTest)clash.RootTests()[0]);
                }
                finally
                {
                    NavisApplication.EndProgress();
                }
                ClashTest test = (ClashTest)clash.RootTests()[0];
                Log("TEST_RUN status=" + test.Status + ", results=" + test.Children.Count);

                document.SaveFile(Path.Combine(folder, "output.nwf"));
                Log("SAVED=" + File.Exists(Path.Combine(folder, "output.nwf")));
                Log("DONE");
                return 0;
            }
            catch (Exception ex)
            {
                Log("ERROR " + ex);
                return 1;
            }
        }
    }
}
'@

$package = @'
<?xml version="1.0" encoding="utf-8"?>
<ApplicationPackage SchemaVersion="1.0" AutodeskProduct="Navisworks" Name="ClashProbe" Description="ClashProbe" AppVersion="1.0.0" ProductType="Application" ProductCode="{5D0B2F0E-9B7C-4C39-8E55-6E0A6D5D7A11}">
  <CompanyDetails Name="IBIM" />
  <Components Description="Autodesk Navisworks Manage">
    <RuntimeRequirements OS="Win64" Platform="NAVMAN" SeriesMin="Nw{0}" SeriesMax="Nw{0}" />
    <ComponentEntry AppName="ClashProbe" AppType="ManagedPlugin" ModuleName="./Contents/v{0}/ClashProbe.dll" AppDescription="ClashProbe" />
  </Components>
</ApplicationPackage>
'@

function Invoke-Probe([string]$name, [string]$switches) {
    $dir = Join-Path $work $name
    New-Item -ItemType Directory -Path $dir | Out-Null
    Copy-Item -LiteralPath $Nwf -Destination (Join-Path $dir 'input.nwf')
    Set-ItemProperty -LiteralPath (Join-Path $dir 'input.nwf') -Name IsReadOnly -Value $false
    Remove-Item -LiteralPath $noVariableLog -ErrorAction SilentlyContinue

    # Те же настройки запуска, что у TelegramBot.Worker.
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = $roamer
    $info.Arguments = $switches
    $info.WorkingDirectory = $dir
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.EnvironmentVariables['CLASHPROBE_DIR'] = $dir

    Say "=== $name : Roamer.exe $switches"
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    $process = [System.Diagnostics.Process]::Start($info)
    $process.BeginOutputReadLine()
    $process.BeginErrorReadLine()
    $exited = $process.WaitForExit($TimeoutMinutes * 60000)
    if (-not $exited) {
        # Останавливаем только процесс, который запустили сами.
        $process.Kill()
        [void]$process.WaitForExit(10000)
    }
    Say ("Завершился сам: {0}, секунд: {1:N0}" -f $exited, $watch.Elapsed.TotalSeconds)
    if ($exited) { Say "Код выхода: $($process.ExitCode)" }

    $log = Join-Path $dir 'probe.log'
    $done = $false
    if (Test-Path -LiteralPath $log) {
        $lines = @(Get-Content -LiteralPath $log -Encoding UTF8)
        $lines | ForEach-Object { Say "  $_" }
        $done = [bool]($lines -match ' DONE$')
    }
    elseif (Test-Path -LiteralPath $noVariableLog) {
        Say '  Плагин запустился, но переменную окружения не получил.'
    }
    else {
        Say '  Плагин не запустился.'
    }
    return ($exited -and $done)
}

try {
    Say "PowerShell $($PSVersionTable.PSVersion), $([Environment]::OSVersion.VersionString)"

    Say 'Шаг 1: поиск Navisworks'
    if (-not $NavisworksDir) {
        $found = @([System.IO.DriveInfo]::GetDrives() | Where-Object { $_.DriveType -eq 'Fixed' } | ForEach-Object {
            Get-ChildItem -Path (Join-Path $_.Name 'Program Files\Autodesk\Navisworks*\Roamer.exe') -ErrorAction SilentlyContinue
        })
        $found | ForEach-Object { Say "  Найден: $($_.FullName)" }
        $manage = $found | Where-Object { $_.DirectoryName -match 'Navisworks Manage 202[67]$' } | Sort-Object DirectoryName | Select-Object -First 1
        if (-not $manage) { throw 'Укажите каталог Navisworks Manage 2026 или 2027 в -NavisworksDir.' }
        $NavisworksDir = $manage.DirectoryName
    }
    $roamer = Join-Path $NavisworksDir 'Roamer.exe'
    if (-not (Test-Path -LiteralPath $roamer)) { throw "Не найден файл $roamer" }
    $api = Join-Path $NavisworksDir 'Autodesk.Navisworks.Api.dll'
    $series = [Reflection.AssemblyName]::GetAssemblyName($api).Version.Major
    if ($series -notin 23, 24) { throw "Не поддерживается версия API $series" }
    $contents = Join-Path $bundle "Contents\v$series"
    $define = if ($series -eq 24) { '/define:NAVISWORKS2027' } else { '/define:NAVISWORKS2026' }
    $compatibility = Join-Path $PSScriptRoot '..\Helpers\ClashTestRoot.cs'

    Say 'Шаг 2: выбор NWF'
    if (-not $Nwf) {
        Add-Type -AssemblyName System.Windows.Forms
        $dialog = New-Object System.Windows.Forms.OpenFileDialog
        $dialog.Title = 'Выберите NWF для пробы'
        $dialog.Filter = 'Navisworks (*.nwf)|*.nwf'
        if ($dialog.ShowDialog() -ne [System.Windows.Forms.DialogResult]::OK) { throw 'Файл NWF не выбран.' }
        $Nwf = $dialog.FileName
    }
    if (-not (Test-Path -LiteralPath $Nwf -PathType Leaf)) { throw "Не найден файл NWF: $Nwf" }
    $Nwf = (Resolve-Path -LiteralPath $Nwf).ProviderPath

    Say 'Шаг 3: сборка плагина'
    # Остаток прошлой пробы: эту папку создаёт только этот скрипт.
    if (Test-Path -LiteralPath $bundle) { Remove-Item -LiteralPath $bundle -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $work, $contents | Out-Null
    $sourceFile = Join-Path $work 'Probe.cs'
    [System.IO.File]::WriteAllText($sourceFile, $source)
    [System.IO.File]::WriteAllText((Join-Path $bundle 'PackageContents.xml'), $package.Replace('{0}', $series))
    $csc = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $output = & $csc /nologo /target:library /platform:x64 "/out:$contents\ClashProbe.dll" `
        "/reference:$NavisworksDir\Autodesk.Navisworks.Api.dll" `
        "/reference:$NavisworksDir\Autodesk.Navisworks.Clash.dll" `
        /reference:System.Core.dll /reference:System.Windows.Forms.dll /reference:System.Drawing.dll $define $compatibility $sourceFile
    if ($LASTEXITCODE -ne 0) { throw "Сборка плагина не удалась:`n$($output -join "`n")" }

    Say 'Шаг 4: запуск Navisworks (это может занять несколько минут)'
    $hashBefore = (Get-FileHash -LiteralPath $Nwf).Hash
    $ok = Invoke-Probe 'no-gui' '-NoGui -ExecuteAddInPlugin ClashProbe.Run.IBIM -Exit'
    if (-not $ok) {
        Say 'Без окна не получилось, проверяю запуск с окном.'
        $withGui = Invoke-Probe 'with-gui' '-ExecuteAddInPlugin ClashProbe.Run.IBIM -Exit'
        if ($withGui) { Say 'ИТОГ: работает только с окном.' } else { Say 'ИТОГ: не работает ни без окна, ни с окном.' }
    }
    else {
        Say 'ИТОГ: работает без окна.'
    }
    Say ("Исходный NWF не изменён: {0}" -f ($hashBefore -eq (Get-FileHash -LiteralPath $Nwf).Hash))
}
catch {
    Say "ОШИБКА: $($_.Exception.Message)"
    Say "Место: строка $($_.InvocationInfo.ScriptLineNumber)"
    Say 'ИТОГ: проба не дошла до конца.'
}
finally {
    Remove-Item -LiteralPath $bundle -Recurse -Force -ErrorAction SilentlyContinue
    if (Test-Path -LiteralPath $bundle) { Say "Не удалось удалить $bundle" }
    try { Get-Content -LiteralPath $report -Encoding UTF8 -Raw | Set-Clipboard; Write-Host 'Отчёт скопирован в буфер обмена.' } catch { }
    Write-Host "Отчёт: $report"
}
