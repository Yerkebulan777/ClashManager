# Команда CLASH в TelegramBot: Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Пользователь выбирает в боте проект, разделы и файлы RVT, а получает в чат итог проверки коллизий и два отчёта Excel.

**Architecture:** `CLASH` — ещё одна команда существующего механизма: кнопка в `/automation`, тот же `SelectionFlow`, та же очередь, тот же TaskFile/ResultFile, что у экспорта. Отличий два. На весь выбор ставится одна команда `CLASH`: `FilePath` — папка проекта, пути выбранных RVT лежат в `ModelPaths`. Перед ней в то же задание ставятся обычные команды `NWC` для файлов, чей NWC отсутствует или устарел, и `CLASH` ждёт их завершения. Новых сервисов, обработчиков и экранов нет.

**Tech Stack:** net10.0, Dapper/Npgsql, PostgreSQL 18, Telegram.Bot, XSD. Новых зависимостей нет.

**Spec:** `docs/superpowers/specs/2026-12-23-telegram-background-run-design.md` (репозиторий ClashManager). Пути ниже — в репозитории `TelegramBot`.

## Global Constraints

- Уточнение заказчика: «механизм должен быть аналогичный реализованному».
- Уточнение заказчика: сначала проверяется актуальность NWC; неактуальные автоматически выгружаются, затем идёт проверка коллизий.
- «Актуален» значит то же, что при экспорте (`ExportOutputFreshness`): NWC не пустой, новее RVT и моложе 30 дней.
- Тестовые проекты и тесты не добавлять (ADR-009, AGENTS.md). Проверка: сборка, `scripts/validate-bim-schemas.ps1`, сквозной запуск.
- Перед правкой метода — `gitnexus impact`, перед коммитом — `detect_changes` (AGENTS.md).
- Имена элементов XML точно: `options/modelNames/modelName`, `summaryMessage`. Незнакомый элемент плагин пропустит и проверит весь проект.
- SQL только с параметрами; схема меняется через `ADD COLUMN IF NOT EXISTS`.
- Команды экспорта, `RESAVE` и `MERGEDWG` ведут себя как раньше, их `<options />` остаётся пустым.

## Review Focus

1. Выгрузка NWC не удалась → `CLASH` завершается отказом, причины по файлам видны у команд `NWC`, Navisworks не запускается, NWF цел (задача 3, шаг 2).
2. Navisworks завершился с кодом 0 без ResultFile → сбой и повтор, а не «выполнено» (задача 3, шаг 4).
3. Повтор из `/status` → тот же список моделей, а не весь проект, и снова с проверкой NWC (задача 2, шаг 3).
4. Два запуска подряд, в том числе разных проектов → один Navisworks за раз (задача 1, шаг 2).
5. Excel не отправился → итог в чате остаётся и не дублируется (задача 4, шаг 3).

## Условие начала

В TelegramBot 31 изменённый незакоммиченный файл, и не меньше девяти из них правит этот план (`CommandTraits`, `PendingCommand`, `SessionCompletionSummary`, `CommandTaskFileStore`, `CompletionMessageFormatter`, `NotificationSenderService`, `SlashCommandService` и другие). Сначала заказчик коммитит их сам или разрешает это сделать. Затем ветка `feat/clash-command` от `master`.

---

### Task 1: Контракт и хранение

**Files:**
- Modify: `Docs/BimContract/TaskFile.schema.xsd`, `Docs/BimContract/ResultFile.schema.xsd`
- Create: `scripts/bim-schema-test-samples/taskfile-valid-4.xml`, `taskfile-invalid-empty-model-names.xml`, `resultfile-valid-5.xml`
- Modify: `scripts/validate-bim-schemas.ps1`
- Modify: `TelegramBot.Core/Constants/CommandCodes.cs`, `TelegramBot.Core/Models/{TaskFile,ResultFile,PendingCommand,CommandQueueItem,CommandRerunSnapshot,SessionCompletionSummary}.cs`
- Modify: `TelegramBot.Data/Sql/Queries.Schema.cs`, `Queries.Commands.cs`, `SessionDataService.cs`, `CommandDataService.cs`

**Interfaces — Produces:**
- `CommandCodes.Clash = "CLASH"`
- `CommandQueueItem(string CommandText, string FilePath, int Priority, string? ModelPaths = null)`; полные пути RVT разделены `\n`
- `string? ModelPaths` в `PendingCommand` и `CommandRerunSnapshot`; `bool HasFailedNwc` в `PendingCommand`
- `[XmlArray("modelNames"), XmlArrayItem("modelName")] string[]? TaskFileOptions.ModelNames` (null не пишется)
- `string? ResultFile.SummaryMessage`; `string? OutputFiles`, `string? SummaryMessage` в `SessionCommandInfo`
- `CompleteCommandAndNotifyAsync(..., string? outputFiles = null, string? summaryMessage = null)`

- [ ] **Step 1: Схемы.** Сначала добавить образцы в `validate-bim-schemas.ps1` и увидеть, что `taskfile-valid-4` и `resultfile-valid-5` не проходят.
  - TaskFile: в `options` необязательный `modelNames`, внутри не меньше одного `modelName` (`xs:string`, `minLength 1`).
  - ResultFile: необязательный `summaryMessage` последним, после `executionTimeMilliseconds`.
  - `resultfile-valid-5.xml` — реальный ответ плагина: `status`, `outputFiles` из двух строк, `executionTimeMilliseconds`, `summaryMessage`.

  Run: `powershell -File scripts/validate-bim-schemas.ps1` → `ALL BIM SCHEMA VALIDATIONS PASSED`; `taskfile-invalid-unknown-option.xml` по-прежнему отклоняется.
- [ ] **Step 2: Столбцы и очередь.** В `EnsureCommandsColumns`: `ModelPaths TEXT`, `OutputFiles TEXT`, `SummaryMessage TEXT`. В `InsertBatch` — ещё один массив `@ModelPaths::text[]`. Раздел очереди: для `CLASH` `'command:CLASH'`, для остальных прежнее `'file:' || md5(...)`. Так один Navisworks за раз обеспечивает существующее правило «одна команда на Partition»; отдельный `ProcessLaunchGate` не нужен.
- [ ] **Step 3: Ожидание NWC.** В `candidates` запроса `ClaimAndReturn` добавить условие:

```sql
AND (c.CommandText <> 'CLASH' OR NOT EXISTS (
    SELECT 1 FROM Commands nwc
    WHERE nwc.CommandText = 'NWC'
      AND nwc.Status IN ('pending', 'processing')
      AND starts_with(lower(nwc.FilePath), lower(c.FilePath || '\'))))
```

  Условие по папке проекта, а не по заданию: так `CLASH` дождётся и выгрузки, которую раньше запустил другой пользователь. Ждущая команда остаётся `pending` и не занимает место среди параллельных.
- [ ] **Step 4: Чтение.** `ClaimAndReturn`: в последний `RETURNING` добавить `c.ModelPaths` и `EXISTS (SELECT 1 FROM Commands nwc WHERE nwc.SessionId = c.SessionId AND nwc.CommandText = 'NWC' AND nwc.Status = 'Failed') AS HasFailedNwc`. `GetRerunSnapshots`: `c.ModelPaths`. `UpdateStatus`: записать `OutputFiles` и `SummaryMessage`. `GetCommandsForCompletion`: прочитать их.
- [ ] **Step 5: Сборка.** `dotnet build TelegramBot.slnx` → 0 ошибок.
- [ ] **Step 6: Коммит** `feat(data): store clash models and wait for NWC exports`

### Task 2: Выбор и постановка в очередь (Server)

**Files:**
- Modify: `TelegramBot.Core/Constants/CallbackPrefixes.cs`, `TelegramBot.Core/Models/{CommandTraits,SelectionFlow}.cs`
- Modify: `TelegramBot.Server/Models/CommandDefinition.cs`, `Services/Application/CommandSubmissionService.cs`, `Services/Application/SlashCommandService.cs`

**Interfaces:**
- Consumes: `CommandCodes.Clash`, `CommandQueueItem.ModelPaths`
- Produces: `CallbackPrefixes.Clash = "CLASH:"`; `JobSubmission(Commands, Files, string ProjectPath)`

- [ ] **Step 1: Кнопка.** Строка в `CommandCatalog.All`: `new(CommandCodes.Clash, "Clash (перезапишет NWF)", CallbackPrefixes.Clash, CommandGroup.Automation)`. `CommandToggleHandler` и клавиатура берут её из каталога сами. Название заменяет отдельное окно с предупреждением. Приоритет: `Medium`.
- [ ] **Step 2: NWC и одна команда CLASH.** `ProjectPath` — папка, в которой лежит `01_PROJECT`; её вычисляет `SelectionFlow.Confirm` подъёмом от `CurrentPath`. В `SubmitSelectionAsync`, если выбран `CLASH`:
  - в списке команд `CLASH` заменяется на `NWC`, и пары «NWC × файл» идут через существующую проверку `FindUpToDateFlagsAsync`: свежие пропускаются, остальные ставятся в очередь;
  - к `stalePairs` добавляется один `CommandQueueItem(CLASH, ProjectPath, priority, пути существующих RVT через \n)`.

  Всё попадает в одно задание, поэтому пользователь получает одно итоговое сообщение. Если `NWC` файла уже выгружает другое задание, существующая защита от дублей пропустит пару, а `CLASH` её дождётся.
- [ ] **Step 3: Повтор.** `SubmitRerunAsync` для `CLASH` ставит `NWC` для каждого пути из `ModelPaths` и сам `CLASH` с тем же списком. Свежие файлы пропустит Worker без запуска Revit, как и сейчас.
- [ ] **Step 4: Сообщение.** Имена команд в «Задание успешно добавлено» берутся из `QueuedCommands` как есть: `Export to NWC` видна, только если что-то выгружается. В `QueuedFiles` для `CLASH` передаются выбранные RVT, а не папка проекта. Свежие NWC попадают в существующий блок «Уже актуальны».
- [ ] **Step 5: Сборка** → 0 ошибок. **Коммит** `feat(server): queue one clash command per selection`

### Task 3: Запуск Navisworks (Worker)

**Files:**
- Modify: `TelegramBot.Worker/appsettings.json`, `TelegramBot.Core/Config/WorkerOptions.cs`, `TelegramBot.Core/Models/CommandTraits.cs`
- Modify: `TelegramBot.Worker/Services/{CommandPreparer,CommandTaskFileStore,ResultAnalyzer,CommandOutcome}.cs`

**Interfaces:**
- Consumes: `PendingCommand.ModelPaths`, `PendingCommand.HasFailedNwc`, `TaskFileOptions.ModelNames`, `CompleteCommandAndNotifyAsync(..., outputFiles, summaryMessage)`
- Produces: `WorkerOptions.ClashTaskFileEnvironmentVariable = "CLASHMANAGER_TASK_FILE"`; `CommandTraits.RequiresResultFile(string)` = `RequiresRevit` или `CLASH`

- [ ] **Step 1: Настройка.** В `Worker:Commands`:

```json
"CLASH": {
  "ExecutablePath": "C:\\Program Files\\Autodesk\\Navisworks Manage 2026\\Roamer.exe",
  "ArgumentsTemplate": "-NoGui -ExecuteAddInPlugin ClashManager.BackgroundRunAddin.IBIM -Exit",
  "WorkingDirectory": "."
}
```

  Другой путь задаётся в `appsettings.Local.json`. Отсутствие файла уже даёт понятный отказ `Executable not found`.
- [ ] **Step 2: Подготовка.** `ValidateFilePath`: для `CLASH` вместо `File.Exists` проверяется папка `{FilePath}\01_PROJECT`; проверки корня, обхода пути и reparse point общие. Пустой `ModelPaths` у `CLASH` → `Failed("Не выбрано ни одной модели.")`: иначе плагин проверит весь проект.

  `HasFailedNwc` → `Failed("Выгрузка NWC не выполнена, проверка коллизий не запускалась.")`; причины по файлам уже есть в том же сообщении у команд `NWC`. Даты здесь повторно не сравниваются: RVT могли сохранить, пока задание ждало очереди, и отказ был бы лишним. Такие модели плагин перечислит в предупреждении, а при отсутствующем NWC сам вернёт отказ. `CreateProcessStartInfo` для `CLASH` задаёт переменную `CLASHMANAGER_TASK_FILE`.
- [ ] **Step 3: TaskFile.** `Options = new TaskFileOptions { ModelNames = ... }`: имена файлов из `ModelPaths` без расширения; `null` для остальных команд.
- [ ] **Step 4: Результат.** `DetermineExitResult`: условие успеха без ResultFile — `!RequiresResultFile`; текст для `CLASH` — `Navisworks завершился без отчёта о результате`. Поиск журнала Revit — только при `RequiresRevit`. `ResolveExportFolder` для `CLASH`: первая строка `outputFiles`, два уровня вверх (папка `X_BIM`). `outputFiles` и `summaryMessage` проходят через `CommandResult.Success` и `CommandOutcome` в БД; `outputFiles` сохраняется только для `CLASH`.
- [ ] **Step 5: Сборка** → 0 ошибок. **Коммит** `feat(worker): run ClashManager in Navisworks`

### Task 4: Итог и отчёты в чат (Server)

**Files:** Modify `TelegramBot.Server/Helpers/CompletionMessageFormatter.cs`, `Services/Infrastructure/Telegram/NotificationSenderService.cs`

**Interfaces — Consumes:** `SessionCommandInfo.OutputFiles`, `SessionCommandInfo.SummaryMessage`, `TelegramOutputService.SendDocumentAsync(long, byte[], string, CancellationToken)`

- [ ] **Step 1: Текст.** После строки статуса добавить `SummaryMessage` каждой успешной команды через `Encode`. Общее ограничение длины уже есть.
- [ ] **Step 2: Файлы.** После успешного `MarkSentAsync` для `session_completed` отправить каждый путь из `OutputFiles` (по `\n`). Путь обязан пройти `FileSystemOptions.IsPathWithinRoot(RootPath, path)` и иметь расширение `.xlsx`. Имя в чате — `{папка шаблона} {имя файла}`: у обоих отчётов одинаковое имя файла.
- [ ] **Step 3: Сбой отправки** не меняет статус уведомления: предупреждение в журнал, повторной отправки нет. Тайм-аут 60 секунд на файл, потому что рассылка идёт в одном потоке.
- [ ] **Step 4: Сборка** → 0 ошибок. **Коммит** `feat(server): send clash summary and Excel reports`

### Task 5: Документы и сквозная проверка

**Files:** Modify `Docs/ADR.md` (ADR-017: одна команда на выбор, общий Partition), `Docs/ExecutionAlgorithm.md`, `AGENTS.md`, `CLAUDE.md`, `README.md`. В репозитории `RevitBIMFusion`, если заказчик согласен: `Docs/{TaskFile,ResultFile}.schema.xsd`, `Docs/BimPluginContract.md` — там эталон контракта.

- [ ] **Step 1: Документы. Коммит** `docs: describe the CLASH command`
- [ ] **Step 2: Сквозная проверка** на проекте, который назовёт заказчик: нужны RVT крупнее 50 МБ и свежие NWC (`Z:\00_TEMPWORK` не подходит, там нет RVT). Перед запуском — копия `X_BIM`: NWF и отчёты будут заменены.

| Сценарий | Ожидается |
|---|---|
| Два файла из разных разделов | Одно задание; «Моделей: 2 из N»; два файла Excel в чате |
| Все NWC свежие | Revit не запускается, сразу проверка |
| У одного файла NWC нет, у другого он старше RVT | Две выгрузки NWC, затем Navisworks; одно итоговое сообщение |
| NWC файла уже выгружается другим заданием | `CLASH` ждёт его в `pending`, затем стартует |
| Выгрузка NWC не удалась | Две ошибки в одном сообщении: `NWC` и `CLASH`; NWF не изменился |
| Повторная отправка, пока первая в очереди | «Повторно не добавлено операций: 1» |
| Два разных проекта подряд | Второй Navisworks стартует после выхода первого |
| Повтор из `/status` | Та же строка «Моделей: 2 из N» |
| RVT сохранён после выгрузки NWC, до проверки | Проверка выполнена; «есть предупреждения» с именем модели |
| Неверный путь к `Roamer.exe` | Ошибка в чате, NWF не изменился |
| Процесс Roamer снят вручную | Повтор по обычным правилам |
| Обычный экспорт PDF | Работает как раньше |

- [ ] **Step 3:** Убедиться, что Worker видит выход Navisworks сразу. `WaitForExitAsync` ждёт закрытия перенаправленного вывода, и оставшийся дочерний процесс Autodesk может его задержать.

## Известные ограничения

- Список файлов в боте показывает только RVT крупнее 50 МБ, как при экспорте. Модель с меньшим RVT выбрать нельзя, поэтому «Выбрать все» может дать «40 из 54».
- Имя NWC должно совпадать с именем RVT. Если экспорт отбросил из имени суффикс пользователя, файл будет выгружаться каждый раз, а плагин вернёт отказ «Нет файлов NWC».
- `CLASH` ждёт все выгрузки NWC своего проекта, в том числе невыбранных файлов. Выгрузка с повторами может задержать его примерно на полчаса и дольше.
- Если устаревший NWC выгружало другое задание и выгрузка упала, проверка пойдёт по старому NWC с предупреждением плагина.
- Выгрузка NWC, начатая уже во время проверки, не блокируется. Недописанный NWC плагин не откроет и вернёт отказ, старый NWF останется.
- Каждая выгрузка NWC считается в дневном лимите файлов пользователя, как и при обычном экспорте. Повтор из `/status` считает все выбранные файлы, даже со свежими NWC.
- Запускать проверку может любой пользователь с доступом к боту, как и экспорт.
