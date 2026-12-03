using System.Drawing;
using System.Threading;
using System.Windows.Forms;

/// <summary>Owns the optional notification-area icon for a long-running session.</summary>
internal sealed class TrayIconController : IDisposable
{
    private readonly Action _requestExit;
    private readonly ManualResetEventSlim _started = new(false);
    private Thread? _thread;
    private ApplicationContext? _applicationContext;
    private ContextMenuStrip? _menu;
    private NotifyIcon? _notifyIcon;
    private SynchronizationContext? _uiContext;
    private Exception? _startupError;
    private int _disposed;

    public TrayIconController(Action requestExit) => _requestExit = requestExit;

    public void Start()
    {
        _thread = new Thread(TrayThreadMain)
        {
            IsBackground = true,
            Name = "TarkovNvColor tray icon"
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();

        if (!_started.Wait(TimeSpan.FromSeconds(10)))
            throw new TimeoutException("The tray icon did not initialize in time.");
        if (_startupError is not null)
            throw new InvalidOperationException("The tray icon could not be initialized.", _startupError);
    }

    private void TrayThreadMain()
    {
        try
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            _uiContext = new WindowsFormsSynchronizationContext();
            SynchronizationContext.SetSynchronizationContext(_uiContext);

            _menu = new ContextMenuStrip();
            _menu.Items.Add("Show console", null, (_, _) => Program.ShowConsoleFromTray());
            _menu.Items.Add("Hide console", null, (_, _) => Program.HideConsoleFromTray());
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add("Exit and restore colors", null, (_, _) => _requestExit());

            _notifyIcon = new NotifyIcon
            {
                Icon = SystemIcons.Application,
                Text = "TarkovNvColor session",
                ContextMenuStrip = _menu,
                Visible = true
            };
            _notifyIcon.DoubleClick += (_, _) => Program.ShowConsoleFromTray();

            _applicationContext = new ApplicationContext();
            _started.Set();
            Application.Run(_applicationContext);
        }
        catch (Exception ex)
        {
            _startupError = ex;
            _started.Set();
        }
        finally
        {
            if (_notifyIcon is not null)
            {
                _notifyIcon.Visible = false;
                _notifyIcon.Dispose();
            }
            _menu?.Dispose();
            _applicationContext?.Dispose();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        if (_uiContext is not null && _applicationContext is not null)
            _uiContext.Post(_ => _applicationContext.ExitThread(), null);

        if (_thread is { IsAlive: true } && Thread.CurrentThread != _thread)
            _thread.Join(TimeSpan.FromSeconds(3));

        _started.Dispose();
    }
}
