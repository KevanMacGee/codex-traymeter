namespace CodexTraymeter;

internal sealed class TrayApplicationContext : ApplicationContext
{
    private readonly NotifyIcon tray;
    private readonly Icon icon;
    private readonly TrayIconVariants iconVariants;
    private readonly ContextMenuStrip menu = new();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 120_000 };
    private readonly System.Windows.Forms.Timer tooltipTimer = new() { Interval = 30_000 };
    private readonly Control dispatcher = new();
    private readonly CodexUsageService service = new();
    private readonly ToolStripMenuItem remaining = new("Remaining");
    private readonly ToolStripMenuItem used = new("Used");
    private readonly ToolStripMenuItem startup = new("Start with Windows");
    private readonly ToolStripMenuItem refresh = new("Refresh");
    private DisplayMode mode = Settings.Load();
    private UsageState state = new();
    private ResetIconColor iconColor = ResetIconColor.Normal;
    private bool exiting;

    public TrayApplicationContext()
    {
        _ = dispatcher.Handle; // Invisible marshal target, never a window or taskbar button.
        using var stream = typeof(Program).Assembly.GetManifestResourceStream("CodexTraymeter.Assets.tray.ico")!;
        icon = new Icon(stream);
        iconVariants = new TrayIconVariants(icon);
        var display = new ToolStripMenuItem("Display");
        display.DropDownItems.AddRange([remaining, used]);
        menu.Items.AddRange([display, startup, refresh, new ToolStripMenuItem("Exit", null, (_, _) => ExitThread())]);
        remaining.Click += (_, _) => SetDisplay(DisplayMode.Remaining);
        used.Click += (_, _) => SetDisplay(DisplayMode.Used);
        startup.Click += (_, _) => { StartupManager.SetEnabled(!StartupManager.IsEnabled()); startup.Checked = StartupManager.IsEnabled(); };
        menu.Opening += (_, _) => startup.Checked = StartupManager.IsEnabled();
        refresh.Click += async (_, _) => await RefreshAsync();
        timer.Tick += async (_, _) => await RefreshAsync();
        tray = new NotifyIcon { Icon = icon, ContextMenuStrip = menu, Text = state.Tooltip(mode), Visible = true };
        tooltipTimer.Tick += (_, _) => UpdateTooltip();
        tray.MouseMove += (_, _) => UpdateTooltip();
        service.Changed += next =>
        {
            if (exiting) return;
            try { dispatcher.BeginInvoke(() => { if (!exiting) { state = next; UpdateTooltip(); } }); }
            catch (InvalidOperationException) { }
        };
        UpdateTooltip();
        timer.Start();
        tooltipTimer.Start();
        _ = RefreshAsync();
    }

    private void SetDisplay(DisplayMode next)
    {
        if (Settings.Save(next)) mode = next;
        UpdateTooltip();
    }

    private void UpdateTooltip()
    {
        remaining.Checked = mode == DisplayMode.Remaining;
        used.Checked = mode == DisplayMode.Used;
        UpdateTrayIcon();
        string text = state.Tooltip(mode);
        if (tray.Text != text) tray.Text = text;
    }

    private void UpdateTrayIcon()
    {
        ResetIconColor next = ResetIconState.Select(state.BankedResetExpirations, DateTimeOffset.UtcNow);
        if (next == iconColor) return;
        tray.Icon = iconVariants.Get(next);
        iconColor = next;
    }

    private async Task RefreshAsync()
    {
        if (exiting || !refresh.Enabled) return;
        refresh.Enabled = false;
        try { await service.RefreshAsync(); }
        finally { if (!exiting) refresh.Enabled = true; }
    }

    protected override void ExitThreadCore()
    {
        Cleanup();
        base.ExitThreadCore();
    }

    private void Cleanup()
    {
        if (exiting) return;
        exiting = true;
        timer.Stop();
        tooltipTimer.Stop();
        tray.Visible = false;
        service.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Cleanup();
            timer.Dispose(); tooltipTimer.Dispose(); tray.Dispose(); menu.Dispose(); iconVariants.Dispose(); icon.Dispose(); dispatcher.Dispose();
        }
        base.Dispose(disposing);
    }
}
