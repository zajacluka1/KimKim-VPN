using System.Windows.Threading;

namespace VpnClient.App.Tests;

/// <summary>
/// Единственный живой UI-поток с диспетчером на весь прогон тестов: WPF-объекты привязаны
/// к потоку (кисти темы нельзя заморозить — они перекрашиваются), поэтому все интерфейсные
/// тесты выполняются здесь, а не каждый на своём одноразовом STA-потоке.
/// Ресурсы приложения загружаются до старта цикла диспетчера — как в настоящем приложении
/// (InitializeComponent до Application.Run): от этого зависит, что видят шаблоны.
/// </summary>
internal static class UiThread
{
    private static readonly object Gate = new();
    private static Dispatcher? _dispatcher;
    private static Exception? _startupError;

    public static void Run(Action action)
    {
        Exception? error = null;
        lock (Gate)
        {
            GetDispatcherLocked().Invoke(() =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    error = ex;
                }
            });
        }

        Assert.Null(error);
    }

    /// <summary>Прокрутить очередь диспетчера (привязки, отложенные обновления) до опустения. Только на UI-потоке.</summary>
    public static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static Dispatcher GetDispatcherLocked()
    {
        if (_dispatcher is null)
        {
            var ready = new ManualResetEventSlim();
            var thread = new Thread(() =>
            {
                _dispatcher = Dispatcher.CurrentDispatcher;
                try
                {
                    UiResources.EnsureLoaded();
                }
                catch (Exception ex)
                {
                    _startupError = ex;
                }

                ready.Set();
                Dispatcher.Run();
            }) { IsBackground = true, Name = "KimKim UI tests" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait(TimeSpan.FromSeconds(10));
            Assert.Null(_startupError);
        }

        return _dispatcher ?? throw new InvalidOperationException("UI thread did not start.");
    }
}
