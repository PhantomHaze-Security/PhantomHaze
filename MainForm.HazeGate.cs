namespace PhantomHaze;

public partial class MainForm
{
    private readonly PillButton _quotaButton = new();
    private readonly HazeGateQuota? _quota;
    private Form? _quotaWindow, _quotaNotice;
    private Label? _quotaSummary;
    private HazeGateUsage? _lastUsage;
    private DateTimeOffset _nextGatewayCheck;
    private bool _checkingGateway;
    private DateTimeOffset? _shortReset, _longReset;

    private void UpdateQuotaButton()
    {
        _quotaButton.Visible = _quota is not null && _settings.WebViewProtocol == WebProtocolCatalog.HazeGateId &&
            CurrentTopBarStyle is TopBarStyle.Comfortable or TopBarStyle.Comfy;
    }

    private IReadOnlyList<HazeGateProtocolOption> GetHazeGateAlternatives()
    {
        return GetAvailableWebProtocols()
            .Where(protocol => !protocol.Id.Equals(WebProtocolCatalog.HazeGateId, StringComparison.OrdinalIgnoreCase) &&
                protocol.GetUnavailableReason() is null)
            .GroupBy(protocol => protocol.Id, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .Select(protocol => new HazeGateProtocolOption(protocol.Id, protocol.DisplayName))
            .ToList();
    }

    private async Task SwitchHazeGateProtocolAsync(string id)
    {
        if (!GetHazeGateAlternatives().Any(option => option.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
        {
            Log("The selected HazeGate recovery protocol is no longer available under the current privacy settings.");
            return;
        }

        if (_privacy.Allows(PrivacyFeature.Preferences))
            SaveSettingChange(settings => settings.WebViewProtocol = id);
        else
            _settings.WebViewProtocol = id;
        UpdateQuotaButton();
        await ApplyWebViewProtocolToOpenTabsAsync();
    }

    private void OnQuotaUsage(HazeGateUsage usage)
    {
        if (IsDisposed || Disposing || _privacySession.Changing) return;
        var now = DateTimeOffset.UtcNow;
        var notices = new List<string>(2);
        void UpdateWindow(string name, LoadWindow window, LoadWindow? previous, ref DateTimeOffset? notifyAt)
        {
            bool expired = notifyAt <= now;
            if (expired) notices.Add($"The {name} limit has started to reset.");
            if (window.Used == window.Limit - 1 && (expired || previous?.Used != window.Used))
                notices.Add($"One page load remains in the {name} limit.");
            notifyAt = window.Used >= window.Limit - 1 ? window.NextExpiry : null;
        }

        UpdateWindow("3-minute", usage.Short, _lastUsage?.Short, ref _shortReset);
        UpdateWindow("3-hour", usage.Long, _lastUsage?.Long, ref _longReset);
        _lastUsage = usage;
        if (_quotaSummary is { IsDisposed: false }) _quotaSummary.Text = DescribeQuota(usage);
        if (notices.Count > 0) ShowQuotaNotice(string.Join(Environment.NewLine, notices), usage);
    }

    private static string DescribeQuota(HazeGateUsage usage)
    {
        static string Describe(string period, LoadWindow window)
        {
            string next = window.Used == 0 ? "" : $"   ·   Next slot in {HazeGateUsage.Countdown(window.NextExpiry)}";
            return $"{period}     {window.Used} of {window.Limit} used{next}";
        }
        return Describe("3 minutes", usage.Short) + Environment.NewLine + Environment.NewLine + Describe("3 hours", usage.Long);
    }

    private void RefreshQuota()
    {
        if (_quota is null || IsDisposed) return;
        try { OnQuotaUsage(_quota.Read()); }
        catch (IOException ex)
        {
            if (_quotaSummary is { IsDisposed: false }) _quotaSummary.Text = ex.Message;
            _shortReset = _longReset = null;
        }
    }

    private void TickQuota()
    {
        var now = DateTimeOffset.UtcNow;
        if (_quotaWindow is { IsDisposed: false } || _shortReset <= now || _longReset <= now) RefreshQuota();
        if (_quotaWindow is { IsDisposed: false } && now >= _nextGatewayCheck) _ = RefreshGatewayQuotaAsync();
    }

    private async Task RefreshGatewayQuotaAsync()
    {
        if (_quota is null || _checkingGateway) return;
        _checkingGateway = true;
        _nextGatewayCheck = DateTimeOffset.UtcNow.AddSeconds(30);
        try
        {
            var usage = await HazeGateClient.ReadUsageAsync(_updateCheckCancellation.Token);
            if (usage is not null && !IsDisposed && !_updateCheckCancellation.IsCancellationRequested) _quota.ObserveGateway(usage);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or System.Text.Json.JsonException)
        {
            // The device quota remains available offline and on gateways without the usage response.
        }
        finally { _checkingGateway = false; }
    }

    private Form NewQuotaWindow(string title)
    {
        var window = new Form
        {
            Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false,
            StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false,
            AutoScaleMode = AutoScaleMode.Dpi, ClientSize = new Size(435, 148), Padding = new Padding(16),
        };
        var close = new Button { Dock = DockStyle.Bottom, Text = "Close", Height = 30 };
        close.Click += (_, _) => window.Close();
        window.CancelButton = close;
        window.Controls.Add(close);
        RegisterProtectedAuxiliaryWindow(window, title);
        return window;
    }

    private void ShowQuotaWindow()
    {
        if (_quotaWindow is { IsDisposed: false }) { _quotaWindow.Activate(); return; }
        _quotaWindow = NewQuotaWindow("HazeGate page-load limits");
        _quotaSummary = SetupWindow.Paragraph("");
        _quotaWindow.Controls.Add(_quotaSummary);
        ApplyDialogTheme(_quotaWindow);
        _quotaWindow.FormClosed += (_, _) => { _quotaWindow = null; _quotaSummary = null; };
        RefreshQuota();
        _quotaWindow.Show(this);
        _ = RefreshGatewayQuotaAsync();
    }

    private void ShowQuotaNotice(string message, HazeGateUsage usage)
    {
        if (!Visible || !IsHandleCreated) return;
        _quotaNotice?.Close();
        var notice = NewQuotaWindow("HazeGate usage");
        _quotaNotice = notice;
        var label = SetupWindow.Paragraph(message + Environment.NewLine + Environment.NewLine + DescribeQuota(usage));
        notice.ClientSize = new Size(435, 200);
        notice.Controls.Add(label);
        ApplyDialogTheme(notice);
        var timer = new System.Windows.Forms.Timer { Interval = 8500 };
        timer.Tick += (_, _) => notice.Close();
        notice.FormClosed += (_, _) => { timer.Dispose(); if (_quotaNotice == notice) _quotaNotice = null; };
        notice.Show(this);
        timer.Start();
    }
}
