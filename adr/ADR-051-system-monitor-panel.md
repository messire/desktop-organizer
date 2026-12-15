# ADR-051: Панель системного монитора (Rainmeter-подобная)

**Статус:** Accepted (2026-12-14) — реализовано на ветке `claude/project-thread-jobbdv` (Stage 0 `tools/sysmon-probe` + пакеты P1–P5 [плана](../docs/PLANS/system-monitor-plan.md)); критерий плана — 0 errors / 0 warnings, тесты зелёные; проверка на живом Windows 10/11 — только вручную (не блокер, см. «Manual verify»). Amends [ADR-024](ADR-024-versioned-json-persistence.md) (revision 1: `pages.items[].systemMonitor`, с явного поштучного разрешения пользователя 2026-12-14), расширяет инвариант «P/Invoke только за `INativeApi`» (раздел D-2) без исключений. Использует решения [ADR-001](ADR-001-desktop-integration.md), [ADR-007](ADR-007-system-icons-panel-window-type.md), [ADR-034](ADR-034-explorer-restart-recovery.md), [ADR-037](ADR-037-permonitor-v2-dual-mode-desktop-scale.md), [ADR-049](ADR-049-desktop-band-top-level-fence-panels.md)
**Дата:** 2026-12-14
**Источник:** [docs/PLANS/system-monitor-plan.md](../docs/PLANS/system-monitor-plan.md), результаты замера [docs/PLANS/system-monitor-g0-results.md](../docs/PLANS/system-monitor-g0-results.md), `tools/sysmon-probe`.

---

## Контекст

У пользователя есть скин Rainmeter: часы, диски, загрузка по ядрам, сеть, top-10 процессов по CPU/GPU/RAM, LAN/WAN IP, ping, карта мира. Нужно то же внутри DesktopOrganizer — как ещё один вид окна на рабочем столе, привязанный к странице ([ADR-004](ADR-004-phase5-pages-snapshots-multimonitor.md)).

**Жёсткое требование — стоимость уровня Rainmeter или ниже.** Замер на машине пользователя (Windows 11 build 26300, 16 логических ядер, ~340 процессов): скин пользователя в Rainmeter стоит **1.2 % CPU, 77 МБ WS, 90 МБ private**. Ориентир для модуля — ≈0.1–0.5 % CPU и единицы МБ сверх уже работающего приложения. Отсюда запреты: WMI, `System.Diagnostics.PerformanceCounter`, `Process.GetProcesses`/`System.Management` (тяжёлые, аллоцирующие, с непредсказуемыми пиками); любая работа, когда монитор не виден.

### Рассмотренные варианты

| Вариант | Итог |
|---|---|
| **Модуль внутри приложения** (нативные источники, окно в desktop-слое, как fence) | **Выбран пользователем 2026-12-14.** Переиспользует встраивание, DPI-шкалу, страницы, локализацию, дизайн-систему, трей и persistence; WPF уже загружен, поэтому маргинальная стоимость мала (подтверждено G0) |
| Отдельный helper-процесс (свой рендер, IPC) | Fallback, **не понадобился**: гейт G0 — рендер in-proc укладывается в бюджет. Стоил бы второй рантайм .NET/WPF (десятки МБ), IPC, второй жизненный цикл и ещё один процесс в установке |
| Хостинг скинов Rainmeter | **Отвергнут:** Rainmeter — GPL-2.0, проект — MIT (с 2026-11-21); линковка/встраивание его кода или API несовместима с лицензией, а запуск чужого процесса не даёт ни интеграции со страницами, ни управления стоимостью |
| Переписать стек (нативный C++/Direct2D, WinUI) | **Отвергнут:** причина — паритет с Fences и единая кодовая база; выигрыш в CPU на фоне измеренных 0.015–0.05 % не нужен |

## Решение

### D-1. Нативные источники — только дешёвые, без WMI/PerformanceCounter

| Метрика | Источник | Каденс (production) |
|---|---|---|
| CPU по ядрам | `NtQuerySystemInformation(SystemProcessorPerformanceInformation)`, дельты per-core | 1 с |
| Процессы (top-10 CPU/RAM) | `NtQuerySystemInformation(SystemProcessInformation)` в переиспользуемый буфер (рост ×2 по `STATUS_INFO_LENGTH_MISMATCH`), дельты по ключу `(PID, CreateTime)` (переиспользование PID не даёт «скачка»), частичный отбор top-10 без LINQ, имя материализуется в `string` только при входе в top-10 | 2 с |
| GPU (top-10) | **PDH «GPU Engine»** (`\GPU Engine(*)\Utilization Percentage`, агрегирование по `pid_N`) — выбор по G0, см. D-8 | 2 с |
| Сеть | `GetIfTable2` (выбор активных интерфейсов, `FreeMibTable`) раз в 60 с + `GetIfEntry2` по выбранным | 1 с |
| Диски | `GetDiskFreeSpaceExW` по фиксированным дискам (`GetLogicalDrives` + `GetDriveTypeW`) | 30 с |
| Ping | `IcmpSendEcho2` async (event + `RegisterWaitForSingleObject`, таймаут 1000 мс) | 5 с |
| LAN IP | `GetAdaptersAddresses` | 60 с |
| Память (общая загрузка RAM) | `GlobalMemoryStatusEx` | с процессным тиком (2 с) |
| WAN IP | один HTTPS GET, см. D-6 | 15 мин, **выкл. по умолчанию** |

DNS-разрешение хоста ping — асинхронное (`Dns.GetHostAddressesAsync`, не более одного запроса в полёте; IP-литерал разбирается на месте); ожидание никогда не блокирует поток сэмплирования. Ошибки источников (диск недоступен, защищённый процесс, отказ ICMP) дают «n/a» в блоке/0 в колонке, а не исключение. Каденсы — константы в коде (`IAppSettings` не расширяется).

### D-2. `ISystemMetricsApi` — расширение инварианта, не исключение

Весь P/Invoke новых источников лежит за узким internal-интерфейсом `ISystemMetricsApi` (`Services/Interfaces`), реализация `SystemMetricsApi` — в `Services/Tools/`, сэмплеры — `Services/Tools/SystemMetrics/*Sampler.cs` (порт кода из `tools/sysmon-probe` почти без изменений). Это та же роль, что у `INativeApi` (ADR-003/ADR-022): P/Invoke не просачивается в сервисы и UI, всё подменяется фейком в тестах. Вариант «добавить члены в `INativeApi`» отвергнут: интерфейс уже велик, а его мок есть почти в каждом тесте — раздувание ради изолированной подсистемы. Инвариант **уточнён**: «P/Invoke только за интерфейсом-обёрткой в `Services/Tools/` (`INativeApi` — для оконно-shell-слоя, `ISystemMetricsApi` — для метрик)». Исключений нет: pre-DI доступ не нужен.

### D-3. `SystemMetricsService` — спящий поток, lease'ы, double-buffer

- `ISystemMetricsService.Acquire(SystemMetricsDemand demand, pingHost) → IDisposable` (флаги `Cpu|Processes|Gpu|Net|Disk|Ping|LanIp|WanIp`). **Demand-lease с ref-count:** сэмплер запускается, только если его флаг кем-то запрошен; нет активных lease — выделенный поток спит на событии (**0 % CPU**, ни одного вызова API).
- Один выделенный поток с расписанием дедлайнов (`Slot.NextDue`), без `Task`/`async` в цикле; слияние близких дедлайнов (`MergeWindow` 10 мс) — один пробуждение на несколько сэмплеров.
- **Double-buffered `SystemMetricsSnapshot`:** поток пишет в задний буфер и публикует версию; UI читает `TryCopyLatest(target, ref version)` (версия не изменилась → `false`, ничего не копируется). Steady-state цикл — **0 Б аллокаций** (подтверждено G0: gc0 = 0 без рендера).
- **Без `Dispatcher.BeginInvoke` из сэмплера:** доставку в UI делает UI-`DispatcherTimer` 1 Гц (приоритет `Render`), живущий только пока есть lease. Это исключает очередь сообщений Dispatcher'а и межпоточную гонку Freeze ([ADR-012](ADR-012-performance-and-resilience-hardening.md)).
- Сбой сэмплера изолируется (`SamplerFailures`), не валит поток и соседей.

### D-4. Пауза: страница неактивна / сессия заблокирована или отключена / дисплей выключен

Lease держится, только пока монитор реально виден: страница активна, окно показано, сессия не заблокирована и не отключена (`ISessionLockNotifier`), дисплей включён. Переключение страницы → `Dispose` lease → поток засыпает. **Дисплей:** новый `IDisplayPowerMonitor` (`GUID_CONSOLE_DISPLAY_STATE` через `RegisterPowerSettingNotification`, `INativeApi`) со **своим скрытым окном-слушателем**, существующим только пока есть подписчик, — по тому же правилу, что [ADR-034](ADR-034-explorer-restart-recovery.md) и `SystemThemeProvider`: слушатели друг от друга не зависят, общего «окна-шины» нет. «Dimmed» считается включённым. Критерий DoD: монитор на неактивной странице — Δ CPU ≈ 0.

### D-5. Окно: `SystemMonitorWindow`, не `ChildWindow`

Отдельный тип окна по образцу [ADR-007](ADR-007-system-icons-panel-window-type.md): `SystemMonitorWindow` + `SystemMonitorState` (модель страницы) + `SystemMonitorManager` (страница/видимость/lease). Встраивание в desktop-слой — теми же `IDesktopIntegrationService.EmbedInDesktop` и режимами E/T ([ADR-001](ADR-001-desktop-integration.md), [ADR-049](ADR-049-desktop-band-top-level-fence-panels.md) — удержание в desktop band), позиция/размер — через `DesktopScaleModel` ([ADR-037](ADR-037-permonitor-v2-dual-mode-desktop-scale.md)). **Не `ChildWindow`** (обязательное решение): сборка r0 увидела бы «пустой fence», в который пользователь мог бы бросить файлы (Move-семантика [ADR-009](ADR-009-drag-drop-move-semantics.md)) — см. D-9. Монитор — максимум **один на страницу**; не является панелью, поэтому не участвует в anti-overlap ([ADR-017](ADR-017-panel-anti-overlap-on-drag.md)) и снапшотах раскладки. Команда «Добавить/убрать системный монитор на текущей странице» + раздел настроек (`SystemMonitorSection`, чекбоксы блоков, ping-хост, WAN) — локализовано ([ADR-032](ADR-032-ui-localization.md)), в стиле [ADR-047](ADR-047-unified-design-system.md).

### D-6. Рендер: `DrawingVisual` на блок, перерисовка только изменившихся

`SystemMonitorSurface : FrameworkElement` с `VisualCollection` из `DrawingVisual` по одному на блок. Блок перерисовывается **только при изменении своих данных**: часы — раз в секунду (текст), диски — раз в 30 с, карта — один раз (кэш). Все `Brush`/`Pen` заморожены; статичные подписи — кэш `GlyphRun`; график сети — `StreamGeometry` по кольцевому буферу 60 точек. Без биндингов, `ItemsControl`, анимаций, `Dispatcher`-таймеров на блок. Блоки v1: `clock`, `disks`, `cpu` (до 64 ядер), `net`, `topCpu`, `topGpu`, `topRam`, `ip`, `ping`, `map`.

**Layered-окно подтверждено G0.** Окно монитора — `AllowsTransparency=True`, как fence-панели; Δ CPU рендера 0.016–0.038 % (порог 0.2 %), отличие от opaque — в пределах шума (DWM 0.55 vs 0.50 %). Fallback «opaque-окно» и «отдельный процесс» не нужны.

### D-7. WAN IP — выключен по умолчанию; ping — ICMP к настраиваемому хосту

- **WAN IP:** единственный исходящий запрос к стороннему сервису — HTTPS GET `WanIpProvider.Endpoint` (изначально `https://api.ipify.org`, plain-text; с 2026-12-15 — `get.geojs.io`, см. Amendments; раз в 15 мин, статический `HttpClient`, ответ валидируется как IP-адрес). **По умолчанию выключен** (`wanIp: false`): включается только явным чекбоксом в настройках монитора. Причина — приватность: это единственный сетевой вызов приложения помимо ручной проверки обновлений ([ADR-038](ADR-038-release-engineering.md)) и он раскрывает IP стороннему сервису. Выключенный блок `ip` показывает только LAN-адреса.
- **Ping:** ICMP (`IcmpSendEcho2`) каждые 5 с к хосту `pingHost` (по умолчанию `1.1.1.1`; пустое/пробельное значение → дефолт). Хост — единственная пользовательская строка, уходящая в сеть; DNS — асинхронно (D-1).

### D-8. GPU: PDH «GPU Engine» вместо `D3DKMTQueryStatistics` (по G0)

План допускал два метода и предписывал выбор по замеру. На build 26300 `D3DKMTQueryStatistics` отказал на **всех** запросах (`queryFail`) при стоимости 3.6–4.3 мс/вызов; PDH «GPU Engine» — 0.6–0.9 мс/2 с с правдоподобными значениями. **В продукт перенесён PDH**; D3DKMT-сэмплер не портирован (остался только в `tools/sysmon-probe` как артефакт сравнения). `PdhGetFormattedCounterArrayW` — в переиспользуемый буфер, агрегирование по `pid_N`. Если счётчик недоступен, колонка GPU пуста (ошибка источника — не исключение, D-1).

### D-9. Persistence: ровно одно аддитивное поле `pages.items[].systemMonitor` (revision 0 → 1)

**Явное разрешение пользователя 2026-12-14** на **одно** новое persisted-поле через `schemaRevision` (CLAUDE.md, «Настройки и persistence — ЗАМОРОЖЕНЫ»): `StateEnvelope.CurrentSchemaRevision = 1`, `schemaVersion` остаётся **7**, **без миграции**, golden-фикстура `v7-r1-full.json`. `IAppSettings`/`user.config` не затронуты.

```json
"pages": { "items": [ { "id": "default", "name": "Work",
  "systemMonitor": {
    "geometry": { /* ключи и смысл — как PanelGeometryDto */ },
    "blocks": ["clock","disks","cpu","net","topCpu","topGpu","topRam","ip","ping","map"],
    "pingHost": "1.1.1.1",
    "wanIp": false
  } } ] }
```

**Проверка по правилу аддитивности ADR-024:**

1. только новый опциональный ключ существующего объекта (`PageStateDto`), существующие ключи не меняются — выполнено;
2. отсутствие ключа ⇒ монитора на странице нет, документ байт-в-байт как у r0 (`WhenWritingNull`; отличается только `schemaRevision`); отсутствующие `blocks`/`pingHost`/`wanIp` внутри объекта ⇒ полный набор / `1.1.1.1` / `false`;
3. не «must-understand»: сборка r0 кладёт ключ в `PageStateDto.Extras` и пишет обратно как есть, монитор просто не показывает — ничего неверного с известными данными;
4. терпит устаревание: старая сборка правит известные поля страницы (имя) и сохраняет объект; новая лечит рассогласование (битая геометрия — существующий clamp на экран; неизвестные имена блоков и под-ключи — `[JsonExtensionData]` на `SystemMonitorStateDto`, сохраняются и пропускаются при отрисовке);
5. не envelope-ключ и не новый вид элементов массива (ключ — свойство существующего элемента `pages.items[]`);
6. enum-членов не добавляется (имена блоков — строки, не enum).

Известное следствие: удаление страницы сборкой r0 удалит и монитор (п.4 правила, приемлемо). Снапшоты раскладок (`layoutSnapshots[].panels`) монитор **не** включают; `Restore` снапшота его не трогает.

**Почему не флаг на панели (`panels[].content.monitor` / новый `kind`).** Правило аддитивности п.3 прямо называет анти-примером «новый вид панели, который старая сборка отрисовала бы как обычную». Сборка r0 открыла бы такую запись как обычный fence — пустой, с возможностью положить в него файлы (Move-семантика ADR-009 → файлы пользователя в панели, которую новая сборка потом не откроет как fence). Ключ на странице этого не допускает: r0 его просто не знает и не рисует. Будущие под-ключи `systemMonitor` — новое поле — новое отдельное «да».

### D-10. Карта мира: Natural Earth 110m, public domain

Контуры суши — Natural Earth 1:110m Physical Vectors «Land» (`ne_110m_land`): public domain, разрешение не требуется. Векторный ассет строится в `StreamGeometry` (`WorldMapGeometry`) и рисуется один раз. Атрибуция (добровольная) и условия — в `THIRD_PARTY_NOTICES.md` (раздел «Natural Earth»). Растровая карта и тайловые сервисы не используются (сетевых запросов нет).

## G0 — измерения (Windows 11 build 26300, 16 логических ядер, ~340 процессов, 120 с, warmup 10 с)

| Прогон | CPU сэмплеров Δ | CPU рендера Δ | DWM CPU | Private |
|---|---|---|---|---|
| сэмплеры, без рендера | 0.015 % | — | — | +6.9 МБ к baseline |
| + layered-окно 1 Гц | 0.001–0.050 % | 0.016–0.038 % | 0.55 % | WPF загружен (+85 МБ — в приложении уже есть) |
| + opaque-окно 1 Гц | 0.024 % | 0.018 % | 0.50 % | — |
| Rainmeter (скин пользователя) | — | — | — | **1.2 % CPU, 77 МБ WS, 90 МБ private** |

Стоимость сэмплеров (avg за вызов): cpu 0.04–0.10 мс, proc 3.7–5.2 мс, gpu-pdh 0.6–0.9 мс, gpu-d3dkmt 3.6–4.3 мс (все запросы `queryFail`), net 0.16–0.22 мс, disk 0.15–0.34 мс, ping 0.16 мс, lan 2.3–3.2 мс. Аллокации steady-state — 0 Б. Пороги `proc ≤ 2 мс` и `net ≤ 0.1 мс` из плана оказались завышенно строгими: в пересчёте на CPU это 0.012 % и 0.001 %; суммарный бюджет ≤ 0.3 % выполнен с запасом ×10 — оптимизация сэмплеров не требуется. Итого модуль в **десятки раз дешевле** Rainmeter-скина пользователя. Решения G0: GPU — PDH (D-8); рендер — in-proc layered (D-6); fallback «отдельный процесс» не нужен.

**Открыто (не блокер):** рост private +20 МБ за 120 с в render-прогонах (инициализация WPF vs утечка) — проверяется 10-минутным прогоном `--duration 600 --gpu pdh --render layered`; в продукте — DoD п.2 плана (Δ CPU ≤ 0.5 %, Δ private ≤ 8 МБ с видимым монитором).

## Последствия

**Плюсы.** Монитор в духе Rainmeter без второго процесса и без сторонних зависимостей; стоимость измерена и на порядок ниже эталона; при неактивной странице/блокировке/выключенном дисплее — 0 % CPU; r0-сборка открывает r1-файл writable и ничего не теряет.

**Минусы и ограничения.**
- Файл, записанный сборкой r1, открытой затем сборкой **r0**, монитора не показывает (ключ уходит в `Extras` и возвращается при следующей записи r1 — монитор «на месте»); удаление страницы сборкой r0 удаляет монитор.
- Сборки ≤0.8.0 по-прежнему read-only на v7-файле ([ADR-024](ADR-024-versioned-json-persistence.md), «Известное последствие»); новый разрыв совместимости **не создаётся** — это revision, не major.
- `IAppSettings`/`user.config` не расширены: настройки монитора живут только в `systemMonitor` (набор/порядок блоков, ping-хост, WAN), каденсы — константы. Любое дополнительное поле — отдельное «да».
- Один монитор на страницу; нет снапшотов раскладки монитора; нет per-monitor-DPI рендера сверх возможностей режима Embedded ([ADR-037](ADR-037-permonitor-v2-dual-mode-desktop-scale.md)).
- Структура `SYSTEM_PROCESS_INFORMATION` частично недокументирована: используются только поля, стабильные с Win8 (`WorkingSetPrivateSize`, `CreateTime`), размеры проверены тестом. Защищённые процессы — GPU = 0, без ошибки.
- WAN IP — единственный опциональный внешний вызов (D-7); endpoint — константа кода, смена — правка кода.
- Релиз: новая функция + revision-поле = **minor** (CLAUDE.md «Версии»); номер версии без запроса пользователя не менялся.

**Что не менялось.** `schemaVersion` (7), миграции, `StateEnvelope`-ключи (кроме значения `CurrentSchemaRevision`), `JsonApplicationStateStore`, `IAppSettings`/`user.config`, `LayoutSnapshotService`, протокол записи, `ChildWindow` и его конвейер.

## Manual verify (справочно, не блокер)

Windows 10/11: монитор на двух страницах, переключение страниц (CPU приложения падает до ≈0); блокировка сессии и выключение дисплея; 16+ ядер (бары по ядрам); два монитора с разным DPI (ADR-037); Explorer restart (re-embed, ADR-034); открытие r1-файла сборкой r0 (монитор не виден, после сохранения r0-сборкой и возврата r1 — монитор на месте); WAN IP по включению; смена ping-хоста; 10-минутный прогон `sysmon-probe` на рост private.

## Amendments

### 2026-12-15 — по отзыву на 1.2.0-preview.1

- **WAN IP + местоположение:** `WanIpProvider.Endpoint` = `https://get.geojs.io/v1/ip/geo.json` (бесплатно, без ключа): один HTTPS GET раз в 15 мин даёт и адрес, и примерные координаты (`latitude`/`longitude`). Флаг тот же (`wanIp`, выкл. по умолчанию); запрос по-прежнему один и тот же по частоте. Координаты не сохраняются, живут в памяти (`SystemMetricsSnapshot.HasLocation/Location`). Блок `map` при `wanIp` тоже запрашивает секцию WAN.
- **Карта:** при включённых `ip`/`ping` карта занимает свою область слева (`SystemMonitorSlot.Content`), текст — колонку справа, без наложения. Точка «вы здесь» — равнопромежуточная проекция ассета; пульс — render-side анимация (`AnimationClock`, `DesiredFrameRate` = 12), ставится на паузу при `Stop()` поверхности (страница неактивна, сессия заблокирована, дисплей выключен).
- **График сети:** подписи скоростей в полосе посередине; верхний график начинается от верхней линии полосы, нижний — от нижней (как в эталонном скине), текст не лежит на кривых.
- **Внешний вид (persistence, явное «да» пользователя 2026-12-15):** ревизия схемы 1 → 2, ровно одно аддитивное поле `pages.items[].systemMonitor.appearance` {`accentColor`, `textColor`, `surfaceOpacity`} — те же ключи и смысл, что у панели. Все ключи опциональны, отсутствие = тема приложения; пока ничего не настроено, объект не пишется. Без миграции, golden `v7-r2-full.json`. Сборка ревизии 1 хранит объект в `SystemMonitorStateDto.Extras`. Редактор — тот же `PanelColorEditor`, что у панели, плюс ползунок прозрачности карточек (0.2–1). В high contrast собственные цвета игнорируются.
