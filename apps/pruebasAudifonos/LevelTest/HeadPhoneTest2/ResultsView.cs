namespace HeadPhoneTest2
{
    internal enum Verdict { Pass, Fail, Info }

    // Lo que muestra una tarjeta: el valor medido, su veredicto y una nota opcional.
    internal sealed record CardData(string Value, Verdict Verdict, string? Note);

    // Pantalla de resultados de LevelTest: titulo, aviso opcional, una tarjeta por
    // medicion y "Repetir prueba". Solo muestra; las reglas de PASS/FAIL son de Form1.
    internal sealed class ResultsView : UserControl
    {
        public event EventHandler? RepeatRequested;

        // Veredicto general: franja verde/roja, o titulo neutro si la medicion no se evaluo.
        private readonly Label title = new()
        {
            Text = "Resultados de la prueba",
            Dock = DockStyle.Top,
            Height = 64,
            Font = StationTheme.Title,
            ForeColor = StationTheme.TextPrimary,
            Padding = new Padding(16, 0, 0, 0),
            TextAlign = ContentAlignment.MiddleLeft,
        };
        private readonly Label warning = new()
        {
            Dock = DockStyle.Top,
            Font = StationTheme.BodyBold,
            ForeColor = StationTheme.Danger,
            BackColor = StationTheme.DangerMuted,
            Padding = new Padding(14, 10, 14, 10),
            TextAlign = ContentAlignment.MiddleLeft,
            Visible = false,
        };
        private readonly TableLayoutPanel cards = new()
        {
            Dock = DockStyle.Fill,
            RowCount = 1,
            Padding = new Padding(0, 12, 0, 12),
        };
        // Valores crudos y ruta del log: para depurar desde una foto de la pantalla.
        private readonly Label details = new()
        {
            Dock = DockStyle.Bottom,
            Font = StationTheme.Caption,
            ForeColor = StationTheme.TextMuted,
            Padding = new Padding(4, 8, 4, 0),
            TextAlign = ContentAlignment.TopLeft,
        };
        private readonly Panel repeatRow = new() { Dock = DockStyle.Bottom, Height = 88 };
        private readonly Button repeat = new() { Text = "Repetir prueba", Size = new Size(280, StationTheme.ButtonHeight) };

        private readonly ResultCard balance = new("Balance de volumen");
        private readonly ResultCard volume = new("Volumen");
        private readonly ResultCard clipping = new("Clipping");

        public ResultsView()
        {
            BackColor = StationTheme.Card;
            cards.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            StationTheme.StyleButton(repeat, StationTheme.ButtonKind.Secondary);
            repeat.Click += (_, _) => RepeatRequested?.Invoke(this, EventArgs.Empty);
            repeatRow.Controls.Add(repeat);
            repeatRow.Resize += (_, _) => CenterRepeat();

            // Dock: el ultimo agregado se acomoda primero (titulo arriba de todo).
            Controls.Add(cards);
            Controls.Add(details);
            Controls.Add(repeatRow);
            Controls.Add(warning);
            Controls.Add(title);
            Resize += (_, _) => { FitWarning(); FitDetails(); };
        }

        // Una tarjeta null no se muestra (volumen en HD/IE; todas si no hubo medicion).
        // warningText null: sin aviso. detailsText: valores crudos para depurar.
        // overallPass: true = APROBADO (verde), false = FALLA (rojo), null = sin veredicto.
        public void ShowResults(CardData? balanceCard, CardData? volumeCard, CardData? clippingCard,
            string? warningText, string detailsText, bool? overallPass)
        {
            (title.Text, title.ForeColor, title.BackColor) = overallPass switch
            {
                true => ("✔  APROBADO — nivel dentro de límites", StationTheme.Success, StationTheme.SuccessMuted),
                false => ("✖  FALLA — revise la tarjeta en rojo", StationTheme.Danger, StationTheme.DangerMuted),
                _ => ("Resultados de la prueba", StationTheme.TextPrimary, StationTheme.Card),
            };

            var shown = new List<ResultCard>();
            foreach (var (card, data) in new[] { (balance, balanceCard), (volume, volumeCard), (clipping, clippingCard) })
            {
                if (data == null)
                    continue;
                card.Set(data);
                shown.Add(card);
            }
            cards.SuspendLayout();
            cards.Controls.Clear();
            cards.ColumnStyles.Clear();
            cards.ColumnCount = Math.Max(1, shown.Count);
            for (int i = 0; i < shown.Count; i++)
            {
                cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / shown.Count));
                shown[i].Dock = DockStyle.Fill;
                shown[i].Margin = new Padding(i == 0 ? 0 : 8, 0, i == shown.Count - 1 ? 0 : 8, 0);
                cards.Controls.Add(shown[i], i, 0);
            }
            cards.ResumeLayout(true);

            warning.Text = warningText ?? "";
            warning.Visible = warningText != null;
            details.Text = detailsText;
            FitWarning();
            FitDetails();
            CenterRepeat();
        }

        private void FitWarning()
        {
            if (!warning.Visible || Width <= 0)
                return;
            int width = Math.Max(100, warning.Width - warning.Padding.Horizontal);
            Size text = TextRenderer.MeasureText(warning.Text, warning.Font, new Size(width, int.MaxValue), TextFormatFlags.WordBreak);
            warning.Height = text.Height + warning.Padding.Vertical + 4;
        }

        private void FitDetails()
        {
            int width = Math.Max(100, Width - details.Padding.Horizontal);
            Size text = TextRenderer.MeasureText(details.Text.Length == 0 ? " " : details.Text, details.Font,
                new Size(width, int.MaxValue), TextFormatFlags.WordBreak);
            details.Height = text.Height + details.Padding.Vertical + 4;
        }

        private void CenterRepeat()
        {
            repeat.Left = (repeatRow.Width - repeat.Width) / 2;
            repeat.Top = (repeatRow.Height - repeat.Height) / 2;
        }
    }

    // Tarjeta de un resultado: encabezado arriba; simbolo, valor, veredicto y nota centrados.
    // Verde si pasa, rojo si falla, neutra si solo informa.
    // Se acomoda a mano con el texto medido, asi nada queda cortado ni flotando.
    internal sealed class ResultCard : Panel
    {
        private const int Pad = 20;
        private const int Gap = 12;

        private readonly Label heading = new()
        {
            Font = StationTheme.Heading,
            ForeColor = StationTheme.TextMuted,
            TextAlign = ContentAlignment.MiddleCenter,
        };
        private readonly Label glyph = new()
        {
            Font = new Font(StationTheme.FontFamily, 48f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleCenter,
        };
        private readonly Label value = new()
        {
            Font = StationTheme.Value,
            ForeColor = StationTheme.TextPrimary,
            TextAlign = ContentAlignment.MiddleCenter,
        };
        private readonly Label verdict = new()
        {
            Font = StationTheme.BodyBold,
            TextAlign = ContentAlignment.MiddleCenter,
        };
        private readonly Label note = new()
        {
            Font = StationTheme.Body,
            ForeColor = StationTheme.TextMuted,
            TextAlign = ContentAlignment.TopCenter,
        };

        public ResultCard(string headingText)
        {
            BackColor = StationTheme.Bg;
            DoubleBuffered = true;
            ResizeRedraw = true;
            heading.Text = headingText;
            foreach (var label in new[] { heading, glyph, value, verdict, note })
            {
                label.AutoSize = false;
                label.BackColor = Color.Transparent;
                Controls.Add(label);
            }
            Resize += (_, _) => LayoutContent();
        }

        private Color borderColor = StationTheme.Border;
        private int borderWidth = 1;

        public void Set(CardData data)
        {
            (BackColor, borderColor, borderWidth, glyph.Text, glyph.ForeColor, value.ForeColor) = data.Verdict switch
            {
                Verdict.Pass => (StationTheme.SuccessMuted, StationTheme.Success, 3, "✔", StationTheme.Success, StationTheme.Success),
                Verdict.Fail => (StationTheme.DangerMuted, StationTheme.Danger, 3, "✖", StationTheme.Danger, StationTheme.Danger),
                _ => (StationTheme.Bg, StationTheme.Border, 1, "", StationTheme.TextMuted, StationTheme.TextPrimary),
            };
            glyph.Visible = glyph.Text.Length > 0;
            value.Text = data.Value;
            (verdict.Text, verdict.ForeColor, verdict.BackColor) = data.Verdict switch
            {
                Verdict.Pass => ("✔  APROBADO", Color.White, StationTheme.Success),
                Verdict.Fail => ("✖  FALLA", Color.White, StationTheme.Danger),
                _ => ("Informativo", StationTheme.TextMuted, StationTheme.AccentMuted),
            };
            note.Text = data.Note ?? "";
            note.ForeColor = data.Verdict == Verdict.Fail ? StationTheme.Danger : StationTheme.TextMuted;
            note.Visible = !string.IsNullOrEmpty(data.Note);
            LayoutContent();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using var pen = new Pen(borderColor, borderWidth) { Alignment = System.Drawing.Drawing2D.PenAlignment.Inset };
            e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        private void LayoutContent()
        {
            int width = Math.Max(80, ClientSize.Width - 2 * Pad);
            int Measure(Label label) => TextRenderer.MeasureText(label.Text.Length == 0 ? " " : label.Text,
                label.Font, new Size(width, int.MaxValue), TextFormatFlags.WordBreak).Height;

            heading.SetBounds(Pad, Pad, width, Measure(heading));

            Size chip = TextRenderer.MeasureText(verdict.Text, verdict.Font);
            int chipWidth = Math.Min(width, chip.Width + 36);
            int chipHeight = chip.Height + 14;
            int glyphHeight = glyph.Visible ? Measure(glyph) : 0;
            int valueHeight = Measure(value);
            int noteHeight = note.Visible ? Measure(note) : 0;
            int block = (glyph.Visible ? glyphHeight + Gap : 0) + valueHeight + Gap + chipHeight + (note.Visible ? Gap + noteHeight : 0);

            // El bloque valor/veredicto/nota va centrado en el espacio bajo el encabezado.
            int top = heading.Bottom + Gap;
            int y = top + Math.Max(0, (ClientSize.Height - Pad - top - block) / 2);
            glyph.SetBounds(Pad, y, width, glyphHeight);
            if (glyph.Visible)
                y += glyphHeight + Gap;
            value.SetBounds(Pad, y, width, valueHeight);
            verdict.SetBounds(Pad + (width - chipWidth) / 2, value.Bottom + Gap, chipWidth, chipHeight);
            note.SetBounds(Pad, verdict.Bottom + Gap, width, noteHeight);
        }
    }
}
