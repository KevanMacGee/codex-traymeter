using Microsoft.Win32;

namespace CodexTraymeter;

internal sealed class TrayApplicationContext : ApplicationContext
{
    private readonly NotifyIcon tray;
    private readonly Icon icon;
    private readonly TrayIconVariants iconVariants;
    private readonly ContextMenuStrip menu = new();
    private readonly System.Windows.Forms.Timer timer = new();
    private readonly System.Windows.Forms.Timer tooltipTimer = new() { Interval = 30_000 };
    private readonly Control dispatcher = new();
    private readonly CodexUsageService service = new();
    private readonly ToolStripMenuItem remaining = new("Remaining");
    private readonly ToolStripMenuItem used = new("Used");
    private readonly ToolStripMenuItem startup = new("Start with Windows");
    private readonly ToolStripMenuItem autoUse = new("Auto-use banked resets (30 min before expiry)");
    private readonly ToolStripMenuItem refresh = new("Refresh");
    private Settings settings = Settings.Load();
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
        menu.Items.AddRange([display, autoUse, startup, refresh, new ToolStripMenuItem("Exit", null, (_, _) => ExitThread())]);
        remaining.Click += (_, _) => SetDisplay(DisplayMode.Remaining);
        used.Click += (_, _) => SetDisplay(DisplayMode.Used);
        startup.Click += (_, _) => { StartupManager.SetEnabled(!StartupManager.IsEnabled()); startup.Checked = StartupManager.IsEnabled(); };
        autoUse.Checked = service.AutoUse.Enabled = settings.AutoUseBankedReset;
        autoUse.Click += async (_, _) => await ToggleAutoUseAsync();
        menu.Opening += (_, _) =>
        {
            startup.Checked = StartupManager.IsEnabled();
            autoUse.ToolTipText = service.AutoUse.Enabled && service.AutoUse.LastResult is { } result
                ? result : "Uses an eligible, expiring reset on the signed-in Codex account. Never buys a reset.";
        };
        refresh.Click += async (_, _) => await RefreshAsync();
        timer.Tick += async (_, _) => await RefreshAsync();
        tray = new NotifyIcon { Icon = icon, ContextMenuStrip = menu, Text = state.Tooltip(settings.Display), Visible = true };
        tooltipTimer.Tick += (_, _) => UpdateTooltip();
        tray.MouseMove += (_, _) => UpdateTooltip();
        service.Changed += next =>
        {
            if (exiting) return;
            try { dispatcher.BeginInvoke(() => { if (!exiting) { state = next; UpdateTooltip(); } }); }
            catch (InvalidOperationException) { }
        };
        UpdateTooltip();
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        tooltipTimer.Start();
        _ = RefreshAsync();
    }

    private void SetDisplay(DisplayMode next)
    {
        var updated = settings with { Display = next };
        if (updated.Save()) settings = updated;
        UpdateTooltip();
    }

    private async Task ToggleAutoUseAsync()
    {
        var updated = settings with { AutoUseBankedReset = !settings.AutoUseBankedReset };
        bool saved = updated.Save();
        if (saved || !updated.AutoUseBankedReset) settings = updated;
        autoUse.Checked = service.AutoUse.Enabled = settings.AutoUseBankedReset;
        UpdateTrayIcon();
        if (!saved)
        {
            MessageBox.Show("Auto-use is off for this session. TrayMeter could not save the change. Check the setting after restarting.",
                "Codex TrayMeter", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        else if (autoUse.Checked) await RefreshAsync();
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume) return;
        try { dispatcher.BeginInvoke(() => { if (autoUse.Checked) _ = RefreshAsync(); }); }
        catch (InvalidOperationException) { }
    }

    private void UpdateTooltip()
    {
        remaining.Checked = settings.Display == DisplayMode.Remaining;
        used.Checked = settings.Display == DisplayMode.Used;
        UpdateTrayIcon();
        string text = state.Tooltip(settings.Display);
        if (tray.Text != text) tray.Text = text;
    }

    private void UpdateTrayIcon()
    {
        var now = DateTimeOffset.UtcNow;
        ResetIconColor next = service.AutoUse.HasWarning(now)
            ? ResetIconColor.Warning
            : ResetIconState.Select(state.BankedResetExpirations, now);
        if (next == iconColor) return;
        tray.Icon = iconVariants.Get(next);
        iconColor = next;
    }

    private async Task RefreshAsync()
    {
        if (exiting || !refresh.Enabled) return;
        timer.Stop();
        refresh.Enabled = false;
        try { await service.RefreshAsync(); }
        finally
        {
            if (!exiting)
            {
                UpdateTrayIcon();
                refresh.Enabled = true;
                timer.Interval = Math.Max(1000, (int)Math.Ceiling(service.PollDelay.TotalMilliseconds));
                timer.Start();
            }
        }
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
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        service.AutoUse.Enabled = false;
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
