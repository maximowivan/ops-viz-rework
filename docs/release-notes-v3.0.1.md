# OpsViz Rework 3.0.1

Патч-релиз к 3.0.0: из верхней панели приложения убраны логотип и блок
«OpsViz / REWORK / разбор операций и трендов».

## Что изменилось

- Шапка стала компактнее: вкладки «Обзор периода», «Операции», «Схема», «Тренды»
  расположены по центру, справа — индикатор источника, «ДЕМО-ДАННЫЕ», настройки и справка.
- Иконка приложения (окно Windows, панель задач) и системный заголовок окна сохранены.
- Функциональность, диагностика, PI/SQL-пути и формат данных не менялись относительно
  [3.0.0](https://github.com/maximowivan/ops-viz-rework/releases/tag/v3.0.0).
- Проверено локально: 320/320 тестов ядра, Release — 0 предупреждений/0 ошибок,
  демо-набор и реальная выгрузка `Просмотр операций_v5 — копия.xlsm` (414 операций, 214
  объектов), GUI-смоук финального exe. Живой SQL Server/PI Collective не проверялись —
  на рабочем ПК используйте `--diagnose` и `--pitest` (см. README).

## Ассеты

| Файл | Что это |
|---|---|
| `OpsVizRework-v3.0.1-win64.zip` | один self-contained `OpsVizRework.exe` (win-x64) |
| `OpsVizRework-v3.0.1-win64-folder.zip` | папка win-x64 (запасной вариант) |
| `OpsVizRework-v3.0.1-x86-win32.zip` | x86-сборка (для 32-битного PI SDK COM) |
| `SHA256SUMS.txt` | SHA-256 архивов |

Настройки и журналы: `%AppData%\OpsVizRework`; старые настройки `%AppData%\OpsViz2`
не читаются и не изменяются. Полное описание — в [README](https://github.com/maximowivan/ops-viz-rework#readme),
[руководстве пользователя](https://github.com/maximowivan/ops-viz-rework/blob/main/docs/USER_GUIDE.md)
и [заметках к 3.0.0](https://github.com/maximowivan/ops-viz-rework/releases/tag/v3.0.0).
