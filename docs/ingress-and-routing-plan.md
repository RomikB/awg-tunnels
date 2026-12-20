# План работ: входные туннели (Ingress) и маршрутизация по цепочкам (Вариант 2Б)

Документ фиксирует архитектуру, контракты и поэтапный план внедрения входных WireGuard / AmneziaWG (`2.0` / `3.1`) туннелей для подключения клиентских устройств и End-to-End L3-маршрутизации через существующие межсерверные туннели (`awg-master v0.5.0–v0.7.0`).

---

## 1. Цель и зафиксированные решения

1. **Входные туннели (Вариант 1А — hub + список устройств-пиров):**
   - На выбранном сервере создаётся один или несколько серверных WireGuard-интерфейсов (`wg-in-1`, `wg-in-2`, …).
   - Каждый входной интерфейс имеет свой `ListenPort`, непересекающуюся dual-stack подсеть и список клиентских устройств (`[Peer]`).
2. **Все входные узлы — dual-stack (IPv4 + IPv6):**
   - Каждому клиенту выделяются `IPv4 /32` и `IPv6 /128`.
   - В клиентской конфигурации по умолчанию: `AllowedIPs = 0.0.0.0/0, ::/0`.
   - Выход в интернет на Exit-сервере поддерживает IPv4 (`masquerade`) и IPv6 (`NAT66 masquerade` в `nftables`).
3. **Маршрутизация (Вариант 2Б — End-to-End L3 PBR по `from <cidr>` + NAT только на Exit-сервере):**
   - Поддерживаются цепочки длиной `0` (прямой выход с входного сервера), `1` (`S1 → S2`), `2+` (`S1 → S2 → S3 → …`).
   - Через один и тот же межсерверный туннель могут проходить несколько разных цепочек с ветвлением на транзитном сервере (например, `S1(wg-in-1, wg-in-2) --T12--> S2`, далее `wg-in-1` через `T23` на `S3`, а `wg-in-2` через `T24` на `S4`).
4. **QR-код конфигурации клиента:**
   - В интерфейсе раздела «Клиенты» добавляется отдельная кнопка **«QR-код»**, открывающая модальное окно `ClientQrWindow`.
   - Рендеринг выполняется через NuGet-пакет `QRCoder` (`PngByteQRCode` → Avalonia `Bitmap`) на контрастном белом фоне в обеих темах (`Dark` / `Light`).
   - В окне доступны действия **«Копировать»** и **«Сохранить .conf»**.
5. **Безопасность клиентских ключей:**
   - Приватные ключи устройств генерируются локально в `AwgTunnels.Core` (чистый C#, RFC 7748 X25519).
   - Приватные ключи клиентов **никогда не отправляются** на серверы — на сервер передаются только публичные ключи устройств.

---

## 2. Сетевая архитектура и адресация

### 2.1. Адресные пулы и именование

| Назначение | IPv4 | IPv6 (внутри `Ipv6PoolPrefix` `/48`) | Именование интерфейса (≤ 15 символов) |
|---|---|---|---|
| Межсерверные туннели (без изменений) | `10.200.0.0/16` (`/30` на туннель: `.1`, `.2`) | `/126`, hextet `0x0001..0x7fff` | `<proto>-<peer_slug>-<af><dir><idx>` |
| Входные узлы (Ingress) | `IngressIpv4PoolCidr` (по умолчанию `10.210.0.0/16`, `/24` на узел: шлюз `.1/24`, клиенты `.2/32 .. .254/32`) | `/64`, hextet `0x8001..0xffff` (шлюз `::1/64`, клиенты `::2/128 .. ::fe/128`) | `<proto>-in-<N>` (`wg-in-1`, `awg-in-1`, …) |

Разделение hextet-диапазона (`0x0001..0x7fff` против `0x8001..0xffff`) гарантирует отсутствие пересечений между межсерверными туннелями и клиентскими подсетями в пределах одного случайного RFC 4193 ULA `/48`.

### 2.2. Транзитный режим межсерверных туннелей

Чтобы существующие туннели могли переносить произвольный интернет-трафик, не нарушая собственный SSH и системную таблицу `main`:

- В `[Interface]` добавляется `Table = off` (чтобы `wg-quick` не перенаправлял трафик самого сервера).
- В `[Peer]` устанавливается `AllowedIPs = 0.0.0.0/0, ::/0`.
- Локальные адреса из `Address = 10.200.x.1/30, fd..::1/126` автоматически создают kernel-маршруты до соседа в таблице `main`, поэтому `ping` и `iperf3` между серверами продолжают работать без изменений.

### 2.3. Приоритеты `ip -4 / -6 rule` и таблиц маршрутизации

| Приоритет | Правило / таблица | Назначение |
|---|---|---|
| `0` | `lookup local` | Системная таблица ядра (локальные адреса, `ping`, `iperf3`) |
| `10050` | `lookup 190` | Все `RETURN`-маршруты до клиентских подсетей (как локальные `dev wg-in-N` на входном сервере, так и обратные `dev <prev_tunnel>` на транзитных и Exit-серверах) |
| `10100..10999` | `from <client_cidr> lookup <table 200+>` | Прямые PBR-правила отправки трафика конкретной клиентской подсети в следующий туннель цепочки |

Приоритет `10050` выше `10100+` гарантирует корректный возврат ответных пакетов, честный `traceroute` и отсутствие петель маршрутизации между клиентскими подсетями.

### 2.4. Пример правил для ветвящейся схемы

Схема:
- `wg-in-1` (`10.210.1.0/24`, `fdXX::8001::/64`) на `S1` → `T12` → `S2` → `T23` → `S3` (Exit)
- `wg-in-2` (`10.210.2.0/24`, `fdXX::8002::/64`) на `S1` → `T12` → `S2` → `T24` → `S4` (Exit)

| Сервер | `table 190` (`prio 10050`, RETURN) | `from`-правила (`prio 10100+`, `table 200+`, FORWARD) | `nftables` (`postrouting` NAT, EXIT) |
|---|---|---|---|
| **S1** (вход) | `10.210.1.0/24 dev wg-in-1`<br>`fdXX::8001::/64 dev wg-in-1`<br>`10.210.2.0/24 dev wg-in-2`<br>`fdXX::8002::/64 dev wg-in-2` | `from 10.210.1.0/24` → `default dev T12`<br>`from fdXX::8001::/64` → `default dev T12`<br>`from 10.210.2.0/24` → `default dev T12`<br>`from fdXX::8002::/64` → `default dev T12` | нет |
| **S2** (развязка) | `10.210.1.0/24 dev T12`<br>`fdXX::8001::/64 dev T12`<br>`10.210.2.0/24 dev T12`<br>`fdXX::8002::/64 dev T12` | `from 10.210.1.0/24` → `default dev T23`<br>`from fdXX::8001::/64` → `default dev T23`<br>`from 10.210.2.0/24` → `default dev T24`<br>`from fdXX::8002::/64` → `default dev T24` | нет |
| **S3** (Exit) | `10.210.1.0/24 dev T23`<br>`fdXX::8001::/64 dev T23` | нет (выход по `main`) | `masquerade` для `10.210.1.0/24` и `fdXX::8001::/64` на `wan_v4` / `wan_v6` |
| **S4** (Exit) | `10.210.2.0/24 dev T24`<br>`fdXX::8002::/64 dev T24` | нет (выход по `main`) | `masquerade` для `10.210.2.0/24` и `fdXX::8002::/64` на `wan_v4` / `wan_v6` |

> Для цепочки длиной `0` (прямой выход с `S1`) на `S1` добавляются `table 190` (`dev wg-in-N`) и `EXIT` (`masquerade` на WAN), без `FORWARD`-правил.

### 2.5. `nftables`, `sysctl`, UFW и персистентность

- **Изолированная таблица `nftables` (`table inet awg_tunnels`):**
  - Не модифицирует правила UFW, Docker или системные цепочки; очищается одной командой `nft delete table inet awg_tunnels`.
  - `chain forward`:
    - TCP MSS clamping: `tcp flags syn / syn,rst tcp option maxseg size set rt mtu` (предотвращает зависание HTTPS на многохоповых WG-цепочках).
    - Изоляция клиентских подсетей друг от друга (запрет межподсетевого форвардинга `client_cidr_A → client_cidr_B`).
  - `chain postrouting`:
    - `masquerade` для IPv4 и IPv6 (NAT66) только на Exit-серверах по автоопределённым или явно указанным `wan_v4` / `wan_v6`.
    - Если на Exit-сервере отсутствует IPv6 default route, `route sync` возвращает мягкое предупреждение (без падения IPv4-маршрута).
- **`sysctl` (`/etc/sysctl.d/99-awg-tunnels.conf`):**
  - `net.ipv4.ip_forward = 1`
  - `net.ipv6.conf.all.forwarding = 1`
  - `net.ipv4.conf.<iface>.rp_filter = 2` (loose mode) на задействованных WG-интерфейсах.
- **UFW:** проверка `DEFAULT_FORWARD_POLICY=DROP` в `/etc/default/ufw` — при обнаружении возвращать предупреждение в JSON-ответе `route sync` и `route status`.
- **Персистентность после перезагрузки:**
  - Манифест маршрутизации сохраняется в `/etc/awg-tunnels/routing.conf` (`root:root`, `0600`).
  - Создаётся `systemd`-юнит `awg-routing.service` (`After=network-online.target`), вызывающий `/usr/local/sbin/awg-master route apply`.

---

## 3. Контракт серверного скрипта (`scripts/awg-master.sh` v0.5.0 и `docs/protocol.md`)

Инварианты из `AGENTS.md`: окончания строк **LF**, без зависимости от `jq`, без автоустановки системных пакетов, права `root:root 0700`, обновление `SCRIPT_VERSION="0.5.0"` и синхронизация [protocol.md](file:///c:/Users/RomikB/source/repos/awg-tunnels/docs/protocol.md).

### 3.1. Расширение существующих команд
- **`info --json`**:
  - Добавить `tools.nft` (`true|false`), `tools.ip` (`true|false`).
  - Опционально вернуть `default_wan_v4` и `default_wan_v6` (из `ip -4/-6 route show default`).
- **`wg create`**:
  - Добавить опциональный флаг `--transit`: записывает `Table = off` и `AllowedIPs = 0.0.0.0/0, ::/0`.

### 3.2. Новые команды
- **`wg set-transit --iface <name> --enabled true|false [--peer-ipv4 <cidr>] [--peer-ipv6 <cidr>] --json`**
  - Переводит существующий межсерверный туннель в транзитный режим и обратно без потери ключей и порта (обновляет `Table = off` и `AllowedIPs` в `.conf`, применяет конфигурацию).
- **`wg ingress-sync --iface <name> --ipv4 <gw/24> --ipv6 <gw/64> --listen-port <port> [--peers-stdin] --json`**
  - Читает список активных пиров из `stdin` построчно: `<pubkey> <ipv4/32> <ipv6/128>` (без `jq`).
  - Формат пиров и генерация `.conf` рассчитаны на будущее расширение опциональными параметрами `Endpoint`, `PersistentKeepalive` и дополнительными подсетями в `AllowedIPs` (для «обратных» входных нод `OutboundInitiator`, см. раздел 7.1) без ломки существующего протокола.
  - Если интерфейс уже поднят с теми же адресами и `ListenPort` — применяет изменения пиров через `wg syncconf` без разрыва сессий других подключённых устройств.
  - Иначе создаёт/обновляет `/etc/wireguard/<iface>.conf` (`0600`), поднимает `wg-quick up <iface>` и включает `wg-quick@<iface>`.
- **`route sync --json`**
  - Читает декларативный текстовый манифест из `stdin` с директивами:
    - `RETURN <cidr> <iface>`
    - `FORWARD <cidr> <next_iface> <table_id> <prio>`
    - `EXIT <cidr> <wan_iface|auto>`
    - `MSS <on|off>`
  - Сохраняет манифест в `/etc/awg-tunnels/routing.conf`, обновляет `/etc/sysctl.d/99-awg-tunnels.conf`, атомарно пересобирает правила `ip -4/-6 rule` (в диапазонах `10050` и `10100..10999`), таблицы `190`/`200+` и `table inet awg_tunnels`, включает `awg-routing.service`.
  - В JSON возвращает применённые счётчики и массив `warnings` (например, отсутствие IPv6 default route или `UFW DEFAULT_FORWARD_POLICY=DROP`).
- **`route apply --json`** — повторно применяет сохранённый `/etc/awg-tunnels/routing.conf` (используется `systemd`-юнитом при загрузке).
- **`route status --json`** — возвращает текущие правила `ip rule` / маршруты в диапазонах `awg-tunnels`, статус `table inet awg_tunnels`, состояние `ip_forward` и предупреждения UFW/IPv6.
- **`route clear --json`** — удаляет правила в диапазонах `10050`/`10100..10999`, очищает таблицы `190`/`200+`, удаляет `table inet awg_tunnels`, удаляет `/etc/awg-tunnels/routing.conf` и отключает `awg-routing.service`.

---

## 4. Изменения в `AwgTunnels.Core` и SQLite

### 4.1. Миграции схемы БД (`AppDatabase.InitializeAsync`)
- Безопасные `ALTER TABLE` с предварительной проверкой `PRAGMA table_info(...)`:
  - `tunnels.is_transit INTEGER NOT NULL DEFAULT 0`
  - `servers.has_awg_quick INTEGER NOT NULL DEFAULT 0`
  - `servers.has_nft INTEGER NOT NULL DEFAULT 0`
  - `ingress_clients.awg_client_overrides_json TEXT NULL`
- Новые таблицы:
  - `ingress_nodes` (`id`, `server_id`, `iface_name`, `protocol`, `awg_params_json`, `direction`, `endpoint_family`, `listen_port`, `ipv4_subnet`, `ipv4_gateway`, `ipv6_subnet`, `ipv6_gateway`, `dns_v4`, `dns_v6`, `mtu`, `is_enabled`, `comment`, `created_utc`)
    - Поле `protocol`: `TunnelProtocol` (`WireGuard = 0`, `AmneziaWg = 1`; на первом шаге UI/скрипт реализуют `WireGuard`, поле закладывается сразу, см. раздел 7.3).
    - Поле `awg_params_json`: JSON-объект параметров обфускации `AwgObfuscationParams` (`Jc`, `Jmin`, `Jmax`, `S1`, `S2`, `H1–H4`, расширяемый полями AWG 1.5/2.0 `S3`, `S4`, `I1–I5` без новых миграций БД); для `WireGuard` равно `NULL`.
    - Поле `direction`: `InboundListener = 0` (реализуется сейчас — сервер слушает входящие подключения), `OutboundInitiator = 1` (задел на «обратные» входные ноды, см. раздел 7.1).
    - Поле `listen_port` допускает `0` / `NULL` для `OutboundInitiator`.
  - `ingress_clients` (`id`, `ingress_node_id`, `name`, `private_key`, `public_key`, `ipv4_address`, `ipv6_address`, `remote_endpoint`, `keepalive_seconds`, `extra_allowed_ips`, `is_enabled`, `comment`, `created_utc`)
    - Опциональные поля `remote_endpoint`, `keepalive_seconds`, `extra_allowed_ips` (дополнительные маршрутизируемые LAN-подсети за удалённым роутером) закладываются как задел для `OutboundInitiator` и на текущем этапе остаются `NULL` для обычных клиентов.
  - `route_chains` (`id`, `ingress_node_id`, `name`, `is_default`, `exit_ipv6_enabled`, `is_enabled`, `last_applied_utc`, `comment`, `created_utc`)
    - Поле `is_default` закладывается под будущие условные маршруты (см. раздел 7.2): сейчас у входного узла одна цепочка с `is_default = 1`, позже дополнительные правила (`route_rules`) смогут ссылаться на альтернативные цепочки или прямой выход.
  - `route_hops` (`id`, `route_chain_id`, `hop_order`, `tunnel_id`, `from_server_id`, `to_server_id`)

### 4.2. Новые настройки (`AppSettings`)
- `IngressIpv4PoolCidr` (по умолчанию `"10.210.0.0/16"`)
- `DefaultClientDnsV4` (по умолчанию `"1.1.1.1"`)
- `DefaultClientDnsV6` (по умолчанию `"2606:4700:4700::1111"`)
- Настройки генерации AmneziaWG по умолчанию (`DefaultAwgVersion = V3_1`, диапазоны `AwgJc/Jmin/Jmax/SPadding/S4`, `DefaultAwgMtu = 1360`, `AwgDefaultI1`, `AwgDefaultRandomTrailers`, `AwgDefaultDisableCookies`, `AwgDefaultContentPaddingAddition`)

### 4.3. Модели и репозитории
- Модели: `IngressNode`, `IngressClient`, `RouteChain`, `RouteHop`, `ServerRoutingPlan` (и DTO ответов `route sync` / `route status` в `MasterResponses.cs`).
- Репозитории: `IngressRepository` (узлы и клиенты), `RouteChainRepository` (цепочки и хопы).

### 4.4. Сервисы
- **`WgKeyGenerator`** — генерация пары ключей WireGuard (`privateKey`, `publicKey`) на чистом C# (RFC 7748 X25519) без внешних зависимостей.
- **`IngressAllocator`** — генерация имени `<proto>-in-<N>` (`wg-in-1`, `awg-in-1`, …; ≤ 15 символов, согласовано с `TunnelAllocator`), выделение свободного UDP-порта с учётом занятых портов совместно по всем `tunnels` и `ingress_nodes` (и `wg`, и `awg`), выделение dual-stack подсети `/24` + `/64` (hextet `0x8001..0xffff`), выделение клиентских адресов `.2/32..254/32` и `::2/128..::fe/128`.
- **`ClientConfigBuilder`** — формирование текста клиентского `.conf` с dual-stack `Address`, `DNS` (v4 + v6), опциональным `MTU`, `AllowedIPs = 0.0.0.0/0, ::/0`, `Endpoint` и `PersistentKeepalive = 25`. При `Protocol == AmneziaWg` в `[Interface]` автоматически подставляются параметры обфускации (`Jc`, `Jmin`, `Jmax`, `S1`, `S2`, `H1–H4`, плюс будущие `S3`/`S4`/`I1–I5`), а в `[Peer]` — `Server.AwgPublicKey`.
- **`IngressOrchestrator`** — создание, обновление, включение/отключение и удаление входных узлов и клиентов с синхронизацией через `wg ingress-sync` / `wg delete` и сохранением в SQLite.
- **`RoutingPlanner`** — детерминированный расчёт `ServerRoutingPlan` для каждого сервера на основе всех активных `RouteChain` и `IngressNode`, валидация отсутствия циклов, неразрывности хопов и конфликтов подсетей.
- **`RoutingOrchestrator`** — автоматический перевод задействованных межсерверных туннелей в транзитный режим (`is_transit = true`), транзакционный вызов `route sync` на всех затронутых серверах (включая снятие старых правил с серверов, из которых ветка была переключена), автоматический откат при ошибке на одном из узлов.

### 4.5. Экспорт / импорт рабочего пространства
- Поднять `WorkspaceExportDto.SchemaVersion` до `2` (с сохранением обратной совместимости при импорте файлов `SchemaVersion = 1`).
- Добавить поля `IngressNodes`, `IngressClients`, `RouteChains` в `WorkspaceExportDto` и `WorkspaceTransferService`.
- При `includeSecrets == false` очищать `IngressClient.PrivateKey` (при повторном импорте сохранять существующий локальный приватный ключ, если он совпадает по `PublicKey` или `Id`).

---

## 5. Изменения в `AwgTunnels.UI` (Avalonia 11.3)

Общие требования: использовать `{DynamicResource ...}` (без захардкоженных hex-цветов), `ShowButtonSpinner="False"` для числовых полей, явный `x:DataType` (с `x:CompileBindings="False"` в кнопках ячеек `DataGridTemplateColumn`).

- **Зависимость:** добавить NuGet-пакет `QRCoder` в [AwgTunnels.UI.csproj](file:///c:/Users/RomikB/source/repos/awg-tunnels/src/AwgTunnels.UI/AwgTunnels.UI.csproj).
- **Навигация в `MainWindow`:** добавить пункты меню **«Клиенты»** и **«Маршруты»**.
- **Раздел «Клиенты»:**
  - Верхняя панель / таблица входных узлов (`wg-in-N`, сервер, Endpoint, порт, подсети v4/v6, число устройств, статус).
  - Нижняя таблица устройств выбранного узла (имя, IPv4/IPv6, статус, живые `Handshake` и `RX / TX` из `wg status --json`).
  - Кнопки: `+ Входной узел`, `+ Устройство`, `Конфиг`, **`QR-код`**, `Вкл/Выкл`, `Удалить`.
- **Новые окна-диалоги:**
  - `IngressNodeEditorWindow`: выбор сервера, тип внешнего Endpoint (`IPv4` / `IPv6` / `Домен`), порт (с кнопкой случайного свободного порта), DNS v4/v6, опциональный MTU, комментарий.
  - `IngressClientEditorWindow`: имя устройства, автогенерация ключей и адресов (или ручное указание), комментарий.
  - `ClientQrWindow`: отображение QR-кода на контрастном белом фоне, текстовое превью `.conf`, кнопки **«Копировать»** и **«Сохранить .conf»**.
- **Раздел «Маршруты»:**
  - Таблица цепочек (входной узел, визуальная строка пути `S1 (wg-in-1) → S2 → S3 (Exit)`, режим IPv6 NAT66, статус применения, предупреждения).
  - Кнопка **«Применить маршруты»** с подробным выводом хода синхронизации и предупреждений в общий «Лог команд».
  - `RouteChainEditorWindow`: выбор входного узла → пошаговое добавление существующих туннелей (`0..N` хопов) с автофильтром доступных исходящих туннелей от текущего сервера и защитой от циклов → живое превью пути → переключатель `IPv6 выход (NAT66)`.
- **Интеграция с «Топологией» (`TopologyCanvas`):**
  - Компактные бейджи/индикаторы входных узлов и Exit-узлов на карточках серверов.
  - Подсветка активной (или выбранной) цепочки маршрутизации на графе поверх связей туннелей.

---

## 6. Поэтапный план внедрения

### Фаза 1 — Серверный скрипт и протокол (`v0.5.0`)
- [x] Доработать `scripts/awg-master.sh`: `SCRIPT_VERSION="0.5.0"`, `info --json` (`tools.nft`, `tools.ip`, `default_wan_v4/v6`), `wg create --transit`, `wg set-transit`, `wg ingress-sync`, `route sync|apply|status|clear`, `systemd`-юнит `awg-routing.service`.
- [x] Синхронизировать `docs/protocol.md` с новыми командами и примерами JSON.
- [x] Проверить синтаксис: `wsl bash -n scripts/awg-master.sh` и LF-окончания строк.

### Фаза 2 — Ядро `AwgTunnels.Core` и юнит-тесты
- [x] Добавить миграции SQLite и новые настройки `AppSettings`.
- [x] Реализовать модели, `IngressRepository`, `RouteChainRepository`.
- [x] Реализовать `WgKeyGenerator`, `IngressAllocator`, `ClientConfigBuilder`, `IngressOrchestrator`, `RoutingPlanner`, `RoutingOrchestrator`.
- [x] Обновить `WorkspaceExportDto` (`SchemaVersion = 2`) и `WorkspaceTransferService` (с сохранением обратной совместимости с `v1`).
- [x] Написать тесты: `WgKeyGeneratorTests` (включая тест-векторы RFC 7748), `IngressAllocatorTests`, `ClientConfigBuilderTests`, `RoutingPlannerTests` (включая сценарий ветвления `S1(wg-in-1, wg-in-2) → S2 → S3 / S4`), тесты репозиториев и оркестраторов.
- [x] Проверить `dotnet build src/AwgTunnels.sln` и `dotnet test src/AwgTunnels.sln --no-build`.

### Фаза 3 — UI раздела «Клиенты» и QR-коды
- [x] Подключить `QRCoder` в `src/AwgTunnels.UI/AwgTunnels.UI.csproj`.
- [x] Добавить вкладку «Клиенты», ViewModel и окна `IngressNodeEditorWindow`, `IngressClientEditorWindow`, `ClientQrWindow`.
- [x] Подключить отображение живых `Handshake` / `RX / TX` клиентов из `wg status --json`.
- [x] Проверить сборку и тесты (`dotnet build` + `dotnet test`) и настройку светлой/тёмной тем (QR-код на белой контрастной карточке).

### Фаза 4 — UI раздела «Маршруты» и граф топологии
- [x] Добавить вкладку «Маршруты», ViewModel и конструктор `RouteChainEditorWindow`.
- [x] Реализовать кнопку «Применить маршруты» с транзакционным выполнением и выводом предупреждений.
- [x] Добавить индикаторы входных/Exit-узлов и подсветку выбранного маршрута в `TopologyCanvas`.
- [x] Проверить сборку и тесты (`dotnet build` + `dotnet test`).

### Фаза 5 — Живая проверка и документация
- [ ] Выполнить `self-update` на тестовых серверах до `v0.7.0`.
- [ ] Проверить входной узел AmneziaWG 3.1 (`awg status --json` показывает `UP`/`ACTIVE` и живые `Handshake`/`RX/TX`, работают `RandomTrailers`/`DisableCookies`/`ContentPaddingAddition`, клиентские `Jc`/`Jmin`/`Jmax`/`I1` и их переопределение на устройстве).
- [ ] Проверить простой сценарий `1 хоп` (`S1 → S2 (Exit)`) с подключением реального устройства по QR-коду.
- [ ] Проверить ветвящийся сценарий `S1(wg-in-1, wg-in-2) --T12--> S2 --T23--> S3` и `S2 --T24--> S4` с одного общего туннеля `T12`.
- [ ] Проверить внешний IPv4 и IPv6 (если есть на Exit), `traceroute`, скорость/отсутствие подвисаний HTTPS (MSS clamping), работу `ping`/`iperf3` между серверами.
- [ ] Проверить сохранение маршрутов после перезагрузки одного из серверов (`awg-routing.service`).
- [x] Обновить `AGENTS.md`, `README.md` и `docs/protocol.md` под `awg-master v0.7.0` и опциональную установку утилит в `scripts/init.sh`.

---

## 7. Заделы на будущее (без переделки архитектуры)

### 7.1. «Обратные» входные ноды (`OutboundInitiator`)

Сценарий: WireGuard-туннель инициирует **сам сервер** в сторону внешнего узла (например, домашнего роутера с белым IP / DDNS или стороннего VPS), а трафик с этого узла заходит в цепочки маршрутизации `awg-tunnels` так же, как с обычной входной ноды.

- В `IngressNode` сразу заложено поле `direction` (`InboundListener = 0` / `OutboundInitiator = 1`), при этом `listen_port` допускает `0` / `NULL`.
- В `IngressClient` заложены опциональные поля `remote_endpoint`, `keepalive_seconds` и `extra_allowed_ips` (для LAN-подсетей за удалённым роутером, если он маршрутизирует не только свой туннельный IP).
- В серверном конфиге у `[Peer]` появятся `Endpoint`, `PersistentKeepalive` и расширенный `AllowedIPs`; формат `wg ingress-sync` расширяется этими опциональными полями без ломки существующего протокола.
- Для `RoutingPlanner` и `route sync` обратная входная нода выглядит точно так же, как обычный входной интерфейс с подсетью-источником (или набором подсетей), поэтому логика `table 190`, `table 200+`, `nftables` и `awg-routing.service` переделываться не будет.

### 7.2. Условные маршруты (Policy / Split Routing) поверх Варианта 2Б

Архитектура Варианта 2Б позволяет позже добавить условные маршруты для отдельных входных нод (включая локальный обход на WAN `S1`, ветвление на `S2` или отправку через альтернативную цепочку) без смены базовой модели. В `route_chains` для этого сразу заложено поле `is_default` — будущая таблица `route_rules` сможет ссылаться на альтернативные цепочки или прямой выход.

- **По подсетям назначения (`dst CIDR`):**
  - Работает нативно прямо внутри таблицы `table 200+` конкретной входной ноды: более специфичный маршрут `<dst_cidr> dev <alt_iface>` (или `via <wan_gw> dev <wan_iface>` для локального обхода) перебивает `default`.
  - Возврат ответных пакетов через `table 190` остаётся полностью симметричным — как при ветвлении на транзитном сервере `S2`, так и при локальном выходе в WAN на `S1`.
  - Для больших списков (тысячи подсетей / GeoIP) используются `nftables set` + `meta mark` в `table inet awg_tunnels` + `ip rule fwmark`.
- **По отдельному устройству внутри одного входного узла:**
  - `ip rule from <client_v4>/32` (и `/128`) с приоритетом выше общего правила для `/24` (`/64`).
- **По протоколу / порту:**
  - Маркировка в `nftables prerouting` (`meta mark`) + `ip rule fwmark`.
  - Если ветвление по порту/протоколу требуется после прохождения общего туннеля на `S2`, аналогичное правило дублируется на `S2` либо трафик сразу уводится на `S1` в отдельный туннель или напрямую в WAN.
- **По доменам:**
  - Чистый L3 не видит доменные имена, но архитектура позволяет позже добавить на `S1` локальный DNS-резолвер (например, `dnsmasq` с поддержкой `nftset`), динамически наполняющий `nftables set` для соответствующего правила, либо обновляемые списки IP/ASN со стороны утилиты.

### 7.3. Поддержка AmneziaWG (`awg`) для входных туннелей — Реализовано (`v0.6.0`–`v0.7.0`)

Поддерживаются только **AmneziaWG 2.0 и 3.1 (по умолчанию)**; устаревший AWG 1.0 не поддерживается.

- **Модель данных и экспорт:** `IngressNode.Protocol`, `AwgParamsJson` (`AwgObfuscationParams`: `Version`, `S1–S4`, `H1–H4`, `HeaderProtectionKey`, `RandomTrailers`, `DisableCookies`, `ContentPaddingAddition`, а также клиентский шаблон `Jc`, `Jmin`, `Jmax`, `I1–I5`), `IngressClient.AwgClientOverridesJson` (`AwgClientOverrides`) и `Server.HasAwgQuick` / `AwgPublicKey` — всё сохраняется в SQLite и входит в `WorkspaceExportDto` (`SchemaVersion = 2`).
- **Серверная часть (`scripts/awg-master.sh`):** отдельный ключ `/etc/amnezia/amneziawg/server.key` (`0600`), команды `awg key-ensure`, `awg ingress-sync`, `awg delete`, `awg status`. Клиентские `Jc`/`Jmin`/`Jmax` и `I1–I5` на сервер входящих узлов не отправляются; live-reload через `awg syncconf` применяется только при неизменной секции `[Interface]`; `awg status --json` определяет заголовок интерфейса по смене имени (из-за доп. колонок обфускации в `awg show all dump`).
- **Маршрутизация Варианта 2Б:** интерфейс `awg-in-N` работает как обычный L3-интерфейс, включая смешанную схему «AmneziaWG на входе → WireGuard между серверами».
- **UI, настройки и QR-коды:** блок «Генерация AmneziaWG» в «Настройках», разделение серверных и клиентских параметров в `IngressNodeEditorWindow`, индивидуальное переопределение `Jc`/`Jmin`/`Jmax`/`I1`/`ContentPaddingAddition` в `IngressClientEditorWindow` и сборка `.conf` / QR в `ClientConfigBuilder` (`DisableCookies` на клиент не пишется).
