# OpsViz Rework 3.4.1

Диагностическая сборка для полного архива PI: если `RecordedValues` снова не сработает,
приложение само запишет все детали в файл — скриншот не нужен.

## Что изменилось относительно 3.4.0

- При отказе всех попыток `RecordedValues` создаётся файл
  **`%AppData%\OpsVizRework\pi-range-error.txt`**: тег, диапазон, разрядность процесса,
  какие сборки PISDK загрузились, полный список попыток (аргументы, формат времени, boundary,
  wFlags, HRESULT, argErr, текст ошибки). В карточке тега — краткая ошибка и путь к файлу.
- Добавлены варианты вызова по синтаксису PI SDK:
  `RecordedValues(StartTime, EndTime, BoundaryType, [FilterExp], [ShowFiltered], [AsyncStatus])`:
  6 аргументов с пропущенными необязательными (`DISP_E_PARAMNOTFOUND`), с `null`/`false`,
  с `""`/`false`; 4- и 5-аргументные; boundary из Interop PISDK либо 1,2,0,3,4; времена BSTR
  в 7 форматах (`dd.MM.yyyy HH:mm:ss`, `dd.MM.yyyy HH:mm`, `yyyy-MM-dd HH:mm:ss`,
  `yyyy-MM-ddTHH:mm:ss`, `MM/dd/yyyy HH:mm:ss`, `dd-MMM-yyyy HH:mm:ss`,
  `dd/MM/yyyy HH:mm:ss`); поддержка `VT_BOOL`; при отказе wFlags=1 пробуется wFlags=3.
- Схема без пометок проблем и таблица «Операций» по структуре Excel — как в 3.4.0.
- Тесты: 340/340; Release — 0 ошибок/0 предупреждений.

## Что сделать на работе

1. Запустить именно **3.4.1** (`OpsVizRework.exe --version` → `3.4.1.0`).
2. Открыть тренд любой операции (лучше с тегом, который точно есть в архиве).
3. Если ошибка повторится — прислать файл `%AppData%\OpsVizRework\pi-range-error.txt`
   (он маленький, только текст). По нему будет видно, какой именно аргумент/формат не принял
   ваш PI SDK, и поправим вызов точно.
4. Если ошибки нет и в карточках «загружено N записей» — всё работает.

## Ассеты

`OpsVizRework-v3.4.1-win64.zip`, `OpsVizRework-v3.4.1-win64-folder.zip`,
`OpsVizRework-v3.4.1-x86-win32.zip`, `SHA256SUMS.txt`.
