# OpsViz Rework 3.4.3

Исправление чтения архива PI (`RecordedValues`).

## Что показало фото ошибки (3.4.2)

- Тег `1554:M_R318/5:L`, провайдер PI SDK COM, тренд: «прочитано тегов 0 из 1, значений 0,
  с ошибками 1».
- Все 423 попытки `RecordedValues` — `DISP_E_TYPEMISMATCH (0x80020005)`, `argErr=0`,
  включая относительное PI Time `*-Ns`, boundary 3 и полный 6-аргументный вызов
  `(from, to, 3, "", 0, null)`.
- Тот же симптом раньше был у `ArcValue` через IDispatch (2.1.2–2.1.3); рабочим оказался
  только вызов через vtable `_PIData` (раннее связывание, 2.1.4).

## Что изменено

- `RecordedValues` теперь вызывается напрямую через vtable `_PIData` (слот 17; сигнатура и
  типы аргументов — из `Interop.PISDK`), тем же путём, что рабочий `ArcValue`. Пробуются
  `DateTime` (VT_DATE), строки `dd.MM.yyyy HH:mm:ss`, `yyyy-MM-dd HH:mm:ss`,
  `yyyy-MM-ddTHH:mm:ss` и относительное `*-Ns`; boundary `3` (Automatic), затем `1`, `0`, `2`;
  фильтр `""`, ShowFiltered `0`, asynchStatus `null`.
- Коллекция `PIValues` перечисляется через vtable `_PIValues` (`Count`/`Item`), без IDispatch.
- Время архивной записи `PIValue.TimeStamp` (COM-объект `PITime`) читается через `LocalDate`
  или `UTCSeconds` — теперь у точек архива и у значений PI есть фактическое время записи.
- Перебор через IDispatch оставлен запасным. Если снова не выйдет — `pi-range-error.txt`
  запишет попытки vtable и IDispatch; если коллекция пришла, но не разобралась — типы свойств
  `Value`/`TimeStamp` первых записей.

## Что сделать

1. Обновиться до **3.4.3** (`OpsVizRework.exe --version` → `3.4.3.0`).
2. Открыть тренд операции с тегом `1554:M_R318/5:L` (или любой другой) и нажать «Читать из PI».
3. Если всё ок — в карточке тега «загружено N записей», график и таблица заполнены.
   Если снова ошибка — прислать `%AppData%\OpsVizRework\pi-range-error.txt` целиком.

## Ассеты

`OpsVizRework-v3.4.3-win64.zip`, `OpsVizRework-v3.4.3-win64-folder.zip`,
`OpsVizRework-v3.4.3-x86-win32.zip`, `SHA256SUMS.txt`.
