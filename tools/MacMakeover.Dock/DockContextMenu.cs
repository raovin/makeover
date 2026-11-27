using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace MacMakeover.Dock;

internal sealed class DockContextMenu : ContextMenuStrip
{
    private Font? _menuFont;

    internal DockContextMenu()
    {
        ShowImageMargin = false;
        ShowCheckMargin = false;
        DropShadowEnabled = true;
        Renderer = new DockMenuRenderer();
        BackColor = DockMenuRenderer.Background;
        ForeColor = DockMenuRenderer.Foreground;
        DoubleBuffered = true;
    }

    protected override Padding DefaultPadding => new((int)Math.Round(6 * DeviceDpi / 96F));

    protected override void OnOpening(CancelEventArgs e)
    {
        ConfigureLayout();
        base.OnOpening(e);
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        ConfigureLayout();
    }

    private void ConfigureLayout()
    {
        var scale = DeviceDpi / 96F;
        var font = new Font("Segoe UI Variable Text", 13 * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        var previous = _menuFont;
        Font = _menuFont = font;
        previous?.Dispose();
        Padding = new Padding((int)Math.Round(6 * scale));

        var textWidth = Items.OfType<ToolStripMenuItem>()
            .Select(item => TextRenderer.MeasureText(item.Text, font, Size.Empty,
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width)
            .DefaultIfEmpty(0).Max();
        var width = Math.Clamp(textWidth + (int)Math.Round(52 * scale),
            (int)Math.Round(208 * scale), (int)Math.Round(380 * scale));
        MinimumSize = new Size(width, 0);
        MaximumSize = new Size(width, 0);
        foreach (ToolStripItem item in Items)
        {
            item.AutoSize = false;
            item.Margin = Padding.Empty;
            item.Padding = Padding.Empty;
            item.Size = new Size(width - Padding.Horizontal,
                (int)Math.Round((item is ToolStripSeparator ? 9 : 25) * scale));
        }

        if (SystemInformation.HighContrast)
        {
            Renderer = new ToolStripSystemRenderer();
            BackColor = SystemColors.Menu;
            ForeColor = SystemColors.MenuText;
            ShowCheckMargin = true;
            Region = null;
        }
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (SystemInformation.HighContrast || Width < 2 || Height < 2) return;
        using var outline = DockMenuRenderer.Rounded(new RectangleF(0, 0, Width, Height), 9 * DeviceDpi / 96F);
        var previous = Region;
        Region = new Region(outline);
        previous?.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) _menuFont?.Dispose();
    }
}

internal sealed class DockMenuRenderer : ToolStripRenderer
{
    internal static readonly Color Background = Color.FromArgb(39, 39, 43);
    internal static readonly Color Foreground = Color.FromArgb(242, 242, 247);
    private static readonly Color Selection = Color.FromArgb(10, 112, 245);

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        var bounds = new Rectangle(0, 0, e.ToolStrip.Width, e.ToolStrip.Height);
        using var brush = new LinearGradientBrush(bounds, Color.FromArgb(49, 49, 54), Background, 90F);
        e.Graphics.FillRectangle(brush, bounds);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        var scale = e.ToolStrip.DeviceDpi / 96F;
        var bounds = new RectangleF(.5F, .5F, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        using var outline = Rounded(bounds, 9 * scale);
        using var border = new Pen(Color.FromArgb(91, 91, 97));
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.DrawPath(border, outline);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled) return;
        var scale = (e.Item.Owner?.DeviceDpi ?? 96) / 96F;
        using var outline = Rounded(new RectangleF(4 * scale, scale,
            e.Item.Width - 8 * scale, e.Item.Height - 2 * scale), 5 * scale);
        using var brush = new SolidBrush(Selection);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.FillPath(brush, outline);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        var scale = (e.Item.Owner?.DeviceDpi ?? 96) / 96F;
        var color = !e.Item.Enabled ? Color.FromArgb(143, 143, 148) :
            e.Item.Selected ? Color.White : Foreground;
        var inset = (int)Math.Round(23 * scale);
        var bounds = new Rectangle(inset, 0, Math.Max(0, e.Item.Width - inset - (int)Math.Round(12 * scale)), e.Item.Height);
        TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, bounds, color,
            TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

        if (e.Item is not ToolStripMenuItem { Checked: true }) return;
        var centerY = e.Item.Height / 2F;
        using var check = new Pen(color, 1.5F * scale)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.DrawLines(check,
        [
            new PointF(7 * scale, centerY),
            new PointF(10 * scale, centerY + 3 * scale),
            new PointF(15 * scale, centerY - 3 * scale)
        ]);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        var inset = (int)Math.Round(8 * (e.Item.Owner?.DeviceDpi ?? 96) / 96F);
        using var line = new Pen(Color.FromArgb(76, 76, 82));
        var y = e.Item.Height / 2;
        e.Graphics.DrawLine(line, inset, y, e.Item.Width - inset, y);
    }

    internal static GraphicsPath Rounded(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        var diameter = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        if (diameter <= 0) return path;
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}
