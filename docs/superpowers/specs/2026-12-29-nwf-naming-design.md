# Реализация именования сборок NWF

Правила и примеры приведены в [открытой документации по именованию NWF](../../guide.md#именование-сборки-и-отчётов).

## Реализация и проверка

Оба режима используют [FileNameHelper.GetAssemblyFileName](../../../Helpers/FileNameHelper.cs).
Суффикс задаётся одной константой `AssemblySuffix`. Экспорт использует
`GetAssemblyPrefix` и `GetReportFolderName` без повторного анализа NWC.

При изменении стандарта обновите [тесты имён сборок](../../../ClashManager.Tests/HelperTests.cs)
и [тесты путей отчётов](../../../ClashManager.Tests/ClashExportTests.cs).
