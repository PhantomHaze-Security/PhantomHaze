namespace PhantomHaze;

internal sealed record SetupAccessibility(
    string FontName,
    int FontSize,
    bool HighContrast,
    bool LargerControls,
    bool DarkTheme);

internal sealed record SetupChoices(
    string? Theme,
    string? Protocol,
    bool? SaveHistory,
    bool? SaveCookies,
    bool OpenSettings,
    SetupAccessibility Accessibility,
    string? ImportPackage);

internal sealed class PrivacyPicker : UserControl
{
    private sealed record PrivacyOption(PrivacyMode Value, string Label)
    {
        public override string ToString() => Label;
    }

    private readonly ComboBox _mode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 270, AccessibleName = "Privacy mode" };
    private readonly Label _description = SetupWindow.Paragraph("");
    private readonly CheckedListBox _features = new()
    {
        Dock = DockStyle.Top, Height = 175, CheckOnClick = true, AccessibleName = "Permitted storage features",
        IntegralHeight = false, HorizontalScrollbar = true,
    };
    public event EventHandler? SelectionChanged;

    public PrivacyPicker(TyCoPrivacy? current)
    {
        AutoSize = true;
        Dock = DockStyle.Top;
        Width = 560;
        var layout = SetupWindow.Stack();
        Controls.Add(layout);
        _description.MaximumSize = new Size(540, 0);
        layout.Controls.Add(_mode);
        layout.Controls.Add(_description);
        layout.Controls.Add(_features);
        foreach (var option in TyCoPrivacy.Options)
            _features.Items.Add(option.Label, ((current?.Custom ?? TyCoPrivacy.Essential) & option.Feature) != 0);
        _mode.Items.AddRange(
        [
            new PrivacyOption(PrivacyMode.Cloud, "Compatibility + Cloud"),
            new PrivacyOption(PrivacyMode.Compatibility, "Compatibility"),
            new PrivacyOption(PrivacyMode.Lite, "Lite"),
            new PrivacyOption(PrivacyMode.Core, "Core"),
            new PrivacyOption(PrivacyMode.Custom, "Custom"),
        ]);
        _mode.SelectedIndexChanged += (_, _) => UpdateDescription();
        _mode.SelectedItem = _mode.Items.OfType<PrivacyOption>().FirstOrDefault(item => item.Value == current?.Mode);
        UpdateDescription();
    }

    public TyCoPrivacy? SelectedPolicy
    {
        get
        {
            if (_mode.SelectedItem is not PrivacyOption option) return null;
            var custom = PrivacyFeature.None;
            foreach (int index in _features.CheckedIndices) custom |= TyCoPrivacy.Options[index].Feature;
            return new TyCoPrivacy(option.Value, custom);
        }
    }

    private void UpdateDescription()
    {
        var mode = SelectedPolicy?.Mode;
        _features.Visible = mode == PrivacyMode.Custom;
        _description.Text = mode switch
        {
            PrivacyMode.Cloud => "Allows all features, including HazeGate and cloud-based extensions.",
            PrivacyMode.Compatibility => "Allows local features. Cloud browsing and cloud-based extensions stay off.",
            PrivacyMode.Lite => "Keeps essential items: your look, users, logs and Master Log. Web pages stay in memory.",
            PrivacyMode.Core => "Keeps no app data except this privacy choice. Web pages stay in memory.",
            PrivacyMode.Custom => "Choose each type of data PhantomHaze may keep.",
            _ => "Choose what PhantomHaze may keep on this computer.",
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
    private readonly Label _settingsPreview = Paragraph("");
    private readonly List<(string Title, Control Page)> _pages = new();
    private int _index;
    private readonly bool _firstRun;
    private bool _finished;
    private bool _quickStart;
    private string? _importPackage;
    private int _customisationPage = -1;
    private string _accessibilityFontName = "Segoe UI";
    private int _accessibilityFontSize = 9;
    private bool _accessibilityHighContrast;
    private bool _accessibilityLargerControls;
    private bool _accessibilityDarkTheme;
    private Font? _setupFont;
    private Font _titleFont;

    public TyCoPrivacy? SelectedPolicy => _quickStart
        ? new TyCoPrivacy(PrivacyMode.Compatibility, PrivacyFeature.None)
        : _privacy.SelectedPolicy;
    public SetupChoices Choices => new(
        _theme.Enabled && _theme.SelectedIndex > 0 ? _theme.SelectedItem as string : null,
        _protocol.Enabled && _protocol.SelectedItem is WebProtocol p ? p.Id : null,
        StorageValue(_history),
        StorageValue(_cookies),
        _more.Checked,
        new SetupAccessibility(
            _accessibilityFontName,
            _accessibilityFontSize,
            _accessibilityHighContrast,
            _accessibilityLargerControls,
            _accessibilityDarkTheme),
        _importPackage);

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
        ClientSize = new Size(680, 560);
        MinimumSize = new Size(450, 390);
        _titleFont = new Font(Font.FontFamily, 18, FontStyle.Bold);
        _heading.Font = _titleFont;
        Padding = new Padding(22);
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Top, ColumnCount = 2, AutoSize = true, Margin = Padding.Empty,
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var headingLayout = Stack();
        headingLayout.Controls.Add(_step);
        headingLayout.Controls.Add(_heading);
        var accessibility = new Button
        {
            Text = "Accessibility",
            AutoSize = true,
            AccessibleDescription = "Change text, contrast, control size and setup colours.",
        };
        accessibility.Visible = _firstRun;
        accessibility.Click += (_, _) => ShowAccessibilityOptions();
        header.Controls.Add(headingLayout, 0, 0);
        header.Controls.Add(accessibility, 1, 0);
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
                Paragraph(recoveryMessage ?? "Choose what PhantomHaze can save, then choose how it looks and opens pages."),
                Paragraph("You can use the full guided setup, or choose Quick Start."));

            var quick = Stack();
            var quickHelp = Paragraph("Not sure where to start? Quick Start uses safe local defaults or imports a settings backup.");
            var skip = new Button
            {
                Text = "Skip setup — not recommended for new users",
                AutoSize = true,
                AccessibleDescription = "Finish with local Compatibility privacy and normal app defaults.",
            };
            skip.Click += (_, _) =>
            {
                if (ShowProtectedDialog(() => MessageBox.Show(this,
                    "Skip the guided setup and use Compatibility with the default settings?\n\n" +
                    "Cloud browsing and cloud-based extensions will be off. This is not recommended for new users.",
                    "Quick Start",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2)) == DialogResult.Yes)
                    FinishQuickStart(null);
            };
            var import = new Button
            {
                Text = "Import a .phstg file and open PhantomHaze",
                AutoSize = true,
            };
            import.Click += (_, _) => ImportQuickStart();
            quick.Controls.AddRange([quickHelp, skip, import]);
            AddPage("Quick Start", quick);
        }
        AddPage("TyCo Privacy Settings", _privacy,
            Paragraph("Your choice applies to everyone using PhantomHaze on this Windows account. It overrides Settings and extensions."),
            Paragraph(_firstRun
                ? "Data blocked by this choice is deleted. You can change this later in Settings."
                : "Blocked data is deleted. Saving closes open tabs and discards unsaved Settings changes. Close other PhantomHaze windows first."));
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
                UpdateSettingsPreview();
            };
            _theme.SelectedIndexChanged += (_, _) => UpdateSettingsPreview();
            _history.SelectedIndexChanged += (_, _) => UpdateSettingsPreview();
            _cookies.SelectedIndexChanged += (_, _) => UpdateSettingsPreview();
            _settingsPreview.BorderStyle = BorderStyle.FixedSingle;
            _settingsPreview.Padding = new Padding(10);
            _settingsPreview.BackColor = SystemColors.Window;
            _customisationPage = _pages.Count;
            AddPage("Make it yours", Paragraph("Choose a look and how pages open."), Paragraph("Theme"), _theme,
                Paragraph("Web View protocol"), _protocol, _protocolHelp, _advanced, advancedOptions,
                Paragraph("Preview"), _settingsPreview, _blocked);
            AddPage("Browse and manage tabs",
                Paragraph("Choose Web. Type an address or search in the address box, then press Enter."),
                Paragraph("Shortcuts: Ctrl+T opens a tab, F5 refreshes, Alt+Left goes back, Ctrl+W closes a tab, and Ctrl+H opens history."),
                Paragraph("The protection switch controls screen-capture protection. The indicator tells you if it is on."));
            AddPage("Extensions and settings",
                Paragraph("Open the Settings gear to change the app. Choose Save when you are done."),
                Paragraph("Install a .phext extension from Settings → Extensions → Import extension."),
                Paragraph("Use Settings → Change privacy settings to review or change what PhantomHaze may save."), _more);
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
        Margin = new Padding(0, 5, 0, 10), MaximumSize = new Size(560, 0),
    };

    private static ComboBox Choice(string name) => new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 335, AccessibleName = name };

    private static ComboBox StorageChoice(string name)
    {
        var box = Choice(name);
        box.Items.AddRange(["Keep my current choice", "Save between sessions", "Keep in memory for this session"]);
        box.SelectedIndex = 0;
        return box;
    }

    private void ImportQuickStart()
    {
        using var picker = new OpenFileDialog
        {
            Title = "Import PhantomHaze Settings",
            Filter = "PhantomHaze settings (*.phstg)|*.phstg",
            DefaultExt = "phstg",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (ShowProtectedDialog(() => picker.ShowDialog(this)) != DialogResult.OK) return;
        try
        {
            _ = PhantomSettingsPackage.Read(picker.FileName);
            if (ShowProtectedDialog(() => MessageBox.Show(this,
                    "Import this settings file and open PhantomHaze?\n\n" +
                    "Quick Start uses Compatibility privacy. Cloud browsing and cloud-based extensions stay off.",
                    "Quick Start",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question)) == DialogResult.Yes)
                FinishQuickStart(picker.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            ShowProtectedDialog(() => MessageBox.Show(this, $"This settings file could not be used:\n\n{ex.Message}", "Quick Start",
                MessageBoxButtons.OK, MessageBoxIcon.Warning));
        }
    }

    private void FinishQuickStart(string? package)
    {
        _quickStart = true;
        _importPackage = package;
        _finished = true;
        DialogResult = DialogResult.OK;
    }

    private void ShowAccessibilityOptions()
    {
        using var dialog = new Form
        {
            Text = "Setup accessibility",
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false,
            ClientSize = new Size(420, 450),
            AutoScaleMode = AutoScaleMode.Dpi,
        };
        dialog.HandleCreated += (_, _) => NativeMethods.ExcludeFromCapture(dialog.Handle, true);
        var layout = Stack();
        layout.Padding = new Padding(16);
        var font = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 320 };
        foreach (string name in FontFamily.Families.Select(family => family.Name).OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
            font.Items.Add(name);
        font.SelectedItem = font.Items.Cast<string>().FirstOrDefault(name =>
            name.Equals(_accessibilityFontName, StringComparison.OrdinalIgnoreCase)) ?? "Segoe UI";
        var size = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
        size.Items.AddRange([9, 11, 13, 15]);
        size.SelectedItem = _accessibilityFontSize;
        var theme = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
        theme.Items.AddRange(["Light", "Dark"]);
        theme.SelectedIndex = _accessibilityDarkTheme ? 1 : 0;
        var highContrast = new CheckBox { Text = "Use high-contrast colours", Checked = _accessibilityHighContrast, AutoSize = true };
        var largeControls = new CheckBox { Text = "Make controls larger", Checked = _accessibilityLargerControls, AutoSize = true };
        var preview = Paragraph("Preview: The quick brown fox jumps over the lazy dog.");
        preview.BorderStyle = BorderStyle.FixedSingle;
        preview.Padding = new Padding(10);
        Font? previewFont = null;

        void Refresh()
        {
            bool dark = theme.SelectedIndex == 1;
            preview.BackColor = dark ? Color.Black : Color.White;
            preview.ForeColor = dark ? Color.White : Color.Black;
            float points = size.SelectedItem is int point ? point : 9;
            string family = font.SelectedItem as string ?? "Segoe UI";
            Font next = new(family, points, FontStyle.Regular);
            Font? previous = previewFont;
            preview.Font = previewFont = next;
            previous?.Dispose();
        }
        font.SelectedIndexChanged += (_, _) => Refresh();
        size.SelectedIndexChanged += (_, _) => Refresh();
        theme.SelectedIndexChanged += (_, _) => Refresh();
        layout.Controls.AddRange(
        [
            Paragraph("Font"), font,
            Paragraph("Text size"), size,
            Paragraph("Setup theme"), theme,
            highContrast, largeControls,
            Paragraph("Preview"), preview,
        ]);
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom, AutoSize = true };
        var apply = new Button { Text = "Apply", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        buttons.Controls.Add(apply);
        buttons.Controls.Add(cancel);
        dialog.Controls.Add(layout);
        dialog.Controls.Add(buttons);
        dialog.AcceptButton = apply;
        dialog.CancelButton = cancel;
        Refresh();
        DialogResult result = dialog.ShowDialog(this);
        if (result != DialogResult.OK)
        {
            previewFont?.Dispose();
            return;
        }

        _accessibilityFontName = font.SelectedItem as string ?? "Segoe UI";
        _accessibilityFontSize = size.SelectedItem is int point ? point : 9;
        _accessibilityDarkTheme = theme.SelectedIndex == 1;
        _accessibilityHighContrast = highContrast.Checked;
        _accessibilityLargerControls = largeControls.Checked;
        if (_theme.Items.Count > 0) _theme.SelectedIndex = _accessibilityDarkTheme ? 2 : 1;
        ApplySetupAccessibility();
        UpdateSettingsPreview();
        previewFont?.Dispose();
    }

    private void ApplySetupAccessibility()
    {
        _setupFont?.Dispose();
        _titleFont.Dispose();
        _setupFont = new Font(_accessibilityFontName, _accessibilityFontSize, FontStyle.Regular);
        _titleFont = new Font(_accessibilityFontName, _accessibilityFontSize + 9, FontStyle.Bold);
        _heading.Font = _titleFont;
        foreach (Control control in AllControls(this))
        {
            if (!ReferenceEquals(control, _heading))
                control.Font = _setupFont;
        }

        Color background = _accessibilityDarkTheme ? Color.Black :
            _accessibilityHighContrast ? Color.White : SystemColors.Control;
        Color foreground = _accessibilityDarkTheme ? Color.White : SystemColors.ControlText;
        BackColor = _body.BackColor = background;
        ForeColor = foreground;
        foreach (Control control in AllControls(this))
        {
            if (control is not Label and not Button and not ComboBox and not CheckBox and not TextBox and
                not CheckedListBox and not ListBox and not NumericUpDown)
                control.BackColor = background;
        }
        foreach (Control control in AllControls(this).OfType<Label>())
        {
            if (control == _blocked) control.ForeColor = Color.Firebrick;
            else if (control == _step) control.ForeColor = _accessibilityDarkTheme ? Color.Silver : Color.DimGray;
            else control.ForeColor = foreground;
        }
        if (_accessibilityLargerControls)
        {
            MinimumSize = new Size(540, 450);
            foreach (Button button in AllControls(this).OfType<Button>())
                button.MinimumSize = new Size(Math.Max(105, button.MinimumSize.Width), 38);
        }
        else
        {
            MinimumSize = new Size(450, 390);
            foreach (Button button in AllControls(this).OfType<Button>())
                button.MinimumSize = new Size(button == _next ? 105 : 0, 32);
        }
    }

    private static IEnumerable<Control> AllControls(Control root)
    {
        var pending = new Stack<Control>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            Control control = pending.Pop();
            yield return control;
            foreach (Control child in control.Controls) pending.Push(child);
        }
    }

    private static T ShowProtectedDialog<T>(Func<T> show)
    {
        return NativeMethods.RunWithDialogActivationHook(
            window => _ = NativeMethods.ExcludeFromCapture(window, true),
            show);
    }

    private void UpdateSettingsPreview()
    {
        string theme = _theme.Enabled && _theme.SelectedItem is string value && _theme.SelectedIndex > 0 ? value : "Current look";
        string protocol = _protocol.SelectedItem switch
        {
            WebProtocol selected => selected.DisplayName,
            _ => "Current protocol",
        };
        string history = !_advanced.Checked || !_history.Enabled ? "history unchanged" :
            _history.SelectedIndex == 1 ? "save history" : "keep history for this session";
        string cookies = !_advanced.Checked || !_cookies.Enabled ? "cookies unchanged" :
            _cookies.SelectedIndex == 1 ? "save sign-in cookies" : "keep cookies for this session";
        _settingsPreview.Text = $"{theme} theme · {protocol} · {history} · {cookies}";
        _settingsPreview.BackColor = _accessibilityDarkTheme || theme.Equals("Dark", StringComparison.OrdinalIgnoreCase)
            ? Color.FromArgb(31, 36, 43) : Color.White;
        _settingsPreview.ForeColor = IsDarkColor(_settingsPreview.BackColor) ? Color.White : Color.Black;
    }

    private static bool IsDarkColor(Color color) =>
        ((color.R * 299) + (color.G * 587) + (color.B * 114)) / 1000 < 145;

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
        if (_firstRun && _index == _customisationPage && SelectedPolicy is { } privacy)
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
            UpdateSettingsPreview();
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
            _ => SelectedPolicy?.Allows(PrivacyFeature.BrowserFiles) == false ? "Pages open in memory with HTMLRenderer." : "Keep the current choice.",
        };
        UpdateSettingsPreview();
    }

    private void UpdateNext() => _next.Enabled = _firstRun && _index < 2 || SelectedPolicy is not null;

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
        if (disposing)
        {
            _titleFont.Dispose();
            _setupFont?.Dispose();
        }
    }
}
