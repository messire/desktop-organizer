# План: панель системного монитора (Rainmeter-подобная) — `system-monitor`

Статус: **план** (2026-12-14). Scope: Stage 0 — **M**, Stage 1+ — **XL** (нативный слой + сервис + UI + persistence r1).
Будущий ADR: **ADR-051 «System monitor panel»** + строка в таблице поправок ADR-024 (revision 0→1).

Решения, принятые пользователем (не пересматриваются): модуль внутри текущего WPF-приложения; fallback — отдельный
процесс рендера **только** если Stage 0 покажет дорогой WPF-рендер. Источники: `NtQuerySystemInformation`
(`SystemProcessorPerformanceInformation`, `SystemProcessInformation`), `GetIfEntry2`/`GetIfTable2`, `GetDiskFreeSpaceEx`
(~30 с), `IcmpSendEcho2` async (5–10 с), WAN IP — один HTTP-запрос в 10–15 мин, GPU per-process — `D3DKMTQueryStatistics`
или PDH «GPU Engine» (выбор по замеру), период 2–3 с. **Запрещены:** WMI, `PerformanceCounter`, `Process.GetProcesses`.
Разрешено **одно** аддитивное persisted-поле через `schemaRevision` 0→1 (без major, без миграции).

Бюджет (жёсткое требование): уровень Rainmeter — ≈0.1–0.5 % CPU, единицы МБ.

---

## Stage 0 — measurement spike `tools/sysmon-probe` (делать первым)

Отдельный консольный инструмент по образцу `tools/dpi-probe` (не входит в `DesktopOrganizer.sln`, свои
`Directory.Build.props`/`Directory.Packages.props`, `TreatWarningsAsErrors`, `AnalysisLevel=latest-recommended`, 0 warnings).
Код сэмплеров пишется так, чтобы в Stage 1 перенести его в `Services/Tools/SystemMetrics/` почти без изменений.

### 0.1 Файлы

| Файл | Назначение |
|---|---|
| `tools/sysmon-probe/sysmon-probe.csproj` | `Exe`, `net8.0-windows`, `UseWPF=true` (для `--render`), `AllowUnsafeBlocks`, `InvariantGlobalization`, manifest |
| `tools/sysmon-probe/Directory.Build.props`, `Directory.Packages.props`, `app.manifest` | изоляция от корня репо (копия схемы dpi-probe), PerMonitorV2 |
| `Program.cs` | разбор CLI, warmup, главный цикл, exit code |
| `NativeMethods.cs` | все P/Invoke (`LibraryImport`, blittable-структуры, без маршалинга строк в цикле) |
| `Samplers/ISampler.cs` | `void Sample(long nowTicks)`, `string Name`, счётчики времени вызова |
| `Samplers/CpuCoreSampler.cs` | `SystemProcessorPerformanceInformation`, дельты per-core, массивы на N ядер аллоцируются один раз |
| `Samplers/ProcessSampler.cs` | `SystemProcessInformation` в переиспользуемый буфер (рост ×2 по `STATUS_INFO_LENGTH_MISMATCH`), дельты CPU по ключу (PID, CreateTime) в open-addressing таблице, top-10 CPU/RAM частичным отбором без сортировки/LINQ; имя процесса материализуется в string только при входе в top-10 (кэш по ключу) |
| `Samplers/GpuD3dkmtSampler.cs` | `D3DKMTEnumAdapters2` + `D3DKMTQueryStatistics` (QUERYSTATISTICS_PROCESS_NODE) per process×adapter×node, дельты running time |
| `Samplers/GpuPdhSampler.cs` | PDH `\GPU Engine(*)\Utilization Percentage`, `PdhGetFormattedCounterArrayW` в переиспользуемый буфер, агрегирование по `pid_N` |
| `Samplers/NetSampler.cs` | `GetIfTable2` раз в 60 с (выбор активных интерфейсов, `FreeMibTable`), `GetIfEntry2` раз в 1 с по выбранным |
| `Samplers/DiskSampler.cs` | `GetDiskFreeSpaceExW` по фиксированным дискам (C:, D: — из `GetLogicalDrives`+`GetDriveTypeW`) раз в 30 с |
| `Samplers/PingSampler.cs` | `IcmpCreateFile` + `IcmpSendEcho2` с event-handle и `ThreadPool.RegisterWaitForSingleObject`, раз в 5 с, таймаут 1000 мс |
| `Samplers/LanIpSampler.cs` | `GetAdaptersAddresses` раз в 60 с |
| `Samplers/WanIpSampler.cs` | один `HttpClient` (static), один GET раз в 15 мин; только при `--wan` |
| `Measure/SelfCost.cs` | `GetProcessTimes` своего процесса + `ProcessMemoryCounters` (`K32GetProcessMemoryInfo`: WS, PrivateUsage), `GC.GetTotalAllocatedBytes`, `GC.CollectionCount(0..2)` |
| `Measure/ForeignProcessCost.cs` | CPU%/WS/Private чужого процесса (`Rainmeter.exe`) — **из того же** `SystemProcessInformation`, без `Process`-API |
| `Render/RenderHarness.cs` | WPF-окно 420×900 DIP, `DispatcherTimer` 1 Гц, один `FrameworkElement` с `DrawingVisual` на блок (прототип Stage 1) |
| `Report.cs` | текстовая таблица + строка `RESULT …`, опционально CSV |
| `README.md` | как запускать, интерпретация, сценарий «с Rainmeter / без» |

### 0.2 CLI

```
sysmon-probe [--duration 120] [--warmup 10] [--samplers all|cpu,proc,gpu,net,disk,ping,lan,wan]
             [--gpu d3dkmt|pdh|both|none] [--render none|layered|opaque] [--render-size 420x900]
             [--ping-host 1.1.1.1] [--wan] [--compare Rainmeter] [--baseline] [--csv <path>]
```
- `--baseline` — тот же процесс без сэмплеров (пустой цикл/таймер): даёт фон .NET-рантайма; итоговые пороги считаются по **дельте** к baseline (в приложении рантайм уже загружен).
- `--gpu both` — оба метода в одном прогоне поочерёдно (по `duration/2`), стоимость каждого отдельно.
- `--render layered` — окно `AllowsTransparency=True` (как `ChildWindow`); `opaque` — без layered, для сравнения.
- Каденс (production): CPU per-core 1 с; процессы 2 с; GPU 2 с; net 1 с; диски 30 с; ping 5 с; LAN 60 с; WAN 15 мин.
- Главный цикл: один выделенный поток, `WaitableTimer` (high-res) / `Thread.Sleep` до следующего дедлайна; без `Task`/`async` в цикле.

### 0.3 Формат вывода

```
sysmon-probe 1.0  cores=16  duration=120s  warmup=10s  gpu=both  render=layered
SAMPLER     period  calls  avg_ms  p95_ms  max_ms  alloc_B/call
cpu         1s      120    0.012   0.020   0.05    0
proc        2s      60     0.85    1.30    2.1     0
gpu-d3dkmt  2s      30     …
gpu-pdh     2s      30     …
net / disk / ping / lan …
SELF        cpu%(machine)=0.08  ws=18.4MB  private=9.1MB  Δprivate(run)=+12KB  gc0=0 gc1=0 gc2=0  alloc=3.1KB
BASELINE    cpu%=0.01  ws=16.9MB  private=8.0MB               (если прогонялся --baseline, иначе n/a)
RENDER      frames=120  avg_frame_ms=1.9  cpu%Δ=0.11
RAINMETER   cpu%=0.21  ws=11.2MB  private=6.3MB  (или "not running")
RESULT PASS cpuΔ=0.07 privΔ=1.1MB allocSteady=0 gpuChoice=d3dkmt render=PASS
```
CPU% нормирован на всю машину (как Диспетчер задач): `Δ(kernel+user) / (wall × logicalCores)`.

### 0.4 Пороги pass/fail (exit code 0 = PASS, 1 = FAIL, 2 = ошибка запуска)

| Метрика (steady state, после warmup) | PASS |
|---|---|
| CPU Δ к baseline, все сэмплеры без рендера | ≤ **0.3 %** машины |
| CPU Δ рендера (`--render layered`, 1 Гц) | ≤ **0.2 %**; иначе → G0 решает про `opaque`/отдельный процесс |
| Private bytes Δ к baseline | ≤ **5 МБ**; рост за прогон ≤ **64 КБ** |
| Аллокации в цикле (кроме WAN/ping-колбэка) | **0 Б/тик**; `gc0` за прогон = **0** |
| `cpu` / `net` / `disk` avg | ≤ 0.1 / 0.1 / 1 мс |
| `proc` avg (~300 процессов) | ≤ 2 мс |
| GPU выбранный метод avg | ≤ 5 мс за вызов; иначе GPU-колонка урезается (см. G0) |
| Сравнение с Rainmeter | информационно; цель — сумма Δ ≤ CPU Rainmeter при сопоставимом наборе скинов |

### 0.5 Gate G0 (решение по результатам, фиксируется в ADR-051)

1. **GPU-метод:** дешевле по avg_ms при сопоставимых значениях → в production. Если оба > 5 мс — GPU top-10 считается
   раз в 5 с и/или только для процессов из top-N по CPU (D3DKMT) — фиксируется в ADR.
2. **Рендер:** layered ≤ 0.2 % → in-proc в layered-окне; иначе opaque ≤ 0.2 % → окно монитора без
   `AllowsTransparency` (непрозрачный фон стиля ADR-047); иначе — **fallback: отдельный процесс рендера** (отдельный под-план, не здесь).
3. Любой FAIL по сэмплерам → правка сэмплера и повтор (макс 2 итерации), затем эскалация пользователю.

Ручной прогон (Windows 11): `dotnet run -c Release -- --duration 120 --gpu both --render layered --compare Rainmeter`
при запущенном Rainmeter с эквивалентным скином; затем `--baseline`. Результаты → `docs/PLANS/system-monitor-g0-results.md`.

---

## Stage 1+ — функциональность в приложении

### 1.1 Архитектура

```mermaid
graph TD
  Api["ISystemMetricsApi (internal, Services/Interfaces)\nSystemMetricsApi (Services/Tools) — P/Invoke"] --> Samplers["Tools/SystemMetrics/*Sampler (порт из probe)"]
  Samplers --> Svc["SystemMetricsService (выделенный поток, расписание, lease ref-count)"]
  Svc -->|"double-buffer SystemMetricsSnapshot"| UI["SystemMonitorSurface (FrameworkElement, DrawingVisual на блок)"]
  Mgr["SystemMonitorManager (страница/видимость)"] -->|"Acquire/Dispose lease"| Svc
  Mgr --> Win["SystemMonitorWindow (embed как fence, ADR-001)"]
  Win --> UI
  State["PagesStateMapper + SystemMonitorStateDto"] --> Mgr
```

- **Нативный слой:** узкий internal-интерфейс `ISystemMetricsApi` рядом с `INativeApi` (та же роль: весь P/Invoke за
  интерфейсом, реализация в `Tools/`); вариант «добавить члены в `INativeApi`» отклонён — раздувает моки всех тестов.
  ADR-051 фиксирует это как расширение инварианта, а не исключение.
- **Сервис** (`Services.Abstractions`): `ISystemMetricsService.Acquire(SystemMetricsDemand demand) → IDisposable`
  (флаги `Cpu|Processes|Gpu|Net|Disk|Ping|LanIp|WanIp`), `bool TryCopyLatest(SystemMetricsSnapshot target, ref long version)`.
  Нет активных lease → поток спит на событии (0 % CPU). Сэмплер запускается, только если его флаг кем-то запрошен.
- **Пауза:** lease держится, только пока окно монитора реально видимо: страница активна, окно показано, сессия не
  заблокирована и дисплей включён (`SessionSwitch`/`WM_POWERBROADCAST GUID_CONSOLE_DISPLAY_STATE` — переиспользовать
  существующие уведомления, если есть). Переключение страницы → `Dispose` lease → поток засыпает.
- **Передача в UI:** без `Dispatcher.BeginInvoke` из сэмплера. UI-`DispatcherTimer` 1 Гц (`DispatcherPriority.Render`)
  копирует последний снапшот (версия не изменилась → ничего не делает). Таймер останавливается вместе с lease.
- **Рендер:** один `SystemMonitorSurface : FrameworkElement` с `VisualCollection` из `DrawingVisual` на блок; блок
  перерисовывается **только при изменении своих данных** (часы — раз в секунду только текст; диски — раз в 30 с; карта —
  один раз, кэш `BitmapCache`/замороженный `DrawingImage`). Все `Brush`/`Pen` заморожены, статичные подписи — кэш
  `GlyphRun`; график сети — `StreamGeometry` по кольцевому буферу 60 точек. Без биндингов, `ItemsControl`, анимаций.
- **Окно:** отдельный тип окна по образцу ADR-007 (`SystemMonitorWindow`, `SystemMonitorPanelModel` INPC,
  `SystemMonitorManager`), встраивание в desktop-слой тем же `IDesktopIntegrationService.EmbedInDesktop`, перемещение/
  resize через существующие хелперы панелей; не `ChildWindow` (иначе старая сборка увидит «пустой fence», см. 1.2).
  Layered или opaque — по G0. Максимум **один монитор на страницу**.
- **Блоки v1:** `clock` (время/дата), `disks` (C:, D: — фиксированные диски), `cpu` (бары по ядрам, до 64), `net`
  (график up/down), `topCpu`, `topGpu`, `topRam` (top-10), `ip` (LAN/WAN), `ping`, `map` (статичная карта мира,
  векторный ассет Natural Earth 110m — public domain, лицензия в `THIRD_PARTY_NOTICES`).
- **Настройки:** `IAppSettings`/`user.config` **не трогаем** (заморожены). Всё, что настраивается (набор/порядок
  блоков, ping-хост, WAN вкл/выкл), живёт в одном persisted-поле (1.2). Каденсы — константы в коде.
  UI: команда «Добавить системный монитор на страницу» (контекстное меню рабочего стола/трей/окно настроек) и
  раздел в Customize (ADR-031) с чекбоксами блоков. Все строки — ресурсы локализации (ADR-032).
- **WAN IP:** по умолчанию **выключен** (исходящий сетевой запрос стороннему сервису; влияет на privacy policy
  Store-канала, ADR-050). Endpoint — константа, выбирается в ADR-051 (HTTPS, plain-text ответ).

### 1.2 Persisted-поле (revision 0 → 1) — точное предложение

Правило аддитивности ADR-024 п.3 прямо называет анти-примером «новый вид панели, который старая сборка отрисовала бы
как обычную» — поэтому флаг на `panels[]` (`content.monitor`) **не подходит**: сборка r0 покажет пустой fence, в который
пользователь может бросить файлы (move-семантика ADR-009). Предлагается **один** новый опциональный ключ
`systemMonitor` в элементе `pages.items[]` (у `PageStateDto` уже есть `[JsonExtensionData]`):

```json
"pages": { "items": [ { "id": "default", "name": "Work",
  "systemMonitor": {
    "geometry": { /* ровно те же ключи и смысл, что PanelGeometryDto */ },
    "blocks": ["clock","disks","cpu","net","topCpu","topGpu","topRam","ip","ping","map"],
    "pingHost": "1.1.1.1",
    "wanIp": false
  } } ] }
```
- Отсутствие ключа ⇒ монитора на странице нет (поведение r0 байт-в-байт, `WhenWritingNull`).
- Сборка r0: ключ уходит в `PageStateDto.Extras` и пишется обратно как есть; монитор просто не показывается —
  ничего неверного с известными данными (п.3). Удаление страницы старой сборкой удаляет и монитор (п.4 — допустимо).
- Неизвестные имена блоков и неизвестные под-ключи (`[JsonExtensionData]` на `SystemMonitorStateDto`) сохраняются и
  пропускаются при отрисовке; битая геометрия лечится существующим clamp-ом на экран. Отсутствующие
  `pingHost`/`wanIp`/`blocks` ⇒ дефолты (`1.1.1.1`, `false`, полный набор).
- Снапшоты раскладок (`layoutSnapshots[].panels`) монитор **не** включают; restore снапшота его не трогает (ADR-051).
- Механика: `StateEnvelope.CurrentSchemaRevision = 1`, golden `v7-r1-full.json`, **без** миграции, `schemaVersion`
  остаётся 7. Будущие под-ключи `systemMonitor` = новое поле = новое отдельное «да».

### 1.3 Пакеты (порядок; P1∥P3 параллельно)

| Пакет | Агент | Артефакты |
|---|---|---|
| P1 нативка + сэмплеры | win32-interop-specialist | `Services/Interfaces/ISystemMetricsApi.cs`, `Services/Tools/SystemMetricsApi.cs`, `Services/Tools/SystemMetrics/{CpuCore,Process,Gpu*,Net,Disk,Ping,LanIp}Sampler.cs` |
| P2 сервис | dotnet-services-engineer | `Services.Abstractions/Interfaces/ISystemMetricsService.cs`, `…/Models/SystemMetricsSnapshot.cs`, `…/Enums/SystemMetricsDemand.cs`, `Services/SystemMetricsService.cs`, `Services/WanIpProvider.cs`, DI-регистрация |
| P3 persistence r1 | dotnet-services-engineer | `UI/State/Dto/SystemMonitorStateDto.cs`, `PageStateDto.SystemMonitor`, `PagesStateMapper`, `StateEnvelope.CurrentSchemaRevision=1`, golden `v7-r1-full.json` + golden `README.md` |
| P4 UI | wpf-ui-builder | `UI/Models/SystemMonitorPanelModel.cs`, `UI/ViewModels/SystemMonitorViewModel.cs`, `UI/Views/SystemMonitorWindow.xaml(.cs)`, `UI/Controls/SystemMonitorSurface.cs`, `UI/Rendering/Monitor/*BlockRenderer.cs`, `UI/Services/SystemMonitorManager.cs`, ассет карты, resx-строки, Customize-раздел |
| P5 тесты | tdd-test-engineer | см. 1.4 |
| P6 доки | architecture-documenter | ADR-051, поправка ADR-024 (r1), `adr/README.md`, ROADMAP, `CHANGELOG.md` `[Unreleased]` (minor: новая функция + revision-поле) |

### 1.4 Тесты

- Сэмплеры на фейковом `ISystemMetricsApi`: дельты CPU per-core; переиспользование PID (новый CreateTime ⇒ новый
  процесс, без «скачка»); top-10 при равенствах/менее 10 процессов; рост буфера по `STATUS_INFO_LENGTH_MISMATCH`;
  wrap/сброс счётчиков интерфейса; диск недоступен ⇒ блок «n/a», не исключение; ping timeout.
- Аллокации: `GC.GetAllocatedBytesForCurrentThread()` до/после 100 тиков с фейковым API ⇒ 0 (cpu/proc/net/disk).
- Сервис: нет lease ⇒ ни одного вызова API; lease только `Cpu` ⇒ процессный сэмплер не вызывается; Dispose
  последнего lease ⇒ поток засыпает; `TryCopyLatest` с той же версией ⇒ `false`.
- Persistence: round-trip `systemMonitor` (включая неизвестные блоки/под-ключи); r0-документ без ключа ⇒ байт-в-байт
  (кроме `schemaRevision`); r1-файл, прочитанный «r0-кодом» (тест на `Extras`) ⇒ ключ сохранён;
  `RevisionFixtures_ExistForEveryRevisionUpToCurrent` зелёный; `PersistedGeometryInvarianceTests` без диффа.
- Manager: смена страницы ⇒ lease освобождён/взят; удаление страницы ⇒ монитор закрыт.

### 1.5 Definition of Done

1. G0-результаты записаны; выбранные GPU-метод и режим рендера зафиксированы в ADR-051.
2. In-app прогон (`sysmon-probe`-эквивалент через diag-счётчики или ручной замер Диспетчером задач): Δ CPU приложения
   с видимым монитором ≤ 0.5 %, Δ private ≤ 8 МБ; с монитором на неактивной странице — Δ CPU ≈ 0 (поток спит).
3. Нет WMI/`PerformanceCounter`/`Process.GetProcesses`/`System.Management` (проверка grep в ревью); весь P/Invoke — в `Tools/`.
4. Ровно одно новое persisted-поле `pages.items[].systemMonitor`; `CurrentSchemaRevision == 1`, `schemaVersion == 7`,
   миграций не добавлено; golden `v7-r1-full.json` есть.
5. Все блоки 1.1 отрисовываются; перерисовка только изменившихся блоков (проверка счётчиком перерисовок в тесте Surface).
6. `dotnet build` и `dotnet test` по solution и по `tools/sysmon-probe`: **0 errors, 0 warnings**, без подавлений.
7. ADR-051, поправка ADR-024, ROADMAP, CHANGELOG обновлены.

### 1.6 Риски

| Риск | Нативный/только Windows | Митигация |
|---|---|---|
| Layered WPF-окно перерисовывает всю поверхность через `UpdateLayeredWindow` (software path) | да | замер в G0; opaque-окно; fallback — отдельный процесс |
| PDH «GPU Engine» — тысячи инстансов, дорогой wildcard; D3DKMT требует `OpenProcess` на процесс | да | сравнение в Stage 0; урезание частоты/набора процессов |
| Структуры `SYSTEM_PROCESS_INFORMATION` недокументированы частично, различия Win10/11 | да | только поля, стабильные с Win8 (`WorkingSetPrivateSize`, `CreateTime`), проверка размеров в тесте |
| Защищённые процессы (`OpenProcess` отказ) | да | пропуск без ошибки, GPU = 0 |
| WAN-запрос — приватность/Store policy | нет | по умолчанию выкл., endpoint в ADR |
| Нарушение правила аддитивности при расширении конфигурации | нет | 1.2: только `pages.items[]`, новые под-ключи — новое «да» |

Ручная проверка (Windows 10/11): Stage 0 прогоны; монитор на 2 страницах, переключение страниц (CPU падает до 0);
блокировка сессии/выключение дисплея; 16+ ядер; 2 монитора с разным DPI (ADR-037); открытие r1-файла сборкой r0
(монитор не виден, после сохранения r0-сборкой и возврата r1 — монитор на месте).
