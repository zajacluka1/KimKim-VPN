# KimKim VPN

Легковесный VPN-клиент для Windows 10/11 x64: C# / .NET 10 LTS / WPF.
Каталог серверов получается из внешнего источника, туннель устанавливается
open-source движком, привилегированные операции выполняет SYSTEM-служба.

## Структура решения

```
VpnClient.slnx
├── src/
│   ├── VpnClient.Core/            Домен: модели, машина состояний, ошибки, интерфейсы
│   ├── VpnClient.Infrastructure/  Источник каталога, парсеры, health-checks, кэш, DPAPI, лог
│   ├── VpnClient.Vpn/             Генератор конфигов движка, адаптер, менеджер, монитор, реконнект
│   ├── VpnClient.Ipc/             Транспорт named pipes (конверты, сервер с ACL, клиент)
│   ├── VpnClient.Service/         SYSTEM-служба: хост движка + IPC
│   └── VpnClient.App/             WPF GUI: Themes/ (палитра dark/light, стили), Views/ (Home, Servers, Settings), Controls/, en/es, трей
├── tests/                         xUnit: Core / Infrastructure / Vpn (+живой sing-box) / App
├── build/publish.ps1              Полный цикл публикации (см. ниже)
├── spike/                         Материалы этапа исследования (ТЗ §21, этап 1)
├── техническое задание.md         ТЗ
├── план разработки.md             План (v1.2) и ревью
└── THIRD-PARTY-NOTICES.txt        Лицензии сторонних компонентов
```

## Сборка и запуск (разработка)

Требуется .NET 10 SDK, Windows 10/11 x64.

```
dotnet build VpnClient.slnx
dotnet test tests/VpnClient.Core.Tests
```

Запуск GUI в dev-режиме (движок в процессе GUI, без службы):

```
# бинарник движка указывается переменной окружения:
set KIMKIM_ENGINE_BIN=<путь>\sing-box.exe
dotnet run --project src/VpnClient.App
```

При запущенной службе (именованный канал `kimkim-vpn-service`) приложение
автоматически переключается на удалённое управление службой.

Запуск службы вручную (для отладки IPC): `dotnet run --project src/VpnClient.Service` — от
имени администратора (её каталоги в `C:\ProgramData\KimKimVPN` доступны только SYSTEM и
администраторам). Служба принимает команды только от процессов из каталога пакета; при
ручном запуске каталог GUI задаётся переменной `KIMKIM_IPC_ALLOWED_DIR` (без неё связка
GUI ↔ служба в дереве исходников не установится). For dev GUI clients, the
expected service image can be pinned with `KIMKIM_IPC_EXPECTED_SERVER_IMAGE`;
packaged clients ignore this override.

## Интерфейс

Окно 1100×700 (минимум 960×640, разворачивается): свой заголовок и рейл навигации
слева — Home, Servers, Settings, внизу — свернуть в трей. MVVM без внешних пакетов.

- **Home** — чип статуса и кнопка питания с кольцом: cyan→violet в покое, янтарная
  «бегущая» дуга при подключении, зелёное свечение при активном подключении, красная
  при ошибке. Справа — выбор страны (флаг, число доступных серверов), переключатель
  «Automatic» (§8.2), выбор конкретного сервера в ручном режиме и «Quick connect».
  Внизу — скорости ↓/↑ с мини-графиком, сессия, трафик, статус.
- **Servers** — поиск, сортировка (задержка / имя / последняя проверка, §8.3), список
  с индикатором задержки и панель деталей выбранного сервера (кольцо задержки,
  последняя проверка, Connect).
- **Settings** — General (язык, автозапуск, сворачивание в трей), Connection
  (автоподключение), Appearance (тёмная / светлая / системная тема), About. Изменения
  применяются по «Apply changes»; «Restore defaults» сбрасывает только черновик.

### Первый запуск и состояния каталога

Сервер считается доступным только после проверки (TCP-подключение). Проверка запускается
сразу после загрузки списка страны, первыми загружаются популярные страны (de, nl, us, gb,
fr, ch, se, jp, sg, ca) — на пустом кэше первый доступный сервер появляется через 2–5 с.

- **Первый запуск** (нет сохранённой страны): пока идут проверки — «Checking server
  availability…» и индикатор, в поле страны «Picking the best location…». Как только
  появились доступные серверы, выбирается страна с лучшей задержкой и выбор сохраняется.
- **Сохранённая страна** восстанавливается всегда и автоматически не подменяется. Если в
  ней нет серверов — «No servers in <страна> right now», где серверы есть сейчас, и кнопка
  «Choose another country».
- **Список не загрузился** (сбой сети у нескольких стран подряд и ни одного сервера) —
  «Couldn't load the server list» и «Retry». **Серверов нет нигде** — «No servers available»
  и «Retry».

Пока нет доступного сервера, кнопка Connect выключена, а подпись под ней и блок справа
объясняют причину — одного «No servers available» на все случаи больше нет.

Где что менять:

- `Themes/Dark.xaml`, `Themes/Light.xaml` — цвета тем с одинаковым набором ключей
  (`Palette.xaml` привязывает к ним кисти; смена темы перекрашивает их на месте).
- `Themes/Controls.*.xaml`, `Themes/Templates.xaml` — стили контролов и шаблоны строк.
- `Views/CatalogStatusView.xaml` — блок «проверяем / в стране нет серверов / список не
  загрузился» (общий для Home и Servers); состояние каталога — `CatalogStatus` в
  `ViewModels/MainViewModel.cs`, порядок и периоды проверки — `CatalogUpdateService`.
- `Localization/Strings.cs` — подписи en/es; в разметке — `{loc:Str Ключ}`, где
  `Ключ` — имя константы `Strings.Keys`.
- `Assets/Flags` — флаги стран (ресурсы сборки).

## Публикация

`build/publish.ps1`: проверка SDK → restore → build → все тесты →
publish App и Service (self-contained win-x64, single-file) → копирование
движка (sing-box, libcronet, wintun) → контрольные суммы SHA256SUMS.txt →
при `-Msix` — неподписанный пакет makeappx.

```
powershell -File build/publish.ps1                  # полный цикл
powershell -File build/publish.ps1 -SkipTests       # без тестов
powershell -File build/publish.ps1 -Msix            # + unsigned MSIX
powershell -File build/publish.ps1 -Msix -Sign      # + MSIX, подписанный дев-сертификатом (build/KimKimVPN-dev.msix)
powershell -File build/publish.ps1 -Store           # пакет для отправки в Microsoft Store (build/store/, без подписи)
```

`-Store`: идентичность пакета (`Package/Identity/Name`, `Publisher`, `PublisherDisplayName`)
берётся из `spike/msix/Package.appxmanifest.store.xml` — значения «App identity» из
Partner Center. Пакет не подписывается (Store подписывает сам) и не содержит `.pdb`.
Версия в этом манифесте должна быть выше предыдущего сабмишена, а `Package/Properties/DisplayName` —
совпадать с зарезервированным именем приложения («Manage app names»).

Нестандартный код выхода (≠0) при ошибке любого обязательного этапа.

## GitHub Actions — сборка MSIX

В разделе **Actions** доступны два workflow:

- **Build signed VM package** — создаёт тестовый `KimKimVPN-dev.msix`, соответствующий ему сертификат `.cer`, инструкцию установки и SHA-256. Импортируйте сертификат из того же артефакта в Trusted People на тестовой VM.
- **Build Microsoft Store MSIX** — создаёт неподписанный x64-пакет, SHA-256 и заметки для Partner Center. Пакет загружается без подписи; Microsoft Store подписывает его при публикации.

Оба workflow запускаются вручную или автоматически при изменениях исходников, скрипта публикации, движка и MSIX-манифестов в PR в `main` и при push в `main`. Они используют .NET 10 и актуальный `build/publish.ps1`; тесты выполняет отдельный CI workflow.

### Windows VM integration validation

Workflow **Windows VM MSIX validation** builds a fresh signed development MSIX on a clean GitHub-hosted Windows runner, verifies its signature with SignTool, trusts the temporary development certificate, and attempts a real AppX deployment. If installation succeeds, it verifies package identity, the packaged `KimKimVpnService` registration and LocalSystem account, exercises service start/stop, and removes the package. The temporary certificate is removed afterwards.

Every run uploads a diagnostic artifact (including the structured JSON report, transcript, AppX deployment events, service state, driver inventory, network adapters, IPv4/IPv6 routes, DNS servers, and package/certificate files), including when validation fails. A failed deployment is intentionally a failed check; its AppX deployment activity and event log should be inspected rather than treating a successful build as proof of installability.

This hosted-runner test covers package deployment and service lifecycle only. It does **not** create a VPN connection or prove Wintun TUN traffic, DNS leak prevention, route restoration after forced process termination/reboot, or Windows 10 compatibility. Those require a dedicated interactive Windows 10/11 VM test. The Store-signed package and Store restricted-capability approval are also outside this development-certificate test.

For the next Store submission, increase `Version` in `spike/msix/Package.appxmanifest.store.xml` and verify that `DisplayName` is reserved in Partner Center.

## Security checks

Pull requests run the Windows build and test suites. The dedicated
`security-hardening` workflow additionally runs CodeQL for C# and GitHub
Actions, audits direct and transitive NuGet packages, and checks the pinned
sing-box binary hash while recording sing-box/Wintun provenance. Dependabot
checks NuGet and GitHub Actions updates weekly. Dependency Review is currently
unavailable because GitHub Dependency Graph is disabled for this repository. The **Update sing-box stable engine** workflow verifies an official stable release archive and executable, then prepares a review branch; it never merges engine updates automatically.

See [docs/security-hardening.md](docs/security-hardening.md) for implemented
controls and the separate Windows VM evidence still required for service
privileges, Wintun/TUN cleanup, driver provenance, and MSIX lifecycle. The GUI
and packaged service authenticate each other's process image and package
identity before exchanging VPN configuration secrets. Before launching the privileged
engine, the service validates DNS answers and pins the connection to a public IP while
preserving the TLS server name.

## Хранилище данных

`%LOCALAPPDATA%\KimKimVPN\` (GUI): settings.json, cache/ (каталог + ключ
источника + DPAPI-блоб конфигураций), logs/ (ротация, секреты маскируются),
runtime/ (конфиг движка; стирается при остановке).
`C:\ProgramData\KimKimVPN\` (служба): runtime движка.

## Документация

- `техническое задание.md` — полное ТЗ.
- `план разработки.md` — план и ревью.
- `spike/Форматы и совместимость.md` — результаты исследования источника
  и протоколов (этап 1), включая проверенные правила конвертации конфигов.
- `docs/Чек-лист приёмки.md` — статусы 21 критерия приёмки ТЗ.
