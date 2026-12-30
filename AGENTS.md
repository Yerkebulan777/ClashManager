# ClashManager — инструкции для агентов

Плагин для Autodesk Navisworks Manage 2026 и 2027: C# 7.3, .NET Framework 4.8, x64, WPF + WinForms.
Проверяет коллизии в моделях NWC, сохраняет отчёты Excel/HTML/XML, ищет элементы по свойствам
и скрывает их перед проверкой, запускается в фоне по команде из Telegram.

С пользователем — на русском. Комментарии в коде — на английском, строки интерфейса и сообщения об ошибках — на русском.

## Структура

| Каталог | Что там |
|---|---|
| `Core/` | точки входа: `MainPanePlugin : DockPanePlugin` (панель с WPF-контролом), `MainPaneAddin` (кнопка, `AddInLocation.AddIn`), `BackgroundRunAddin` (`AddInLocation.None`, фоновый запуск по task-файлу), `AssemblyResolver` |
| `Helpers/` | вся логика: коллизии (`ClashDetectHelpers`, группировка, отчёты), поиск (`NavisSearchHelper.cs`, `.PropertyScan.cs`, `.Suggestions.cs`, `SearchExpression.cs`), фоновый запуск (`BackgroundClashRun.cs`) |
| `View/` | `MainUserControl.xaml` и его code-behind, разложенный по возможностям (`MainUserControl.Search.cs`, `.Isolation.cs`, `.ModelRemoval.cs`, …); конвертеры |
| `ViewModels/`, `Models/` | `ViewModelBase`, `OperationGate`; `ConditionModel`, `SearchPreset`, модели отчётов |
| `Logging/` | `LogManager` |
| `ClashManager.Tests/` | xunit, только чистая логика |
| `Templates/` | шаблоны Clash Detective, ставятся вместе с плагином |
| `tools/` | сценарии фонового запуска (`Invoke-BackgroundRun.ps1`, `Test-NavisBackground.ps1`) |
| `docs/superpowers/specs`, `plans` | принятые решения и планы по функциям |

## Команды

[Требования к сборке и установка](README.md#сборка-и-установка)

~~~powershell
# все тесты
dotnet test ClashManager.Tests/ClashManager.Tests.csproj -c Release -p:NavisworksYear=2026 -p:DeployNavisworksBundle=false --nologo -v q
# один класс тестов
dotnet test ClashManager.Tests/ClashManager.Tests.csproj -p:DeployNavisworksBundle=false --filter "FullyQualifiedName~SearchExpressionTests"
# сборка и установка в Navisworks 2026: Navisworks должен быть закрыт
dotnet build ClashManager.csproj -c Release -p:NavisworksYear=2026
~~~

- Сборка главного проекта по умолчанию **устанавливает** плагин (`DeployNavisworksBundle=true`) в `%APPDATA%\Autodesk\ApplicationPlugins\ClashManager.bundle\Contents\v23`; для 2027 — `v24` (`-p:NavisworksYear=2027`). Только собрать: `-p:DeployNavisworksBundle=false`.
- Заготовки поиска (`~/Documents/ClashManager.SearchPresets.xml`) у обеих версий общие: после изменения их формата пересобрать обе.
- Линтера и отдельной проверки типов нет; `dotnet build` и есть проверка.

## Стандарт имени сборки NWF

Соблюдайте [стандарт имени сборки и папок отчётов](docs/guide.md#именование-сборки-и-отчётов). В обоих режимах используйте [общую реализацию](docs/superpowers/specs/2026-12-29-nwf-naming-design.md). Не вычисляйте префикс повторно при экспорте.

## Границы

- Тесты не ссылаются на типы Navisworks. То, что нужно проверять, выносится из API в чистые функции и дженерики (`SearchExpression.cs` целиком, `PlanIsolation<T>`, `HasProperties<T>`) и вызывается из кода Navisworks; внутренние члены доступны тестам через `InternalsVisibleTo`. Всё, что зависит от API Navisworks, проверяется только в живом Navisworks.
- Обёртки Navisworks (`ModelItem`, `PropertyCategories`, `DataProperty`, `VariantData`, `ModelItemCollection`, `Search`) имеют финализаторы: в циклах освобождайте их через `using`, иначе на сборной модели растёт память и падает скорость. Коллекцию, которую метод отдал вызывающему, не освобождайте. `SavedItemCollection` — не `IDisposable`.
- Проверено через отражение: у `SearchCondition` есть `StartGroup()` и нет EndGroup — OR-группа начинается с первого условия; `ModelItem.InstanceGuid` у узлов без свойств элемента нулевой и ключом быть не может; исключения ищутся с `PruneBelowMatch = true`, потому что скрытый родитель скрывает потомков.

## Поиск по свойствам: в документ сохраняется только поисковой набор

- «Найти и сохранить» сохраняет условия **поисковым набором**: `new SelectionSet(search)`, у которого `HasSearch == true` (`ApplySearchResults`, `SaveSearchSet` в `Helpers/NavisSearchHelper.cs`).
- **Запрещено** сохранять найденное статичным набором выделения (списком элементов), набором или папкой наборов по одному на модель — каким бы ни был повод. Такой набор привязан к файлу, где создан, и в других моделях не находит ничего.
- Условия для всех трёх потребителей — поиска и изоляции на вкладке, исключений перед проверкой (`FindExclusions`) и набора в документе — собирает одно место: `ElementQuery.Apply`. Если набор чего-то не находит, дорабатывается запрос в `Apply`, а не способ сохранения.
- Узлы без свойств элемента Revit (вложенные тела семейств вроде «Задание на отверстие», узлы группировки дерева) ищутся только по `Item → Имя`: для них строки имени повторяются отдельной альтернативой в `Apply`.
- Формула заготовки (скобки, «И»/«ИЛИ») разбирается без Navisworks в `Helpers/SearchExpression.cs` и раскрывается в варианты «И», соединённые через «ИЛИ». Уже сохранённая заготовка после изменения поиска должна скрывать те же элементы, что раньше.

## Видимость элементов при проверках

- **Самовольно менять итоговую видимость документа запрещено.** Как видимость была настроена до запуска проверки (вручную или через «Найти и сохранить»), ровно такой же она должна остаться после проверки — и на экране, и в сохранённом NWF, в том числе при отмене или ошибке.
- **Скрытие автоматических наборов исключений перед самой проверкой при этом обязательно сохраняется:** внутри `RunScheduledTests` плагин сначала снимает текущее состояние скрытых элементов (`NavisSearchHelper.FindHiddenCollection`), затем на время `ExecuteTests` временно показывает прочую модель (`ResetAllHidden`, если что-то было скрыто) и скрывает совпадения по сохранённым заготовкам (`FindExclusions` → `SetHidden(exclusions, true)`), а в `finally` всегда восстанавливает ровно исходный набор скрытых элементов (`NavisSearchHelper.RestoreVisibility`).
- **Запрещено** вызывать `ResetAllHidden()` заранее до `RunScheduledTests` (в `RebuildClashTests` / `ImportAndRun`) или возвращать видимость только исключениям (`SetHidden(exclusions, false)`) вместо восстановления исходного состояния.
- **Единый алгоритм для ручного и фонового режимов:** оба режима обязаны идти через один и тот же `ClashDetectHelpers.RunScheduledTests`, без отдельной логики или исключений видимости для фонового запуска.
- Менять видимость по итогам действия разрешено только там, где пользователь явно об этом просит («Найти и сохранить», «Изолировать» / «Вернуть вид»).
- Единственное автоматическое скрытие — `NavisSearchHelper.ApplyPresets` при загрузке и обновлении моделей (открытая панель и фоновый запуск): добавляет недостающие поисковые наборы заготовок и скрывает найденное. Существующие наборы с тем же именем не перезаписываются. Повторный показ панели без новых файлов ничего не скрывает (`ShouldApplyPresets`), как и изолированный вид, оставшийся после смены моделей (`IsViewLeftIsolated`).

## Соглашения

- Над каждым нетривиальным членом — `//`-комментарий о том, зачем он нужен. Между членами класса две пустые строки.
- Журнал: `LogManager.Info` / `Warn` / `Error(nameof(Класс), $"…")` — английский текст и затраты времени (`…Ms=…`). `LogManager.Debug` — `[Conditional("DEBUG")]`: в Release вызов исчезает вместе со своим сообщением.
- Тесты: имя `Метод_УсловиеОжидание`; таблица случаев — один `[Theory]` с `[InlineData]`, а не несколько `[Fact]`.
- Коммиты: `тип(область): сообщение` на английском в нижнем регистре (`fix(search): …`); ветки `feat/…`.
- Концы строк и BOM в файлах разные (большинство `.cs` — CRLF): сохраняйте стиль файла. `sed -i` переводит CRLF в LF и даёт диф на весь файл.
- C# 7.3: без `using var`, switch-выражений и nullable-ссылочных типов.

## Проверка в живом Navisworks

- Проба — временный bundle `%APPDATA%\Autodesk\ApplicationPlugins\<Имя>.bundle` (свой `PackageContents.xml`, `AppType="ManagedPlugin"`) с классом `[Plugin("<Имя>.Run", "IBIM")] [AddInPlugin(AddInLocation.None)]` и `Execute`. Запуск: `Roamer.exe -NoGui -ExecuteAddInPlugin <Имя>.Run.IBIM -Exit`; пути передавайте переменными окружения; модель открывается через `Application.ActiveDocument.TryOpenFile(path)`. Компилятор `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe` понимает только C# 5.
- Navisworks загружает установленный `ClashManager.dll` при старте: берите его из `AppDomain.CurrentDomain.GetAssemblies()` и вызывайте внутренние члены через отражение. `Assembly.LoadFrom` другой копии с тем же именем вернёт установленную; непоставленную сборку проверяйте на копии, собранной с другим `AssemblyName`.
- После пробы удалите bundle и её журналы из `~/Documents/ClashManager/Logs`.
- Модели проектов лежат на общем диске: открывайте копии и ничего не сохраняйте туда. Настоящий фоновый запуск (`tools/Invoke-BackgroundRun.ps1`) перезаписывает NWF и отчёты в папке проекта — только по просьбе пользователя.

## Git Bash в этой среде

- Аргументы вида `/nologo` превращаются в пути: пишите `-nologo`.
- UNC-пути передавайте через `cygpath -w '//host/share/…'`; кириллицу в выводе печатайте через Python с `sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding='utf-8')`.

## Что прочитать перед изменениями

- [Руководство](docs/guide.md) и [поиск по свойствам](docs/guide.md#поиск-по-свойствам-и-исключения).
- По теме изменения — [формулы](docs/superpowers/specs/2026-12-28-search-brackets-design.md), [изоляция](docs/superpowers/specs/2026-12-28-search-isolate-toggle-design.md), [обмен XML и Telegram](docs/superpowers/specs/2026-12-23-telegram-background-run-design.md) или [именование NWF](docs/guide.md#именование-сборки-и-отчётов).
