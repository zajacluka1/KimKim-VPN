using System.Windows;
using System.Windows.Controls;
using VpnClient.App.ViewModels;

namespace VpnClient.App.Views;

/// <summary>Главный экран (§8.1): кнопка питания, выбор страны/сервера, метрики.</summary>
public partial class HomeView : UserControl
{
    private MainViewModel? _viewModel;

    public HomeView()
    {
        InitializeComponent();
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
        DataContextChanged += (_, _) => Attach();
    }

    /// <summary>
    /// «Выбрать другую страну» при пустой стране: открыть список стран сразу, а не заставлять
    /// искать его. Подписка живёт, пока представление в дереве (страница пересоздаётся при переходах).
    /// </summary>
    private void Attach()
    {
        Detach();
        if (DataContext is MainViewModel viewModel)
        {
            _viewModel = viewModel;
            viewModel.OpenCountryPickerRequested += OpenCountryPicker;
        }
    }

    private void Detach()
    {
        if (_viewModel is not null)
        {
            _viewModel.OpenCountryPickerRequested -= OpenCountryPicker;
            _viewModel = null;
        }
    }

    private void OpenCountryPicker(object? sender, EventArgs e) => CountryPicker.IsDropDownOpen = true;
}
