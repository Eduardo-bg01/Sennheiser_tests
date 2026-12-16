using System;
using System.Drawing;
using System.Windows.Forms;

namespace BluetoothHeadphoneTest
{
    public class SummaryPanel : Panel
    {
        public event Action<BluetoothDeviceInfo> OnRestart;

        // Todo aprobado: se cierra solo para que run.bat siga. NUEVA PRUEBA lo cancela.
        private const int AutoCloseSeconds = 3;
        private Timer _autoClose;

        private static readonly Color BgDark = AppColors.BgDark;
        private static readonly Color BgCard = AppColors.BgCard;
        private static readonly Color BgRow = StationTheme.AccentMuted;
        private static readonly Color BgRowAlt = StationTheme.HeaderBg;
        private static readonly Color AccentCyan = AppColors.AccentCyan;
        private static readonly Color AccentGreen = AppColors.AccentGreen;
        private static readonly Color AccentRed = AppColors.AccentRed;
        private static readonly Color AccentYellow = AppColors.AccentYellow;
        private static readonly Color TextPrimary = AppColors.TextPrimary;
        private static readonly Color TextMuted = AppColors.TextMuted;
        private static readonly Color BorderColor = AppColors.BorderColor;

        public SummaryPanel(TestSession session)
        {
            BackColor = BgDark;
            Dock = DockStyle.Fill;

            bool passed = session.AllPassed;
            int passCount = 0;
            foreach (var r in session.Records) if (r.Result == TestResult.Pass) passCount++;
            var duration = DateTime.Now - session.StartTime;

            session.SaveReport();

            var scroll = new Panel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                BackColor = BgDark,
                Padding = new Padding(20)
            };

            var card = new Panel
            {
                BackColor = BgCard,
                Width = 860,
                Height = 520,
                Location = new Point(20, 20),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            card.Paint += (s, e) =>
            {
                using var pen = new Pen(BorderColor, 1);
                e.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1);
            };

            scroll.Controls.Add(card);
            scroll.Resize += (s, e) =>
            {
                card.Width = Math.Max(600, scroll.ClientSize.Width - 40);
            };

            Controls.Add(scroll);
            BuildCard(card, session, passed, passCount, duration);
        }

        private void BuildCard(Panel card, TestSession session,
                               bool passed, int passCount, TimeSpan duration)
        {
            card.Controls.Clear();
            int w = card.Width;
            int y = 16;

            var lblDev = new Label
            {
                Text = $"Dispositivo: {session.SelectedDevice?.Name ?? "—"}",
                Font = new Font("Segoe UI", 11f, FontStyle.Bold),
                ForeColor = TextPrimary,
                AutoSize = false,
                Size = new Size(w - 40, 28),
                Location = new Point(20, y),
                TextAlign = ContentAlignment.MiddleLeft
            };
            card.Controls.Add(lblDev);
            y += 30;

            var lblMac = new Label
            {
                Text = $"MAC: {session.SelectedDevice?.Address ?? "—"}",
                Font = new Font("Segoe UI", 9.5f),
                ForeColor = TextMuted,
                AutoSize = false,
                Size = new Size(w - 40, 24),
                Location = new Point(20, y),
                TextAlign = ContentAlignment.MiddleLeft
            };
            card.Controls.Add(lblMac);
            y += 32;

            var sep = new Panel
            {
                BackColor = BorderColor,
                Location = new Point(20, y),
                Size = new Size(w - 40, 1),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            card.Controls.Add(sep);
            y += 12;

            var hdrPanel = new Panel
            {
                BackColor = StationTheme.HeaderBg,
                Location = new Point(20, y),
                Size = new Size(w - 40, 30),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            AddRowLabel(hdrPanel, "PRUEBA", 0, w - 280, new Font("Segoe UI", 9f, FontStyle.Bold), AccentCyan);
            AddRowLabel(hdrPanel, "RESULTADO", w - 280, 120, new Font("Segoe UI", 9f, FontStyle.Bold), AccentCyan, ContentAlignment.MiddleCenter);
            AddRowLabel(hdrPanel, "HORA", w - 160, 140, new Font("Segoe UI", 9f, FontStyle.Bold), AccentCyan, ContentAlignment.MiddleRight);
            card.Controls.Add(hdrPanel);
            y += 34;

            int i = 0;
            foreach (var rec in session.Records)
            {
                bool ok = rec.Result == TestResult.Pass;
                bool na = rec.Result == TestResult.NotApplicable;
                bool fail = rec.Result == TestResult.Fail;

                var row = new Panel
                {
                    BackColor = i % 2 == 0 ? BgRow : BgRowAlt,
                    Location = new Point(20, y),
                    Size = new Size(w - 40, 42),
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
                };

                Color accentColor = ok ? AccentGreen : (na ? BorderColor : (fail ? AccentRed : TextMuted));
                var accent = new Panel
                {
                    BackColor = accentColor,
                    Location = new Point(0, 0),
                    Size = new Size(4, 42)
                };
                row.Controls.Add(accent);

                AddRowLabel(row, rec.Name, 14, w - 300,
                    new Font("Segoe UI", 10.5f, na ? FontStyle.Italic : FontStyle.Regular),
                    na ? TextMuted : TextPrimary);

                string resText = ok ? "✔  PASS" : (na ? "—  N/A" : (fail ? "✘  FAIL" : "·  Pend."));
                Color resColor = ok ? AccentGreen : (na ? TextMuted : (fail ? AccentRed : TextMuted));
                AddRowLabel(row, resText, w - 280, 120,
                    new Font("Segoe UI", 10f, FontStyle.Bold), resColor,
                    ContentAlignment.MiddleCenter);

                string timeText = na ? "—" : (rec.Timestamp.HasValue
                    ? rec.Timestamp.Value.ToString("HH:mm:ss") : "--:--:--");
                AddRowLabel(row, timeText, w - 160, 140,
                    new Font("Segoe UI", 9.5f), TextMuted,
                    ContentAlignment.MiddleRight);

                card.Controls.Add(row);
                y += 46;
                i++;
            }

            y += 16;

            Label lblAuto = null;
            if (passed)
            {
                lblAuto = new Label
                {
                    Font = StationTheme.BodyBold,
                    ForeColor = StationTheme.Success,
                    BackColor = StationTheme.SuccessMuted,
                    AutoSize = false,
                    Size = new Size(w - 40, 40),
                    Location = new Point(20, y),
                    TextAlign = ContentAlignment.MiddleLeft,
                    Padding = new Padding(12, 0, 0, 0),
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
                };
                card.Controls.Add(lblAuto);
                y += 52;
            }

            var btnNew = MakeButton("↺  NUEVA PRUEBA", StationTheme.ButtonKind.Secondary, 20, y, 220);
            var btnClose = MakeButton("SIGUIENTE PRUEBA", StationTheme.ButtonKind.Primary, 256, y, 240);
            btnNew.Click += (s, e) =>
            {
                StopAutoClose();
                if (lblAuto != null)
                    lblAuto.Visible = false;
                var btn = (Control)s;
                btn.FindForm()?.BeginInvoke(new Action(() =>
                {
                    using var selectForm = new DeviceSelectForm();
                    if (selectForm.ShowDialog() == DialogResult.OK)
                        OnRestart?.Invoke(selectForm.SelectedDevice);
                }));
            };
            btnClose.Click += (s, e) => FindForm()?.Close();
            card.Controls.AddRange(new Control[] { btnNew, btnClose });

            card.Height = y + StationTheme.ButtonHeight + 20;

            if (passed)
                StartAutoClose(lblAuto);
        }

        private void StartAutoClose(Label banner)
        {
            int left = AutoCloseSeconds;
            banner.Text = $"✔  Todo aprobado — continuando en {left}…";
            _autoClose = new Timer { Interval = 1000 };
            _autoClose.Tick += (s, e) =>
            {
                left--;
                banner.Text = $"✔  Todo aprobado — continuando en {left}…";
                if (left > 0)
                    return;
                StopAutoClose();
                FindForm()?.Close();
            };
            _autoClose.Start();
        }

        private void StopAutoClose()
        {
            _autoClose?.Stop();
            _autoClose?.Dispose();
            _autoClose = null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                StopAutoClose();
            base.Dispose(disposing);
        }

        private void AddRowLabel(Panel parent, string text, int x, int width,
            Font font, Color color,
            ContentAlignment align = ContentAlignment.MiddleLeft)
        {
            var lbl = new Label
            {
                Text = text,
                Font = font,
                ForeColor = color,
                AutoSize = false,
                Size = new Size(width, parent.Height),
                Location = new Point(x, 0),
                TextAlign = align,
                Padding = new Padding(align == ContentAlignment.MiddleLeft ? 8 : 0, 0, 4, 0)
            };
            parent.Controls.Add(lbl);
        }

        private static Button MakeButton(string text, StationTheme.ButtonKind kind, int x, int y, int w)
        {
            var btn = new Button
            {
                Text = text,
                Size = new Size(w, StationTheme.ButtonHeight),
                Location = new Point(x, y),
            };
            StationTheme.StyleButton(btn, kind);
            return btn;
        }
    }
}