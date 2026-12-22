# AGENTS.md

Справочник по репозиторию `awg-tunnels`. Держите этот файл компактным (лимит правила в Antigravity — **24 000 байт** UTF-8); подробные контракты вынесены в `docs/protocol.md` и `docs/ingress-and-routing-plan.md`.

## О проекте и стек

Десктопная утилита для управления Linux-серверами (Ubuntu 24.04 / 26.04), dual-stack WireGuard-туннелями, входными hub-узлами WireGuard / AmneziaWG (`2.0` / `3.1`) с `.conf` и QR-кодами, декларативной L3 PBR-маршрутизацией по цепочкам серверов, графом топологии и тестами `iperf3`. Клиент ходит по SSH и вызывает `/usr/local/sbin/awg-master` через `sudo -n`.

- **Клиент:** C#, `.NET 10` (`net10.0`), `Avalonia UI 11.3.x` (`FluentTheme`, `DataGrid`), `CommunityToolkit.Mvvm 8.4.x`, `QRCoder 1.6.x`.
- **SSH / БД / Тесты:** `SSH.NET 2026.0.x`, `Microsoft.Data.Sqlite 10.0.x` (SQLite + JSON v2), `xUnit 2.9.x`.
- **Сервер:** Bash (`set -euo pipefail`, без `jq`), Ubuntu 24.04 / 26.04.

## Структура

```text
.gitattributes                  # *.sh text eol=lf
AGENTS.md / README.md
docs/
├── protocol.md                 # CLI/JSON контракт awg-master v0.9.0 и адресация
└── ingress-and-routing-plan.md # Архитектура ingress и L3 PBR (Вариант 2Б)
scripts/
├── init.sh                     # Разовый bootstrap от root + опциональная установка утилит (Ubuntu)
├── init-mikrotik.sh            # Bootstrap Gentoo-посредника для MikroTik REST API (без SSL/пакетов)
├── awg-master.sh               # Мастер-скрипт v0.9.0 -> /usr/local/sbin/awg-master (0700)
└── awg-master-mikrotik.py      # Python 3.12+ (stdlib) агент MikroTik -> /usr/local/sbin/awg-master-mikrotik (0700)
src/
├── AwgTunnels.sln
├── AwgTunnels.Core/            # Models/, Storage/, Services/ (без зависимости от UI)
├── AwgTunnels.UI/              # Avalonia MVVM (Controls/, ViewModels/, Views/)
└── AwgTunnels.Tests/           # xUnit-тесты Core
```

SQLite БД: `%LOCALAPPDATA%\AwgTunnels\awg-tunnels.db` (Windows) или `LocalApplicationData` на Linux/macOS.

## Инварианты

### Серверная часть (`scripts/`)
- Все `*.sh` строго **LF** (`\n`). Не объявлять `readonly VERSION=...` (конфликт с `/etc/os-release`; используется `SCRIPT_VERSION`).
- `/usr/local/sbin/awg-master`: владелец `root:root`, права **`0700`** (запуск только через `sudo`).
- `/etc/sudoers.d/awg-tunnels` (`0440`): **не** добавлять `Defaults:... !requiretty` (ломает `sudo-rs` в Ubuntu 26.04).
- `awg-master.sh` поддерживает `self-update` с проверкой `bash -n`. При изменении команд повышайте `SCRIPT_VERSION` и синхронизируйте `docs/protocol.md`.
- `awg-master.sh` **не ставит** системные пакеты автоматически — возвращает JSON-ошибку. Опциональная установка (`wireguard-tools`, `nftables`, `iperf3`, `amneziawg` + `amneziawg-tools` из `ppa:amnezia/ppa`, без `deb-src`) предлагается в конце `scripts/init.sh` (или флагами `--install-tools` / `--install-base-tools` / `--install-awg` / `--skip-tools`).
- `wg status --json` и `awg status --json` **никогда** не возвращают приватные ключи.
- `route sync --manifest-b64 ""`: пустая строка = очистка правил (не читать `stdin`, иначе зависание до таймаута).
- `iperf3-client`: `stdout` и `stderr` разделены, чтобы предупреждения `iperf3` не ломали JSON.

### SSH-подключение
- **Один общий** SSH-пользователь (`awg-agent`) и приватный ключ в `AppSettings` (файл или inline + опц. пароль). Путь к скрипту фиксирован по `Server.Backend`: `AppSettings.MasterScriptPath` (`Linux`) или `AppSettings.MikroTikMasterScriptPath` (`MikroTik`).
- Генерация/экспорт ключей `ed25519` — через системный `ssh-keygen` (`SshKeyService`).
- `SshMasterClient`: пул сессий (1 `SshClient`/сервер + `SemaphoreSlim(1, 1)` + автопереподключение); свой резолвер `SshEndpointResolver` (`IPv4 → Домен → IPv6`, если `SSH-хост` не задан); нативные `ConnectAsync` / `ExecuteAsync` без `Task.Run`; стандартные `KeyExchangeAlgorithms` (не переопределять без запроса).
- Экземпляры `ISshMasterClient` и `TunnelOrchestrator` шарятся между `MainWindow` и диалогами; на `ShutdownRequested` вызывается `Dispose()`.

### Туннели, адресация и именование
- На сервер — один ключ WG (`/etc/wireguard/server.key`, `0600`) и отдельный ключ AWG (`/etc/amnezia/amneziawg/server.key`, `0600`). На межсерверных туннелях preshared-ключи не используются; для входных узлов поддерживается опциональный per-client `PresharedKey` (`psk=<base64>` в `wg/awg ingress-sync`, флаг `IngressNode.UsePresharedKeys`).
- Внутри туннелей всегда **dual-stack**: IPv4 `/30` (`10.200.0.0/16`) + IPv6 из отдельного пула `Ipv6PoolPrefix` (`/56`, расширяемого до `/52`: по одному `/64` на туннель с адресами `::1/126`, `::2/126`).
- `AllowedIPs`: узкие адреса соседа в обычном режиме; при `IsTransit = true` — `Table = off` и `AllowedIPs = 0.0.0.0/0, ::/0` (kernel-маршруты `/30`, `/126` остаются в `main`).
- Внешний `Endpoint` строгий, без скрытого fallback (`IPv4` / `IPv6` / `Домен`).
- Имя интерфейса (≤ 15 символов): `<proto>-<peer_slug>-<af><dir><idx>` (`wg`/`awg`, slug `^[a-z][a-z0-9]{1,4}$`, `4`/`6`/`d`, `o`/`i`/`b`, `1..`).
- Создание туннеля транзакционное, двухфазное (единообразно для Linux и MikroTik): сначала `wg create` без пира на обеих сторонах (слушатель первым) для получения реального `public_key` каждого интерфейса, затем `wg set-peer` (с откатом обоих интерфейсов при ошибке).
- Для входных узлов реальный `public_key` интерфейса сохраняется в `IngressNode.PublicKey` и используется в `ClientConfigBuilder` / UI (с fallback на `Server.WgPublicKey` / `AwgPublicKey`).

### Ingress и маршрутизация (Вариант 2Б)
- Имя входного интерфейса: `<proto>-in-<N>` (`wg-in-1`, `awg-in-1`, ≤ 15 символов). Поддерживаются входящие hub-узлы (`InboundListener`) и обратные 1-к-1 узлы (`OutboundInitiator`, `ListenPort = 0`, 1 пир с внешним `PublicKey` и `RemoteEndpoint`; для AWG на сервер передаются `Jc/Jmin/Jmax` и `I1..I5`, без `DisableCookies`).
- Пулы не пересекаются с туннелями: IPv4 `/24` из `IngressIpv4PoolCidr` (`10.210.0.0/16`, шлюз `.1/24`, клиенты `.2..254/32`), IPv6 `/64` из отдельного пула `IngressIpv6PoolPrefix` (`/56`, начиная с `:01::/64`). Подсети/шлюзы узлов и адреса клиентов редактируются вручную; при смене подсети узла адреса клиентов пересчитываются сразу, а связанные маршруты помечаются `last_applied_utc = NULL` к перезаливке.
- Приватные X25519-ключи клиентов генерируются локально (`WgKeyGenerator`) и **не отправляются** на сервер.
- **AmneziaWG (`2.0` и `3.1` по умолчанию; `1.0` не поддерживается):**
  - На сервер уходят `S1–S4`, `H1–H4`, а для `3.1` — `HeaderProtectionKey` (`S1–S4 ≥ 12`, `H1–H4 = 1..4`), `RandomTrailers` (сервер + клиенты), `DisableCookies` (только сервер), `ContentPaddingAddition` (`0..1280` или `min-max`).
  - `Jc`, `Jmin`, `Jmax` и CPS `I1–I5` **не отправляются** на сервер входных узлов: это шаблон узла для `.conf` / QR (`ClientConfigBuilder`) с переопределением на устройстве (`IngressClient.AwgClientOverridesJson`; `Jc = 0` убирает `Jc/Jmin/Jmax`).
  - Дефолты генерации задаются в `AppSettings` (блок «Генерация AmneziaWG»).
  - `awg syncconf` применяется только при неизменной секции `[Interface]`; `awg status --json` определяет заголовок интерфейса по смене имени (из-за доп. колонок обфускации в `awg show all dump`).
- **Маршрутизация:** `prio 10050` → `table 190` (`RETURN`), `prio 10100..10999` → `table 200..299` (`FORWARD`), `nftables table inet awg_tunnels` (MSS clamping, изоляция подсетей, IPv4/IPv6 NAT66 `masquerade` на Exit), персистентность через `/etc/awg-tunnels/routing.conf` (`0600`) + `awg-routing.service` + `/etc/sysctl.d/99-awg-tunnels.conf` (`ip_forward=1`, `rp_filter=2`).

### Интерфейс (Avalonia UI) и бенчмарки (`iperf3`)
- Использовать `{DynamicResource ...}` (темы `Dark` / `Light` в `App.axaml`), `x:DataType` (в `DataGridTemplateColumn` для команд — `x:CompileBindings="False"`), `ShowButtonSpinner="False"` у числовых полей.
- В `ComboBox` с динамическими подписями (`BenchmarkDirectionOption`) обновлять `Label`, не делать `Clear()`/`Add()`.
- `TopologyCanvas`: drag/pan/zoom, кривые Безье, бейджи `IN`/`EXIT`, подсветка маршрута. QR-код (`ClientQrWindow`) — всегда на белом фоне.
- `iperf3`: TCP/UDP, `forward`/`reverse`/`both sequential`/`bidir`, IPv4/IPv6, матрицы `-l`/`-b`, 6 пресетов (`BenchmarkPresets.All`), `SwapClientServer`.

## Команды проверки

```powershell
wsl bash -n scripts/init.sh
wsl bash -n scripts/init-mikrotik.sh
wsl bash -n scripts/awg-master.sh
wsl python3 -m py_compile scripts/awg-master-mikrotik.py
dotnet build src/AwgTunnels.sln --no-restore
dotnet test src/AwgTunnels.sln --no-build
dotnet run --project src/AwgTunnels.UI/AwgTunnels.UI.csproj
```

Репозиторий использует **SHA-256** формат Git (`extensions.objectformat=sha256`); история `main` линейная.

## Бэклог (несрочные доработки)
- **Межсерверные туннели AmneziaWG (`awg`)** — добавить `awg create` (`--transit`, AWG 2.0/3.1) и `awg set-transit` в `awg-master.sh`, параметры обфускации и переключатель протокола в `TunnelEditorWindow`.
- **Условные маршруты (Policy / Split Routing)** — в `route_chains` заложено `is_default` для будущих правил (`dst CIDR`, `/32`, порты/`fwmark`, DNS `nftset`).
