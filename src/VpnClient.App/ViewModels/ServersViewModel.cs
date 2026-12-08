using System.ComponentModel;
using System.Windows.Data;
using VpnClient.App.Mvvm;
using VpnClient.Core.Models;

namespace VpnClient.App.ViewModels;

/// <summary>
/// Страница серверов: поиск по списку страны, выбор строки и подключение к выбранному
/// серверу. Список, страна, сортировка и состояние — из <see cref="Owner"/> (единый
/// источник, ТЗ §6.3); здесь — только фильтр и команды страницы.
/// </summary>
public sealed class ServersViewModel : ObservableObject, IDisposable
{
    private readonly MainViewModel _owner;
    private string _searchText = string.Empty;

    public ServersViewModel(MainViewModel owner)
    {
        _owner = owner;
        Servers = CollectionViewSource.GetDefaultView(owner.Servers);
        Servers.Filter = MatchesSearch;
        ConnectSelectedCommand = new RelayCommand<ServerViewModel>(
            server => _ = ConnectSelectedAsync(server),
            server => server is not null && _owner.CanConnect);
        _owner.PropertyChanged += OnOwnerPropertyChanged;
    }

    public MainViewModel Owner => _owner;

    /// <summary>Отфильтрованный представлением список строк (обновляется на месте).</summary>
    public ICollectionView Servers { get; }

    public RelayCommand<ServerViewModel> ConnectSelectedCommand { get; }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (Set(ref _searchText, value ?? string.Empty))
            {
                Servers.Refresh();
                Raise(nameof(HasResults));
                Raise(nameof(ShowNoMatches));
                Raise(nameof(SelectedServer)); // Refresh сбрасывает выделение списка — вернуть его
            }
        }
    }

    /// <summary>Есть строки, прошедшие поиск.</summary>
    public bool HasResults => !Servers.IsEmpty;

    /// <summary>Серверы в стране есть, но ни один не прошёл поиск.</summary>
    public bool ShowNoMatches => !HasResults && _owner.Servers.Count > 0;

    /// <summary>
    /// Выделенная строка. Список может только задать выбор: сброс выделения при фильтрации
    /// не должен терять выбранный сервер (сброс — только из Owner).
    /// </summary>
    public ServerViewModel? SelectedServer
    {
        get => _owner.SelectedServer;
        set
        {
            if (value is not null)
            {
                _owner.SelectedServer = value;
            }
        }
    }

    /// <summary>Выбранный сервер — активное подключение.</summary>
    public bool IsConnectedToSelected => _owner.ActiveServerId is { Length: > 0 } activeId
        && string.Equals(_owner.SelectedServer?.Id, activeId, StringComparison.Ordinal);

    /// <summary>Подключено к другому серверу: переключение из интерфейса не предусмотрено — сначала отключиться.</summary>
    public bool NeedsDisconnectFirst => !_owner.CanConnect && _owner.SelectedServer is not null && !IsConnectedToSelected;

    private bool MatchesSearch(object item)
        => item is ServerViewModel server
            && (_searchText.Length == 0
                || server.DisplayName.Contains(_searchText, StringComparison.OrdinalIgnoreCase));

    private async Task ConnectSelectedAsync(ServerViewModel? server)
    {
        if (server is not null)
        {
            _owner.SelectedServer = server;
            await _owner.ConnectToAsync(server);
        }
    }

    private void OnOwnerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.SelectedServer) || e.PropertyName == nameof(MainViewModel.ActiveServerId))
        {
            Raise(nameof(SelectedServer));
            Raise(nameof(IsConnectedToSelected));
            Raise(nameof(NeedsDisconnectFirst));
        }
        else if (e.PropertyName == nameof(MainViewModel.ServersPageSubtitle))
        {
            Raise(nameof(HasResults));
            Raise(nameof(ShowNoMatches));
        }
    }

    public void Dispose()
    {
        _owner.PropertyChanged -= OnOwnerPropertyChanged;
        Servers.Filter = null;
    }
}
