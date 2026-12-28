# ClashManager

Плагин для Navisworks Manage 2026 и 2027. Проверяет коллизии в моделях NWC и сохраняет отчёты в Excel, HTML и XML.

## Установка без сборки

[Скачать ClashManager v1.1.0 для Navisworks Manage 2026 и 2027 (ZIP)](https://github.com/Yerkebulan777/ClashManager/releases/download/v1.1.0/ClashManager-v1.1.0-Navisworks-2026-2027.zip)

Один архив содержит плагин для обеих версий Navisworks. Для работы нужны Windows x64 и .NET Framework 4.8.

1. Закройте Navisworks и распакуйте ZIP.
2. Нажмите **Win + R**, вставьте `%AppData%\Autodesk\ApplicationPlugins` и нажмите **Enter**. Если папки нет, создайте её.
3. Скопируйте туда папку `ClashManager.bundle` из архива. При обновлении замените прежнюю папку целиком.
4. Проверьте, что файл манифеста находится по пути `%AppData%\Autodesk\ApplicationPlugins\ClashManager.bundle\PackageContents.xml`.
5. Запустите Navisworks Manage и откройте **ClashManager**.

## Проверка коллизий

1. В **ClashManager → Загрузить модели** выберите папку с `01_PROJECT`.
2. На вкладке **Модели** проверьте дисциплины и отметки **Учитывать**.
3. На вкладке **Коллизии** выберите проверки по дисциплинам или XML-шаблон. **Экспорт отчёта** пересоздаёт и запускает проверки, затем сохраняет отчёты рядом с документом.

## Исключения

На вкладке **Поиск по свойствам** нажмите **Новая**, задайте условия и нажмите **Найти и сохранить**. Строки объединяются через **И**, флажок **ИЛИ** начинает новую группу. Имя заготовки строится автоматически: для категории — просто значение (`Оборудование +~Задание`), для остальных свойств — `Свойство = значение`; после `+` — начало второго условия (до 8 символов), его знак сравнения (`~`, `≠`, `>`) пишется слитно, «равно» знака не имеет. При совпадении имён добавляется номер: `+~Задание (2)`.

**Все заготовки действуют во всех проектах пользователя Windows** при ручном и фоновом запуске. Перед проверкой плагин сбрасывает ручное скрытие и временно скрывает совпадения по заготовкам. Поддерживаются старые и новые модели Revit, включая смешанные сборки.

В папке «Документы» хранятся заготовки (`ClashManager.SearchPresets.xml`), шаблоны (`ClashManager\Templates`) и журналы за три дня (`ClashManager\Logs`).

## Сборка и установка

Нужны Windows x64, .NET SDK, .NET Framework 4.8 Developer Pack и Navisworks Manage выбранного года. Закройте Navisworks и выполните команды из корня проекта. Для установки под обе версии повторите команды с `$year = 2027`.

~~~powershell
$year = 2026
dotnet test ClashManager.Tests -c Release -p:NavisworksYear=$year
dotnet build ClashManager.csproj -c Release -p:NavisworksYear=$year
~~~

Сборка устанавливает плагин для текущего пользователя в общий пакет `%AppData%\Autodesk\ApplicationPlugins\ClashManager.bundle`. Navisworks 2026 загружает DLL из `Contents\v23`, а 2027 из `Contents\v24`. При сборке одной версии файлы другой сохраняются.

Без `NavisworksYear` сборка выбирает 2026, а при наличии только 2027 выбирает её. Для нестандартного каталога добавьте к обеим командам `-p:NavisworksInstallDir="D:\Autodesk\Navisworks Manage 2027"` и укажите соответствующий год.

[Фоновый запуск](docs/superpowers/plans/2026-12-23-background-clash-run.md) · [TelegramBot](docs/superpowers/plans/2026-12-23-telegrambot-clash-command.md) · [Формат XML](docs/superpowers/specs/2026-12-23-telegram-background-run-design.md)
