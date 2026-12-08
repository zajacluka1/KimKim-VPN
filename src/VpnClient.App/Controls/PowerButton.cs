using System.Windows;
using System.Windows.Controls;
using VpnClient.App.ViewModels;

namespace VpnClient.App.Controls;

/// <summary>
/// Кнопка питания с кольцом (главный экран). Визуальные состояния — триггеры стиля
/// по <see cref="StatusKind"/>; анимации («бегущая» дуга, пульс свечения) включаются
/// только через <see cref="IsAnimating"/> и останавливаются при сворачивании/скрытии окна.
/// </summary>
public sealed class PowerButton : AppButton
{
    public static readonly DependencyProperty StatusKindProperty = DependencyProperty.Register(
        nameof(StatusKind), typeof(ConnectionStatusKind), typeof(PowerButton),
        new FrameworkPropertyMetadata(ConnectionStatusKind.Idle));

    public static readonly DependencyProperty IsBusyProperty = DependencyProperty.Register(
        nameof(IsBusy), typeof(bool), typeof(PowerButton),
        new FrameworkPropertyMetadata(false, OnIsBusyChanged));

    private static readonly DependencyPropertyKey IsAnimatingPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(IsAnimating), typeof(bool), typeof(PowerButton), new FrameworkPropertyMetadata(false));

    public static readonly DependencyProperty IsAnimatingProperty = IsAnimatingPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey IsWindowActivePropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(IsWindowActive), typeof(bool), typeof(PowerButton), new FrameworkPropertyMetadata(true));

    /// <summary>Окно не свернуто и не скрыто — анимации разрешены (см. стиль в Controls.Custom.xaml).</summary>
    public static readonly DependencyProperty IsWindowActiveProperty = IsWindowActivePropertyKey.DependencyProperty;

    private Window? _window;

    public PowerButton() => Loaded += OnLoaded;

    public ConnectionStatusKind StatusKind
    {
        get => (ConnectionStatusKind)GetValue(StatusKindProperty);
        set => SetValue(StatusKindProperty, value);
    }

    public bool IsBusy
    {
        get => (bool)GetValue(IsBusyProperty);
        set => SetValue(IsBusyProperty, value);
    }

    /// <summary>Идёт анимация подключения/отключения; false, когда окно свернуто или скрыто в трей.</summary>
    public bool IsAnimating
    {
        get => (bool)GetValue(IsAnimatingProperty);
        private set => SetValue(IsAnimatingPropertyKey, value);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Unloaded += OnUnloaded;
        _window = Window.GetWindow(this);
        if (_window is not null)
        {
            _window.StateChanged += OnWindowStateChanged;
            _window.IsVisibleChanged += OnWindowVisibilityChanged;
        }

        RefreshAnimation();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Unloaded -= OnUnloaded;
        if (_window is not null)
        {
            _window.StateChanged -= OnWindowStateChanged;
            _window.IsVisibleChanged -= OnWindowVisibilityChanged;
        }

        IsAnimating = false;
    }

    private void OnWindowStateChanged(object? sender, EventArgs e) => RefreshAnimation();

    private void OnWindowVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => RefreshAnimation();

    private bool IsWindowSuspended => _window is null
        || _window.WindowState == WindowState.Minimized
        || !_window.IsVisible;

    public bool IsWindowActive
    {
        get => (bool)GetValue(IsWindowActiveProperty);
        private set => SetValue(IsWindowActivePropertyKey, value);
    }

    private void RefreshAnimation()
    {
        IsWindowActive = !IsWindowSuspended;
        IsAnimating = IsBusy && IsWindowActive;
    }

    private static void OnIsBusyChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        => ((PowerButton)sender).RefreshAnimation();
}
