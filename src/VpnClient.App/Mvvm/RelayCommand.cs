using System.Windows.Input;

namespace VpnClient.App.Mvvm;

public sealed class RelayCommand(Action execute, Func<bool>? canExecute = null) : ICommand
{
    /// <summary>Перезапрос доступности — вместе с CommandManager (как у встроенных команд).</summary>
    public event EventHandler? CanExecuteChanged
    {
        add { CommandManager.RequerySuggested += value; }
        remove { CommandManager.RequerySuggested -= value; }
    }

    public bool CanExecute(object? parameter) => canExecute?.Invoke() ?? true;

    public void Execute(object? parameter) => execute();
}

/// <summary>Команда с типизированным параметром; параметр другого типа передаётся как default(T).</summary>
public sealed class RelayCommand<T>(Action<T?> execute, Predicate<T?>? canExecute = null) : ICommand
{
    public event EventHandler? CanExecuteChanged
    {
        add { CommandManager.RequerySuggested += value; }
        remove { CommandManager.RequerySuggested -= value; }
    }

    public bool CanExecute(object? parameter) => canExecute?.Invoke(Convert(parameter)) ?? true;

    public void Execute(object? parameter) => execute(Convert(parameter));

    private static T? Convert(object? parameter) => parameter is T value ? value : default;
}

/// <summary>
/// Переспрос доступности команд. Доступность зависит не только от ввода (движение мыши
/// переспрашивает её само), но и от данных: пока не пришли серверы, кнопка Connect выключена,
/// а когда пришли — должна включиться сразу. Вне работающего приложения WPF (тесты) — ничего не делает.
/// </summary>
public static class CommandRequery
{
    public static void Request()
    {
        if (System.Windows.Application.Current is { } application)
        {
            application.Dispatcher.BeginInvoke(System.Windows.Input.CommandManager.InvalidateRequerySuggested);
        }
    }
}
