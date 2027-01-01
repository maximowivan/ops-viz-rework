# OpsViz Rework 3.4.2

Исправление чтения архива PI по логу с рабочего ПК.

## Что показал `pi-range-error.txt` (3.4.1)

- Тег `604:Q_SVDOROD_VIX_SUM_DAY:T`, диапазон 31.12.2026 11:00 — 01.01.2027 08:36, 64-бит.
- Все 256 попыток `RecordedValues` (BSTR в разных форматах и `VT_DATE`; 3–6 аргументов) —
  `DISP_E_TYPEMISMATCH`, `argErr=0`.
- Сборки `PISDK`, `PISDKCommon`, `PISDKDlg`, `Interop.PISDK` в процессе не загружены
  (`FileNotFoundException`), т.е. значения boundary берутся из fallback-списка.

## Что изменено

- В рабочем примере OSIsoft/AVEVA для COM:
  `point.Data.RecordedValues('*-6h', '*', 3, "", 0, None)` — время задаётся **относительными
  PI Time строками**, boundary = **3** (Automatic), затем `""`, `0`, `None`.
- Добавлены попытки с относительным временем `*-Ns` от текущего момента (и `*+Ns` для
  будущего), первым boundary идёт `3`; варианты `("", 0, null)`, `("", 0, missing)`, `("", 0)`.
  Абсолютные форматы и прежние варианты сохранены как резервные.
- Диагностика в `pi-range-error.txt` остаётся: если снова ошибка — пришлите файл целиком.

## Что сделать

1. Обновиться до **3.4.2** (`--version` → `3.4.2.0`).
2. Открыть тренд операции.
3. Если ошибка — прислать `%AppData%\OpsVizRework\pi-range-error.txt`.
   Если всё хорошо — в карточках тегов появится «загружено N записей».

## Ассеты

`OpsVizRework-v3.4.2-win64.zip`, `OpsVizRework-v3.4.2-win64-folder.zip`,
`OpsVizRework-v3.4.2-x86-win32.zip`, `SHA256SUMS.txt`.
