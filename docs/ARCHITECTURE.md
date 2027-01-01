# OpsViz Rework — архитектура

## 1. Общая схема

```text
OpsVizRework.App (Avalonia 11.3 / .NET 8)
MainWindow ── MainViewModel ── страницы: Operations (стартовая) / Schema / Trends
       │                │                InspectorView
       │                ├── AppSettings / AppPaths (%AppData%\OpsVizRework)
       │                ├── PiReadingService (реальный PI или Demo-Pi)
       │                └── PiReadCache
       ▼
OpsVizRework.Core
  Models (Operation, OperationalDay, DataSnapshot)
  Import (SQL/OLE DB/Excel/CSV/Audit)
  Analysis (IssueAnalyzer → TagSemantics → DiagnosisBuilder → TagGraph / DataLinkCollector / ReportBuilder)
  Pi (PiContracts, PiAccess/AF SDK/PI SDK COM, PiTrend, PiReadingService)
  Demo (DemoDataset + DemoPiArchive/DemoPiProvider)
  Export (Csv, OperationsCsv, DataLinkCsv)
  Graph (FlowGraph — раскладка и модель схемы, без UI)
```

Зависимости направлены только вниз: App → Core; Core не знает об Avalonia. Тесты работают
только с Core. ViewModel/страницы не содержат доменных правил — они вызывают Core и
отображают результаты.

## 2. Модель операции

`Operation` — неизменяемая запись:

- `SourceName`, `ReceiverName`, `Start`, `End`, продукты, теги, `Uid`, `ShiftMasses`, `RowNumber`;
- `SourceMeasuredMass`, `ReceiverMeasuredMass` — приборные массы (отрицательная = нет данных, `0` — валидный ноль);
- `ManualSourceMass`, `ManualReceiverMass` — только реально применённый ручной ввод (`> 0`);
- `SourceMass`, `ReceiverMass` — вычисляемые эффективные массы (ручной ввод замещает приборную);
- `Delta`, `DeltaPct` (по модулю, % от максимума модулей), `DeltaPctSigned`, `GraphMass`, `Key`.

Разделение приборной и ручной массы — принципиальное отличие от старой модели: разбор
может показать «вручную 75 т (приборная 70 т)», а не только итоговое число.

## 3. Конвейер диагностики

1. **`IssueAnalyzer.Analyze(op, thresholdPct)`** — классификация без PI:
   `IssueFlags` (`MissingMass`, `ZeroMass`, `Imbalance`, `ManualInput`, `OpenOperation`),
   `Finding`-и, `IssueLabel` для UI, `LegacyIssue`, `Severity`, `Priority`.
   `RequiresAttention = MissingMass | ZeroMass | Imbalance`. Разбаланс считается только
   при обеих положительных массах и `DeltaPct > thresholdPct`.
2. **`TagSemantics.Infer(tag)` / `Evaluate(start, end, kind, side)`** — эвристика по имени:
   - `Totalizer` — **суточный сумматор**: маркеры накопления `SUM`, `TOT`, `TOTAL`, `ACCUM`,
     `РАСХОД`, `СУМ`, `СЧЕТ`, `METER`, `DAY` (например, `Q_…SUM:T`, `Q_…_DAY:T`); ожидается
     рост; `end < start` → `ResetSuspected`, ожидаемая Δ недействительна. Просто `Q_…FLOW`
     без признака накопления сумматором не считается;
   - `TankMass` (**масса резервуара**, алиас `Inventory = TankMass`): любой сегмент тега
     начинается с `M_` (`M_R5`, `M_E9`, `M_LINEREZ…`), а также `MASS`, `ЗАПАС`, `ОСТАТ`;
     у источника ожидается снижение (`start − end`), у приёмника рост (`end − start`);
     сброс не ищется — снижение у источника нормально;
   - `Level` — **уровень резервуара**: `LEVEL`, `LVL`, `УРОВ`; направление как у массы;
   - `Unknown` — **другой тег** (давление, температура, мгновенный расход и т.п.): направление
     не проверяется, сравнивается `|end − start|`.
   Тип показывается в UI как предположение. На реальной выгрузке
   `A:\asudnn — копия\Просмотр операций_v5 — копия.xlsm` (414 операций, 256 тегов) эвристика
   относит 115 тегов к сумматорам (`Q_…SUM/DAY`), 141 — к массе резервуара (`M_R…`, `M_E…`,
   `M_LINEREZ…`); тегов уровня/прочих среди тегов операций нет. У 172 операций тег не указан
   хотя бы с одной стороны — это штатно обрабатывается `NoTag`/`Suggestions`.
3. **Чтение PI** (`PiReadingService`): ключи `(tag, moment)`, значения и `ArchiveTime`;
   результат кладётся в `PiReadCache`. `DiagnosisBuilder` сам не делает сетевых вызовов.
4. **`TagGraph.BuildContext(op, all)`** — связи тегов через другие операции выбранного периода:
   `Suggestions` (теги того же объекта в других операциях для стороны без тега),
   `RelatedTags` (глубина ≤ 2), `RelatedOperations`.
5. **`DiagnosisBuilder.Build(op, assessment, cache, context, processedAt, options)`**:
   - `SideDiagnosis` для источника и приёмника: состояние, чтения, `SignedTagDelta`,
     `ExpectedTagDelta`, `MassMinusExpected`, `DifferencePct`, `ConfirmedByTag`, `IsStale`,
     `StatusLabel/StatusDetail`, локальные `Finding`-и;
   - сопоставление массы с ожидаемым изменением тега в допуске
     `max(0.05 т, thresholdPct% × max(|масса|, |Δ|))`;
   - правила для нулей/нет массы, разбаланса (обе стороны подтверждены / одна не подтверждена /
     теги не проверены), ручного ввода, незакрытой операции, сброса, устаревания,
     отсутствия тега/данных/ошибки PI;
   - `Verdict` и `NextStep`; `Severity` — максимум важности базовых и PI-выводов.
6. **`ReportBuilder`** — Markdown одного разбора и сводки за выбранный период. `DataLinkCollector` —
   рекурсивный сбор тегов/моментов для DataLink (аналог VBA `findrecursive`).

### Состояния стороны (`SideTagState`)

| Состояние | Смысл |
|---|---|
| `NoTag` | Тег не указан; возможны подсказки `TagContext.Suggestions` |
| `NotRead` | Тег есть, PI ещё не читали |
| `ReadError` | PI вернул ошибку по тегу |
| `NoData` | PI не вернул значение на одной из границ |
| `MassMissing` | Масса стороны отсутствует — подтверждать нечего |
| `ResetSuspected` | Суточный сумматор снизился → сброс/обнуление, арифметическая Δ недействительна |
| `DirectionAnomaly` | Тег массы/уровня резервуара изменился в противоположную ожидаемую сторону |
| `TagUnchanged` | Тег не менялся (|Δ| ≤ 0.05 т); `ConfirmedByTag` = масса тоже ≈ 0 |
| `Confirmed` | Масса ≈ ожидаемому изменению тега в допуске |
| `Inconsistent` | Масса не совпадает с изменением тега (в т.ч. масса 0 при расходе по тегу) |

## 4. PI-слой

- `PiContracts`: `PiReading` (Value, RequestedAt, ArchiveTime, Error), `IPiPointReader.ReadAt`,
  `IPiReaderProvider`, `PiPoint`, `PiSeries`, `PiBoundaryResult`, `PiTrendResult`, `PiReadCache`.
  `ReadAt` не бросает ошибки по тегу — возвращает `PiReading` с `Error`.
- `PiAccess.TryCreate(server, out log)`: AF SDK (reflection, мягкий откат) → PI SDK COM.
  `RealPiProvider` — фабрика для UI. `Probe`, `TestRead` — диагностика/`--pitest`.
- `PiSdkComPiReader`: `Servers(name)` → `PIPoints[tag]` → `Data`; `ArcValue` через vtable
  `_PIData` (IID `1CB86961-CE23-11D2-BF1D-0060B0290178`, слот 12) с `rtAtOrBefore = 1`,
  `asynchStatus = null`; при неудаче — 12 попыток IDispatch (тип времени × третий аргумент).
  `RecordedValues` — тоже через vtable `_PIData` (слот 17; 6 аргументов как в Interop.PISDK:
  DateTime/строки PI Time, boundary 3→1→0→2, `""`, `0`, `null`); перебор IDispatch — запасной
  (в т.ч. 24 экспериментальные попытки с прямым порядком `rgvarg`, `[rgvarg forward]`).
  `PIValues` перечисляется через vtable `_PIValues` (0 `get_Count`, 1 `get_Item(Int32)`,
  1-based с запасным 0-based), затем IEnumerable/reflection/IDispatch.
  Если `RecordedValues` не сработал (на рабочем PI SDK 1.4.7 — `E_NOTIMPL`), `ReadRange` читает
  архив запасным обратным обходом `ArcValue` (`PiArcValueWalk`): от `to` к `from` по фактическим
  временам `TimeStamp`, шаг на 1 мс назад, лимит 200 000 записей на тег; будущее не запрашивается
  (`to` обрезается до `now`), записи без времени в начале/конце архива обход не роняют (отступ
  1 с до 60/30 раз; при уже собранных точках — конец архива). Ошибка обеих попыток —
  в `PiSeries.Error`.
  `Value` читается через `InvokeMember("Value")`; `ArchiveTime` — `TimeStamp`, затем `Timestamp`;
  `PITime` разворачивается в дату через `LocalDate`/`UTCSeconds`/`UTCFileTime`
  (`PiDiagnostics.TryReadPiTime`), если свойства нет — `null` (не подменяется запрошенным
  временем). При отказе чтения архива диагностика пишется в
  `%AppData%\OpsVizRework\pi-range-error.txt` (секции дописываются по упавшим тегам); значение
  и время доступны в `--pitest`.
- `AfSdkPiReader`: загрузка `OSIsoft.AFSDK.dll` из GAC/PIPC, `RecordedValue(moment, AtOrBefore)`,
  значение и `Timestamp`; на рабочей машине ожидаемо недоступен в .NET 8 → откат на COM.
- `PiTrend.Read`: равномерная сетка `pointsPerTag` (по умолчанию 120, включая концы),
  `RequestedAt` и фактический `Timestamp`; ошибка тега останавливает только его.
- `PiTrend.ReadAll` + `PiReadingService.ReadTrendAllAsync`: **все архивные записи** тегов за
  `[from, to]` через `IPiPointReader.ReadRange(tag, from, to)` — без сетки, лимита 120 точек
  и прореживания; те же лимит 24 тега, прогресс/отмена/ошибки по тегам. Старый sampled-путь
  сохранён для совместимости и модульных тестов.
- `PiSdkComPiReader.ReadRange`: `PIData.RecordedValues(start, end, boundary)` через сырой
  IDispatch (перебор 3/2/4 аргументов, VT_DATE/BSTR, boundary из Interop `PIBoundaryTypeConstants`
  или кандидаты 1,2,0,3,4; коллекция PIValues — `IEnumerable`/`Count+Item`/IDispatch).
  `AfSdkPiReader.ReadRange` — reflection `RecordedValues` (AFValues). `DemoPiArchive.ReadRange` —
  минутная сетка + точки вокруг сброса (17:00:00/17:00:01), т.е. >120 записей за сутки.
  Живой COM/AF `ReadRange` на машине разработки не проверялся; при отказе возвращается
  `PiSeries.Error` с перечнем попыток (не тихий пустой успех).
- `PiReadingService`: фабрика и чтения в `Task.Run` (COM создаётся и используется в одном
  фоновом потоке), отмена, прогресс, освобождение ридера, дедупликация ключей/тегов, лимит 24 тега.

> Время архива и запрошенные моменты считаются в локальном времени, как в PI SDK/старом коде.
> Если на работе `--pitest` покажет сдвиг времени архива на часовой пояс — нормализацию
> нужно добавить в `PiDiagnostics.ToArchiveTime`/ридеры.

## 5. Данные

- **SQL**: `TransferQuery.Sql` — проверенный SELECT; `SqlTransferLoader.Load` → SqlClient,
  при ошибке `OleDbTransferLoader` (SQLOLEDB); `NormalizeConnectionString` убирает Provider
  и добавляет `Encrypt=False;TrustServerCertificate=True`. `AuditLoader` — `oms.Audit` c
  `TRY_CONVERT(uniqueidentifier, …)` и chunking 300, оба провайдера.
- **Excel**: `ExcelOperationsReader` — поиск заголовков в первых 60 строках, нормализация
  заголовков (регистр, ё/е, пунктуация), xlsx/xlsm/xls через ExcelDataReader; ручные массы,
  отрицательные → null, ноль сохраняется; номера строк 1..N.
- **CSV**: `OperationsCsv` — 14 колонок старого формата, `;`, UTF-8 BOM, ru-десятичная запятая;
  `Csv` — общий writer. При ручном вводе в CSV эффективная масса пишется в «Источник/Приемник»,
  ручной ввод — в свои колонки; при чтении ручной ввод замещает массу, приборная для этой
  стороны неизвестна (ограничение старого формата).
- **Демо**: `DemoDataset.CreateAt(shiftStart)` — 12 операций предыдущих/заданных
  операционных суток; `DemoPiArchive` — детерминированные функции значений от времени:
  линейные участки, сброс сумматора в `ResetAt`, устаревшее значение с `ArchiveTime` на 1 ч
  раньше запроса; `DemoPiProvider`/`DemoPiReader` реализуют те же интерфейсы, что и реальный PI;
  `AuditEntries` — синтетический аудит. `BuildBoundaryCache` — готовый кэш для selftest/тестов.
- **DataSnapshot**: операции + происхождение (`Demo/Database/File/Empty`), заголовок, путь,
  период, `LoadedAt` (используется как «время разбора» для незакрытых операций).

## 6. UI

- `MainViewModel` — единое состояние: `Operations` (отфильтрованные по периоду `OperationRow`),
  `SelectedRow`, `Mark`, `Period`, `Settings`, `Pi`, `PiCache`, страницы/события/навигация.
  Тяжёлые операции — `Task.Run`; коллекции обновляются в UI-потоке. `OperationRow` кэширует
  отформатированные поля и обновляется при смене допуска/настроек.
- `MainWindow` — тёмная шапка (три вкладки по центру, бейдж источника/ДЕМО, настройки/справка;
  логотип и название в шапке убраны в 3.0.1),
  панель периода и данных, контент страницы + инспектор 444 px, статус-бар. Страницы
  создаются один раз с `MainViewModel`; переключение — `PageChanged`.
- `OperationsPage` — стартовая вкладка: таблица/поиск/фильтры/отметки/экспорт (отдельная
  страница «Обзор» удалена в 3.1.0 как дублирующая; общие конвертеры вынесены в
  `ViewModels/PageConverters.cs`); `InspectorView` — карточка разбора;
  `TrendsPage` + `TrendChart` — график и таблица;
`SchemaPage` + `GraphView` + `Core/Graph` — схема.

### Схема и переход по цепочке

- `FlowGraph` — раскладка и агрегаты; `FlowNode.InMass` = сумма масс приёмников входящих
  операций, `OutMass` = сумма масс источников исходящих; `FlowEdge.Mass` = максимум сторон
  (для толщины/подписи).
- `GraphObjectKind` — только два типа, как в БД I-OMS: `Tank` («Резервуар (tank)») и `Unit`
  («Установка (unit)»). Отдельного типа «линия» нет: виртуальные линии/трубопроводы относятся
  к `unit`. Тип для оформления определяется по названию: резервуар/РВС/ёмкость/хранилище → tank,
  остальное → unit; в карточке пишется «ТИП ОБЪЕКТА: …», в легенде — «тип объекта:».
- `GraphNavigation.BuildFullGraph/NeighborhoodNames/ChainNames` считают соседей и цепочку
  по **полному** графу за период (без учёта скрытых объектов, но с фильтром продукта и
  группировкой). `SchemaPage.OnFocusRequested` (двойной клик ЛКМ) скрывает всё, кроме
  `NeighborhoodNames`; повторный двойной клик по соседу снова считает соседей в полном
  графе, поэтому цепочка раскрывается дальше, а не упирается в «тупик». На время перехода
  overlay-карточка скрывается, чтобы не заслонять узлы; одинарный клик снова её открывает.
  `OnOnlyRequested(chain: true)` использует `ChainNames` по полному графу.
- Диалоги: `PeriodDialog`, `SettingsWindow`, `HelpWindow`, `ErrorDialog`, `AuditWindow`.
- Стили: `Styles/Theme.axaml` (палитра), `Styles/Controls.axaml` (классы), `Styles/Icons.axaml`
  (векторные иконки), `Palette` (продукты, отметки, серии, важность), конвертеры.

### Тренд

`TrendChart` — собственный контроль (`Control.Render`): расчёт nice-тиков, автомасштаб по
видимым сериям для каждой оси/панели, отрисовка сетки, серий, окна операции, маркеров
сброса, перекрестия и readout. Взаимодействие: wheel zoom к курсору, left-drag выделение →
зум, right-drag пан, double click сброс.

`TrendsPage` (3.1.0): панель тегов — **сверху на всю ширину** (тулбар с поиском/«Все»/«Снять»/
провайдером/кнопкой чтения, горизонтальная лента карточек 344×80 с гориз. скроллом при многих
тегах, строка статуса/прогресса); ниже `MainAreaHost` на всю ширину — график (`Height` по
режиму/числу видимых) и таблица значений. Страница хранит серии/видимость/оси, читает PI через
`vm.Pi.ReadTrendAllAsync`, показывает readout, таблицу, ошибки и CSV.

Таблица/CSV: строки — объединение всех моментов архивных записей видимых тегов; в ячейке —
последняя архивная запись тега не позже этого момента (линейный проход по отсортированным
точкам, без O(rows×points)); подсказка показывает, на какой момент взята запись. `TagColumnMaxWidth`
поднят до 900, чтобы 1–2 тега занимали всю ширину страницы.

## 7. Потоки и устойчивость

- Загрузка файла/БД/демо и чтение PI — асинхронно; `IsBusy` блокирует кнопки, статус-бар и
  прогресс информируют; отмена чтения тренда через `CancellationTokenSource`.
- Ошибки загрузки → `ErrorDialog` с копируемым текстом + `app.log`/`crash.log`; прежние данные
  остаются на экране. Ошибки одного тега PI не роняют остальные.
- `AppDomain.UnhandledException`, `TaskScheduler.UnobservedTaskException`,
  `Dispatcher.UIThread.UnhandledException` логируются; окно не должно закрываться от сбоя
  обработчика. Обработчики страниц оборачивают рискованные действия в try/catch.
- Настройки пишутся атомарно (tmp → move); битый JSON → значения по умолчанию.
- `--data-dir` изолирует настройки/логи/тесты от рабочего `%AppData%`.

## 8. Тестируемость

- Ядро не зависит от UI; демо-набор — детерминированный «стенд» для диагностики и тренда.
- `IPiPointReader`/`IPiReaderProvider` подменяются fake-реализациями (PiTests), `DemoPiProvider`
  используется для интеграционных сценариев.
- `--selftest --demo` прогоняет весь конвейер (демо → PI → диагностика → Markdown) без окна.
- UI проверяется вручную через CUA (скриншоты, клики, значения в AccessibilityTree) —
  см. `docs/QA_REPORT.md`.

## 9. Осознанные ограничения

- Парки/PDI не переносились.
- Тип тега — эвристика по имени; неизвестные теги не штрафуются за направление.
- При сбросе сумматора арифметическая Δ не используется; автоматической «склейки» расхода
  до/после сброса нет — разбор отправляет в тренд и просит проверить участки.
- DataLink CSV сохраняет совместимость со старым форматом и нормализацией 08:01/07:59:59.
- Живой SQL/PI требует проверки на рабочей машине; см. README и QA.
