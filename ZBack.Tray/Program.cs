using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace ZBack.Tray;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new ZBackTrayContext());
    }
}

internal sealed class ZBackTrayContext : ApplicationContext
{
    private const string DashboardUrl = "http://127.0.0.1:5080/";
    private readonly NotifyIcon _icon;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly HttpClient _client = new() { Timeout = TimeSpan.FromSeconds(2) };

    public ZBackTrayContext()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open ZBack dashboard", null, (_, _) => OpenDashboard());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitThread());

        _icon = new NotifyIcon
        {
            ContextMenuStrip = menu,
            Icon = SystemIcons.Warning,
            Text = "ZBack service: Checking...",
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => OpenDashboard();

        _timer = new System.Windows.Forms.Timer { Interval = 5000 };
        _timer.Tick += async (_, _) => await UpdateStatusAsync();
        _timer.Start();
        _ = UpdateStatusAsync();
    }

    protected override void ExitThreadCore()
    {
        _timer.Dispose();
        _client.Dispose();
        _icon.Visible = false;
        _icon.Dispose();
        base.ExitThreadCore();
    }

    private void OpenDashboard() => Process.Start(new ProcessStartInfo
    {
        FileName = DashboardUrl,
        UseShellExecute = true,
    });

    private async Task UpdateStatusAsync()
    {
        try
        {
            using var response = await _client.GetAsync(DashboardUrl + "health");
            if (response.IsSuccessStatusCode)
            {
                _icon.Icon = SystemIcons.Information;
                _icon.Text = "ZBack service: Running";
                return;
            }
        }
        catch (HttpRequestException)
        {
            // The icon below communicates that the local service cannot be reached.
        }
        catch (TaskCanceledException)
        {
            // The icon below communicates that the local service cannot be reached.
        }

        _icon.Icon = SystemIcons.Error;
        _icon.Text = "ZBack service: Not reachable";
    }
}
