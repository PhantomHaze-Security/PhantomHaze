namespace PhantomHaze;

internal sealed record SetupChoices(string? Theme, string? Protocol, bool? SaveHistory, bool? SaveCookies, bool OpenSettings);

internal sealed class PrivacyPicker : UserControl
{
    private readonly ComboBox _mode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 230, AccessibleName = "Privacy mode" };
    private readonly Label _description = SetupWindow.Paragraph("");
    private readonly CheckedListBox _features = new()
    {
        Dock = DockStyle.Top, Height = 175, CheckOnClick = true, AccessibleName = "Permitted storage features",
        IntegralHeight = false,
    };
    public event EventHandler? SelectionChanged;

    public PrivacyPicker(TyCoPrivacy? current)
    {
        AutoSize = true;
        Dock = DockStyle.Top;
        var layout = SetupWindow.Stack();
        Controls.Add(layout);
        layout.Controls.Add(_mode);
        layout.Controls.Add(_description);
        layout.Controls.Add(_features);
        foreach (var option in TyCoPrivacy.Options)
            _features.Items.Add(option.Label, ((current?.Custom ?? TyCoPrivacy.Essential) & option.Feature) != 0);
        _mode.Items.AddRange(Enum.GetNames<PrivacyMode>());
        _mode.SelectedIndexChanged += (_, _) => UpdateDescription();
        _mode.SelectedItem = current?.Mode.ToString();
        UpdateDescription();
    }

    public TyCoPrivacy? SelectedPolicy
    {
        get
        {
            if (!Enum.TryParse(_mode.SelectedItem as string, out PrivacyMode mode)) return null;
            var custom = PrivacyFeature.None;
            foreach (int index in _features.CheckedIndices) custom |= TyCoPrivacy.Options[index].Feature;
            return new TyCoPrivacy(mode, custom);
        }
    }

    private void UpdateDescription()
    {
        var mode = SelectedPolicy?.Mode;
        _features.Visible = mode == PrivacyMode.Custom;
        _description.Text = mode switch
        {
            PrivacyMode.Cloud => "Unlock all storage options, HazeGate and cloud-capable extensions. Optional features such as saved history still have their own switches.",
            PrivacyMode.Compatibility => "Unlock local storage features. HazeGate and extensions with gateways, remote actions or programmable web content are blocked.",
            PrivacyMode.Lite => "Keep your theme, top bar, PhantomHaze Users, activity logs and Master Log. Web View uses HTMLRenderer in memory.",
            PrivacyMode.Core => "Keep only your TyCo privacy choice. Browse with HTMLRenderer in memory, with activity logging and all other app storage disabled.",
            PrivacyMode.Custom => "Check each feature you want to allow. Master Log archives need activity logs, saved cookies need WebView2 temporary files, and cloud extensions need installed extensions.",
            _ => "Choose Cloud, Compatibility, Lite, Core or Custom to continue.",
        };
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }
}

internal sealed class SetupWindow : Form
{
    private readonly Panel _body = new() { Dock = DockStyle.Fill, AutoScroll = true };
    private readonly Label _step = new() { AutoSize = true, ForeColor = Color.DimGray };
    private readonly Label _heading = new() { AutoSize = true, Margin = new Padding(0, 6, 0, 14) };
    private readonly Button _back = new() { Text = "Back", AutoSize = true };
    private readonly Button _next = new() { AutoSize = true, MinimumSize = new Size(105, 32) };
    private readonly PrivacyPicker _privacy;
    private readonly ComboBox _theme = Choice("Theme");
    private readonly ComboBox _protocol = Choice("Web View protocol");
    private readonly CheckBox _advanced = new() { Text = "Customise more settings", AutoSize = true };
    private readonly ComboBox _history = StorageChoice("Browsing history");
    private readonly ComboBox _cookies = StorageChoice("WebView2 sign-in cookies");
    private readonly CheckBox _more = new() { Text = "Open the full Settings window after setup", AutoSize = true };
    private readonly Label _protocolHelp = Paragraph("");
    private readonly Label _blocked = Paragraph(TyCoPrivacy.BlockedMessage);
    private readonly List<(string Title, Control Page)> _pages = new();
    private int _index;
    private readonly bool _firstRun;
    private bool _finished;
    private readonly Font _titleFont;

    public TyCoPrivacy? SelectedPolicy => _privacy.SelectedPolicy;
    public SetupChoices Choices => new(
        _theme.Enabled && _theme.SelectedIndex > 0 ? _theme.SelectedItem as string : null,
        _protocol.Enabled && _protocol.SelectedItem is WebProtocol p ? p.Id : null, StorageValue(_history), StorageValue(_cookies), _more.Checked);

    private bool? StorageValue(ComboBox choice) => _advanced.Checked && choice.Enabled && choice.SelectedIndex > 0
        ? choice.SelectedIndex == 1 : null;

    public SetupWindow(TyCoPrivacy? current = null, string? recoveryMessage = null)
    {
        _firstRun = current is null;
        Text = _firstRun ? "PhantomHaze setup" : "TyCo Privacy Settings";
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = _firstRun ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimizeBox = MaximizeBox = false;
        ControlBox = !_firstRun;
        ClientSize = new Size(640, 530);
        MinimumSize = new Size(450, 390);
        _titleFont = new Font(Font.FontFamily, 18, FontStyle.Bold);
        _heading.Font = _titleFont;
        Padding = new Padding(22);
        var header = Stack();
        header.Controls.Add(_step);
        header.Controls.Add(_heading);
        var footer = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 10, 0, 0),
        };
        footer.Controls.Add(_next);
        footer.Controls.Add(_back);
        Controls.Add(_body);
        Controls.Add(header);
        Controls.Add(footer);
        _privacy = new PrivacyPicker(current);
        if (_firstRun)
        {
            AddPage("Welcome to PhantomHaze",
                Paragraph(recoveryMessage ?? "Set up your browser in a few short steps. First you’ll choose what PhantomHaze may store on this Windows account. Then pick how your browser looks and how it opens pages."),
                Paragraph("Use Back to revisit any step. Your choices take effect when you finish setup."));
        }
        AddPage("TyCo Privacy Settings", _privacy,
            Paragraph("This choice applies to every PhantomHaze User on this Windows account. It takes priority over app settings, backups and extensions. Previously saved data stays on the device."),
            Paragraph(_firstRun ? "You can change this later in Settings." : "Saving closes the current tabs and discards unsaved edits in Settings. PhantomHaze then reopens under your new privacy choice. Close any other PhantomHaze windows first."));
        if (_firstRun)
        {
            _theme.Items.AddRange(["Current theme (Light on a new installation)", "Light", "Dark"]);
            _theme.SelectedIndex = 0;
            _protocol.DisplayMember = nameof(WebProtocol.DisplayName);
            _protocol.SelectedIndexChanged += (_, _) => DescribeProtocol();
            _blocked.ForeColor = Color.Firebrick;
            var advancedOptions = Stack();
            advancedOptions.Controls.AddRange([Paragraph("Browsing history"), _history, Paragraph("WebView2 sign-in cookies"), _cookies]);
            advancedOptions.Visible = false;
            _advanced.CheckedChanged += (_, _) =>
            {
                advancedOptions.Visible = _advanced.Checked;
                UpdateBlockedHint();
            };
            AddPage("Make it yours", Paragraph("Theme"), _theme,
                Paragraph("Web View protocol"), _protocol, _protocolHelp, _advanced, advancedOptions, _blocked);
            AddPage("Browse and manage tabs",
                Paragraph("Select Web on the top bar. Press Ctrl+L to enter an address or search, then press Enter."),
                Paragraph("Open a tab with Ctrl+T. F5 refreshes the page, Alt+Left goes back and Ctrl+W closes the tab. Ctrl+H opens history and favourites."),
                Paragraph("The protection indicator shows whether the window is excluded from screen capture. Use its switch to change protection and see when it will resume."));
            AddPage("Extensions and settings",
                Paragraph("Open the Settings gear to change the theme under Appearance or choose a Web View protocol under General. Click Save to apply your changes."),
                Paragraph("To install a .phext file, choose Settings → Extensions → Import extension, select the file and click Save. The same tab lets you disable or uninstall it."),
                Paragraph("To review what the app can store, choose Change privacy settings. A red message beside a locked feature explains how to unlock it."), _more);
        }

        _back.Click += (_, _) => { _index--; ShowPage(); };
        _next.Click += (_, _) =>
        {
            if (_index < _pages.Count - 1) { _index++; ShowPage(); return; }
            if (SelectedPolicy is null) return;
            _finished = true;
            DialogResult = DialogResult.OK;
        };
        _privacy.SelectionChanged += (_, _) => UpdateNext();
        AcceptButton = _next;
        if (_firstRun) HandleCreated += (_, _) => NativeMethods.ExcludeFromCapture(Handle, true);
        ShowPage();
    }

    internal static TableLayoutPanel Stack()
    {
        var stack = new TableLayoutPanel { ColumnCount = 1, Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty };
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return stack;
    }

    internal static Label Paragraph(string text) => new()
    {
        Text = text, Dock = DockStyle.Top, AutoSize = true, UseMnemonic = false,
        Margin = new Padding(0, 5, 0, 10),
    };

    private static ComboBox Choice(string name) => new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 335, AccessibleName = name };

    private static ComboBox StorageChoice(string name)
    {
        var box = Choice(name);
        box.Items.AddRange(["Keep my current choice", "Save between sessions", "Keep in memory for this session"]);
        box.SelectedIndex = 0;
        return box;
    }

    private void UpdateBlockedHint() => _blocked.Visible = !_theme.Enabled || !_protocol.Enabled ||
        (_advanced.Checked && (!_history.Enabled || !_cookies.Enabled));

    private void AddPage(string title, params Control[] controls)
    {
        var page = Stack();
        page.Visible = false;
        page.Controls.AddRange(controls);
        _pages.Add((title, page));
        _body.Controls.Add(page);
    }

    private void ShowPage()
    {
        var (title, page) = _pages[_index];
        foreach (var item in _pages) item.Page.Visible = item.Page == page;
        _body.AutoScrollPosition = Point.Empty;
        _heading.Text = title;
        _step.Text = _firstRun ? $"Step {_index + 1} of {_pages.Count}" : "";
        _back.Visible = _index > 0;
        _next.Text = _index < _pages.Count - 1 ? "Next" : _firstRun ? "Finish setup" : "Save and reopen";
        if (_firstRun && _index == 2 && SelectedPolicy is { } privacy)
        {
            _theme.Enabled = privacy.Allows(PrivacyFeature.Appearance);
            var old = (_protocol.SelectedItem as WebProtocol)?.Id;
            _protocol.Items.Clear();
            _protocol.Items.Add("Current protocol (privacy rules apply)");
            foreach (var protocol in WebProtocolCatalog.BuiltIn.Where(p => privacy.AllowsProtocol(p.Id)))
                _protocol.Items.Add(protocol);
            _protocol.SelectedItem = _protocol.Items.OfType<WebProtocol>().FirstOrDefault(p => p.Id == old);
            if (_protocol.SelectedIndex < 0) _protocol.SelectedIndex = 0;
            _protocol.Enabled = privacy.Allows(PrivacyFeature.Preferences) || _protocol.Items.Count > 2;
            _history.Enabled = privacy.Allows(PrivacyFeature.History);
            _cookies.Enabled = privacy.Allows(PrivacyFeature.Cookies | PrivacyFeature.BrowserFiles);
            UpdateBlockedHint();
            DescribeProtocol();
        }
        UpdateNext();
    }

    private void DescribeProtocol()
    {
        var p = _protocol.SelectedItem as WebProtocol;
        _protocolHelp.Text = p?.Id switch
        {
            WebProtocolCatalog.HazeGateId => "Loads pages through the HazeGate cloud gateway. Each page or refresh uses one load from both time limits.",
            WebProtocolCatalog.LegacyId => "Uses the Windows Internet Explorer engine for older sites.",
            WebProtocolCatalog.WebView2Id => "Uses Microsoft Edge’s browser engine for modern sites.",
            WebProtocolCatalog.HtmlRendererId => "Draws pages locally with a lightweight renderer. Complex sites may look different.",
            _ => SelectedPolicy?.Allows(PrivacyFeature.BrowserFiles) == false ? "HTMLRenderer opens pages in memory under this privacy choice." : "Keep your current protocol, or use WebView2 on a new installation.",
        };
    }

    private void UpdateNext() => _next.Enabled = _firstRun && _index == 0 || SelectedPolicy is not null;

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (_firstRun && !_finished && e.CloseReason is not (CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing))
        {
            e.Cancel = true;
            DialogResult = DialogResult.None;
        }
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) _titleFont.Dispose();
    }
}
