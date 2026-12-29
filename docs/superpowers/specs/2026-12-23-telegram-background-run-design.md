# Обмен между Worker и ClashManager

[Сценарий Telegram](../plans/2026-12-23-telegrambot-clash-command.md) · [Запуск без бота](../plans/2026-12-23-background-clash-run.md) · [Классы XML](../../../Helpers/BackgroundExchange.cs)

## Запуск процесса

Worker создаёт отдельные пути для задания и результата. В окружении дочернего процесса `CLASHMANAGER_TASK_FILE` содержит абсолютный путь к заданию. Для HTML нужен графический контекст Navisworks, поэтому не добавляйте `-NoGui`.

~~~text
Roamer.exe -ExecuteAddInPlugin ClashManager.BackgroundRunAddin.IBIM -Exit
~~~

## Задание

~~~xml
<taskFile>
  <commandId>42</commandId>
  <commandText>CLASH</commandText>
  <filePath>D:\Projects\Demo</filePath>
  <resultFilePath>D:\Jobs\42\result.xml</resultFilePath>
  <options>
    <modelNames>
      <modelName>Demo_AR</modelName>
      <modelName>Demo_OV</modelName>
    </modelNames>
  </options>
</taskFile>
~~~

Обязательны `commandText`, `filePath` и `resultFilePath`. Папка проекта содержит `01_PROJECT`. В `modelNames` передаются имена без путей и расширений. Регистр не важен. Отсутствие списка выбирает все NWC, пустой список вызывает ошибку.

Шаблоны и заготовки не входят в XML задания. При каждом запуске плагин читает их из [профиля Windows](../../guide.md#файлы-пользователя).

## Результат

[Точка входа](../../../Core/BackgroundRunAddin.cs) записывает `resultFile`. Проверяйте `status` даже при нулевом коде выхода. Отсутствующий или нечитаемый файл означает сбой обмена.

| Поле | Значение |
|---|---|
| `status` | `done` или `failed` |
| `errorMessage`, `errorDetails` | Причина отказа и технические подробности |
| `warningMessage` | Частичный экспорт, устаревшие модели или пустые стороны проверок |
| `outputFiles` | Пути к сохранённым Excel-файлам, по одному в строке |
| `executionTimeMilliseconds` | Длительность выполнения задания внутри плагина |
| `summaryMessage` | Число моделей, проверок и коллизий по шаблонам |

Если часть отчётов сохранилась, [фоновый сценарий](../../../Helpers/BackgroundClashRun.cs) возвращает `done` с предупреждением. Если были ошибки экспорта и не сохранён ни один отчёт, возвращается `failed`. Уже записанный NWF сохраняется. [Как интерпретировать пустые стороны проверок](../../guide.md#что-влияет-на-результат).
