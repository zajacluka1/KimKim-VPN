using System.Drawing;
using VpnClient.App.Localization;

namespace VpnClient.App;

/// <summary>
/// Иконка в системном трее (§8.4): WinForms NotifyIcon поверх WPF — нативный
/// механизм без внешних пакетов. Меню: открыть / подключить / отключить /
/// выход; статус — в тултипе.
/// </summary>
public sealed class TrayController : IDisposable
{
    private readonly System.Windows.Forms.NotifyIcon _notifyIcon;
    private readonly System.Windows.Forms.ToolStripMenuItem _connectItem;
    private readonly System.Windows.Forms.ToolStripMenuItem _disconnectItem;

    private TrayController(
        System.Windows.Forms.NotifyIcon notifyIcon,
        System.Windows.Forms.ToolStripMenuItem connectItem,
        System.Windows.Forms.ToolStripMenuItem disconnectItem)
    {
        _notifyIcon = notifyIcon;
        _connectItem = connectItem;
        _disconnectItem = disconnectItem;
    }

    public static TrayController Create(Action onShow, Action onConnect, Action onDisconnect, Action onExit)
    {
        var menu = new System.Windows.Forms.ContextMenuStrip();
        var showItem = new System.Windows.Forms.ToolStripMenuItem(Strings.Get(Strings.Keys.Show))
        {
            Font = new Font(menu.Font, System.Drawing.FontStyle.Bold),
        };
        showItem.Click += (_, _) => onShow();
        var connectItem = new System.Windows.Forms.ToolStripMenuItem(Strings.Get(Strings.Keys.Connect));
        connectItem.Click += (_, _) => onConnect();
        var disconnectItem = new System.Windows.Forms.ToolStripMenuItem(Strings.Get(Strings.Keys.Disconnect));
        disconnectItem.Click += (_, _) => onDisconnect();
        var exitItem = new System.Windows.Forms.ToolStripMenuItem(Strings.Get(Strings.Keys.Exit));
        exitItem.Click += (_, _) => onExit();

        menu.Items.Add(showItem);
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add(connectItem);
        menu.Items.Add(disconnectItem);
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add(exitItem);

        var icon = new System.Windows.Forms.NotifyIcon
        {
            Icon = CreateIcon(connected: false),
            ContextMenuStrip = menu,
            Text = "KimKim VPN",
            Visible = true,
        };
        icon.DoubleClick += (_, _) => onShow();

        return new TrayController(icon, connectItem, disconnectItem);
    }

    public void UpdateState(bool connected, string statusText)
    {
        _notifyIcon.Icon = CreateIcon(connected);
        _connectItem.Visible = !connected;
        _disconnectItem.Visible = connected;
        var text = $"KimKim VPN — {statusText}";
        _notifyIcon.Text = text.Length <= 63 ? text : text[..63]; // ограничение тултипа
    }

    /// <summary>Простая программная иконка: синий круг, зелёная точка при подключении.</summary>
    private static Icon CreateIcon(bool connected)
    {
        using var bitmap = new Bitmap(16, 16);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.Clear(System.Drawing.Color.Transparent);
        using var circle = new SolidBrush(System.Drawing.Color.FromArgb(37, 99, 235));
        graphics.FillEllipse(circle, 1, 1, 14, 14);
        using var dot = new SolidBrush(connected ? System.Drawing.Color.FromArgb(34, 197, 94) : System.Drawing.Color.White);
        graphics.FillEllipse(dot, 6, 6, 4, 4);
        return Icon.FromHandle(bitmap.GetHicon());
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
    }
}
