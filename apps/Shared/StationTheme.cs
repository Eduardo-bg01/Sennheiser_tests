using System.Drawing;
using System.Runtime.CompilerServices;
using System.Windows.Forms;

// Un solo tema para las cinco apps de la estacion: colores, letras, botones y encabezado.
// Cada .csproj lo enlaza con <Compile Include="...\Shared\StationTheme.cs" Link="StationTheme.cs" />,
// asi un cambio aqui llega a todas. Sin "using" implicitos ni anotaciones nullable: el
// proyecto de botones tiene ambos desactivados.
internal static class StationTheme
{
    public static readonly Color Bg = ColorTranslator.FromHtml("#F4F7FC");
    public static readonly Color Card = ColorTranslator.FromHtml("#FFFFFF");
    public static readonly Color HeaderBg = ColorTranslator.FromHtml("#E8EEF8");
    public static readonly Color Border = ColorTranslator.FromHtml("#D7E1F0");
    public static readonly Color Accent = ColorTranslator.FromHtml("#0099BB");
    public static readonly Color AccentDark = ColorTranslator.FromHtml("#006B8F");
    public static readonly Color AccentMuted = ColorTranslator.FromHtml("#EAF1FA");
    public static readonly Color Success = ColorTranslator.FromHtml("#00A85A");
    public static readonly Color SuccessMuted = ColorTranslator.FromHtml("#E3F6EC");
    public static readonly Color Danger = ColorTranslator.FromHtml("#CC2222");
    public static readonly Color DangerMuted = ColorTranslator.FromHtml("#FBE9E9");
    public static readonly Color Warning = ColorTranslator.FromHtml("#D46800");
    public static readonly Color Pending = ColorTranslator.FromHtml("#D4A000");
    public static readonly Color PendingMuted = ColorTranslator.FromHtml("#FFF8E0");
    public static readonly Color TextPrimary = ColorTranslator.FromHtml("#1A2640");
    public static readonly Color TextMuted = ColorTranslator.FromHtml("#5A6F90");
    public static readonly Color Selected = ColorTranslator.FromHtml("#D0EAF5");

    public const string FontFamily = "Segoe UI";
    public static readonly Font Title = new Font(FontFamily, 20f, FontStyle.Bold);
    public static readonly Font Heading = new Font(FontFamily, 16f, FontStyle.Bold);
    public static readonly Font Value = new Font(FontFamily, 28f, FontStyle.Bold);
    public static readonly Font Body = new Font(FontFamily, 13f, FontStyle.Regular);
    public static readonly Font BodyBold = new Font(FontFamily, 13f, FontStyle.Bold);
    public static readonly Font Caption = new Font(FontFamily, 11f, FontStyle.Regular);
    public static readonly Font Input = new Font(FontFamily, 14f, FontStyle.Regular);
    public static readonly Font ButtonFont = new Font(FontFamily, 14f, FontStyle.Bold);

    public const int HeaderHeight = 64;
    public const int ButtonHeight = 56;

    public enum ButtonKind { Primary, Secondary, Success, Danger }

    // Plano y sin borde (Secondary: blanco con borde). Un boton deshabilitado se ve gris.
    public static void StyleButton(Button button, ButtonKind kind)
    {
        Color back = kind switch
        {
            ButtonKind.Secondary => Card,
            ButtonKind.Success => Success,
            ButtonKind.Danger => Danger,
            _ => Accent,
        };
        button.FlatStyle = FlatStyle.Flat;
        button.UseVisualStyleBackColor = false;
        button.BackColor = back;
        button.ForeColor = kind == ButtonKind.Secondary ? TextPrimary : Color.White;
        button.Font = ButtonFont;
        button.Cursor = Cursors.Hand;
        button.FlatAppearance.BorderSize = kind == ButtonKind.Secondary ? 1 : 0;
        button.FlatAppearance.BorderColor = Border;
        button.FlatAppearance.MouseOverBackColor = kind == ButtonKind.Secondary ? AccentMuted : ControlPaint.Dark(back, 0.08f);
        button.FlatAppearance.MouseDownBackColor = kind == ButtonKind.Secondary ? Border : ControlPaint.Dark(back, 0.18f);
        EnabledLook.AddOrUpdate(button, new ButtonLook(back, button.ForeColor, button.FlatAppearance.BorderSize));
        button.EnabledChanged -= KeepDisabledReadable;
        button.EnabledChanged += KeepDisabledReadable;
        KeepDisabledReadable(button, System.EventArgs.Empty);
    }

    // Aspecto "habilitado" de cada boton, sin usar Tag (algunas apps ya lo usan).
    private sealed class ButtonLook
    {
        public readonly Color Back, Fore;
        public readonly int Border;
        public ButtonLook(Color back, Color fore, int border) { Back = back; Fore = fore; Border = border; }
    }

    private static readonly ConditionalWeakTable<Button, ButtonLook> EnabledLook = new ConditionalWeakTable<Button, ButtonLook>();

    // Deshabilitado = palido con borde y texto apagado: no debe parecer un boton activo.
    private static void KeepDisabledReadable(object sender, System.EventArgs e)
    {
        var button = (Button)sender;
        if (!EnabledLook.TryGetValue(button, out var look))
            return;
        button.BackColor = button.Enabled ? look.Back : AccentMuted;
        button.ForeColor = button.Enabled ? look.Fore : TextMuted;
        button.FlatAppearance.BorderSize = button.Enabled ? look.Border : 1;
    }

    // Encabezado comun: franja de acento, titulo y linea inferior. Se agrega al formulario
    // con Dock=Top y SendToBack para que quede arriba de todo lo demas.
    public static Panel Header(string title)
    {
        var header = new Panel { Dock = DockStyle.Top, Height = HeaderHeight, BackColor = HeaderBg };
        var text = new Label
        {
            Text = title,
            Dock = DockStyle.Fill,
            Font = Heading,
            ForeColor = TextPrimary,
            BackColor = HeaderBg,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(18, 0, 0, 0),
        };
        header.Controls.Add(text);
        header.Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = 1, BackColor = Border });
        header.Controls.Add(new Panel { Dock = DockStyle.Left, Width = 6, BackColor = Accent });
        return header;
    }

    public static void AddHeader(Form form, string title)
    {
        var header = Header(title);
        form.Controls.Add(header);
        header.SendToBack();
    }

    // Tarjeta: fondo blanco con borde de 1 px.
    public static void MakeCard(Control control)
    {
        control.BackColor = Card;
        control.Paint -= PaintCardBorder;
        control.Paint += PaintCardBorder;
    }

    private static void PaintCardBorder(object sender, PaintEventArgs e)
    {
        var control = (Control)sender;
        using var pen = new Pen(Border, 1);
        e.Graphics.DrawRectangle(pen, 0, 0, control.Width - 1, control.Height - 1);
    }
}
