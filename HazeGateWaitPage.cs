namespace PhantomHaze;

// HTMLRenderer draws canvas fallback content. Use a local, double-buffered playfield so the game
// also works without page scripts, WebView2, or any additional gateway traffic.
internal sealed class HazeGateWaitPage : Panel
{
    internal const string TitlePrefix = "Slow down there bud, you can start browsing again in ";
    private readonly System.Windows.Forms.Timer _clock = new() { Interval = 250 };
    private readonly Font _titleFont;
    public HazeGateWaitPage(
        DateTimeOffset reset,
        Action retry,
        IReadOnlyList<HazeGateProtocolOption> alternatives,
        Func<string, Task> switchProtocol)
    {
        Dock = DockStyle.Fill;
        BackColor = Color.White;
        AutoScroll = true;
        Padding = new Padding(18);
        var layout = SetupWindow.Stack();
        Controls.Add(layout);
        _titleFont = new Font(SystemFonts.MessageBoxFont!.FontFamily, 15, FontStyle.Bold);
        var title = SetupWindow.Paragraph(TitlePrefix + HazeGateUsage.Countdown(reset));
        title.Font = _titleFont;
        var game = new GravityGame();
        layout.Controls.Add(title);
        layout.Controls.Add(SetupWindow.Paragraph("You can play this game while you wait"));
        if (alternatives.Count > 0)
        {
            var switcher = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false };
            var choices = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = 220,
                AccessibleName = "Web View protocol",
            };
            choices.Items.AddRange(alternatives.ToArray());
            choices.SelectedIndex = 0;
            var continueButton = new Button { Text = "Switch and continue browsing", AutoSize = true };
            continueButton.Click += async (_, _) =>
            {
                if (choices.SelectedItem is not HazeGateProtocolOption option) return;
                continueButton.Enabled = false;
                try { await switchProtocol(option.Id); }
                finally { if (!IsDisposed) continueButton.Enabled = true; }
            };
            switcher.Controls.Add(choices);
            switcher.Controls.Add(continueButton);
            layout.Controls.Add(switcher);
        }
        layout.Controls.Add(game);
        _clock.Tick += (_, _) =>
        {
            if (DateTimeOffset.UtcNow < reset)
            {
                title.Text = TitlePrefix + HazeGateUsage.Countdown(reset);
                return;
            }
            _clock.Stop();
            retry();
        };
        _clock.Start();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _clock.Dispose();
        base.Dispose(disposing);
        if (disposing) _titleFont.Dispose();
    }

    private sealed class GravityGame : Control
    {
        private readonly System.Windows.Forms.Timer _frames = new() { Interval = 20 };
        private readonly Font _scoreFont = new("Consolas", 30, GraphicsUnit.Pixel);
        private double _y = 120, _speed;
        private int _score, _wall = 480, _gap = 85;
        private bool _lifting, _over, _playing;

        public GravityGame()
        {
            Size = new Size(480, 270);
            DoubleBuffered = true;
            TabStop = true;
            AccessibleName = "Gravity game. Hold Space or the mouse to fly.";
            BackColor = Color.FromArgb(240, 245, 250);
            _frames.Tick += (_, _) => Advance();
        }

        private void Lift()
        {
            if (_over)
            {
                _y = 120;
                _speed = _score = 0;
                _wall = 480;
                _over = false;
            }
            _playing = _lifting = true;
            _frames.Start();
        }

        private void Advance()
        {
            _speed = Math.Clamp(_speed + (_lifting ? -0.09 : 0.05), -4, 4);
            _y += _speed;
            _wall -= 2;
            if (_wall < -24)
            {
                _wall = 480;
                _gap = Random.Shared.Next(28, 142);
                _score++;
            }
            if (_y < 0 || _y + 30 > 270 || (_wall < 40 && _wall + 24 > 10 && (_y < _gap || _y + 30 > _gap + 96)))
            {
                _over = true;
                _frames.Stop();
            }
            Invalidate();
        }

        protected override bool IsInputKey(Keys key) => key == Keys.Space || base.IsInputKey(key);
        protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Space && !_lifting) { Lift(); e.Handled = true; } }
        protected override void OnKeyUp(KeyEventArgs e) { base.OnKeyUp(e); if (e.KeyCode == Keys.Space) _lifting = false; }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Focus(); Capture = true; Lift(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); Capture = false; _lifting = false; }
        protected override void OnLostFocus(EventArgs e) { _lifting = false; base.OnLostFocus(e); }
        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible) { _lifting = false; _frames.Stop(); }
            else if (_playing && !_over) _frames.Start();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.ScaleTransform(Width / 480f, Height / 270f);
            g.FillRectangle(Brushes.SeaGreen, _wall, 0, 24, _gap);
            g.FillRectangle(Brushes.SeaGreen, _wall, _gap + 96, 24, 270 - _gap - 96);
            g.FillRectangle(Brushes.Red, 10, (float)Math.Clamp(_y, 0, 240), 30, 30);
            g.DrawString($"Score {_score}", _scoreFont, Brushes.Black, 280, 10);
            if (_over || !_playing)
                g.DrawString(_over ? "Click or press Space to restart" : "Click or press Space to start", Font, Brushes.Black, 130, 126);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _frames.Dispose(); _scoreFont.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
