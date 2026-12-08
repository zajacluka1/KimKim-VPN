using System.ComponentModel;
using System.Windows;
using VpnClient.App.ViewModels;

namespace VpnClient.App;

/// <summary>
/// Окно оболочки: рейл навигации и страницы. Закрытие по умолчанию сворачивает в трей (§8.4);
/// полный выход — через меню трея.
/// </summary>
public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Icon = AppIcon.Create();
        Closing += OnClosing;
        Activated += OnActivated;
    }

    public bool MinimizeToTrayOnClose { get; set; } = true;

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (MinimizeToTrayOnClose && System.Windows.Application.Current is App { AllowWindowClose: false })
        {
            e.Cancel = true;
            Hide();
        }
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeRestore(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    /// <summary>Кнопка «Hide to tray» в рейле: явное действие, не зависит от настройки закрытия окна.</summary>
    private void OnHideToTray(object sender, RoutedEventArgs e) => Hide();

    /// <summary>Тема «system»: системная перечитывается, когда окно снова получает фокус.</summary>
    private void OnActivated(object? sender, EventArgs e)
    {
        if (DataContext is MainViewModel viewModel)
        {
            viewModel.SettingsPage.RefreshTheme();
        }
    }
}
