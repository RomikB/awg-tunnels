# AGENTS.md

Справочник для ИИ-агентов и разработчиков, работающих с репозиторием `awg-tunnels`.

## О проекте

`awg-tunnels` — кроссплатформенная десктопная утилита (.NET 10 LTS + Avalonia UI) для управления списком Linux-серверов (Ubuntu 24.04 / 26.04), создания и мониторинга dual-stack WireGuard-туннелей, визуализации топологии сети и тестирования пропускной способности через `iperf3`.

Клиент подключается к серверам по SSH и вызывает привилегированный мастер-скрипт `/usr/local/sbin/awg-master` через `sudo -n` без пароля.

## Стек технологий

- **Клиент:** C#, `.NET 10` (`net10.0`, LTS), `Avalonia UI 11.3.x` (`FluentTheme`, `Avalonia.Controls.DataGrid`), `CommunityToolkit.Mvvm 8.4.x`.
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
│   └── protocol.md                # Контракт CLI/JSON команд awg-master и правила адресации
├── scripts/
│   ├── init.sh                    # Разовая инициализация сервера от root (пользователь, ключ, sudoers, скрипт)
│   └── awg-master.sh              # Мастер-скрипт (v0.4.1), ставится в /usr/local/sbin/awg-master (root:root, 0700)
└── src/
    ├── AwgTunnels.sln
    ├── AwgTunnels.Core/           # Бизнес-логика без зависимости от UI
    │   ├── Models/                # Enums, Server, Tunnel, AppSettings, MasterResponses, BenchmarkModels, WorkspaceExportDto
    │   ├── Storage/               # AppDatabase, ServerRepository, TunnelRepository, BenchmarkRepository, SettingsRepository, WorkspaceTransferService
    │   └── Services/              # ServerValidator, SshKeyService, BootstrapCommandBuilder, SshEndpointResolver,
    │                              # ISshMasterClient, SshMasterClient, MasterScriptParser, Iperf3JsonParser,
    │                              # TunnelAllocator, TunnelOrchestrator, BenchmarkOrchestrator, TopologyLayoutHelper
    ├── AwgTunnels.UI/             # Avalonia UI (MVVM, AvaloniaUseCompiledBindingsByDefault=true)
    │   ├── Controls/              # TopologyCanvas (интерактивный граф с drag/pan/zoom и параллельными дугами)
    │   ├── ViewModels/            # MainWindowViewModel, ServerItemViewModel, ServerEditorViewModel,
    │   │                          # TunnelItemViewModel, TunnelEditorViewModel, BenchmarkRunItemViewModel
    │   └── Views/                 # MainWindow, ServerEditorWindow, TunnelEditorWindow
    └── AwgTunnels.Tests/          # Юнит-тесты Core (парсеры, аллокатор, резолвер, репозитории, оркестраторы, раскладка)
```

Локальная БД SQLite создаётся по пути `%LOCALAPPDATA%\AwgTunnels\awg-tunnels.db` (Windows) или в соответствующем `LocalApplicationData` на Linux/macOS.

## Ключевые архитектурные правила и инварианты

### Серверная часть (`scripts/`)
- Все `*.sh` файлы обязаны иметь окончания строк **LF** (`\n`). Не используйте `readonly VERSION=...` — имя `VERSION` конфликтует с `/etc/os-release` (в `awg-master.sh` используется `SCRIPT_VERSION`).
- Права на `/usr/local/sbin/awg-master`: **`root:root`, режим `0700`** (запуск возможен **только** через `sudo`, прямой запуск возвращает `Permission denied`).
- Правило sudoers `/etc/sudoers.d/awg-tunnels` (`0440`): **не** добавлять устаревший `Defaults:... !requiretty` — он не поддерживается в `sudo-rs` на Ubuntu 26.04.
- `awg-master.sh` поддерживает `self-update` с проверкой `bash -n` до замены файла. При обновлении команд обязательно повышайте `SCRIPT_VERSION` и синхронизируйте `docs/protocol.md`.
- Мастер-скрипт **не устанавливает** системные пакеты (`wireguard-tools`, `iperf3`) автоматически — пользователь ставит их сам, а скрипт возвращает понятную JSON-ошибку при их отсутствии.
- `wg status --json` **никогда не возвращает** приватные ключи.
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
- `AllowedIPs` содержит **только** туннельные адреса противоположной стороны (`<peer_v4>/32, <peer_v6>/128`).
- Выбор внешнего `Endpoint` строгий, без скрытого fallback: `IPv4` → `Ipv4Address`, `IPv6` → `Ipv6Address`, `Домен` → `Domain`.
- Имя Linux-интерфейса (≤ 15 символов): `<proto>-<peer_slug>-<af><dir><idx>`, где:
  - `<proto>`: `wg` (или `awg` в будущем);
  - `<peer_slug>`: slug удалённого сервера (`^[a-z][a-z0-9]{1,4}$`);
  - `<af>`: `4` (IPv4), `6` (IPv6), `d` (домен);
  - `<dir>`: `o` (инициатор), `i` (слушатель), `b` (двусторонний);
  - `<idx>`: `1`, `2`, `3`…
- Создание туннеля транзакционное: сначала создаётся слушающая сторона, потом инициатор; при ошибке на втором сервере первый автоматически откатывается.

### Интерфейс (Avalonia UI)
- В `App.axaml` включена тема `DataGrid` и объявлены `ResourceDictionary.ThemeDictionaries` (`Dark` / `Light`). Используйте `{DynamicResource ...}` вместо захардкоженных hex-цветов для фонов, рамок и текста.
- `AvaloniaUseCompiledBindingsByDefault=true`: указывайте `x:DataType` в шаблонах (для команд из ячеек `DataGridTemplateColumn` используется `x:CompileBindings="False"`).
- В Avalonia `11.3.x` у числовых полей портов и счётчиков используется `ShowButtonSpinner="False"`.
- Для `ComboBox` с динамическими подписями (`Направление` в «Бенчмарках») не вызывайте `Clear()`/`Add()` на коллекции — обновляйте `Label` на стабильных объектах (`BenchmarkDirectionOption`), чтобы не сбрасывался `SelectedItem`.
- `TopologyCanvas` поддерживает drag узлов, панорамирование, масштаб колесом мыши, параллельные квадратичные кривые Безье для нескольких туннелей между одной парой и перерисовку при изменении статусов и темы.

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

- **Поддержка AmneziaWG (`awg`)** — несрочная задача. В коде уже заложены заделы (`TunnelProtocol.AmneziaWg`, `Server.AwgPublicKey`, `Server.HasAwg`, префикс `awg` в `TunnelAllocator`). Потребуется:
  - расширить `scripts/awg-master.sh` командами `awg key-ensure`, `awg create`, `awg delete`, `awg status` с поддержкой параметров обфускации (`Jc`, `Jmin`, `Jmax`, `S1`, `S2`, `H1–H4`) и `awg-quick`;
  - добавить хранение и автогенерацию одинаковых параметров обфускации для обеих сторон туннеля в `AwgTunnels.Core` / SQLite / JSON экспорт-импорт;
  - добавить переключатель `WireGuard` / `AmneziaWG` в `TunnelEditorWindow` и отображение параметров обфускации в Инспекторе.
