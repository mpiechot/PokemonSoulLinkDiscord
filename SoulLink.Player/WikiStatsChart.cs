using System.Drawing.Drawing2D;
using SoulLink;

namespace SoulLink.Player;

internal sealed class WikiStatsChart : Control
{
    private static readonly string[] Labels = ["KP", "Angriff", "Verteid.", "Initiative", "Sp.-Vert.", "Sp.-Ang."];
    private static readonly string[] AccessibleLabels = ["KP", "Angriff", "Verteidigung", "Initiative", "Spezial-Verteidigung", "Spezial-Angriff"];
    private static readonly PointF[] Axes =
    [
        new(0, -1), new(0.866f, -0.5f), new(0.866f, 0.5f),
        new(0, 1), new(-0.866f, 0.5f), new(-0.866f, -0.5f),
    ];
    private int[] values = [];

    public WikiStatsChart()
    {
        this.AccessibleName = "Netzdiagramm der Basiswerte";
        this.DoubleBuffered = true;
        this.BackColor = DashboardTheme.Surface;
        this.Margin = Padding.Empty;
    }

    public void ShowStats(PokemonStats stats)
    {
        this.values = [stats.Hp, stats.Attack, stats.Defense, stats.Speed, stats.SpecialDefense, stats.SpecialAttack];
        this.AccessibleDescription = string.Join(", ", AccessibleLabels.Zip(this.values, (label, value) => $"{label} {value}"));
        this.Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        int labelWidth = this.LogicalToDeviceUnits(68);
        int lineHeight = this.LogicalToDeviceUnits(17);
        float radius = Math.Min((this.Height - 4 * lineHeight) / 2f, (this.Width - 2 * labelWidth) / 2f);
        if (this.values.Length != Axes.Length || radius < 10) return;

        var canvas = e.Graphics;
        canvas.SmoothingMode = SmoothingMode.AntiAlias;
        DashboardTheme.Fill(canvas, this.ClientRectangle, DashboardTheme.Background, this.LogicalToDeviceUnits(8));
        var center = new PointF(this.Width / 2f, this.Height / 2f);
        using var grid = new Pen(DashboardTheme.Border);
        foreach (float ring in new[] { 0.25f, 0.5f, 0.75f, 1f })
            canvas.DrawPolygon(grid, Axes.Select(axis => Project(axis, ring)).ToArray());
        foreach (var axis in Axes) canvas.DrawLine(grid, center, Project(axis, 1f));

        float scale = Math.Max(100f, MathF.Ceiling(this.values.Max() / 25f) * 25f);
        PointF[] outline = Axes.Select((axis, index) => Project(axis, Math.Clamp(this.values[index] / scale, 0f, 1f))).ToArray();
        using var fill = new SolidBrush(Color.FromArgb(86, DashboardTheme.Accent));
        using var edge = new Pen(DashboardTheme.Accent, 1.6f);
        canvas.FillPolygon(fill, outline);
        canvas.DrawPolygon(edge, outline);
        TextRenderer.DrawText(canvas, $"0–{scale:0}", this.Font,
            new Rectangle(this.Width - labelWidth - 8, this.Height - lineHeight - 3, labelWidth, lineHeight),
            DashboardTheme.Muted, TextFormatFlags.Right | TextFormatFlags.NoPadding);

        for (int i = 0; i < Axes.Length; i++)
        {
            var axis = Axes[i];
            var anchor = Project(axis, 1f);
            var alignment = axis.X == 0 ? TextFormatFlags.HorizontalCenter : axis.X < 0 ? TextFormatFlags.Right : TextFormatFlags.Left;
            int gap = this.LogicalToDeviceUnits(6);
            int x = axis.X == 0 ? (int)center.X - labelWidth / 2 : axis.X < 0 ? (int)anchor.X - labelWidth - gap : (int)anchor.X + gap;
            int y = axis.X == 0 ? axis.Y < 0 ? 1 : this.Height - 2 * lineHeight - 1 : (int)anchor.Y - lineHeight;
            const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter;
            TextRenderer.DrawText(canvas, Labels[i], this.Font, new Rectangle(x, y, labelWidth, lineHeight), DashboardTheme.Muted, flags | alignment);
            TextRenderer.DrawText(canvas, this.values[i].ToString(System.Globalization.CultureInfo.CurrentCulture), this.Font,
                new Rectangle(x, y + lineHeight, labelWidth, lineHeight), DashboardTheme.Text, flags | alignment);
        }

        PointF Project(PointF axis, float fraction) => new(center.X + axis.X * radius * fraction, center.Y + axis.Y * radius * fraction);
    }
}
