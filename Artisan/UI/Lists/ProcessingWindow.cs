using Artisan.CraftingLists;
using Artisan.GameInterop;
using Artisan.RawInformation;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using System;
using System.Numerics;

namespace Artisan.UI
{
    internal class ProcessingWindow : Window
    {
        /// <summary>Unscaled window width. The height follows the content.</summary>
        private const float Width = 340f;

        private const float IconSize = 40f;
        private const float ButtonHeight = 30f;

        public ProcessingWindow() : base("Processing List###ProcessingList", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse)
        {
            IsOpen = true;
            ShowCloseButton = false;
            RespectCloseHotkey = false;
            SizeConstraints = new WindowSizeConstraints
            {
                MinimumSize = new Vector2(Width, 0),
                MaximumSize = new Vector2(Width, 10000),
            };
        }

        public override bool DrawConditions() => CraftingListUI.Processing;

        public override void PreDraw() => Theme.PushForWindow();

        public override void PostDraw() => Theme.PopForWindow();

        public unsafe override void Draw()
        {
            using var content = Theme.WindowContent();
            try
            {
                if (!CraftingListUI.Processing)
                    return;

                CraftingListFunctions.ProcessList(CraftingListUI.selectedList);

                Theme.TitleBarAccent();

                var paused = CraftingListFunctions.Paused;
                DrawHeader(CraftingListUI.selectedList.Name ?? string.Empty, paused);

                if (CraftingListUI.CurrentProcessedItem != 0)
                {
                    DrawCurrentItem();
                    ImGui.Spacing();

                    ProgressRow(LabelOf(ListsStrings.CurrentItemProgressXX),
                        CraftingListUI.CurrentProcessedItemCount, CraftingListUI.CurrentProcessedItemListCount, paused);
                    ProgressRow(LabelOf(ListsStrings.OverallListProgressXX),
                        CraftingListFunctions.CurrentIndex + 1, CraftingListUI.selectedList.ExpandedList.Count, paused);

                    ValueRow(LabelOf(CommonStrings.ApproximateRemainingDurationX), FormatDuration(CraftingListFunctions.ListEndTime));
                }

                ImGui.Spacing();
                DrawButtons(paused);
            }
            catch { }
        }

        /// <summary>A caption and the list's name, with a pause mark at the right while paused.</summary>
        private static void DrawHeader(string listName, bool paused)
        {
            var pos = ImGui.GetCursorScreenPos();
            var width = ImGui.GetContentRegionAvail().X;

            using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(ImGui.GetStyle().ItemSpacing.X, Theme.Px(2f))))
            {
                ClippedText(LabelOf(ListsStrings.NowProcessingX), Theme.TextMuted, width - Theme.Px(24f));
                ClippedText(listName, Theme.Text, width);
            }

            if (paused)
            {
                var glyph = FontAwesomeIcon.Pause.ToIconString();
                using (ImRaii.PushFont(UiBuilder.IconFont))
                {
                    var size = ImGui.CalcTextSize(glyph);
                    ImGui.GetWindowDrawList().AddText(new Vector2(pos.X + width - size.X, pos.Y), Theme.U32(Theme.Warning), glyph);
                }
            }

            ImGui.Dummy(new Vector2(0, Theme.Px(2f)));
            Theme.GradientDivider();
        }

        /// <summary>The item being crafted: its icon, with a caption and its name beside it.</summary>
        private static void DrawCurrentItem()
        {
            var item = LuminaSheets.RecipeSheet[CraftingListUI.CurrentProcessedItem].ItemResult.Localized();
            var name = item.Name.ToDalamudString().ToString();

            var iconSize = Theme.Row(IconSize, Theme.TextLines(2));
            var pos = ImGui.GetCursorScreenPos();
            var width = ImGui.GetContentRegionAvail().X;
            var draw = ImGui.GetWindowDrawList();
            var rounding = Theme.Px(Theme.Radius.Md);

            // A tile behind the icon, so the row keeps its shape while the icon loads
            draw.AddRectFilled(pos, pos + new Vector2(iconSize), Theme.U32(Theme.Surface), rounding);
            var iconTask = P.Icons.TryLoadIconAsync(item.Icon);
            if (iconTask.IsCompletedSuccessfully && iconTask.Result is { } icon)
                draw.AddImageRounded(icon.Handle, pos, pos + new Vector2(iconSize), Vector2.Zero, Vector2.One, 0xFFFFFFFF, rounding);
            draw.AddRect(pos, pos + new Vector2(iconSize), Theme.U32(Theme.BorderStrong), rounding);

            // Two lines of text, centred against the icon
            var textX = iconSize + Theme.Px(Theme.Space.Md);
            var gap = Theme.Px(2f);
            var textY = (iconSize - ImGui.GetTextLineHeight() * 2f - gap) / 2f;
            var cursor = ImGui.GetCursorPos();
            using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(ImGui.GetStyle().ItemSpacing.X, gap)))
            {
                ImGui.SetCursorPos(cursor + new Vector2(textX, textY));
                ClippedText(LabelOf(ListsStrings.CraftingX), Theme.TextMuted, width - textX);
                ImGui.SetCursorPosX(cursor.X + textX);
                ClippedText(name, Theme.Text, width - textX);
            }

            ImGui.SetCursorPos(cursor);
            ImGui.Dummy(new Vector2(width, iconSize));
        }

        /// <summary>
        ///     "current / total" with a bar underneath that fills to the same fraction, so the bar always
        ///     matches the numbers shown. With <see cref="Configuration.ListProgressBarsFinishedOnly"/> on, the
        ///     bar fills only for the ones before <paramref name="current"/>, as <paramref name="current"/> is
        ///     the one still being worked on.
        /// </summary>
        private static void ProgressRow(string label, int current, int total, bool paused)
        {
            if (total <= 0)
                return;

            current = Math.Clamp(current, 0, total);
            using var tight = ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(ImGui.GetStyle().ItemSpacing.X, Theme.Px(4f)));
            ValueRow(label, $"{current} / {total}");

            var filled = P.Config.ListProgressBarsFinishedOnly ? Math.Max(current - 1, 0) : current;
            var done = filled / (float)total;
            var fraction = Anim.Ease(ImGui.GetID(label), done, 8f);

            var pos = ImGui.GetCursorScreenPos();
            var size = new Vector2(ImGui.GetContentRegionAvail().X, Theme.Px(6f));
            var radius = size.Y / 2f;
            var draw = ImGui.GetWindowDrawList();
            draw.AddRectFilled(pos, pos + size, Theme.U32(Theme.Input), radius);

            if (fraction > 0f)
            {
                var from = paused ? Theme.Warning with { W = 0.75f } : Theme.AccentFrom;
                var to = paused ? Theme.Warning with { W = 0.75f } : Theme.AccentTo;
                var fill = MathF.Max(size.Y, size.X * fraction);
                // Where the fill stops, it shows as much of the gradient as it has covered
                var tip = Theme.Lerp(from, to, fill / size.X);

                // A rounded rect can't take a gradient: a circle at each end and a gradient rect between
                var cy = pos.Y + radius;
                draw.AddCircleFilled(new Vector2(pos.X + radius, cy), radius, Theme.U32(from));
                draw.AddCircleFilled(new Vector2(pos.X + fill - radius, cy), radius, Theme.U32(tip));
                if (fill > size.Y)
                    draw.AddRectFilledMultiColor(
                        new Vector2(pos.X + radius, pos.Y), new Vector2(pos.X + fill - radius, pos.Y + size.Y),
                        Theme.U32(from), Theme.U32(tip), Theme.U32(tip), Theme.U32(from));
            }

            ImGui.Dummy(size);
            ImGui.Dummy(new Vector2(0, Theme.Px(2f)));
        }

        /// <summary>A muted label at the left and its value at the right.</summary>
        private static void ValueRow(string label, string value)
        {
            var pos = ImGui.GetCursorScreenPos();
            var width = ImGui.GetContentRegionAvail().X;
            var valueWidth = ImGui.CalcTextSize(value).X;

            var draw = ImGui.GetWindowDrawList();
            // The label gives way to the value if the two would collide
            draw.PushClipRect(pos, new Vector2(pos.X + width - valueWidth - Theme.Px(Theme.Space.Sm), pos.Y + ImGui.GetTextLineHeight()), true);
            draw.AddText(pos, Theme.U32(Theme.TextMuted), label);
            draw.PopClipRect();
            draw.AddText(new Vector2(pos.X + width - valueWidth, pos.Y), Theme.U32(Theme.Text), value);
            ImGui.Dummy(new Vector2(width, ImGui.GetTextLineHeight()));
        }

        private static void DrawButtons(bool paused)
        {
            var spacing = Theme.Px(Theme.Space.Sm);
            var size = new Vector2((ImGui.GetContentRegionAvail().X - spacing) / 2f, Theme.LineRow(ButtonHeight));

            if (!paused)
            {
                if (ImGui.Button(ListsStrings.Pause, size))
                {
                    CraftingListFunctions.Paused = true;
                    P.TM.Abort();
                    CraftingListFunctions.CLTM.Abort();
                    PreCrafting.Tasks.Clear();
                }
            }
            else if (PrimaryButton(ListsStrings.Resume, size))
            {
                if (Crafting.CurState is Crafting.State.IdleNormal or Crafting.State.IdleBetween)
                {
                    var recipe = LuminaSheets.RecipeSheet[CraftingListUI.CurrentProcessedItem];
                    PreCrafting.Tasks.Add((() => PreCrafting.TaskSelectRecipe(recipe), default));
                }

                CraftingListFunctions.Paused = false;
            }

            ImGui.SameLine(0, spacing);
            if (DangerButton(ListsStrings.Cancel, size))
            {
                CraftingListUI.Processing = false;
                CraftingListFunctions.Paused = false;
                P.TM.Abort();
                CraftingListFunctions.CLTM.Abort();
                PreCrafting.Tasks.Clear();
            }
        }

        /// <summary>A button in the accent colour, for the main thing to do.</summary>
        private static bool PrimaryButton(string label, Vector2 size)
        {
            var accent = Theme.Accent;
            using var colours = ImRaii.PushColor(ImGuiCol.Button, accent)
                .Push(ImGuiCol.ButtonHovered, Theme.AccentHover)
                .Push(ImGuiCol.ButtonActive, Theme.Lerp(accent, Theme.Ink, 0.15f))
                .Push(ImGuiCol.Text, Theme.OnColour(accent));
            return ImGui.Button(label, size);
        }

        /// <summary>A red-tinted button, for stopping things.</summary>
        private static bool DangerButton(string label, Vector2 size)
        {
            using var colours = ImRaii.PushColor(ImGuiCol.Button, Theme.Danger with { W = 0.16f })
                .Push(ImGuiCol.ButtonHovered, Theme.Danger with { W = 0.30f })
                .Push(ImGuiCol.ButtonActive, Theme.Danger with { W = 0.42f })
                .Push(ImGuiCol.Border, Theme.Danger with { W = 0.45f })
                .Push(ImGuiCol.Text, Theme.Danger);
            return ImGui.Button(label, size);
        }

        /// <summary>One line of text cut off at <paramref name="width"/>, with the whole of it in a tooltip if it was cut.</summary>
        private static void ClippedText(string text, Vector4 colour, float width)
        {
            var pos = ImGui.GetCursorScreenPos();
            var size = new Vector2(MathF.Max(width, 1f), ImGui.GetTextLineHeight());

            var draw = ImGui.GetWindowDrawList();
            draw.PushClipRect(pos, pos + size, true);
            draw.AddText(pos, Theme.U32(colour), text);
            draw.PopClipRect();

            ImGui.Dummy(size);
            if (ImGui.CalcTextSize(text).X > size.X && ImGui.IsItemHovered())
            {
                using (ImRaii.Tooltip())
                    ImGui.TextUnformatted(text);
            }
        }

        /// <summary>
        ///     The label part of a "Label: {0}" string, so the label and its value can be laid out apart
        ///     without a second set of translations.
        /// </summary>
        private static string LabelOf(string format)
        {
            const char mark = '\u0001';
            var text = string.Format(format, mark, mark);
            var at = text.IndexOf(mark);
            // A language that puts the value first keeps whatever comes after it
            var label = at > 0 ? text[..at] : text.Replace(mark.ToString(), string.Empty).Replace(" / ", string.Empty);
            return label.Trim(' ', ':', '：', ' ', ' ');
        }

        private static string FormatDuration(TimeSpan time)
        {
            if (time == TimeSpan.Zero)
                return "-";
            if (time.Days > 0)
                return $"{time.Days}d {time.Hours:D2}h {time.Minutes:D2}m";
            if (time.Hours > 0)
                return $"{time.Hours}h {time.Minutes:D2}m {time.Seconds:D2}s";
            return $"{time.Minutes}m {time.Seconds:D2}s";
        }
    }
}
