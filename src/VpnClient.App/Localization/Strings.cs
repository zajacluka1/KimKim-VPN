using System.Globalization;

namespace VpnClient.App.Localization;

/// <summary>
/// Минимальная локализация en/es (ТЗ §17.1 — собственная реализация без пакетов).
/// Ключи — константы; отсутствующий ключ отдаётся как есть. Значение константы равно её имени:
/// то же имя пишется в разметке ({loc:Str NavHome}), тест сверяет оба словаря и все использования.
/// </summary>
public static class Strings
{
    public static class Keys
    {
        public const string Connect = "Connect";
        public const string Disconnect = "Disconnect";
        public const string Connecting = "Connecting";
        public const string Disconnecting = "Disconnecting";
        public const string Preparing = "Preparing";
        public const string Connected = "Connected";
        public const string Reconnecting = "Reconnecting";
        public const string Disconnected = "Disconnected";
        public const string ErrorState = "ErrorState";
        public const string AutoServer = "AutoServer";
        public const string ServersSuffix = "ServersSuffix";
        public const string NoServers = "NoServers";
        public const string SourceUnavailableHint = "SourceUnavailableHint";
        public const string Settings = "Settings";
        public const string Show = "Show";
        public const string Exit = "Exit";
        public const string Language = "Language";
        public const string AutoConnect = "AutoConnect";
        public const string StartWithWindows = "StartWithWindows";
        public const string MinimizeToTray = "MinimizeToTray";
        public const string Save = "Save";
        public const string NoServerError = "NoServerError";
        public const string Uptime = "Uptime";
        public const string Traffic = "Traffic";
        public const string Country = "Country";
        public const string Server = "Server";
        public const string Status = "Status";
        public const string SortByFastest = "SortByFastest";
        public const string SortByName = "SortByName";
        public const string SortByLastCheck = "SortByLastCheck";

        // Навигация и общие подписи оболочки
        public const string NavHome = "NavHome";
        public const string NavServers = "NavServers";
        public const string HideToTray = "HideToTray";
        public const string ViewAll = "ViewAll";
        public const string On = "On";
        public const string Milliseconds = "Milliseconds";

        // Семантика статуса (красный → янтарный → зелёный)
        public const string NotProtected = "NotProtected";
        public const string Protected = "Protected";
        public const string StatusConnecting = "StatusConnecting";
        public const string StatusReconnecting = "StatusReconnecting";
        public const string StatusDisconnecting = "StatusDisconnecting";
        public const string ConnectionError = "ConnectionError";
        public const string RealIpVisible = "RealIpVisible";
        public const string ConnectedToFormat = "ConnectedToFormat";
        public const string ConnectingAutoFormat = "ConnectingAutoFormat";
        public const string ConnectingManualFormat = "ConnectingManualFormat";
        public const string RestoringConnection = "RestoringConnection";
        public const string ClosingConnection = "ClosingConnection";
        public const string ConnectionFailed = "ConnectionFailed";

        // Главный экран
        public const string Location = "Location";
        public const string FastestServer = "FastestServer";
        public const string ChooseServer = "ChooseServer";
        public const string QuickConnect = "QuickConnect";
        public const string FastestInCountryFormat = "FastestInCountryFormat";

        // Метрики
        public const string Download = "Download";
        public const string Upload = "Upload";
        public const string DataUsed = "DataUsed";

        // Страница серверов
        public const string AvailableFormat = "AvailableFormat";
        public const string SearchServer = "SearchServer";
        public const string NoMatches = "NoMatches";
        public const string SelectServerHint = "SelectServerHint";
        public const string AutoPickHint = "AutoPickHint";
        public const string Latency = "Latency";
        public const string LastChecked = "LastChecked";
        public const string LatencyGood = "LatencyGood";
        public const string LatencyFair = "LatencyFair";
        public const string LatencyPoor = "LatencyPoor";
        public const string LatencyUnknown = "LatencyUnknown";
        public const string ServerAvailable = "ServerAvailable";
        public const string DisconnectFirst = "DisconnectFirst";

        // Настройки
        public const string SectionGeneral = "SectionGeneral";
        public const string SectionConnection = "SectionConnection";
        public const string SectionAppearance = "SectionAppearance";
        public const string SectionAbout = "SectionAbout";
        public const string ApplyChanges = "ApplyChanges";
        public const string RestoreDefaults = "RestoreDefaults";
        public const string UnsavedChanges = "UnsavedChanges";
        public const string LanguageHint = "LanguageHint";
        public const string StartWithWindowsHint = "StartWithWindowsHint";
        public const string MinimizeToTrayHint = "MinimizeToTrayHint";
        public const string Theme = "Theme";
        public const string ThemeHint = "ThemeHint";
        public const string ThemeDark = "ThemeDark";
        public const string ThemeLight = "ThemeLight";
        public const string ThemeSystem = "ThemeSystem";
        public const string Version = "Version";
        public const string SettingsLoadError = "SettingsLoadError";

        // Каталог серверов: состояния первого запуска и пустой страны
        public const string CheckingServers = "CheckingServers";
        public const string NoServersInCountryFormat = "NoServersInCountryFormat";
        public const string AvailableNowFormat = "AvailableNowFormat";
        public const string StillCheckingOthers = "StillCheckingOthers";
        public const string NoServersAnywhere = "NoServersAnywhere";
        public const string PickingLocation = "PickingLocation";
        public const string LocationUnavailable = "LocationUnavailable";
        public const string ChooseCountry = "ChooseCountry";
        public const string CatalogFailed = "CatalogFailed";
        public const string CatalogFailedHint = "CatalogFailedHint";
        public const string Retry = "Retry";
        public const string SettingsSaveError = "SettingsSaveError";
        public const string ThirdPartyServerWarningTitle = "ThirdPartyServerWarningTitle";
        public const string ThirdPartyServerWarningBody = "ThirdPartyServerWarningBody";
        public const string ThirdPartyServerWarningShort = "ThirdPartyServerWarningShort";
    }

    private static readonly Dictionary<string, string> English = new()
    {
        [Keys.Connect] = "Connect",
        [Keys.Disconnect] = "Disconnect",
        [Keys.Connecting] = "Connecting…",
        [Keys.Disconnecting] = "Disconnecting…",
        [Keys.Preparing] = "Preparing…",
        [Keys.Connected] = "Connected",
        [Keys.Reconnecting] = "Reconnecting…",
        [Keys.Disconnected] = "Disconnected",
        [Keys.ErrorState] = "Error",
        [Keys.AutoServer] = "Automatic",
        [Keys.ServersSuffix] = "servers",
        [Keys.NoServers] = "No servers available",
        [Keys.SourceUnavailableHint] = "Source unavailable, showing cached list",
        [Keys.Settings] = "Settings",
        [Keys.Show] = "Open KimKim VPN",
        [Keys.Exit] = "Exit",
        [Keys.Language] = "Language",
        [Keys.AutoConnect] = "Connect automatically at startup",
        [Keys.StartWithWindows] = "Start with Windows",
        [Keys.MinimizeToTray] = "Minimize to tray on close",
        [Keys.Save] = "Save",
        [Keys.NoServerError] = "No available server. Try again in a moment.",
        [Keys.Uptime] = "Session",
        [Keys.Traffic] = "Traffic",
        [Keys.Country] = "Country",
        [Keys.Server] = "Server",
        [Keys.Status] = "Status",
        [Keys.SortByFastest] = "Fastest",
        [Keys.SortByName] = "Name",
        [Keys.SortByLastCheck] = "Last check",
        [Keys.NavHome] = "Home",
        [Keys.NavServers] = "Servers",
        [Keys.HideToTray] = "Hide to tray",
        [Keys.ViewAll] = "View all",
        [Keys.On] = "ON",
        [Keys.Milliseconds] = "ms",
        [Keys.NotProtected] = "NOT PROTECTED",
        [Keys.Protected] = "PROTECTED",
        [Keys.StatusConnecting] = "CONNECTING",
        [Keys.StatusReconnecting] = "RECONNECTING",
        [Keys.StatusDisconnecting] = "DISCONNECTING",
        [Keys.ConnectionError] = "CONNECTION ERROR",
        [Keys.RealIpVisible] = "Your real IP is visible",
        [Keys.ConnectedToFormat] = "Connected to {0}",
        [Keys.ConnectingAutoFormat] = "Connecting to the fastest server in {0}",
        [Keys.ConnectingManualFormat] = "Connecting to {0}",
        [Keys.RestoringConnection] = "Trying to restore the connection",
        [Keys.ClosingConnection] = "Closing the VPN connection",
        [Keys.ConnectionFailed] = "The connection could not be established",
        [Keys.Location] = "Location",
        [Keys.FastestServer] = "Fastest server",
        [Keys.ChooseServer] = "Choose a server",
        [Keys.QuickConnect] = "Quick connect",
        [Keys.FastestInCountryFormat] = "Fastest in {0}",
        [Keys.Download] = "Download",
        [Keys.Upload] = "Upload",
        [Keys.DataUsed] = "Data used",
        [Keys.AvailableFormat] = "{0} · {1} available",
        [Keys.SearchServer] = "Search server",
        [Keys.NoMatches] = "No servers match your search",
        [Keys.SelectServerHint] = "Select a server to see its details",
        [Keys.AutoPickHint] = "Automatic mode: the fastest available server will be used",
        [Keys.Latency] = "Latency",
        [Keys.LastChecked] = "Last checked",
        [Keys.LatencyGood] = "Low latency",
        [Keys.LatencyFair] = "Medium latency",
        [Keys.LatencyPoor] = "High latency",
        [Keys.LatencyUnknown] = "Not measured",
        [Keys.ServerAvailable] = "Available",
        [Keys.DisconnectFirst] = "Disconnect before choosing another server",
        [Keys.SectionGeneral] = "General",
        [Keys.SectionConnection] = "Connection",
        [Keys.SectionAppearance] = "Appearance",
        [Keys.SectionAbout] = "About",
        [Keys.ApplyChanges] = "Apply changes",
        [Keys.RestoreDefaults] = "Restore defaults",
        [Keys.UnsavedChanges] = "Unsaved changes",
        [Keys.LanguageHint] = "Interface language",
        [Keys.StartWithWindowsHint] = "Launch the app when you sign in",
        [Keys.MinimizeToTrayHint] = "The app keeps running in the background",
        [Keys.Theme] = "Theme",
        [Keys.ThemeHint] = "Applies to the whole app",
        [Keys.ThemeDark] = "Dark",
        [Keys.ThemeLight] = "Light",
        [Keys.ThemeSystem] = "System",
        [Keys.Version] = "Version",
        [Keys.SettingsLoadError] = "Settings could not be loaded",
        [Keys.SettingsSaveError] = "Settings could not be saved",
        [Keys.CheckingServers] = "Checking server availability…",
        [Keys.NoServersInCountryFormat] = "No servers in {0} right now",
        [Keys.AvailableNowFormat] = "Available now: {0}",
        [Keys.StillCheckingOthers] = "Still checking other countries…",
        [Keys.NoServersAnywhere] = "No servers are available right now. Please try again later.",
        [Keys.PickingLocation] = "Picking the best location…",
        [Keys.LocationUnavailable] = "Server list unavailable",
        [Keys.ChooseCountry] = "Choose another country",
        [Keys.CatalogFailed] = "Couldn't load the server list",
        [Keys.CatalogFailedHint] = "Check your internet connection and try again.",
        [Keys.Retry] = "Retry",
        [Keys.ThirdPartyServerWarningShort] = "The server list is provided by v2nodes.com over HTTPS. VPN servers are operated by independent third parties, not KimKim; operators may observe your IP address, connection metadata and unencrypted traffic. Connectivity checks also contact independent providers. See Settings → About for details.",
        [Keys.ThirdPartyServerWarningTitle] = "Third-party server privacy",
        [Keys.ThirdPartyServerWarningBody] = "The server list is provided by v2nodes.com over HTTPS. The servers in this catalog are operated by independent third parties, not by KimKim. Their operators may see your IP address, connection times, traffic volume, destination addresses, and any traffic that is not protected by end-to-end encryption. KimKim does not operate or independently audit these servers and cannot guarantee each operator's logging or privacy practices. To refresh the catalog, the app contacts v2nodes.com over HTTPS. To verify connectivity and the public exit address, it also sends requests to a small set of independent connectivity and public-IP verification services. Those services may observe the IP address used for each request and its time; the baseline public-IP check is performed before a VPN tunnel is connected. Connect only to servers and services you trust.",
    };

    private static readonly Dictionary<string, string> Spanish = new()
    {
        [Keys.Connect] = "Conectar",
        [Keys.Disconnect] = "Desconectar",
        [Keys.Connecting] = "Conectando…",
        [Keys.Disconnecting] = "Desconectando…",
        [Keys.Preparing] = "Preparando…",
        [Keys.Connected] = "Conectado",
        [Keys.Reconnecting] = "Reconectando…",
        [Keys.Disconnected] = "Desconectado",
        [Keys.ErrorState] = "Error",
        [Keys.AutoServer] = "Automático",
        [Keys.ServersSuffix] = "servidores",
        [Keys.NoServers] = "No hay servidores disponibles",
        [Keys.SourceUnavailableHint] = "Fuente no disponible, se muestra la lista en caché",
        [Keys.Settings] = "Ajustes",
        [Keys.Show] = "Abrir KimKim VPN",
        [Keys.Exit] = "Salir",
        [Keys.Language] = "Idioma",
        [Keys.AutoConnect] = "Conectar automáticamente al iniciar",
        [Keys.StartWithWindows] = "Iniciar con Windows",
        [Keys.MinimizeToTray] = "Minimizar a la bandeja al cerrar",
        [Keys.Save] = "Guardar",
        [Keys.NoServerError] = "No hay servidores disponibles. Inténtalo de nuevo en un momento.",
        [Keys.Uptime] = "Sesión",
        [Keys.Traffic] = "Tráfico",
        [Keys.Country] = "País",
        [Keys.Server] = "Servidor",
        [Keys.Status] = "Estado",
        [Keys.SortByFastest] = "Más rápidos",
        [Keys.SortByName] = "Nombre",
        [Keys.SortByLastCheck] = "Última comprobación",
        [Keys.NavHome] = "Inicio",
        [Keys.NavServers] = "Servidores",
        [Keys.HideToTray] = "Ocultar en la bandeja",
        [Keys.ViewAll] = "Ver todos",
        [Keys.On] = "ON",
        [Keys.Milliseconds] = "ms",
        [Keys.NotProtected] = "SIN PROTECCIÓN",
        [Keys.Protected] = "PROTEGIDO",
        [Keys.StatusConnecting] = "CONECTANDO",
        [Keys.StatusReconnecting] = "RECONECTANDO",
        [Keys.StatusDisconnecting] = "DESCONECTANDO",
        [Keys.ConnectionError] = "ERROR DE CONEXIÓN",
        [Keys.RealIpVisible] = "Tu IP real está visible",
        [Keys.ConnectedToFormat] = "Conectado a {0}",
        [Keys.ConnectingAutoFormat] = "Conectando con el servidor más rápido en {0}",
        [Keys.ConnectingManualFormat] = "Conectando con {0}",
        [Keys.RestoringConnection] = "Restaurando la conexión",
        [Keys.ClosingConnection] = "Cerrando la conexión VPN",
        [Keys.ConnectionFailed] = "No se pudo establecer la conexión",
        [Keys.Location] = "Ubicación",
        [Keys.FastestServer] = "Servidor más rápido",
        [Keys.ChooseServer] = "Elige un servidor",
        [Keys.QuickConnect] = "Conexión rápida",
        [Keys.FastestInCountryFormat] = "Los más rápidos en {0}",
        [Keys.Download] = "Descarga",
        [Keys.Upload] = "Subida",
        [Keys.DataUsed] = "Datos usados",
        [Keys.AvailableFormat] = "{0} · {1} disponibles",
        [Keys.SearchServer] = "Buscar servidor",
        [Keys.NoMatches] = "Ningún servidor coincide con la búsqueda",
        [Keys.SelectServerHint] = "Selecciona un servidor para ver sus detalles",
        [Keys.AutoPickHint] = "Modo automático: se usará el servidor disponible más rápido",
        [Keys.Latency] = "Latencia",
        [Keys.LastChecked] = "Última comprobación",
        [Keys.LatencyGood] = "Latencia baja",
        [Keys.LatencyFair] = "Latencia media",
        [Keys.LatencyPoor] = "Latencia alta",
        [Keys.LatencyUnknown] = "Sin medir",
        [Keys.ServerAvailable] = "Disponible",
        [Keys.DisconnectFirst] = "Desconéctate antes de elegir otro servidor",
        [Keys.SectionGeneral] = "General",
        [Keys.SectionConnection] = "Conexión",
        [Keys.SectionAppearance] = "Apariencia",
        [Keys.SectionAbout] = "Acerca de",
        [Keys.ApplyChanges] = "Aplicar cambios",
        [Keys.RestoreDefaults] = "Restablecer valores",
        [Keys.UnsavedChanges] = "Cambios sin guardar",
        [Keys.LanguageHint] = "Idioma de la interfaz",
        [Keys.StartWithWindowsHint] = "Iniciar la aplicación al iniciar sesión",
        [Keys.MinimizeToTrayHint] = "La aplicación sigue ejecutándose en segundo plano",
        [Keys.Theme] = "Tema",
        [Keys.ThemeHint] = "Se aplica a toda la aplicación",
        [Keys.ThemeDark] = "Oscuro",
        [Keys.ThemeLight] = "Claro",
        [Keys.ThemeSystem] = "Sistema",
        [Keys.Version] = "Versión",
        [Keys.SettingsLoadError] = "No se pudo cargar la configuración",
        [Keys.SettingsSaveError] = "No se pudo guardar la configuración",
        [Keys.CheckingServers] = "Comprobando la disponibilidad de los servidores…",
        [Keys.NoServersInCountryFormat] = "Ahora mismo no hay servidores en {0}",
        [Keys.AvailableNowFormat] = "Disponible ahora: {0}",
        [Keys.StillCheckingOthers] = "Comprobando el resto de países…",
        [Keys.NoServersAnywhere] = "No hay servidores disponibles en este momento. Inténtalo de nuevo más tarde.",
        [Keys.PickingLocation] = "Eligiendo la mejor ubicación…",
        [Keys.LocationUnavailable] = "Lista de servidores no disponible",
        [Keys.ChooseCountry] = "Elegir otro país",
        [Keys.CatalogFailed] = "No se pudo cargar la lista de servidores",
        [Keys.CatalogFailedHint] = "Comprueba tu conexión a Internet e inténtalo de nuevo.",
        [Keys.Retry] = "Reintentar",
        [Keys.ThirdPartyServerWarningShort] = "La lista de servidores la proporciona v2nodes.com mediante HTTPS. Los nodos VPN son operados por terceros independientes, no por KimKim; sus operadores pueden observar tu IP, los metadatos de conexión y el tráfico sin cifrar. Las comprobaciones de conectividad también contactan con proveedores independientes. Consulta Ajustes → Acerca de para más detalles.",
        [Keys.ThirdPartyServerWarningTitle] = "Privacidad de servidores de terceros",
        [Keys.ThirdPartyServerWarningBody] = "La lista de servidores la proporciona v2nodes.com mediante HTTPS. Los servidores de este catálogo son operados por terceros independientes, no por KimKim. Sus operadores pueden ver tu dirección IP, las horas de conexión, el volumen de tráfico, las direcciones de destino y el tráfico que no esté protegido mediante cifrado de extremo a extremo. KimKim no opera ni audita de forma independiente estos servidores y no puede garantizar las prácticas de registro o privacidad de cada operador. Para actualizar el catálogo, la aplicación se comunica con v2nodes.com mediante HTTPS. Para comprobar la conectividad y la dirección IP pública de salida, también envía solicitudes a un pequeño conjunto de servicios independientes de conectividad y verificación de IP pública. Estos servicios pueden observar la dirección IP utilizada en cada solicitud y la hora; la comprobación de la IP pública inicial se realiza antes de conectar el túnel VPN. Conéctate únicamente a servidores y servicios en los que confíes.",
    };

    private static string _language = "en";

    public static event Action? LanguageChanged;

    /// <summary>"en" | "es".</summary>
    public static string Language => _language;

    public static void SetLanguage(string language)
    {
        var normalized = language == "es" ? "es" : "en";
        if (_language == normalized)
        {
            return;
        }

        _language = normalized;
        LanguageChanged?.Invoke();
    }

    public static string Get(string key)
        => (_language == "es" ? Spanish : English).TryGetValue(key, out var value) ? value : key;

    /// <summary>Форматированная строка по ключу (InvariantCulture — интернациональные плейсхолдеры).</summary>
    public static string Format(string key, params object[] args)
        => string.Format(CultureInfo.InvariantCulture, Get(key), args);
}
