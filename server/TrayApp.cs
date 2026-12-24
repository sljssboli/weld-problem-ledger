using System.Drawing;
using System.Windows.Forms;

namespace ProblemLedger.Server;

/// <summary>
/// Windows 系统托盘：单 exe 分发版启动后在通知区域显示图标，
/// 右键菜单可打开工作台、打开数据目录和退出服务（关闭进程）。
/// </summary>
public sealed class TrayApp : IDisposable
{
    private readonly string _tooltip;
    private readonly string _localUrl;
    private readonly string _dataDir;
    private readonly Func<Task> _onExit;
    private readonly Action<string> _openUrl;
    private Thread? _thread;
    private volatile bool _started;
    private volatile bool _exitRequested;
    private NotifyIcon? _icon;
    private ContextMenuStrip? _menu;
    private ApplicationContext? _context;

    public TrayApp(string tooltip, string localUrl, string dataDir, Action<string> openUrl, Func<Task> onExit)
    {
        _tooltip = tooltip.Length > 63 ? tooltip[..63] : tooltip;
        _localUrl = localUrl;
        _dataDir = dataDir;
        _openUrl = openUrl;
        _onExit = onExit;
    }

    public bool Start()
    {
        _thread = new Thread(RunMessageLoop)
        {
            IsBackground = true,
            Name = "ProblemLedgerTray"
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        // 等待最多 3 秒确认托盘线程已初始化
        for (var i = 0; i < 30 && !_started && _thread.IsAlive; i++)
            Thread.Sleep(100);
        return _started;
    }

    private void RunMessageLoop()
    {
        try
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            _menu = new ContextMenuStrip();

            var openWorkbench = new ToolStripMenuItem("打开本机工作台")
            {
                Font = new Font(_menu.Font, FontStyle.Bold)
            };
            openWorkbench.Click += (_, _) => _openUrl(_localUrl);

            var openDataDir = new ToolStripMenuItem("打开数据目录");
            openDataDir.Click += (_, _) =>
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = _dataDir,
                        UseShellExecute = true
                    });
                }
                catch { /* ignore */ }
            };

            var exitItem = new ToolStripMenuItem("退出服务（关闭进程）");
            exitItem.Click += async (_, _) =>
            {
                if (_exitRequested) return;
                _exitRequested = true;
                exitItem.Enabled = false;
                openWorkbench.Enabled = false;
                try { await _onExit(); } catch { /* ignore */ }
                CloseTray();
                _context?.ExitThread();
            };

            _menu.Items.Add(openWorkbench);
            _menu.Items.Add(openDataDir);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(exitItem);

            _icon = new NotifyIcon
            {
                Icon = SystemIcons.Application,
                Text = _tooltip,
                Visible = true,
                ContextMenuStrip = _menu
            };
            _icon.DoubleClick += (_, _) => _openUrl(_localUrl);
            _icon.MouseClick += (_, e) =>
            {
                if (e.Button == MouseButtons.Left) _openUrl(_localUrl);
            };

            _context = new ApplicationContext();
            _started = true;

            try
            {
                _icon.ShowBalloonTip(2500, "焊装现场问题台账", "服务已在后台运行，双击托盘图标可打开工作台；右键可退出服务。", ToolTipIcon.Info);
            }
            catch { /* ignore */ }

            Application.Run(_context);
        }
        catch
        {
            _started = false;
        }
        finally
        {
            CloseTray();
        }
    }

    private void CloseTray()
    {
        try { if (_icon != null) { _icon.Visible = false; _icon.Dispose(); _icon = null; } } catch { /* ignore */ }
        try { _menu?.Dispose(); _menu = null; } catch { /* ignore */ }
    }

    /// <summary>由外部关闭进程时调用：退出托盘消息循环。</summary>
    public void Stop()
    {
        try
        {
            if (_context != null && _thread != null && _thread.IsAlive)
                _context.ExitThread();
        }
        catch { /* ignore */ }
    }

    public void Dispose()
    {
        Stop();
        try { if (_thread != null && _thread.IsAlive) _thread.Join(2000); } catch { /* ignore */ }
        CloseTray();
    }
}
