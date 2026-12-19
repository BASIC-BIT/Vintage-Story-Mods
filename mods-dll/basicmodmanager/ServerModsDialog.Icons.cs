using Cairo;
using Vintagestory.API.Client;

namespace BasicModManager;

internal sealed partial class ServerModsDialog
{
    private enum Icon { None, Help, Package, Search, Changes, Clock, Download, Restart, Check, Caution, Up, Down, Plus, Minus, Off, Undo, Comments }

    private static Icon ChangeIcon(string? kind) => kind switch
    {
        "downgrade" => Icon.Down,
        "update" => Icon.Up,
        "install" => Icon.Plus,
        "remove" => Icon.Minus,
        _ => Icon.Package
    };

    // Draw once into the existing control or dialog texture. No special font or per-frame drawing.
    private static void DrawIcon(Context ctx, Icon icon, double cx, double cy, double size, double[] color)
    {
        ctx.Save();
        ctx.Translate(cx - size / 2, cy - size / 2);
        ctx.Scale(size / 24, size / 24);
        ctx.LineWidth = 2;
        ctx.LineJoin = LineJoin.Round;
        ctx.LineCap = LineCap.Round;
        ctx.SetSourceRGBA(color);
        void Line(double x, double y, double toX, double toY)
        {
            ctx.MoveTo(x, y);
            ctx.LineTo(toX, toY);
        }
        switch (icon)
        {
            case Icon.Help:
                ctx.Arc(12, 12, 10, 0, 2 * Math.PI);
                ctx.MoveTo(9, 9);
                ctx.CurveTo(9, 5, 15.3, 5, 15.3, 9);
                ctx.CurveTo(15.3, 11.5, 12, 11, 12, 14);
                Line(12, 17, 12, 17.2);
                break;
            case Icon.Comments:
                Line(3, 4, 21, 4);
                ctx.LineTo(21, 17);
                ctx.LineTo(11, 17);
                ctx.LineTo(5, 21);
                ctx.LineTo(5, 17);
                ctx.LineTo(3, 17);
                ctx.ClosePath();
                Line(7, 9, 17, 9);
                Line(7, 12.5, 14, 12.5);
                break;
            case Icon.Package:
                Line(3, 7, 12, 2);
                ctx.LineTo(21, 7);
                ctx.LineTo(21, 17);
                ctx.LineTo(12, 22);
                ctx.LineTo(3, 17);
                ctx.ClosePath();
                Line(3, 7, 12, 12);
                ctx.LineTo(21, 7);
                Line(12, 12, 12, 22);
                Line(7.5, 4.5, 16.5, 9.5);
                break;
            case Icon.Search:
                ctx.Arc(10, 10, 7, 0, 2 * Math.PI);
                Line(15, 15, 21, 21);
                break;
            case Icon.Changes:
                for (var y = 5; y <= 19; y += 7)
                {
                    Line(2, y, 4, y + 2);
                    ctx.LineTo(7, y - 2);
                    Line(11, y, 21, y);
                }
                break;
            case Icon.Clock:
                ctx.Arc(12, 12, 9.5, 0, 2 * Math.PI);
                Line(12, 6, 12, 12);
                ctx.LineTo(16, 14);
                break;
            case Icon.Download:
                Line(12, 3, 12, 15);
                Line(7, 10, 12, 15);
                ctx.LineTo(17, 10);
                Line(3, 15, 3, 20);
                ctx.LineTo(21, 20);
                ctx.LineTo(21, 15);
                break;
            case Icon.Restart:
                ctx.Arc(12, 12, 9, .16, Math.PI * 1.84);
                Line(13, 8, 20, 8);
                ctx.LineTo(20, 1);
                break;
            case Icon.Check:
                ctx.LineWidth = 2.7;
                Line(3, 12, 9, 18);
                ctx.LineTo(21, 5);
                break;
            case Icon.Caution:
                Line(12, 3, 22, 20);
                ctx.LineTo(2, 20);
                ctx.ClosePath();
                Line(12, 9, 12, 13);
                Line(12, 16.5, 12, 16.7);
                break;
            case Icon.Up:
            case Icon.Down:
                var tip = icon == Icon.Up ? 4 : 20;
                Line(12, 24 - tip, 12, tip);
                Line(5, 12, 12, tip);
                ctx.LineTo(19, 12);
                break;
            case Icon.Plus:
            case Icon.Minus:
                if (icon == Icon.Plus) Line(12, 4, 12, 20);
                Line(4, 12, 20, 12);
                break;
            case Icon.Off:
                ctx.Arc(12, 12, 9, 0, 2 * Math.PI);
                Line(5.6, 18.4, 18.4, 5.6);
                break;
            case Icon.Undo:
                Line(9, 4, 3, 10);
                ctx.LineTo(9, 16);
                ctx.MoveTo(3, 10);
                ctx.CurveTo(14, 10, 19, 9, 21, 20);
                break;
        }
        ctx.Stroke();
        ctx.Restore();
    }

    private static void Badge(Context ctx, double cx, double cy, double size, double[] color, Icon icon, int number = 0)
    {
        ctx.Save();
        ctx.Arc(cx, cy, size / 2, 0, 2 * Math.PI);
        ctx.SetSourceRGBA(color[0], color[1], color[2], .10);
        ctx.FillPreserve();
        ctx.SetSourceRGBA(color[0], color[1], color[2], .52);
        ctx.LineWidth = GuiElement.scaled(1);
        ctx.Stroke();
        if (number == 0) DrawIcon(ctx, icon, cx, cy, size * .64, color);
        else
        {
            var digit = number.ToString();
            var font = Body(color).WithWeight(FontWeight.Bold);
            font.SetupContext(ctx);
            ctx.SetFontSize(size * .62);
            var ext = ctx.TextExtents(digit);
            ctx.MoveTo(cx - ext.Width / 2 - ext.XBearing, cy - ext.Height / 2 - ext.YBearing);
            ctx.ShowText(digit);
            // ShowText leaves a current point. An arc for the next badge would connect to it.
            ctx.NewPath();
        }
        ctx.Restore();
    }

    // Use the same top-left light as the buttons. Reserve inset edges for scrollable content.
    private static ElementBounds RaisedPanel(GuiComposer composer, double x, double y, double width, double height,
        Icon icon = Icon.None, double[]? color = null, int number = 0)
    {
        // The caller can still adjust fixedHeight to the wrapped text before composition.
        var bounds = ElementBounds.Fixed(x, y, width, height);
        composer.AddStaticCustomDraw(bounds, (ctx, _, b) =>
        {
            var unit = GuiElement.scaled(1d);
            var w = b.OuterWidth;
            var h = b.OuterHeight;
            ctx.Save();
            ctx.Translate(b.drawX, b.drawY);
            ctx.NewPath();
            ctx.SetSourceRGBA(.38, .30, .22, .86);
            ctx.Rectangle(0, 0, w, h);
            ctx.Fill();

            ctx.LineWidth = unit;
            ctx.SetSourceRGBA(1, .88, .68, .53);
            ctx.MoveTo(unit / 2, h - unit);
            ctx.LineTo(unit / 2, unit / 2);
            ctx.LineTo(w - unit, unit / 2);
            ctx.Stroke();
            ctx.LineWidth = 2 * unit;
            ctx.SetSourceRGBA(.10, .065, .035, .80);
            ctx.MoveTo(w - unit, 0);
            ctx.LineTo(w - unit, h - unit);
            ctx.LineTo(0, h - unit);
            ctx.Stroke();

            if (icon != Icon.None || number > 0)
                Badge(ctx, 31 * unit, h / 2, 36 * unit, color ?? Accent, icon, number);
            ctx.Restore();
        });
        return bounds;
    }
}
