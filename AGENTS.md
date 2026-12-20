# AGENTS.md

Справочник для ИИ-агентов и разработчиков, работающих с репозиторием `awg-tunnels`.

## О проекте

`awg-tunnels` — кроссплатформенная десктопная утилита (.NET 10 LTS + Avalonia UI) для управления списком Linux-серверов (Ubuntu 24.04 / 26.04), создания и мониторинга dual-stack WireGuard-туннелей, входных hub-узлов WireGuard и AmneziaWG для клиентских устройств (с `.conf` и QR-кодами), декларативной L3 PBR-маршрутизации по цепочкам серверов, визуализации топологии сети и тестирования пропускной способности через `iperf3`.

Клиент подключается к серверам по SSH и вызывает привилегированный мастер-скрипт `/usr/local/sbin/awg-master` через `sudo -n` без пароля.

## Стек технологий

- **Клиент:** C#, `.NET 10` (`net10.0`, LTS), `Avalonia UI 11.3.x` (`FluentTheme`, `Avalonia.Controls.DataGrid`), `CommunityToolkit.Mvvm 8.4.x`, `QRCoder 1.6.x`.
- **SSH:** `SSH.NET 2026.0.x` (нативные `ConnectAsync` / `ExecuteAsync`).
- **Хранение:** `Microsoft.Data.Sqlite 10.0.x` (локальная БД + JSON экспорт/импорт).
- **Тесты:** `xUnit 2.9.x`, `Microsoft.NET.Test.Sdk 17.14.x`, `xunit.runner.visualstudio 3.1.x`.
- **Серверная часть:** Bash (`#!/usr/bin/env bash`, `set -euo pipefail`, без зависимости от `jq`), Ubuntu 24.04 / 26.04.

## Структура репозитория

```text
awg-tunnels/
├── .gitattributes                 # *.sh text eol=lf (обязательно при работе с Windows)
├── AGENTS.md                      # Этот файл
├── README.md                      # Пользовательская документация и команды запуска
├── docs/
│   ├── protocol.md                # Контракт CLI/JSON команд awg-master и правила адресации
│   └── ingress-and-routing-plan.md # Архитектура и чеклист входных узлов и L3 PBR маршрутизации
├── scripts/
│   ├── init.sh                    # Разовая инициализация сервера от root (пользователь, ключ, sudoers, скрипт)
│   └── awg-master.sh              # Мастер-скрипт (v0.7.0), ставится в /usr/local/sbin/awg-master (root:root, 0700)
└── src/
    ├── AwgTunnels.sln
    ├── AwgTunnels.Core/           # Бизнес-логика без зависимости от UI
    │   ├── Models/                # Enums, Server, Tunnel, IngressModels, RouteModels, AppSettings,
    │   │                          # MasterResponses, BenchmarkModels, WorkspaceExportDto
    │   ├── Storage/               # AppDatabase, ServerRepository, TunnelRepository, IngressRepository,
    │   │                          # RouteChainRepository, BenchmarkRepository, SettingsRepository, WorkspaceTransferService
    │   └── Services/              # ServerValidator, SshKeyService, BootstrapCommandBuilder, SshEndpointResolver,
    │                              # ISshMasterClient, SshMasterClient, MasterScriptParser, Iperf3JsonParser,
    │                              # TunnelAllocator, TunnelOrchestrator, WgKeyGenerator, IngressAllocator,
    │                              # ClientConfigBuilder, IngressOrchestrator, RoutingPlanner, RoutingOrchestrator,
    │                              # BenchmarkOrchestrator, TopologyLayoutHelper
    ├── AwgTunnels.UI/             # Avalonia UI (MVVM, AvaloniaUseCompiledBindingsByDefault=true)
    │   ├── Controls/              # TopologyCanvas (drag/pan/zoom, параллельные дуги, бейджи IN/EXIT, подсветка маршрута)
    │   ├── ViewModels/            # MainWindowViewModel, Server*, Tunnel*, Ingress*, ClientQrViewModel,
    │   │                          # RouteChain*, BenchmarkRunItemViewModel
    │   └── Views/                 # MainWindow, ServerEditorWindow, TunnelEditorWindow,
    │                              # IngressNodeEditorWindow, IngressClientEditorWindow, ClientQrWindow, RouteChainEditorWindow
    └── AwgTunnels.Tests/          # Юнит-тесты Core (парсеры, X25519, аллокаторы, конфиги, маршрутизатор, репозитории, оркестраторы)
```

Локальная БД SQLite создаётся по пути `%LOCALAPPDATA%\AwgTunnels\awg-tunnels.db` (Windows) или в соответствующем `LocalApplicationData` на Linux/macOS.

## Ключевые архитектурные правила и инварианты

### Серверная часть (`scripts/`)
- Все `*.sh` файлы обязаны иметь окончания строк **LF** (`\n`). Не используйте `readonly VERSION=...` — имя `VERSION` конфликтует с `/etc/os-release` (в `awg-master.sh` используется `SCRIPT_VERSION`).
- Права на `/usr/local/sbin/awg-master`: **`root:root`, режим `0700`** (запуск возможен **только** через `sudo`, прямой запуск возвращает `Permission denied`).
- Правило sudoers `/etc/sudoers.d/awg-tunnels` (`0440`): **не** добавлять устаревший `Defaults:... !requiretty` — он не поддерживается в `sudo-rs` на Ubuntu 26.04.
- `awg-master.sh` поддерживает `self-update` с проверкой `bash -n` до замены файла. При обновлении команд обязательно повышайте `SCRIPT_VERSION` и синхронизируйте `docs/protocol.md`.
- Мастер-скрипт **не устанавливает** системные пакеты (`wireguard-tools`, `amneziawg-tools`, `iperf3`, `nftables`, `iproute2`) автоматически — скрипт возвращает понятную JSON-ошибку при их отсутствии. Опциональная установка этих утилит (включая `amneziawg` и `amneziawg-tools` из `ppa:amnezia/ppa` на Ubuntu 24.04 / 26.04) предлагается в конце `scripts/init.sh` (либо через флаги `--install-tools` / `--install-base-tools` / `--install-awg` / `--skip-tools`).
- `wg status --json` и `awg status --json` **никогда не возвращают** приватные ключи.
- В `route sync --manifest-b64 ""` пустая строка означает очистку правил (не читать `stdin`), чтобы вызов из клиента не зависал до таймаута.
- В `iperf3-client` `stdout` и `stderr` разделены, чтобы нефатальные предупреждения `iperf3` (например, `UDP block size exceeds TCP MSS`) не ломали JSON-ответ.

### SSH-подключение и ключи
- **Один общий SSH-пользователь и один общий приватный SSH-ключ** хранятся в глобальных настройках `AppSettings` (по умолчанию `awg-agent`). Режимы: файл ключа или inline-текст, с опциональным паролем.
- Путь к мастер-скрипту фиксирован константой `AppSettings.MasterScriptPath` (`/usr/local/sbin/awg-master`).
- Генерация `ed25519`-ключей и извлечение публичного ключа выполняются через системный `ssh-keygen` (`SshKeyService`).
- `SshMasterClient` использует:
  - пул постоянных SSH-сессий (1 `SshClient` на сервер с `SemaphoreSlim(1, 1)` и автопереподключением при разрыве);
  - собственный DNS-резолвер и fallback `SshEndpointResolver` (порядок `IPv4 → Домен → IPv6`, если `SSH-хост` не задан явно), так как `SSH.NET` сам не перебирает несколько адресов;
  - нативные `await client.ConnectAsync(...)` и `await cmd.ExecuteAsync(...)` без обёрток `Task.Run`;
  - стандартные алгоритмы `ConnectionInfo.KeyExchangeAlgorithms` (не переопределять без явного запроса пользователя).
- Экземпляр `ISshMasterClient` и `TunnelOrchestrator` шарится между `MainWindow` и диалогами, чтобы переиспользовать сессии и писать все команды в общий «Лог команд». На `ShutdownRequested` вызывается `Dispose()`.

### Туннели, адресация и именование
- На каждый сервер создаётся **один** приватный ключ WireGuard (`/etc/wireguard/server.key`, `0600`), который не покидает сервер. Preshared-ключи не используются.
- Внутри каждого туннеля **всегда dual-stack**: `IPv4 /30` (из пула `10.200.0.0/16`) + `IPv6 /126` (из случайного RFC 4193 ULA `/48`).
- `AllowedIPs` для обычных межсерверных туннелей содержит **только** адреса противоположной стороны (`<peer_v4>/32, <peer_v6>/128`); для туннелей в транзитном режиме (`IsTransit = true`) включаются `Table = off` и `AllowedIPs = 0.0.0.0/0, ::/0` (при этом kernel-маршруты `/30` и `/126` сохраняются в `main`).
- Выбор внешнего `Endpoint` строгий, без скрытого fallback: `IPv4` → `Ipv4Address`, `IPv6` → `Ipv6Address`, `Домен` → `Domain`.
- Имя Linux-интерфейса (≤ 15 символов): `<proto>-<peer_slug>-<af><dir><idx>`, где:
  - `<proto>`: `wg` (или `awg` в будущем);
  - `<peer_slug>`: slug удалённого сервера (`^[a-z][a-z0-9]{1,4}$`);
  - `<af>`: `4` (IPv4), `6` (IPv6), `d` (домен);
  - `<dir>`: `o` (инициатор), `i` (слушатель), `b` (двусторонний);
  - `<idx>`: `1`, `2`, `3`…
- Создание туннеля транзакционное: сначала создаётся слушающая сторона, потом инициатор; при ошибке на втором сервере первый автоматически откатывается.

### Входные узлы (Ingress) и маршрутизация (Вариант 2Б)
- Имя входного интерфейса: `<proto>-in-<N>` (`wg-in-1`, `awg-in-1`, …; ≤ 15 символов).
- Пулы входных узлов не пересекаются с межсерверными туннелями: IPv4 `/24` из `IngressIpv4PoolCidr` (по умолчанию `10.210.0.0/16`, шлюз `.1/24`, клиенты `.2/32..254/32`) и IPv6 `/64` из того же ULA `/48` (hextet `0x8001..0xffff`, шлюз `::1/64`, клиенты `::2/128..::fe/128`).
- Приватные X25519-ключи устройств генерируются локально (`WgKeyGenerator`, RFC 7748) и **никогда не отправляются** на сервер (передаётся только `PublicKey`). Обновление пиров на поднятом узле выполняется live через `wg syncconf` (`wg ingress-sync`) или `awg syncconf` (`awg ingress-sync`).
- Для входных узлов AmneziaWG (`awg-in-N`, поддерживаются **только 2.0 и 3.1 по умолчанию**, без 1.0) используется отдельный серверный ключ (`/etc/amnezia/amneziawg/server.key`, `0600`), валидируются `S1–S4`, диапазоны/значения `H1–H4`, а для 3.1 — 32-байтовый Base64 `HeaderProtectionKey` (`S1–S4 ≥ 12`, рекомендуемые `H1–H4 = 1..4`), `RandomTrailers` (сервер + клиенты), `DisableCookies` (только сервер) и `ContentPaddingAddition` (`0..1280` или `min-max`). Клиентские параметры `Jc`, `Jmin`, `Jmax` и CPS-пакеты `I1–I5` **не отправляются** на сервер входящих узлов — они задаются как дефолт на узле и применяются в `.conf` / QR (`ClientConfigBuilder`) с возможностью индивидуального переопределения на устройстве (`IngressClient.AwgClientOverridesJson`). Настройки диапазонов генерации, версии и опций по умолчанию, `MTU` и клиентского `I1` задаются в `AppSettings` (блок «Генерация AmneziaWG» в «Настройках»). Live-reload через `awg syncconf` применяется только при неизменной секции `[Interface]`, а `awg status --json` определяет заголовок интерфейса по смене имени (так как строка интерфейса в `awg show all dump` содержит дополнительные колонки обфускации).
- Маршрутизация — декларативный End-to-End L3 PBR по `from <client_cidr>` с NAT только на Exit-сервере (поддерживается ветвление нескольких клиентских подсетей через один общий туннель):
  - `prio 10050`: `lookup 190` (`RETURN`-маршруты до клиентских подсетей);
  - `prio 10100..10999`: `from <client_cidr> lookup <200..299>` (`FORWARD`-маршруты к следующему туннелю цепочки);
  - изолированная таблица `nftables` `table inet awg_tunnels`: TCP MSS clamping (`maxseg size set rt mtu`), попарная изоляция клиентских подсетей, IPv4/IPv6 (NAT66) `masquerade` на Exit;
  - персистентность после перезагрузки: `/etc/awg-tunnels/routing.conf` (`0600`) + `awg-routing.service` (`awg-master route apply`) + `/etc/sysctl.d/99-awg-tunnels.conf` (`ip_forward=1`, `rp_filter=2`).

### Интерфейс (Avalonia UI)
- В `App.axaml` включена тема `DataGrid` и объявлены `ResourceDictionary.ThemeDictionaries` (`Dark` / `Light`). Используйте `{DynamicResource ...}` вместо захардкоженных hex-цветов для фонов, рамок и текста.
- `AvaloniaUseCompiledBindingsByDefault=true`: указывайте `x:DataType` в шаблонах (для команд из ячеек `DataGridTemplateColumn` используется `x:CompileBindings="False"`).
- В Avalonia `11.3.x` у числовых полей портов и счётчиков используется `ShowButtonSpinner="False"`.
- Для `ComboBox` с динамическими подписями (`Направление` в «Бенчмарках») не вызывайте `Clear()`/`Add()` на коллекции — обновляйте `Label` на стабильных объектах (`BenchmarkDirectionOption`), чтобы не сбрасывался `SelectedItem`.
- `TopologyCanvas` поддерживает drag узлов, панорамирование, масштаб колесом мыши, параллельные квадратичные кривые Безье, бейджи `IN` / `EXIT`, подсветку выбранной цепочки маршрутизации и перерисовку при изменении статусов и темы.
- QR-код клиентской конфигурации (`ClientQrWindow`, `QRCoder`) всегда отображается на контрастной белой карточке в обеих темах.

### Бенчмарки (`iperf3`)
- Поддерживаются TCP/UDP, направления `forward` / `reverse` / `both sequential` / `bidir`, внутренние адреса IPv4/IPv6, матрицы размеров `-l` и скоростей `-b` (для обоих протоколов), 6 диагностических пресетов (`BenchmarkPresets.All`) и смена ролей `SwapClientServer` (клиент/сервер).
- При смене ролей сохранённое направление нормализуется относительно пары `(A, B)` туннеля.

## Команды проверки

```powershell
# Проверка синтаксиса shell-скриптов (из Windows через WSL)
wsl bash -n scripts/init.sh
wsl bash -n scripts/awg-master.sh

# Сборка и тесты
dotnet build src/AwgTunnels.sln --no-restore
dotnet test src/AwgTunnels.sln --no-build

# Запуск десктопного клиента
dotnet run --project src/AwgTunnels.UI/AwgTunnels.UI.csproj
```

Примечание: репозиторий использует **SHA-256** формат объектов Git (`extensions.objectformat=sha256`). Не все GUI-инструменты корректно строят граф для 64-символьных хэшей — сама история `main` линейная.

## Планируемые несрочные доработки

- **Поддержка межсерверных туннелей AmneziaWG (`awg`)** — входные узлы `awg-in-N` уже реализованы; для межсерверных туннелей в коде заложены `TunnelProtocol.AmneziaWg` и префикс `awg` в `TunnelAllocator`. Потребуется:
  - расширить `scripts/awg-master.sh` командой `awg create` (с поддержкой `--transit`, AWG 2.0/3.1) и `awg set-transit`;
  - добавить хранение/генерацию параметров обфускации для обеих сторон межсерверного туннеля и переключатель протокола в `TunnelEditorWindow`.
- **«Обратные» входные ноды (`IngressDirection.OutboundInitiator`)** — когда сервер сам инициирует WireGuard-туннель к внешнему узлу (роутеру/VPS). В БД/моделях уже заложены `IngressNode.Direction`, `IngressClient.RemoteEndpoint`, `KeepaliveSeconds`, `ExtraAllowedIps` и опциональные токены в `wg ingress-sync`.
- **Условные маршруты (Policy / Split Routing)** — в `route_chains` заложено поле `is_default`, чтобы позже добавить альтернативные цепочки/правила (`dst CIDR`, отдельные устройства `/32`, порты/`fwmark`, DNS `nftset`).
