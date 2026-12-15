using Cairo;
using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace ModDbUpdater;

internal sealed partial class ServerModsDialog
{
    private static readonly double[] Accent = [1, .84, .56, 1];
    private static readonly double[] Muted = [.85, .80, .72, 1];
    private static readonly double[] Positive = [.64, .91, .79, 1];
    private static readonly double[] Warning = [1, .72, .56, 1];
    private static readonly double[] White = [1, .96, .89, 1];

    private enum Style { Secondary, Primary, Caution, Tab, SelectedTab, Row, SelectedRow }
    private readonly record struct Row(string Id, string Label, string Status = "", double[]? Color = null, Icon Symbol = Icon.None, string? Thumbnail = null);

    private static CairoFont Body(double[]? color = null) =>
        CairoFont.WhiteSmallText().WithFontSize(15).WithColor(color ?? White);
    private static CairoFont Detail(double[]? color = null) =>
        CairoFont.WhiteDetailText().WithFontSize(13).WithColor(color ?? Muted);
    private static CairoFont Title(double[]? color = null) =>
        CairoFont.WhiteMediumText().WithFontSize(20).WithColor(color ?? Accent);

    // One texture per control, including both baselines of a row. Stock text buttons center
    // the first baseline of multiline text and clip the status line at some GUI scales.
    private sealed class Choice(ICoreClientAPI client, ElementBounds bounds, string label, string subtitle,
        Style style, double[]? color, ActionConsumable click, Icon icon = Icon.None, System.Func<LoadedTexture?>? thumbnail = null) : GuiElementControl(client, bounds)
    {
        private LoadedTexture texture = new(client);
        private bool pressed;
        internal ElementBounds? Viewport { get; init; }
        private bool needsTexture;
        private bool hovered;
        public GuiElementHoverText? Hint { get; set; }

        public override bool Focusable => Enabled;
        public bool Activate() => Enabled && click();

        public override void ComposeElements(Context context, ImageSurface surface)
        {
            Bounds.CalcWorldBounds();
            // Large inventories keep all keyboard targets but only draw visible row textures.
            needsTexture = true;
            if (Viewport is null) DrawTexture();
        }

        private void DrawTexture()
        {
            needsTexture = false;
            var w = (int)Bounds.OuterWidth;
            var h = (int)Bounds.OuterHeight;
            using var canvas = new ImageSurface(Format.Argb32, w, h);
            using var ctx = genContext(canvas);
            var selected = style is Style.SelectedRow or Style.SelectedTab;
            var list = style is Style.Row or Style.SelectedRow;
            var primary = style == Style.Primary;
            var background = style switch
            {
                Style.Primary => new[] { .27, .43, .37, 1 },
                Style.SelectedRow or Style.SelectedTab => [.42, .32, .20, .98],
                Style.Row => [.31, .25, .19, .68],
                Style.Tab => [.16, .13, .11, .48],
                _ => [.28, .22, .17, .92]
            };
            ctx.SetSourceRGBA(background);
            ctx.Paint();
            ctx.LineWidth = Math.Max(1, scaled(1));
            ctx.SetSourceRGBA(1, .92, .77, primary ? .40 : list ? .11 : .2);
            ctx.MoveTo(0, h);
            ctx.LineTo(0, 0);
            ctx.LineTo(w, 0);
            ctx.Stroke();
            ctx.SetSourceRGBA(.08, .05, .02, .65);
            ctx.MoveTo(w, 0);
            ctx.LineTo(w, h);
            ctx.LineTo(0, h);
            ctx.Stroke();
            if (selected)
            {
                ctx.SetSourceRGBA(Accent);
                if (list) ctx.Rectangle(0, 0, scaled(3), h);
                else ctx.Rectangle(0, h - scaled(2), w, scaled(2));
                ctx.Fill();
            }

            var title = selected ? Accent : style == Style.Caution ? Warning : style == Style.Tab ? Muted : White;
            var font = Body(title);
            if (primary || selected && !list) font.WithWeight(FontWeight.Bold);
            if (icon == Icon.Help || label.Length == 0 && icon != Icon.None)
            {
                DrawIcon(ctx, icon, w * .5, h * .5, scaled(21), Accent);
                generateTexture(canvas, ref texture);
                return;
            }

            var draw = new TextDrawUtil();
            var artWidth = thumbnail is null ? 0 : 44;
            var available = Bounds.fixedWidth - (list ? 20 : 10) - artWidth;
            // Never shorten an action or a mod name just to fit an icon.
            const int iconWidth = 23;
            var space = icon != Icon.None && font.GetTextExtents(label).XAdvance <= scaled(available - iconWidth)
                && (subtitle.Length == 0 || Detail().GetTextExtents(subtitle).XAdvance <= scaled(available - iconWidth))
                ? iconWidth : 0;
            void Line(string value, CairoFont face, double centerY, bool showIcon = false)
            {
                var fitted = FitLabel(face, value, available - space);
                face.SetupContext(ctx);
                var x = list ? scaled(10 + artWidth) : (w - ctx.TextExtents(fitted).XAdvance - scaled(space)) * .5;
                if (showIcon)
                    DrawIcon(ctx, icon, x + scaled(8), h * .5, scaled(17), color ?? (primary ? White : Accent));
                draw.DrawTextLine(ctx, face, fitted, x + scaled(space), centerY - ctx.FontExtents.Height * .5);
            }
            Line(label, font, subtitle.Length > 0 ? h * .31 : h * .5, showIcon: space > 0);
            if (subtitle.Length > 0) Line(subtitle, Detail(color), h * .73);
            generateTexture(canvas, ref texture);
        }

        public override void RenderInteractiveElements(float deltaTime)
        {
            if (Viewport is { } clip && (Bounds.renderY + Bounds.OuterHeight <= clip.renderY ||
                Bounds.renderY >= clip.renderY + clip.OuterHeight)) return;
            if (needsTexture) DrawTexture();
            api.Render.Render2DTexturePremultipliedAlpha(texture.TextureId, Bounds);
            if (thumbnail?.Invoke() is { TextureId: > 0 } art)
                RenderImage(api, art, Bounds.renderX + scaled(8), Bounds.renderY, scaled(38), Bounds.OuterHeight - scaled(1));
            Hint?.SetVisible(Enabled && (hovered || HasFocus));
            var glow = !Enabled ? 0x65000000 : pressed ? 0x40000000 : hovered ? 0x20ffffff : 0;
            if (glow != 0) api.Render.RenderRectangle((float)Bounds.renderX, (float)Bounds.renderY, 51,
                (float)Bounds.OuterWidth, (float)Bounds.OuterHeight, glow);
            if (HasFocus && Enabled)
                api.Render.RenderRectangle((float)Bounds.renderX + 2, (float)(Bounds.renderY + Bounds.OuterHeight - scaled(2)),
                    52, (float)Bounds.OuterWidth - 4, (float)scaled(1.5), unchecked((int)0xffe2f4ff));
        }

        public override void OnMouseMove(ICoreClientAPI api, MouseEvent args)
        {
            hovered = Enabled && IsPositionInside(args.X, args.Y);
        }

        public override void OnMouseDownOnElement(ICoreClientAPI api, MouseEvent args)
        {
            if (Enabled && args.Button == EnumMouseButton.Left)
            {
                pressed = true;
                args.Handled = true;
                api.Gui.PlaySound("menubutton_down");
            }
        }

        public override void OnMouseUp(ICoreClientAPI api, MouseEvent args)
        {
            var activate = pressed && Enabled && args.Button == EnumMouseButton.Left && IsPositionInside(args.X, args.Y);
            pressed = false;
            if (activate)
            {
                args.Handled = true;
                click();
            }
        }

        public override void OnKeyDown(ICoreClientAPI api, KeyEvent args)
        {
            if (!Enabled || !HasFocus || args.KeyCode != (int)GlKeys.Enter && args.KeyCode != (int)GlKeys.Space) return;
            args.Handled = true;
            api.Gui.PlaySound("menubutton_press");
            click();
        }

        public override void Dispose()
        {
            texture.Dispose();
            base.Dispose();
        }
    }

    private Choice Button(GuiComposer composer, string text, ActionConsumable onClick,
        double x, double y, double width, string key, Style style = Style.Secondary, bool enabled = true, Icon icon = Icon.None)
    {
        var button = new Choice(capi, ElementBounds.Fixed(x, y, width, 31), text, "", style, null,
            () => !Busy && onClick(), icon)
        { Enabled = !Busy && enabled };
        composer.AddInteractiveElement(button, key);
        return button;
    }

    private static string FitLabel(CairoFont font, string label, double width)
    {
        label = label.ReplaceLineEndings(" ");
        var available = GuiElement.scaled(Math.Max(12, width));
        if (font.GetTextExtents(label).XAdvance <= available) return label;
        var line = new TextDrawUtil().Lineize(font, label, Math.Max(10, available - font.GetTextExtents("…").XAdvance),
            EnumLinebreakBehavior.AfterCharacter);
        return line.Length == 0 ? "…" : line[0].Text.TrimEnd() + "…";
    }

    private static void Caption(GuiComposer composer, string label, CairoFont font, double x, double top, double width,
        EnumTextOrientation orientation = EnumTextOrientation.Left)
    {
        composer.AddStaticText(FitLabel(font, label, width - 4), font, orientation, ElementBounds.Fixed(x, top, width, 22));
    }

    private double AddText(GuiComposer composer, string text, CairoFont font, double x, double top, double width,
        double maxHeight, bool rememberNotes = false)
    {
        if (string.IsNullOrWhiteSpace(text) || maxHeight <= 0) return top;
        var draw = new TextDrawUtil();
        var textWidth = Math.Max(20, width - 20);
        var wrap = GuiElement.scaled(textWidth - 3);
        var lines = text.ReplaceLineEndings("\n").Split('\n').SelectMany(line =>
            draw.Lineize(font, line, wrap, EnumLinebreakBehavior.AfterWord)
                .SelectMany(part => part.Bounds.Width <= wrap ? [part.Text.TrimEnd()]
                    : draw.Lineize(font, part.Text, wrap, EnumLinebreakBehavior.AfterCharacter).Select(piece => piece.Text))
                .DefaultIfEmpty(""));
        var wrapped = string.Join('\n', lines);
        var measured = Math.Ceiling(draw.GetMultilineTextHeight(font, wrapped,
            GuiElement.scaled(textWidth), EnumLinebreakBehavior.AfterWord) / GuiElement.scaled(1d)) + 5;
        var viewport = Math.Min(maxHeight, measured);
        if (measured <= viewport)
        {
            composer.AddStaticText(wrapped, font, ElementBounds.Fixed(x, top, textWidth, measured));
            return top + measured;
        }

        var clip = ElementBounds.Fixed(x, top, textWidth + 3, viewport);
        var bounds = ElementBounds.Fixed(0, 0, textWidth, measured);
        var content = new GuiElementRichtext(capi, [new RichTextComponent(capi, wrapped, font)], bounds);
        var scrollbar = new PanelScrollbar(capi, offset =>
        {
            if (rememberNotes) notesScroll = offset;
            Scroll(bounds, offset);
        }, ElementBounds.Fixed(x + width - 14, top, 13, viewport), clip);
        composer.BeginClip(clip).AddInteractiveElement(content).EndClip()
            .AddInteractiveElement(scrollbar, rememberNotes ? "notes-scroll" : null);
        afterCompose.Add(() =>
        {
            var saved = notesScroll;
            scrollbar.SetHeights((float)viewport, (float)measured);
            if (!rememberNotes) return;
            scrollbar.CurrentYPosition = Math.Clamp(saved, 0, (float)(measured - viewport));
            scrollbar.TriggerChanged();
        });
        return top + viewport;
    }

    private void AddRows(GuiComposer composer, Row[] entries, string selected, System.Func<string, bool> select, float scroll,
        Action<float> setScroll, string keyPrefix, double x, double top, double width, double height)
    {
        var rowHeight = entries.Any(entry => entry.Status.Length > 0) ? 50 : 36;
        var contentHeight = entries.Length * (double)rowHeight;
        var viewportHeight = height - 12;
        var canScroll = contentHeight > viewportHeight;
        var rowWidth = width - (canScroll ? 32 : 14);
        var clip = ElementBounds.Fixed(x + 7, top + 6, rowWidth, viewportHeight);
        var rows = ElementBounds.Fixed(0, 0, rowWidth, contentHeight);
        listRows = rows;
        rowKeys = entries.Select(entry => keyPrefix + entry.Id).ToArray();
        composer.AddInset(ElementBounds.Fixed(x, top, width, height), 2)
            .BeginClip(clip).BeginChildElements(rows);
        var y = 0d;
        foreach (var entry in entries)
        {
            var button = new Choice(capi, ElementBounds.Fixed(0, y, rowWidth, rowHeight - 3),
                entry.Label, entry.Status, entry.Id == selected ? Style.SelectedRow : Style.Row,
                entry.Color, () => !Busy && select(entry.Id), entry.Thumbnail == "" ? Icon.Package : entry.Symbol,
                entry.Thumbnail is { Length: > 0 } url ? () => Thumbnail(url) : null)
            { Enabled = !Busy, Viewport = clip };
            composer.AddInteractiveElement(button, keyPrefix + entry.Id);
            y += rowHeight;
        }
        composer.EndChildElements().EndClip();
        if (!canScroll)
        {
            setScroll(0);
            return;
        }

        var scrollbar = new PanelScrollbar(capi, offset =>
        {
            setScroll(offset);
            Scroll(rows, offset);
        }, ElementBounds.Fixed(x + width - 20, top + 6, 13, viewportHeight), clip, list: true);
        composer.AddInteractiveElement(scrollbar, "list-scroll");
        afterCompose.Add(() =>
        {
            scrollbar.SetHeights((float)viewportHeight, (float)contentHeight);
            scrollbar.CurrentYPosition = Math.Clamp(scroll, 0, (float)(contentHeight - viewportHeight));
            scrollbar.TriggerChanged();
        });
    }

    private void AddPager(GuiComposer composer, double top, double width, string label, bool previous, bool next,
        System.Func<int, bool> move, double x = 0)
    {
        var buttonWidth = width >= 260 ? 90 : 54;
        var margin = buttonWidth + 4;
        Caption(composer, label, Detail(), x + margin, top + 7, width - 2 * margin, EnumTextOrientation.Center);
        Button(composer, width >= 260 ? "Previous" : "Prev", () => move(-1), x, top, buttonWidth, "page-prev", enabled: previous);
        Button(composer, "Next", () => move(1), x + width - buttonWidth, top, buttonWidth, "page-next", enabled: next);
    }

    private void ScrollFocusedRow()
    {
        if (listRows is null || SingleComposer?.CurrentTabIndexElement?.Bounds is not { } focused
            || focused.ParentBounds != listRows || SingleComposer.GetScrollbar("list-scroll") is not { } scrollbar)
            return;
        var scroll = scrollbar.CurrentYPosition;
        var window = scrollbar.Bounds.fixedHeight;
        var top = focused.fixedY;
        var bottom = top + focused.fixedHeight;
        if (top >= scroll && bottom <= scroll + window) return;
        scrollbar.CurrentYPosition = (float)(top < scroll ? top : bottom - window);
        scrollbar.TriggerChanged();
    }

    private static void Scroll(ElementBounds bounds, float offset)
    {
        bounds.fixedY = -offset;
        bounds.MarkDirtyRecursive();
        bounds.CalcWorldBounds();
    }

    private sealed class PanelScrollbar(ICoreClientAPI api, Action<float> scroll, ElementBounds track, ElementBounds viewport, bool list = false)
        : GuiElementScrollbar(api, scroll, track)
    {
        public override bool Focusable => !list && Enabled;

        public override void OnMouseWheel(ICoreClientAPI api, MouseWheelEventArgs args)
        {
            if (!viewport.PointInside(api.Input.MouseX, api.Input.MouseY) && !IsPositionInside(api.Input.MouseX, api.Input.MouseY))
                return;
            // Content heights are already in logical units. Applying GUI scale again skips rows.
            Move(-args.deltaPrecise * Math.Min(52f, visibleHeight * .8f));
            args.SetHandled();
        }

        public override void OnKeyDown(ICoreClientAPI api, KeyEvent args)
        {
            if (!HasFocus) return;
            var amount = (GlKeys)args.KeyCode switch
            {
                GlKeys.Down => 35,
                GlKeys.Up => -35,
                GlKeys.PageDown => visibleHeight * .85f,
                GlKeys.PageUp => -visibleHeight * .85f,
                GlKeys.Home => -totalHeight,
                GlKeys.End => totalHeight,
                _ => 0
            };
            if (amount == 0) return;
            Move(amount);
            args.Handled = true;
        }

        private void Move(float amount)
        {
            CurrentYPosition = Math.Clamp(CurrentYPosition + amount, 0, Math.Max(0, totalHeight - visibleHeight));
            TriggerChanged();
        }
    }
}
