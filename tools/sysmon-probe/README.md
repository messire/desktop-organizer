# sysmon-probe — замер стоимости системного монитора (Stage 0)

Отдельный консольный инструмент из [docs/PLANS/system-monitor-plan.md](../../docs/PLANS/system-monitor-plan.md)
(раздел «Stage 0»). Не входит в `DesktopOrganizer.sln`, ничего не меняет в продукте и его состоянии.
Отвечает на вопросы gate G0: сколько стоят сэмплеры в steady state (CPU, private bytes, аллокации, время вызова),
какой GPU-метод дешевле (D3DKMT или PDH), сколько стоит перерисовка окна монитора 1 Гц (layered или opaque),
и как это соотносится с Rainmeter.

Только Windows 10/11, 64-битный процесс. Без прав администратора (защищённые процессы просто пропускаются).

## Запуск

Все команды — из папки `tools/sysmon-probe` (в PowerShell или cmd):

```powershell
cd tools\sysmon-probe

# 1. Baseline: тот же процесс без сэмплеров (пустой таймер 1 Гц). Результат сохраняется в
#    bin\Release\net8.0-windows\sysmon-probe-baseline.txt и используется следующими прогонами.
dotnet run -c Release -- --baseline --duration 120

# 2. Все сэмплеры, оба GPU-метода, без рендера (основная проверка порогов сэмплеров).
dotnet run -c Release -- --duration 120 --gpu both

# 3. Рендер: layered-окно (как ChildWindow), затем opaque — для сравнения.
dotnet run -c Release -- --duration 120 --gpu both --render layered --compare dwm
dotnet run -c Release -- --duration 120 --gpu both --render opaque --compare dwm
```

`--compare dwm` добавляет строку `DWM` (CPU `dwm.exe` за тот же интервал): композиция окна идёт там, а не в нашем процессе,
поэтому layered vs opaque сравнивается по `RENDER cpu%Δ` **и** по `DWM cpu%`.

### Сравнение с Rainmeter

Одна и та же команда (она же — ручной прогон G0 из плана), дважды:

```powershell
dotnet run -c Release -- --duration 120 --gpu both --render layered --compare Rainmeter
```

- **a) Rainmeter закрыт** — строка `RAINMETER` покажет `not running`; это чистая стоимость нашего монитора.
- **b) Rainmeter открыт** со скином, эквивалентным набору блоков монитора (часы, диски, CPU по ядрам, сеть,
  top-процессы, IP, ping) — строка `RAINMETER` даёт его CPU/WS/private за тот же интервал.

Цель (информационно, §0.4): `cpuΔ` сэмплеров + `cpu%Δ` рендера из прогона (a) ≤ `cpu%` Rainmeter из прогона (b).

Во время прогонов машина должна простаивать (закрыть браузер/IDE/игры, не двигать мышь над окном рендера):
фоновые нагрузки искажают CPU-дельты. `--duration` и `--warmup` у baseline и основных прогонов должны совпадать
(стоимость считается разницей к baseline); при расхождении отчёт печатает строку `NOTE baseline was recorded with ...`. Результаты сохранить в `docs/PLANS/system-monitor-g0-results.md`.

### Параметры

| Параметр | По умолчанию | Смысл |
|---|---|---|
| `--duration N` | 120 | steady state, секунд (после прогрева); меньше 60 — статистика CPU ненадёжна |
| `--warmup N` | 10 | прогрев: сэмплеры работают, но не учитываются (JIT, первые дельты). Tiered compilation выключена (`TieredCompilation=false` в csproj): каждый метод сразу JIT-ится оптимизированным при первом вызове, т.е. в прогреве, и не перекомпилируется (tier-0 → tier-1 после 30 вызовов) внутри окна замера |
| `--samplers list` | `all` | `all` или через запятую: `cpu,proc,gpu,net,disk,ping,lan,wan` |
| `--gpu m` | `d3dkmt` | `d3dkmt`, `pdh`, `both` (первая половина steady — D3DKMT, вторая — PDH), `none` |
| `--render m` | `none` | `layered` (`AllowsTransparency=True`), `opaque`, `none` |
| `--render-size WxH` | `420x900` | размер окна рендера в DIP |
| `--ping-host H` | `1.1.1.1` | адрес ICMP (имя резолвится один раз при старте) |
| `--wan` | выкл. | включить WAN IP: один HTTPS GET к `https://api.ipify.org` раз в 15 мин (в прогоне — только при старте) |
| `--compare Name` | — | процесс для сравнения (`Rainmeter` → `Rainmeter.exe`), данные из того же снимка процессов |
| `--baseline` | — | записать baseline (без сэмплеров и без рендера) |
| `--baseline-file P` | рядом с exe | где хранить/читать baseline |
| `--csv P` | — | дополнительно записать таблицу и итоги в CSV |

`gpu`/`--compare` автоматически включают `proc` (они читают тот же снимок процессов).

Коды выхода: `0` — PASS, `1` — FAIL, `2` — ошибка запуска (неверные аргументы, 32-битный процесс,
не совпала раскладка структур, не удалось инициализировать сэмплер).

## Как читать результат

```
sysmon-probe 1.0  cores=16  duration=120s  warmup=10s  gpu=both  render=none  baseline=compare
SAMPLER     period  calls  avg_ms  p95_ms  max_ms  alloc_B/call  est_cpu%
cpu         1s      120    0.012   0.020   0.050   0             0.0001
proc        2s      60     0.850   1.300   2.100   0             0.0027
...
SELF        cpu%(machine)=0.080  samplerThread cpu%=0.040  ws=18.4MB  private=9.1MB  Δprivate(run)=+12.0KB  gc0=0 ...
BASELINE    cpu%=0.010  ws=16.9MB  private=8.0MB  (duration=120s recorded ...)
RENDER      n/a (--render none)
RAINMETER   cpu%=0.210  ws=11.2MB  private=6.3MB  instances=1
VALUES      (последние значения каждого сэмплера — сверить с Диспетчером задач)
CHECK       pass cpuΔ samplers: 0.070% ≤ 0.3% (vs baseline)
...
RESULT PASS cpuΔ=0.070 privΔ=1.1MB allocSteady=0 gpuChoice=d3dkmt render=n/a
```

- **CPU%** везде нормирован на всю машину, как в Диспетчере задач: `Δ(kernel+user) / (wall × логические ядра)`.
- **SAMPLER**: время одного вызова (`avg/p95/max`), аллокации управляемой кучи на вызов (должно быть `0`, кроме `wan`),
  `est_cpu%` — оценка доли машины по суммарному времени вызовов (сэмплеры синхронные, wall ≈ CPU).
- **SELF**: стоимость всего процесса probe за steady state; `samplerThread` — только поток сэмплирования;
  `Δprivate(run)` — рост private bytes от начала до конца steady (утечки); `alloc(loop)` — байты, выделенные в вызовах
  сэмплеров (без WAN); `alloc(loopOverhead)` — байты, выделенные потоком сэмплирования вне вызовов сэмплеров (сам цикл).
  Гейт `alloc in loop` требует `alloc(loop) + alloc(loopOverhead) = 0`.
- **BASELINE**: фон .NET-рантайма. Пороги считаются по **дельте** к нему (в приложении рантайм уже загружен).
  Без baseline-файла CPU сравнивается в абсолютных значениях (строже), а `privΔ` не проверяется.
- **RENDER**: `frames` — тики 1 Гц, `avg_frame_ms` — время UI-потока на перестроение DrawingVisual-ов (без композиции);
  `cpu%Δ = (CPU процесса − CPU потока сэмплеров) − (CPU baseline − CPU потока цикла в baseline)` — включает render-поток
  WPF и `UpdateLayeredWindow`. Baseline уже содержит холостой поток цикла, поэтому вычитается только его «прочая» часть
  (поле `loopcpu` в baseline-файле; файл от старой версии probe без него → `NOTE`, перезаписать baseline).
  **Композиция DWM в `cpu%Δ` не входит** — она выполняется в `dwm.exe`. Для сравнения layered vs opaque запускать оба
  прогона с `--compare dwm` и сравнивать строку `DWM` (без `--compare dwm` отчёт печатает напоминание `NOTE`).
  При `--render` порог CPU сэмплеров считается по потоку сэмплирования, а `privΔ` и `gc0` — только информационные
  (WPF сам по себе аллоцирует и держит память).
- **RAINMETER** (или другое имя из `--compare`): CPU/WS/private процесса за тот же steady state; `not running` — не найден.
- **VALUES**: санитарная проверка корректности — загрузка ядер, top-10 CPU/RAM/GPU, скорость сети, свободное место,
  ping, LAN/WAN IP, счётчики ошибок (`queryFail`, `openFail`, `failures`). Значения должны примерно совпадать
  с Диспетчером задач; `INIT ERROR` у GPU-метода означает, что метод на этой машине не работает.
- **CHECK / RESULT**: пороги §0.4 плана — CPU сэмплеров ≤ 0.3 %, рендер ≤ 0.2 %, `privΔ` ≤ 5 МБ, рост за прогон ≤ 64 КБ,
  аллокации в цикле (сэмплеры + накладные цикла) = 0 Б и `gc0` = 0, avg `cpu`/`net` ≤ 0.1 мс, `disk` ≤ 1 мс, `proc` ≤ 2 мс, выбранный GPU-метод ≤ 5 мс.
  `gpuChoice` — метод с меньшим avg_ms (из тех, что инициализировались). `RESULT` всегда последняя строка.

Решения G0 (GPU-метод, layered/opaque/отдельный процесс) принимаются по этим строкам — см. §0.5 плана.

## Ограничения замера

- `GetProcessTimes`/`GetThreadTimes` квантуются тиком планировщика (~15.6 мс): при `--duration` < 60 с дельты CPU
  порядка 0.01 % — шум. Для решения G0 использовать ≥ 120 с и при сомнениях повторить.
- CPU по ядрам (`SystemProcessorPerformanceInformation`) — только группа процессоров вызывающего потока (≤ 64 ядер).
- Раскладки `SYSTEM_PROCESS_INFORMATION`, `MIB_IF_ROW2`, `IP_ADAPTER_ADDRESSES`, `D3DKMT_QUERYSTATISTICS` (0x328 байт) —
  64-битные; часть проверяется при старте (`layout check failed` → код 2). D3DKMT-раскладка проверяется по факту:
  ненулевые `nodes` и `queryFail=0` в VALUES.
- Данные окна рендера синтетические: меряется стоимость отрисовки/композиции, а не сбора данных.
- Если `wan` включён, первый запрос идёт во время прогрева; его аллокации и колбэк ping (пул потоков) в гейт 0 Б не входят.

## Сборка без запуска (не-Windows)

```bash
dotnet build tools/sysmon-probe -c Release -p:EnableWindowsTargeting=true
```
Требование: 0 warnings, 0 errors (`TreatWarningsAsErrors`, `AnalysisLevel=latest-recommended`), без подавлений.
