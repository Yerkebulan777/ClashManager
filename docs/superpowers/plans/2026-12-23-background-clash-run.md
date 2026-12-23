# Фоновый режим ClashManager Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Navisworks без окна читает TaskFile, выполняет проверки проекта, сохраняет рабочий NWF и Excel, пишет ResultFile.

**Architecture:** Отдельный `AddInPlugin` без кнопки вызывает фоновый сценарий без WPF и `MessageBox`. Сценарий использует `ClashDetectHelpers`, `ExportHelpers` и `ClashStatusFormatter`; общие с панелью правила выносятся из `MainUserControl`, а не копируются.

**Tech Stack:** net48, C# 7.3, Navisworks Manage 2026 API, `XmlSerializer`, xUnit 2.9.2. Новых зависимостей нет.

**Spec:** `docs/superpowers/specs/2026-12-23-telegram-background-run-design.md`

> **Изменено при выполнении (23.12.2026).** Заказчик уточнил: запускать по очереди шаблоны «Высокая» и «Средняя критичность»,
> полностью перезаписывая проверки, без дублирования кода. Задача 2 свелась к общему `ClashTemplateImporter.ImportAndRun`
> и `GetAssemblyNwfPath`. `RunExistingTests`, `CountForeignTests`, `RebuildError`, `BackgroundSummary`, `MissingModels` и `GetStamp`
> не понадобились; ограничение про чужие проверки снято. Причина отказа передаётся исключением.
> Позже: старый NWF не открывается, новый собирается из выбранных (`options/modelNames`) или всех NWC и заменяет его.
> Незагруженная модель — отказ. Где план расходится с дизайном, действует дизайн.

План охватывает только ClashManager. Для TelegramBot нужен отдельный план: это другой репозиторий.

## Что показала проба (23.12.2026, `3240_00_M3.nwf`)

- `-NoGui -ExecuteAddInPlugin <Имя>.IBIM -Exit` работает, переменная окружения доходит, процесс завершается с кодом 0.
- `IsAutomated=False`, `Gui=null`. Фоновый режим определяется только по `CLASHMANAGER_TASK_FILE`.
- После пересохранения файл меньше (3,5 → 0,9 МБ), но 54 модели, 24 проверки, 7185 результатов, 81 вид и 12 наборов на месте. Статусы и комментарии не сравнивались.
- **Navisworks не блокирует открытый NWF.** Проверка «файл занят» не заметит коллегу, у которого файл открыт.
- Все 24 проверки в файле — из XML-шаблона «Высокая критичность», то есть «чужие» для плагина.

## Global Constraints

- net48, C# 7.3; новые пакеты не добавлять.
- Поведение панели не меняется; `MainPaneAddin` не трогать.
- Проверки, созданные не плагином, не удалять, не группировать и не очищать от дублей.
- Рабочий NWF сохранять только после успешного выполнения всех проверок.
- В фоне нельзя вызывать `MessageBox` и обращаться к `NavisApplication.Gui`.
- `done` — только если создан Excel; частичного успеха нет.
- Имена в XML: `commandId`, `commandText`, `filePath`, `resultFilePath`; `status`, `errorMessage`, `warningMessage`, `errorDetails`, `outputFiles`, `executionTimeMilliseconds`, затем новый `summaryMessage` последним. XSD требует именно такой порядок.

## Review Focus

1. Управляющие символы в тексте исключения: ResultFile всё равно записывается (задача 1).
2. Две чужие проверки с одинаковым именем: выполняются обе (задача 2, проверка на компьютере в задаче 4).
3. Коллега сохранил NWF, пока шли проверки: файл не перезаписывается, `failed` (задачи 2 и 3).
4. NWF и NWC заданы через `Z:` и через UNC: модели не добавляются второй раз (задача 4: было 54, осталось 54).
5. Отказ после добавления моделей: Navisworks завершается сам, не ждёт ответа о сохранении (задача 4).

## Файлы

| Файл | Что в нём |
|---|---|
| Создать `Helpers/BackgroundExchange.cs` | `BackgroundTask`, `BackgroundResult`, чтение и запись XML |
| Создать `Helpers/BackgroundClashRun.cs` | Фоновый сценарий |
| Создать `Core/BackgroundRunAddin.cs` | Точка входа |
| Создать `ClashManager.Tests/BackgroundRunTests.cs` | Все новые модульные тесты |
| Создать `tools/Invoke-BackgroundRun.ps1` | Запуск без бота |
| Изменить `Helpers/ClashDetectHelpers.cs` | `RunExistingTests`, `CountForeignTests`, `GetAssemblyNwfPath` |
| Изменить `Helpers/ClashStatusFormatter.cs` | `RebuildError`, `MissingModels`, `BackgroundSummary` |
| Изменить `Helpers/FileWriteHelper.cs` | `GetStamp` |
| Изменить `View/MainUserControl.xaml.cs` | Вызывает вынесенные методы |

Команда тестов во всех задачах: `dotnet test ClashManager.Tests/ClashManager.Tests.csproj`. Сейчас проходят 410 тестов.

---

### Task 1: Файлы обмена

**Files:** Create `Helpers/BackgroundExchange.cs`, `ClashManager.Tests/BackgroundRunTests.cs`

**Interfaces — Produces** (классы `public`, этого требует `XmlSerializer`):
- `BackgroundTask { int CommandId; string CommandText; string FilePath; string ResultFilePath; static BackgroundTask Read(string path) }`
- `BackgroundResult { string Status; string ErrorMessage; string WarningMessage; string ErrorDetails; string OutputFiles; long ExecutionTimeMilliseconds; string SummaryMessage; void Write(string path); static BackgroundResult Failed(string message, string details = null) }`

- [ ] **Step 1: Написать падающие тесты**

```csharp
Read_ReturnsPathsFromTaskFile        // образец по TaskFile.schema.xsd, с пустым <options />
    Assert.Equal(@"Z:\Проект", task.FilePath); Assert.Equal(resultPath, task.ResultFilePath);
Read_MissingResultPath_Throws        // Assert.Throws<InvalidDataException>
Read_WrongCommand_Throws             // commandText=PDF → InvalidDataException; "clash" принимается
Write_KeepsSchemaElementOrder
    Assert.Equal(new[] { "status", "warningMessage", "outputFiles", "executionTimeMilliseconds", "summaryMessage" },
        XDocument.Load(path).Root.Elements().Select(e => e.Name.LocalName));
Write_ControlCharactersInDetails_StillWritesFile   // ErrorDetails = "a\u0001b" → "ab"
Write_ReplacesPreviousResultAndLeavesNoTemporaryFile
```

- [ ] **Step 2: Запустить тесты.** Ожидается ошибка компиляции: `BackgroundTask` не найден.
- [ ] **Step 3: Реализовать.** Запись через `FileWriteHelper.WriteAtomically`; порядок задать `XmlElement(Order = …)`; пустые значения не писать; недопустимые символы убирать через `XmlConvert.IsXmlChar`, сохраняя суррогатные пары.
- [ ] **Step 4: Запустить тесты.** Ожидается: все проходят.
- [ ] **Step 5: Коммит** `feat(background): read task files and write result files`

### Task 2: Общие правила

**Files:** Modify `Helpers/ClashDetectHelpers.cs`, `Helpers/ClashStatusFormatter.cs`, `Helpers/FileWriteHelper.cs`, `View/MainUserControl.xaml.cs`; Test `ClashManager.Tests/BackgroundRunTests.cs`

**Interfaces — Produces:**
- `ClashDetectHelpers.GetAssemblyNwfPath(string projectRoot, List<string> modelPaths) : string` — вынести из `SaveAssemblyAsNwf`.
- `ClashDetectHelpers.CountForeignTests(DocumentClashTests clashData) : int` — вынести из `TryPrepareReport`.
- `ClashDetectHelpers.RunExistingTests(Document document, DocumentClashTests clashData) : ClashRebuildResult` — все `ClashTest` документа по `Guid`, без `ProcessExecutedResults`. Общую часть с `RunTestsByName` вынести в закрытый метод; сверка имён остаётся в `RunTestsByName`.
- `ClashStatusFormatter.MissingModels(List<string> failedNames, List<string> outdatedNames) : string` — перенести `DescribeMissingModels`.
- `ClashStatusFormatter.RebuildError(ClashRebuildResult result, int testCount) : string` — `null`, если можно сохранять.
- `ClashStatusFormatter.BackgroundSummary(IReadOnlyList<ClashReportTest> tests) : string`
- `FileWriteHelper.GetStamp(string path) : (DateTime LastWriteUtc, long Length)`

- [ ] **Step 1: Написать падающие тесты**

```csharp
GetAssemblyNwfPath_UsesXBimFolder    // @"C:\P\01_PROJECT", "3240_01_03_S1_AR_01_M3.nwc" → @"C:\P\01_PROJECT\X_BIM\3240_00_M3.nwf"
RebuildError_ReturnsReason           // Theory, по одному случаю на строку таблицы ниже
RebuildError_AllTestsRun_ReturnsNull
BackgroundSummary_CountsTestsAndStatuses
    Assert.Equal("Проверок: 2, коллизий: 7. Новых: 4, активных: 3.", ClashStatusFormatter.BackgroundSummary(tests));
GetStamp_ChangesWhenFileIsRewritten
```

| Условие, проверять в этом порядке | Текст |
|---|---|
| `!HasEnoughModels` | `Меньше двух моделей с назначенными дисциплинами.` |
| `WasCanceled` | `Проверка коллизий прервана.` |
| `PendingRunCount == 0` | `Нет проверок для запуска. Проверьте выбранные модели и дисциплины.` |
| `!CanExport(testCount)` | `Выполнены не все проверки документа. Отчёт не создан.` |
| `WasProcessingCanceled` | `Обработка результатов прервана.` |

- [ ] **Step 2: Запустить тесты.** Ожидается ошибка компиляции.
- [ ] **Step 3: Реализовать и перевести панель на вынесенные методы.** В панели `RebuildError` заменяет только два текста в `throw` после `CanExport`; её окна и порядок проверок не меняются.
- [ ] **Step 4: Запустить тесты.** Ожидается: проходят и новые, и прежние 410.
- [ ] **Step 5: Коммит** `refactor: share clash run rules between the pane and background mode`

`RebuildError` — место для «Learn by Doing»: заказчик может написать этот метод сам, тесты уже готовы.

### Task 3: Сценарий и точка входа

**Files:** Create `Helpers/BackgroundClashRun.cs`, `Core/BackgroundRunAddin.cs`; Test `ClashManager.Tests/BackgroundRunTests.cs`

**Interfaces:**
- Consumes: всё из задач 1 и 2.
- Produces: `internal static BackgroundResult BackgroundClashRun.Run(string projectPath)`; плагин `ClashManager.BackgroundRunAddin.IBIM` с `[AddInPlugin(AddInLocation.None)]`.

- [ ] **Step 1: Написать падающие тесты** (эти отказы происходят до обращения к Navisworks)

```csharp
Run_WithoutProjectFolder_Fails   // "В папке проекта нет подпапки 01_PROJECT."
Run_WithoutModels_Fails          // "В проекте не найдены модели NWC."
Run_ReadOnlyNwf_FailsAndKeepsFile // начинается с "Файл NWF занят или доступен только для чтения"; хеш файла не изменился
```

- [ ] **Step 2: Запустить тесты.** Ожидается ошибка компиляции.
- [ ] **Step 3: Реализовать `Run`** в таком порядке:
  1. Путь через `PathHelper.GetUNCPath`; проверить `01_PROJECT` и наличие NWC (`ProjectStructureHelper.GetInfoList`).
  2. Если NWF есть: `StaysLocked` или `UnauthorizedAccessException` → отказ; запомнить время записи. Сам файл не открывать.
  3. `GetNavisModels` в пустой документ; незагруженная модель → отказ, устаревшие → `WarningMessage`.
  4. `CountForeignTests > 0` → `RunExistingTests`. Иначе `RebuildClashTests(document, clashData, models, skipComplete: false, groupResults: true, clearExistingTests: true)`.
  5. `RebuildError != null` → отказ без сохранения.
  6. NWF появился или его `GetStamp` изменился → отказ «Файл NWF изменён другим пользователем во время проверки.» Затем создать `X_BIM` и вызвать `SaveFile`.
  7. `ExportNextToDocument(document, ClashExportFormat.ExcelOnly, null, removedDuplicates, Array.Empty<string>())`; `!IsSuccess` → отказ с текстом «NWF сохранён, но отчёт не создан: …».
  8. `done`: путь к Excel в `OutputFiles`, `BackgroundSummary(ClashReportBuilder.Build(document))` в `SummaryMessage`.

  При отказе после открытия или добавления моделей вызвать `document.Clear()`.
  Проверки до загрузки моделей держать в `Run`, а работу с `Document` — в отдельном методе с `NoInlining`: тесты из шага 1 идут без запущенного Navisworks.
- [ ] **Step 4: Реализовать `BackgroundRunAddin.Execute`.** `AssemblyResolver.Initialize()`, затем работа в отдельном методе с `NoInlining`. Нет переменной или TaskFile не читается → запись в журнал и код 1. Любое исключение из `Run` → `BackgroundResult.Failed("Непредвиденная ошибка: " + ex.Message, ex.ToString())`. После записи ResultFile код 0. В `finally` — `LogManager.Shutdown()`.
- [ ] **Step 5: Запустить тесты.** Ожидается: все проходят.
- [ ] **Step 6: Коммит** `feat(background): run clash tests without the Navisworks window`

### Task 4: Проверка на компьютере заказчика

**Files:** Create `tools/Invoke-BackgroundRun.ps1`

**Interfaces — Consumes:** плагин `ClashManager.BackgroundRunAddin.IBIM`, переменная `CLASHMANAGER_TASK_FILE`.

- [ ] **Step 1: Написать скрипт** `-ProjectPath <папка> [-TimeoutMinutes 60]`: создаёт TaskFile во временной папке, запускает `Roamer.exe` как `Test-NavisBackground.ps1`, выводит ResultFile, код выхода, время и хеш NWF до и после. По тайм-ауту останавливает только свой процесс.
- [ ] **Step 2: Собрать и установить плагин** (`dotnet build ClashManager.csproj`; закрыть Navisworks). Сборку для установки запускает заказчик в обычном PowerShell: `%APPDATA%` приложения Claude может быть подменён.
- [ ] **Step 3: Пройти сценарии.** Запуск меняет рабочий NWF, поэтому сначала получить согласие заказчика на конкретный проект и сделать копию NWF.

| Сценарий | Ожидается |
|---|---|
| Проект с 24 чужими проверками | `done`; 24 проверки, 54 модели; группы, статусы и комментарии на месте; записать полное время |
| Две чужие проверки с одинаковым именем | `done`, выполнены обе |
| Проект без NWF | `done`, создан `X_BIM\{имя}.nwf` со встроенными проверками |
| Повторный запуск | `done`, число моделей не выросло |
| NWF только для чтения | `failed`, хеш не изменился |
| NWF пересохранён во время проверки | `failed`, чужая версия сохранена |
| Проект без NWC; меньше двух дисциплин | `failed`, процесс завершился сам |
| Excel открыт в другой программе | `failed`, в тексте сказано, что NWF сохранён |

- [ ] **Step 4: Проверить панель:** открыть тот же NWF, создать отчёт обычной кнопкой.
- [ ] **Step 5: Коммит** `chore(tools): add background run script`

## Известные ограничения

- Если NWF открыт у коллеги, но ещё не сохранён, это не определить: его последующее сохранение заменит результат фонового запуска.
- В чужих проверках остаются дубли изоляции, потому что их результаты не удаляются.
- До обновления `ResultFile.schema.xsd` в TelegramBot файл с `summaryMessage` не пройдёт проверку по схеме. Сначала обновляется бот, затем он начинает запускать плагин.
