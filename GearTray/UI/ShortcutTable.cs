using System.Drawing.Drawing2D;
using System.Windows.Forms.VisualStyles;
using GearTray.Input;

namespace GearTray.UI;

/// <summary>
/// The Shortcuts list: a fixed header over rows that scroll, each with an "Off" and an "Off in games" check box.
/// Drawn in the window's colours, like TextTable (a DataGridView's or ListView's header can't be made dark). A click
/// on a box ticks or unticks it.
/// </summary>
internal sealed class ShortcutTable : UserControl
{
    private sealed class Line(ShortcutEntry entry, bool off, bool games)
    {
        public ShortcutEntry E { get; } = entry;
        public bool Off = off, Games = games;
    }

    private readonly List<Line> _lines = [];
    private readonly Body _body;
    private readonly Panel _scroll;
    private readonly ToolTip _tip = new();
    private const int RowHeight = 22, HeaderHeight = 24, Box = 13;
    private static readonly int[] Widths = [222, 252, 44, 86]; // shortcut, what it does, off, off in games
    private static readonly string[] Headers = ["Shortcut", "What it does", "Off", "Off in games"];
    private int _hover = -1;

    /// <summary>Raised when a box was ticked or unticked.</summary>
    public event Action? Changed;

    public ShortcutTable(int visibleRows = 14)
    {
        DoubleBuffered = true;
        Margin = new Padding(3, 4, 3, 4);
        Size = new Size(Widths.Sum() + SystemInformation.VerticalScrollBarWidth + 2, HeaderHeight + visibleRows * RowHeight + 2);
        BackColor = Theme.Page;
        _body = new Body(this) { Location = Point.Empty, Width = Widths.Sum() };
        _scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Page };
        _scroll.Controls.Add(_body);
        Controls.Add(_scroll);
        Controls.Add(new Header { Dock = DockStyle.Top, Height = HeaderHeight }); // added last: docks first, on top
    }

    public void SetRows(IEnumerable<ShortcutRow> rows)
    {
        _lines.Clear();
        foreach (var r in rows)
            _lines.Add(new Line(r.Entry, !r.Entry.Fixed && r.Choice.Off,
                                !r.Entry.Fixed && (r.Entry.PerGame ? r.Choice.OffInGames : r.Choice.Off)));
        _body.Height = _lines.Count * RowHeight;
        _body.Invalidate();
    }

    /// <summary>Every row that can be blocked, with its boxes as they are now.</summary>
    public IEnumerable<(ShortcutEntry Entry, bool Off, bool OffInGames)> Choices() =>
        _lines.Where(l => !l.E.Fixed).Select(l => (l.E, l.Off, l.E.PerGame ? l.Games : l.Off));

    /// <summary>Ticks (off) or unticks every box that can be changed.</summary>
    public void SetAll(bool off)
    {
        foreach (var l in _lines.Where(l => !l.E.Fixed)) l.Off = l.Games = off;
        _body.Invalidate();
        Changed?.Invoke();
    }

    /// <summary>Diagnostics: the whole list, header and every row, as a picture.</summary>
    public Bitmap RenderAll()
    {
        var bmp = new Bitmap(Widths.Sum(), HeaderHeight + _lines.Count * RowHeight);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Theme.Page);
        DrawHeader(g, Font, Widths.Sum());
        g.TranslateTransform(0, HeaderHeight);
        DrawLines(g, Font, 0, _lines.Count - 1);
        return bmp;
    }

    private static void DrawHeader(Graphics g, Font font, int width)
    {
        int x = 0;
        for (int c = 0; c < Headers.Length; c++)
        {
            var flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | (c >= 2 ? TextFormatFlags.HorizontalCenter : 0);
            TextRenderer.DrawText(g, Headers[c], font, new Rectangle(x + 4, 0, Widths[c] - 8, HeaderHeight), Theme.Dim, flags);
            x += Widths[c];
        }
        using var line = new Pen(Theme.Line);
        g.DrawLine(line, 0, HeaderHeight - 1, width, HeaderHeight - 1);
    }

    private void DrawLines(Graphics g, Font font, int first, int last)
    {
        var flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.PreserveGraphicsTranslateTransform; // RenderAll draws the rows shifted below the header
        for (int i = Math.Max(first, 0); i <= last && i < _lines.Count; i++)
        {
            var l = _lines[i];
            var e = l.E;
            var rowRect = new Rectangle(0, i * RowHeight, Widths.Sum(), RowHeight);
            if (i == _hover)
                using (var hover = new SolidBrush(Theme.Dark ? Theme.Panel : SystemColors.ControlLight)) g.FillRectangle(hover, rowRect);
            TextRenderer.DrawText(g, e.Keys, font, Inset(rowRect, 0), e.Fixed ? Theme.Dim : Theme.Text, flags);
            TextRenderer.DrawText(g, e.What, font, Inset(rowRect, 1), Theme.Dim, flags);
            DrawBox(g, Cell(rowRect, 2), l.Off, enabled: !e.Fixed);
            DrawBox(g, Cell(rowRect, 3), l.Games, enabled: e.PerGame);
        }
    }

    private static Rectangle Inset(Rectangle row, int col) => Rectangle.Inflate(Cell(row, col), -4, 0);

    private static Rectangle Cell(Rectangle row, int col)
    {
        int x = Widths.Take(col).Sum();
        return new Rectangle(x, row.Y, Widths[col], row.Height);
    }

    private static void DrawBox(Graphics g, Rectangle cell, bool on, bool enabled)
    {
        var r = new Rectangle(cell.X + (cell.Width - Box) / 2, cell.Y + (cell.Height - Box) / 2, Box, Box);
        if (!Theme.Dark)
        {
            CheckBoxRenderer.DrawCheckBox(g, r.Location, on
                ? enabled ? CheckBoxState.CheckedNormal : CheckBoxState.CheckedDisabled
                : enabled ? CheckBoxState.UncheckedNormal : CheckBoxState.UncheckedDisabled);
            return;
        }
        using (var fill = new SolidBrush(on && enabled ? Theme.Select : Theme.Field)) g.FillRectangle(fill, r);
        using (var border = new Pen(enabled ? Theme.Muted : Theme.Border)) g.DrawRectangle(border, r.X, r.Y, r.Width - 1, r.Height - 1);
        if (!on) return;
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var pen = new Pen(enabled ? Theme.Fg : Theme.Muted, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            g.DrawLines(pen, [
                new PointF(r.Left + r.Width * .22f, r.Top + r.Height * .52f),
                new PointF(r.Left + r.Width * .43f, r.Top + r.Height * .72f),
                new PointF(r.Left + r.Width * .78f, r.Top + r.Height * .30f)]);
        g.SmoothingMode = smoothing;
    }

    private string? TipFor(int line, int col)
    {
        if (line < 0 || line >= _lines.Count) return null;
        var e = _lines[line].E;
        if (e.Fixed) return "Windows handles this before any program can, so it can't be blocked.";
        if (col == 3 && !e.PerGame) return "A Windows setting: it's changed for all the time, so this follows Off.";
        return null;
    }

    private void OnBodyClick(MouseEventArgs m)
    {
        int i = m.Y / RowHeight;
        if (m.Button != MouseButtons.Left || i < 0 || i >= _lines.Count || _lines[i].E.Fixed) return;
        int x0 = Widths[0] + Widths[1], x1 = x0 + Widths[2];
        var l = _lines[i];
        if (m.X >= x0 && m.X < x1)
        {
            l.Off = !l.Off;
            if (!l.E.PerGame) l.Games = l.Off;
        }
        else if (m.X >= x1 && l.E.PerGame) l.Games = !l.Games;
        else return;
        _body.Invalidate(new Rectangle(0, i * RowHeight, _body.Width, RowHeight));
        Changed?.Invoke();
    }

    /// <summary>The mouse is over line i (−1: it left the list).</summary>
    private void OnBodyHover(int i, int x)
    {
        int col = x < Widths[0] + Widths[1] ? 0 : x < Widths[0] + Widths[1] + Widths[2] ? 2 : 3;
        if (i != _hover)
        {
            if (_hover >= 0) _body.Invalidate(new Rectangle(0, _hover * RowHeight, _body.Width, RowHeight));
            _hover = i;
            if (i >= 0) _body.Invalidate(new Rectangle(0, i * RowHeight, _body.Width, RowHeight));
        }
        string? tip = TipFor(i, col);
        if (_tip.GetToolTip(_body) != (tip ?? "")) _tip.SetToolTip(_body, tip);
    }

    private sealed class Header : Control
    {
        public Header() => SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Page);
            DrawHeader(e.Graphics, Font, Width);
        }
    }

    private sealed class Body : Control
    {
        private readonly ShortcutTable _table;

        public Body(ShortcutTable table)
        {
            _table = table;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Page);
            _table.DrawLines(e.Graphics, Font, e.ClipRectangle.Top / RowHeight, e.ClipRectangle.Bottom / RowHeight);
        }

        protected override void OnMouseClick(MouseEventArgs e) { base.OnMouseClick(e); _table.OnBodyClick(e); }
        protected override void OnMouseDoubleClick(MouseEventArgs e) { base.OnMouseDoubleClick(e); _table.OnBodyClick(e); }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); _table.OnBodyHover(e.Y / RowHeight, e.X); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _table.OnBodyHover(-1, 0); }
    }
}
