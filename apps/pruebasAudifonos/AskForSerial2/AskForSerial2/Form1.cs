namespace AskForSerial2
{
    public partial class Form1 : Form
    {
        private const string SERIAL_FILE = ".\\serial.txt";
        private const int MIN_WINDOW_WIDTH = 1024;
        private const int MIN_WINDOW_HEIGHT = 640;
        private const int CONTENT_WIDTH = 980;
        private const int CONTENT_HEIGHT = 260;

        public string serial;

        public Form1()
        {
            InitializeComponent();

            AcceptButton = button1;

            ApplyCohesiveTheme();
            Resize += (_, _) => ApplyProfessionalLayout();
        }

        private void Form1_Shown(object sender, EventArgs e)
        {
            ApplyProfessionalLayout();
        }

        private void btnCancel_Click(object sender, EventArgs e)
        {
            Application.Exit();
        }

        private void button1_Click(object sender, EventArgs e)
        {
            // Trim antes de validar. Se guarda como texto: nunca se convierte a
            // numero, para no perder los ceros a la izquierda (0364031120).
            serial = textBox1.Text.Trim();

            if (serial.Length == 0)
            {
                MessageBox.Show("Ingrese el numero de serie del producto.",
                    "Serial requerido", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                textBox1.Focus();
                return;
            }

            // Equivale a ^\d{10}$|^\d{12}$: 10 o 12 digitos, nada mas.
            if (serial.Length is not (10 or 12) || !serial.All(char.IsDigit))
            {
                MessageBox.Show(
                    "El serial debe tener 10 o 12 digitos, solo numeros.\n\n" +
                    "No use espacios, guiones ni otros caracteres.",
                    "Serial invalido", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                textBox1.Focus();
                textBox1.SelectAll();
                return;
            }

            File.WriteAllText(SERIAL_FILE, serial);
            Application.Exit();
        }

        private void ApplyCohesiveTheme()
        {
            BackColor = StationTheme.Bg;
            MinimumSize = new Size(MIN_WINDOW_WIDTH, MIN_WINDOW_HEIGHT);
            Font = StationTheme.Body;
            StationTheme.AddHeader(this, "Número de serie");

            tableLayoutPanel1.BackColor = StationTheme.Bg;
            tableLayoutPanel1.Padding = new Padding(28, 20, 28, 20);
            // La fila 0 quedaba vacia: el titulo va en el encabezado comun.
            tableLayoutPanel1.RowStyles[0] = new RowStyle(SizeType.Absolute, 0F);
            tableLayoutPanel1.RowStyles[1] = new RowStyle(SizeType.Percent, 100F);
            tableLayoutPanel1.RowStyles[2] = new RowStyle(SizeType.Absolute, 96F);

            StationTheme.MakeCard(panel1);
            panel1.Padding = new Padding(40, 24, 40, 24);
            panel1.Resize += (_, _) => ApplyProfessionalLayout();

            container.BackColor = Color.Transparent;
            container.MaximumSize = new Size(CONTENT_WIDTH, 320);
            container.Width = Math.Min(panel1.Width - 80, CONTENT_WIDTH);
            container.Height = 220;

            label1.ForeColor = StationTheme.TextPrimary;
            label1.Font = StationTheme.Title;
            label1.Text = "Ingrese el número de serie del producto";

            textBox1.BorderStyle = BorderStyle.FixedSingle;
            textBox1.BackColor = StationTheme.Card;
            textBox1.ForeColor = StationTheme.TextPrimary;
            textBox1.Font = new Font(StationTheme.FontFamily, 20F, FontStyle.Regular);

            tableLayoutPanel2.BackColor = StationTheme.Bg;
            panel2.BackColor = StationTheme.Bg;
            panel3.BackColor = StationTheme.Bg;

            button1.Text = "Siguiente";
            btnCancel.Text = "Cancelar";
            StationTheme.StyleButton(button1, StationTheme.ButtonKind.Primary);
            StationTheme.StyleButton(btnCancel, StationTheme.ButtonKind.Secondary);

            ApplyProfessionalLayout();
        }

        private void ApplyProfessionalLayout()
        {
            int contentWidth = Math.Min(CONTENT_WIDTH - 40, panel1.Width - 80);
            int contentHeight = CONTENT_HEIGHT;
            container.Size = new Size(contentWidth, contentHeight);
            container.Top = (panel1.Height - container.Height) / 2;
            container.Left = (panel1.Width - container.Width) / 2;

            label1.Dock = DockStyle.Top;
            label1.Height = 74;
            label1.TextAlign = ContentAlignment.MiddleCenter;

            textBox1.Dock = DockStyle.Top;
            textBox1.Height = 54;
            textBox1.Margin = new Padding(0, 14, 0, 0);

            panel2.Padding = new Padding(12, 16, 12, 16);
            panel3.Padding = new Padding(12, 16, 12, 16);
            btnCancel.Dock = DockStyle.Fill;
            button1.Dock = DockStyle.Fill;
        }
    }
}
