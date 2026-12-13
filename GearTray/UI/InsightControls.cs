using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace GearTray.UI;

/// <summary>Colours for the Insights tab's drawings, in both looks.</summary>
internal static class InsightColors
{
    public static Color Cpu => Theme.Dark ? Color.FromArgb(0x4A, 0x90, 0xD9) : Color.FromArgb(0x2B, 0x6C, 0xB0);
    public static Color Gpu => Theme.Dark ? Color.FromArgb(0xE8, 0x8A, 0x3C) : Color.FromArgb(0xC2, 0x60, 0x12);
    public static Color Warn => Theme.Dark ? Color.FromArgb(0xE5, 0x6B, 0x6B) : Color.FromArgb(0xB4, 0x23, 0x18);
    public static Color Good => Theme.Dark ? Color.FromArgb(0x6C, 0xBF, 0x7A) : Color.FromArgb(0x2E, 0x7D, 0x32);
    public static Color GameShade => Theme.Dark ? Color.FromArgb(34, 0x4A, 0x90, 0xD9) : Color.FromArgb(26, 0x2B, 0x6C, 0xB0);
    public static Color Grid => Theme.Dark ? Color.FromArgb(0x33, 0x33, 0x33) : Color.FromArgb(0xE4, 0xE4, 0xE4);
}

/// <summary>A small box with a caption, one big number and a line under it.</summary>
internal sealed class StatTile : Control
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public string Caption { get; set; } = "";
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public string Value { get; set; } = "–";
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public string Sub { get; set; } = "";
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public Color? ValueColor { get; set; }

    public StatTile()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Size = new Size(126, 74);
        Margin = new Padding(3, 4, 6, 4);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Page);
        using (var border = new Pen(Theme.Line)) g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
        var flags = TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        TextRenderer.DrawText(g, Caption, Font, new Rectangle(9, 7, Width - 14, 18), Theme.Dim, flags);
        using (var big = new Font(Font.FontFamily, Font.Size * 1.75f, FontStyle.Bold))
            TextRenderer.DrawText(g, Value, big, new Rectangle(8, 24, Width - 12, 28), ValueColor ?? Theme.Text, flags);
        TextRenderer.DrawText(g, Sub, Font, new Rectangle(9, 52, Width - 14, 18), Theme.Dim, flags);
    }
}

/// <summary>
/// Lines over time (temperatures), with stretches shaded (games running) and gaps where nothing was recorded (the PC
/// was off or asleep). The legend sits above the plot.
/// </summary>
internal sealed class LineChart : Control
{
    public sealed record Series(string Name, Color Color, IReadOnlyList<(DateTime Time, double Value)> Points);

    public List<Series> Data { get; } = [];
    public List<(DateTime From, DateTime To)> Shaded { get; } = [];
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public string ShadedName { get; set; } = "";
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public DateTime From { get; set; } = DateTime.Now.AddDays(-1);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public DateTime To { get; set; } = DateTime.Now;
    /// <summary>Points further apart than this are not joined.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public TimeSpan MaxGap { get; set; } = TimeSpan.FromMinutes(5);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public string Unit { get; set; } = "°C";
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public string EmptyText { get; set; } = "Nothing recorded yet.";

    public LineChart()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Size = new Size(640, 200);
        Margin = new Padding(3, 4, 3, 4);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Page);
        var flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;

        // Legend
        int lx = 40;
        foreach (var s in Data)
        {
            using (var b = new SolidBrush(s.Color)) g.FillRectangle(b, lx, 8, 14, 3);
            var size = TextRenderer.MeasureText(g, s.Name, Font, Size.Empty, flags);
            TextRenderer.DrawText(g, s.Name, Font, new Point(lx + 18, 2), Theme.Text, flags);
            lx += 18 + size.Width + 14;
        }
        if (ShadedName.Length > 0)
        {
            using (var b = new SolidBrush(InsightColors.GameShade)) g.FillRectangle(b, lx, 3, 14, 12);
            TextRenderer.DrawText(g, ShadedName, Font, new Point(lx + 18, 2), Theme.Dim, flags);
        }

        var plot = Rectangle.FromLTRB(40, 24, Width - 8, Height - 22);
        var values = Data.SelectMany(s => s.Points).Where(p => p.Time >= From && p.Time <= To).Select(p => p.Value).ToList();
        if (values.Count == 0)
        {
            using (var border = new Pen(InsightColors.Grid)) g.DrawRectangle(border, plot);
            TextRenderer.DrawText(g, EmptyText, Font, plot, Theme.Dim, flags | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        double lo = Math.Floor(Math.Min(values.Min(), 30) / 10) * 10, hi = Math.Ceiling(Math.Max(values.Max(), lo + 40) / 10) * 10;
        double step = hi - lo > 60 ? 20 : 10;
        float X(DateTime t) => plot.Left + (float)((t - From).TotalSeconds / (To - From).TotalSeconds * plot.Width);
        float Y(double v) => plot.Bottom - (float)((v - lo) / (hi - lo) * plot.Height);

        using (var shade = new SolidBrush(InsightColors.GameShade))
            foreach (var (a, b) in Shaded)
            {
                float x0 = Math.Max(plot.Left, X(a)), x1 = Math.Min(plot.Right, X(b));
                if (x1 > x0) g.FillRectangle(shade, x0, plot.Top, Math.Max(1, x1 - x0), plot.Height);
            }

        using var grid = new Pen(InsightColors.Grid);
        for (double v = lo; v <= hi + 0.01; v += step)
        {
            float y = Y(v);
            g.DrawLine(grid, plot.Left, y, plot.Right, y);
            TextRenderer.DrawText(g, $"{v:0}{Unit}", Font, new Rectangle(0, (int)y - 8, plot.Left - 4, 16), Theme.Dim,
                flags | TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
        }
        foreach (var (t, label) in Ticks())
        {
            float x = X(t);
            g.DrawLine(grid, x, plot.Top, x, plot.Bottom);
            TextRenderer.DrawText(g, label, Font, new Rectangle((int)x - 40, plot.Bottom + 3, 80, 16), Theme.Dim, flags | TextFormatFlags.HorizontalCenter);
        }

        g.SmoothingMode = SmoothingMode.AntiAlias;
        foreach (var s in Data)
        {
            using var pen = new Pen(s.Color, 1.8f) { LineJoin = LineJoin.Round };
            var run = new List<PointF>();
            DateTime? last = null;
            void Draw()
            {
                if (run.Count >= 2) g.DrawLines(pen, run.ToArray());
                else if (run.Count == 1) g.FillEllipse(new SolidBrush(s.Color), run[0].X - 1.5f, run[0].Y - 1.5f, 3, 3);
                run.Clear();
            }
            foreach (var (t, v) in s.Points.Where(p => p.Time >= From && p.Time <= To).OrderBy(p => p.Time))
            {
                if (last is DateTime l && t - l > MaxGap) Draw();
                run.Add(new PointF(X(t), Y(v)));
                last = t;
            }
            Draw();
        }
    }

    /// <summary>Time labels: every 3 hours for a day, days for a week, every 5 days for a month.</summary>
    private IEnumerable<(DateTime, string)> Ticks()
    {
        var span = To - From;
        if (span <= TimeSpan.FromDays(1.5))
        {
            var t = new DateTime(From.Year, From.Month, From.Day, From.Hour / 3 * 3, 0, 0).AddHours(3);
            for (; t < To; t = t.AddHours(3)) yield return (t, t.ToString("HH:mm"));
        }
        else if (span <= TimeSpan.FromDays(10))
        {
            for (var t = From.Date.AddDays(1); t < To; t = t.AddDays(1)) yield return (t, t.ToString("ddd d"));
        }
        else
        {
            for (var t = From.Date.AddDays(1); t < To; t = t.AddDays(5)) yield return (t, t.ToString("d MMM"));
        }
    }
}

/// <summary>A read-only table drawn in the window's colours (a ListView's header can't be made dark).</summary>
internal sealed class TextTable : Control
{
    private string[] _headers = [];
    private int[] _widths = [];
    private List<string[]> _rows = [];
    private readonly Dictionary<(int Row, int Col), Color> _colors = [];
    private readonly ToolTip _tip = new();
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public string EmptyText { get; set; } = "Nothing recorded yet.";
    private const int RowHeight = 21;

    public TextTable()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Margin = new Padding(3, 4, 3, 4);
    }

    /// <summary>A cell cut short ("…") shows its whole text when the mouse is over it (a file path at its end, say).</summary>
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        string? tip = null;
        int r = (e.Y - (_headers.Length > 0 ? RowHeight : 0)) / RowHeight;
        if (e.Y >= (_headers.Length > 0 ? RowHeight : 0) && r < _rows.Count)
        {
            int x = 0;
            for (int c = 0; c < _widths.Length && c < _rows[r].Length; x += _widths[c], c++)
            {
                if (e.X < x || e.X >= x + _widths[c]) continue;
                string text = _rows[r][c];
                if (TextRenderer.MeasureText(text, Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width > _widths[c] - 6) tip = text;
                break;
            }
        }
        if (_tip.GetToolTip(this) != (tip ?? "")) _tip.SetToolTip(this, tip);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _tip.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>Columns (no headers: a plain two-column list) and their widths.</summary>
    public void Columns(int[] widths, params string[] headers)
    {
        _widths = widths;
        _headers = headers;
        Width = widths.Sum();
        SetRows([]);
    }

    public void SetRows(List<string[]> rows)
    {
        _rows = rows;
        _colors.Clear();
        Height = (Math.Max(rows.Count, 1) + (_headers.Length > 0 ? 1 : 0)) * RowHeight + 4;
        Invalidate();
    }

    public void Tint(int row, int col, Color c) { _colors[(row, col)] = c; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Page);
        var flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter;
        int y = 0;
        if (_headers.Length > 0)
        {
            int x = 0;
            for (int c = 0; c < _headers.Length; c++)
            {
                TextRenderer.DrawText(g, _headers[c], Font, new Rectangle(x + 2, y, _widths[c] - 6, RowHeight), Theme.Dim, flags);
                x += _widths[c];
            }
            y += RowHeight;
            using var line = new Pen(Theme.Line);
            g.DrawLine(line, 0, y - 1, Width, y - 1);
        }
        if (_rows.Count == 0)
        {
            TextRenderer.DrawText(g, EmptyText, Font, new Rectangle(2, y, Width - 4, RowHeight), Theme.Dim, flags);
            return;
        }
        for (int r = 0; r < _rows.Count; r++, y += RowHeight)
        {
            int x = 0;
            for (int c = 0; c < _widths.Length && c < _rows[r].Length; c++)
            {
                var color = _colors.TryGetValue((r, c), out var col) ? col : _headers.Length == 0 && c == 0 ? Theme.Dim : Theme.Text;
                TextRenderer.DrawText(g, _rows[r][c], Font, new Rectangle(x + 2, y, _widths[c] - 6, RowHeight), color, flags);
                x += _widths[c];
            }
        }
    }
}
