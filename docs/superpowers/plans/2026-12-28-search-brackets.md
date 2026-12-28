# Ручные скобки в поиске — план реализации

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Пользователь ставит «(» и «)» в строках поиска по свойствам и видит получившуюся формулу.

**Architecture:** Новый `Helpers/SearchExpression.cs` без зависимостей от Navisworks разбирает строки в дерево «И/ИЛИ» и раскрывает его в варианты «И». Поиск, исключения, подсказки и таблица пользуются этим деревом.

**Tech Stack:** C# 7.3, net48, WPF, xUnit, Navisworks API 2026/2027.

**Spec:** `docs/superpowers/specs/2026-12-28-search-brackets-design.md`

## Global Constraints

- «И» выполняется раньше «ИЛИ»; скобки читаются так, как расставлены, автоматических нет.
- Заготовка из выпущенной версии после обновления находит те же элементы; преобразования файла нет.
- Тесты не должны создавать `ConditionModel` и другие типы, требующие сборок Navisworks.
- Команда тестов (без `DeployNavisworksBundle=false` сборка перезапишет установленный плагин):
  `dotnet test ClashManager.Tests -c Release -p:NavisworksYear=2026 -p:DeployNavisworksBundle=false`
- Коммиты в текущей ветке `feat/search-suggestions-isolate` после каждой задачи, без push.

## Review Focus

- `A) ИЛИ (B`: число скобок сходится, порядок нет — нужна ошибка, а не поиск (задача 1).
- Лишние пары `((A))` не меняют результат (задача 1).
- Подсказки, пока скобки не закрыты: список не сужается, окна с ошибкой нет (задача 2).
- Подсказки без сужающих условий всё равно ищут значения, а не пустой запрос (задача 1, `Expand(null)`).
- Удаление строки не превращает «ИЛИ» перед ней в «И»; без соседней строки скобка отбрасывается без исключения (задача 2).

---

### Task 1: Разбор и раскрытие формулы

**Files:**
- Create: `Helpers/SearchExpression.cs`
- Test: `ClashManager.Tests/SearchExpressionTests.cs`

**Interfaces (Produces), namespace `ClashManager.Helpers`:**

```csharp
internal interface IExpressionRow { bool OrWithPrevious { get; set; } int OpenBrackets { get; set; } int CloseBrackets { get; set; } }

// Строка (Children == null) или узел «И»/«ИЛИ» минимум с двумя детьми.
internal sealed class ExpressionNode<T> where T : class { T Row; bool IsOr; List<ExpressionNode<T>> Children; }

internal static class SearchExpression
{
    // null и текст ошибки, если скобки не сходятся. OrWithPrevious первой строки не учитывается.
    static ExpressionNode<T> Parse<T>(IList<T> rows, out string error) where T : class, IExpressionRow;
    // Варианты «И»; для null — один пустой вариант.
    static List<List<T>> Expand<T>(ExpressionNode<T> node) where T : class;
    // null от map убирает строку: «И» сохраняет остальное, «ИЛИ» с потерей убирается целиком.
    static ExpressionNode<TResult> Map<T, TResult>(ExpressionNode<T> node, Func<T, TResult> map) where T : class where TResult : class;
}
```

- [ ] **Step 1: Закоммитить спецификацию и план**

```bash
git add docs/superpowers/specs/2026-12-28-search-brackets-design.md docs/superpowers/plans/2026-12-28-search-brackets.md
git commit -m "docs: design and plan for manual search brackets"
```

- [ ] **Step 2: Написать падающие тесты**

```csharp
private sealed class Row : IExpressionRow
{
    public string Name;
    public bool OrWithPrevious { get; set; }
    public int OpenBrackets { get; set; }
    public int CloseBrackets { get; set; }
}

// «(A |B) C»: «|» — строка через ИЛИ.
private static List<Row> Rows(string input) => input.Split(' ').Select(token => new Row
{
    Name = token.Trim('|', '(', ')'),
    OrWithPrevious = token.StartsWith("|"),
    OpenBrackets = token.Count(c => c == '('),
    CloseBrackets = token.Count(c => c == ')')
}).ToList();

private static string Variants(ExpressionNode<Row> node) =>
    string.Join(",", SearchExpression.Expand(node).Select(terms => string.Concat(terms.Select(row => row.Name))));

[Theory]
[InlineData("A |B C", "A,BC")]
[InlineData("(A |B) C", "AC,BC")]
[InlineData("A B |C D", "AB,CD")]
[InlineData("A (B |C)", "AB,AC")]
[InlineData("((A |B) C) |D", "AC,BC,D")]
[InlineData("(A |B) (C |D)", "AC,AD,BC,BD")]
[InlineData("((A)) |(B)", "A,B")]
public void Brackets_AreReadAsWritten(string input, string expected)
{
    var node = SearchExpression.Parse(Rows(input), out string error);
    Assert.Null(error);
    Assert.Equal(expected, Variants(node));
}

[Theory]
[InlineData("A) |(B", "Строка 1: лишняя «)».")]
[InlineData("A B))", "Строка 2: лишняя «)».")]
[InlineData("((A |B) C", "Строка 1: не закрыта «(».")]
[InlineData("A (B", "Строка 2: не закрыта «(».")]
public void UnbalancedBrackets_NameTheRow(string input, string expected)
{
    Assert.Null(SearchExpression.Parse(Rows(input), out string error));
    Assert.Equal(expected, error);
}

[Fact]
public void NoExpression_IsOneEmptyVariant() => Assert.Empty(Assert.Single(SearchExpression.Expand<Row>(null)));

[Theory]
[InlineData("A B C", "B", "AC")]
[InlineData("(A |B) C", "B", "C")]
[InlineData("A |B", "A", "")]
public void DroppedRow_KeepsAndButRemovesOr(string input, string dropped, string expected)
{
    var node = SearchExpression.Parse(Rows(input), out _);
    Assert.Equal(expected, Variants(SearchExpression.Map(node, row => row.Name == dropped ? null : row)));
}
```

- [ ] **Step 3: Запустить тесты, убедиться, что сборка падает** — `SearchExpression` не найден.
- [ ] **Step 4: Реализовать `Expand`, `Map` и типы; `Parse` пишет пользователь**

Режим обучения: в `Parse` оставить один `TODO(human)` с этим контрактом, попросить пользователя написать разбор и ждать.

- [ ] **Step 5: Тесты `SearchExpressionTests` проходят**
- [ ] **Step 6: Commit** — `feat(search): parse bracketed search rows`

---

### Task 2: Правка строк, формула и сужение подсказок

**Files:**
- Modify: `Helpers/SearchExpression.cs`
- Test: `ClashManager.Tests/SearchExpressionTests.cs`

**Interfaces (Consumes):** всё из задачи 1.

**Produces:**

```csharp
// Что обязано выполняться вместе с target; null — ничего. Части берутся из узлов «И» на пути к target, через Map(excluded).
static ExpressionNode<T> Narrowing<T>(ExpressionNode<T> root, T target, Func<T, bool> excluded) where T : class;
static string Format<T>(ExpressionNode<T> node, Func<T, string> text) where T : class;          // дерево: «(A ИЛИ B) И C»
static string FormatRows<T>(IList<T> rows, Func<T, string> text) where T : IExpressionRow;      // скобки как в строках
static void RemoveRow<T>(IList<T> rows, int index) where T : IExpressionRow;
```

- [ ] **Step 1: Падающие тесты**

```csharp
private static string Text(IList<Row> rows) => string.Join(" ", rows.Select(row =>
    (row.OrWithPrevious ? "|" : "") + new string('(', row.OpenBrackets) + row.Name + new string(')', row.CloseBrackets)));

[Theory]
[InlineData("(A |B) C |D", "C", "", "A ИЛИ B")]
[InlineData("(A |B) C |D", "A", "", "C")]
[InlineData("(A |B) C |D", "D", "", null)]
[InlineData("(A |B) C", "C", "B", null)]
[InlineData("A (B |C) D", "A", "", "(B ИЛИ C) И D")]
public void Narrowing_TakesOnlyWhatMustAlsoHold(string input, string target, string dropped, string expected)
{
    var rows = Rows(input);
    var narrowing = SearchExpression.Narrowing(SearchExpression.Parse(rows, out _), rows.Single(r => r.Name == target), r => r.Name == dropped);
    Assert.Equal(expected, narrowing == null ? null : SearchExpression.Format(narrowing, r => r.Name));
}

[Fact]
public void Narrowing_UnbalancedOrRemovedRow_IsNull()
{
    var rows = Rows("(A B");
    Assert.Null(SearchExpression.Narrowing(SearchExpression.Parse(rows, out _), rows[1], r => false));
    var other = Rows("A B");
    Assert.Null(SearchExpression.Narrowing(SearchExpression.Parse(other, out _), new Row { Name = "X" }, r => false));
}

[Fact]
public void Formula_KeepsTheBracketsOfTheRows() =>
    Assert.Equal("((A ИЛИ B)) И C", SearchExpression.FormatRows(Rows("((A |B)) C"), r => r.Name));

[Theory]
[InlineData("(A |B) C", 0, "(B) C")]
[InlineData("X |(A B)", 1, "X |(B)")]
[InlineData("A (B |C)", 2, "A (B)")]
[InlineData("A (B) C", 1, "A C")]
[InlineData("A |B C", 1, "A |C")]
[InlineData("A B |C", 1, "A |C")]
[InlineData("(A |B) C", 1, "(A) C")]
[InlineData("A (B", 1, "A")]
[InlineData("A) B", 0, "B")]
public void RemovingARow_KeepsBracketsAndTheGroupConnector(string input, int index, string expected)
{
    var rows = Rows(input);
    SearchExpression.RemoveRow(rows, index);
    Assert.Equal(expected, Text(rows));
}

```

- [ ] **Step 2: Тесты падают** — методы не найдены.
- [ ] **Step 3: Реализовать четыре метода.** `RemoveRow`: пара «()» на удаляемой строке гасится; остаток «(» уходит на следующую строку вместе с `OrWithPrevious` удаляемой, остаток «)» — на предыдущую; если удаляемая строка через «ИЛИ» и не закрывает скобку, следующая тоже становится «ИЛИ»; без соседа скобка отбрасывается.
- [ ] **Step 4: Тесты проходят**
- [ ] **Step 5: Commit** — `feat(search): edit, format and narrow bracketed rows`

---

### Task 3: Подключить к модели, заготовкам и поиску

**Files:**
- Modify: `Models/ConditionModel.cs`, `Models/SearchPreset.cs`, `Helpers/NavisSearchHelper.cs`, `Helpers/NavisSearchHelper.Suggestions.cs`, `View/MainUserControl.Search.cs`
- Test: `ClashManager.Tests/SearchPresetTests.cs`, `ClashManager.Tests/SearchSuggestionTests.cs`

**Produces:**
- `ConditionModel : ViewModelBase, IExpressionRow`; `OpenBrackets`, `CloseBrackets` (сеттер не пускает меньше 0, есть в `Copy()`).
- `ShortName(..., IEnumerable<(bool Or, string Mark)> rest = null, IList<(int Open, int Close)> brackets = null)` — по паре на строку; не помещается с скобками — имя без них.
- `ElementQuery.TryAddRows(IList<QueryTerm> rows, out string error)`, `ElementQuery.Add(ExpressionNode<QueryTerm> node)` вместо `AddRows`/`AddAlternative`.
- `GetSuggestionFilters(...)` возвращает `ExpressionNode<ConditionModel>`; его принимает `ValueScanSession`.

- [ ] **Step 1: Падающий тест имени**

```csharp
[Fact]
public void Name_ShowsTheBrackets() =>
    Assert.Equal("(Обобщенные модели или Оборудование) и ~Задание",
        SearchPreset.ShortName("Категория", "=", "Обобщенные модели", new string[0],
            new[] { (true, "Оборудование"), (false, "~Задание") }, new[] { (1, 0), (0, 1), (0, 0) }));

[Fact]
public void TruncatedName_HasNoBrackets() =>
    Assert.DoesNotContain("(", SearchPreset.ShortName("Тип", "=", new string('а', 60), new string[0],
        new[] { (true, new string('б', 60)) }, new[] { (1, 0), (0, 1) }));
```

- [ ] **Step 2: Модель и заготовки.** `HasSameConditions` сравнивает скобки всех строк, включая первую. `NameFor` передаёт скобки в `ShortName`.
- [ ] **Step 3: Поиск и исключения.** `BuildRows` бросает `InvalidOperationException(error)` до `Apply` и сохранения; `FindExclusions` — с префиксом `Заготовка «{name}»: `.
- [ ] **Step 4: Подсказки.** `GetSuggestionFilters` = `Parse` + `Narrowing` (исключать то же свойство и незаполненные строки). `ValueScanSession`: `query.Add(Map(filter, ...))`, где строка с неразобранным значением даёт null. Ключ кэша строить через `Format`. Заменить все `List<List<ConditionModel>>`.
- [ ] **Step 5: Удалить `NarrowingRows`, `SplitByOr` и их тесты** (`OnlyOtherProperties…`, `RemovedRow…`, `AndBindsTighterThanOr`).
- [ ] **Step 6: Все тесты проходят**
- [ ] **Step 7: Commit** — `feat(search): search, exclusions and presets read manual brackets`

---

### Task 4: Таблица и формула

**Files:**
- Modify: `View/MainUserControl.xaml`, `View/MainUserControl.Search.cs`, `View/MainUserControl.xaml.cs`

**Consumes:** `RemoveRow`, `FormatRows`, `Parse`, `ComparisonLabelConverter`.

- [ ] **Step 1: Таблица.** Колонки: «(», связка, «Свойство», «Сравнение», «Значение», «)», «×»; заголовки только у трёх средних; `GridLinesVisibility="Horizontal"`, линии и цвета — из системных кистей темы. Скобки — плоские `Button`: щелчок делает `n >= Math.Max(3, Conditions.Count) ? 0 : n + 1`; содержимое — `n` скобок, при нуле одна бледная. Связка — плоский `ToggleButton` на `OrWithPrevious` с текстом «И»/«ИЛИ», в первой строке скрыт. Подсказки: «Щелчок добавляет скобку», «Щелчок переключает И и ИЛИ. Сначала выполняются скобки, затем «И», затем «ИЛИ».» Имена для доступности: «Открывающие скобки», «Закрывающие скобки», «Связь с предыдущим условием».
- [ ] **Step 2: Удаление строки** через `SearchExpression.RemoveRow`.
- [ ] **Step 3: Раскладка вкладки** сверху вниз: заготовка («Удалить» — значком с подсказкой), таблица, «+ Условие» и «Из XML…» тихими кнопками, формула на светлой подложке, нижняя строка: `SearchStatus` слева, «Изолировать» и главная «Найти и сохранить» справа. Существующие стили `RequiresConditionsButtonStyle`/`RequiresPropertiesButtonStyle` и триггеры статуса сохранить.
- [ ] **Step 4: Строка формулы:** пересчитывается при изменении строк, любого их свойства и списка свойств. Строка условия: `Категория равно «Оборудование»`, незаполненная: `…`; при ошибке скобок — текст ошибки красным; без строк скрыта.
- [ ] **Step 5: Обновить комментарий над `SearchByConditions`** про скобки.
- [ ] **Step 6: Тесты и сборка проходят без предупреждений компиляции о новом коде**
- [ ] **Step 7: Проверка в Navisworks 2026** (пользователь, Navisworks закрыт перед сборкой)

`dotnet build ClashManager.csproj -c Release -p:NavisworksYear=2026`

Ожидается: поиск из примера в спецификации и исключения по заготовке из выпущенной версии дают то же число элементов, что до изменения; незакрытая скобка даёт сообщение и не меняет вид.

- [ ] **Step 8: Commit** — `feat(search): bracket columns and formula line`
