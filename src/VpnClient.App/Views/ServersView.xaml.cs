using System.Windows;
using System.Windows.Controls;
using VpnClient.App.ViewModels;

namespace VpnClient.App.Views;

/// <summary>Страница серверов: поиск, сортировка (§8.3), список и детали выбранного сервера.</summary>
public partial class ServersView : UserControl
{
    private MainViewModel? _viewModel;

    public ServersView()
    {
        InitializeComponent();
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
        DataContextChanged += (_, _) => Attach();
    }

    /// <summary>«Выбрать другую страну» при пустой стране открывает список стран на этой странице.</summary>
    private void Attach()
    {
        Detach();
        if (DataContext is ServersViewModel { Owner: { } owner })
        {
            _viewModel = owner;
            owner.OpenCountryPickerRequested += OpenCountryPicker;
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
