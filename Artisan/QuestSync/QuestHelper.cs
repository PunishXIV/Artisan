using Artisan.Autocraft;
using Artisan.GameInterop;
using Artisan.QuestSync;
using Artisan.RawInformation;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Artisan.UI
{
    /// <summary>
    ///     A small overlay listing what can be done right now for the tribal quests the player is on:
    ///     one clickable row per recipe to open, phrase to say or emote to perform.
    /// </summary>
    internal class QuestHelper : Window
    {
        private QuestList.ActiveTasks tasks = new();
        private readonly List<Section> sections = new();

        private sealed record Section(string Title, List<Row> Rows);

        /// <param name="Icon">Game icon to show, or 0 to show <paramref name="Glyph"/> instead.</param>
        private sealed record Row(string Id, uint Icon, FontAwesomeIcon Glyph, string Primary, string Secondary, bool Enabled, Action Click);

        public QuestHelper() : base("Quest Helper###QuestHelper", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar)
        {
            IsOpen = true;
            ShowCloseButton = false;
            RespectCloseHotkey = false;
        }

        public override bool DrawConditions()
        {
            if (P.Config.HideQuestHelper)
                return false;

            try
            {
                tasks = QuestList.GetActiveTasks();
            }
            catch
            {
                return false;
            }

            return tasks.Any;
        }

        public override void PreDraw() => Theme.PushForWindow();

        public override void PostDraw() => Theme.PopForWindow();

        public override void Draw()
        {
            using var content = Theme.WindowContent();
            try
            {
                BuildSections();
                if (sections.Count == 0) return;

                TopAccent();

                var width = ContentWidth();
                for (var i = 0; i < sections.Count; i++)
                {
                    if (i > 0) ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));

                    SectionLabel(sections[i].Title, width);
                    foreach (var row in sections[i].Rows)
                    {
                        if (ActionRow(row, width))
                            row.Click();
                    }
                }
            }
            catch { }
        }

        private void BuildSections()
        {
            sections.Clear();

            if (tasks.Crafts.Count > 0)
            {
                var idle = Crafting.CurState is Crafting.State.IdleNormal or Crafting.State.IdleBetween;
                var rows = new List<Row>();
                foreach (var craft in tasks.Crafts)
                {
                    if (!LuminaSheets.RecipeSheet!.TryGetValue(craft.RecipeId, out var recipe)) continue;

                    rows.Add(new($"questCraft{craft.RecipeId}", recipe.ItemResult.Value.Icon, FontAwesomeIcon.Hammer,
                        craft.QuestId.NameOfQuest(), craft.RecipeId.NameOfRecipe(), idle,
                        () => PreCrafting.Tasks.Add((() => PreCrafting.TaskSelectRecipe(recipe), TimeSpan.FromMilliseconds(500)))));
                }

                if (rows.Count > 0)
                    sections.Add(new(CraftingStrings.QuestHelperClickToOpenRecipe, rows));
            }

            if (tasks.Says.Count > 0)
            {
                sections.Add(new(CraftingStrings.QuestHelperClickToSay, tasks.Says
                    .Select(message => new Row($"questSay{message}", 0, FontAwesomeIcon.CommentDots,
                        string.Format(CraftingStrings.SayX, message), "", true,
                        () => CommandProcessor.ExecuteThrottled($"/say {message}")))
                    .ToList()));
            }

            if (tasks.Emotes.Count > 0)
            {
                sections.Add(new(CraftingStrings.QuestHelperClickToTargetAndEmote, tasks.Emotes
                    .Select(emote =>
                    {
                        var target = QuestList.TargetName(emote);
                        var label = target.Length > 0 ? string.Format(CraftingStrings.TargetXAndDoX, target, emote.Command) : emote.Command;
                        return new Row($"questEmote{emote.Command}{string.Join(',', emote.Targets)}", emote.Icon, FontAwesomeIcon.Smile,
                            label, "", true, () => QuestList.DoEmote(emote));
                    })
                    .ToList()));
            }
        }

        // Shrinks with the UI spacing, but the row it sets the height of still fits two lines of text
        private static float IconSize => Theme.Row(32f, Theme.TextLines(2) - RowPad * 2f);
        private static float RowPad => Theme.Px(Theme.Space.Sm);
        private static float ChevronSlot => Theme.Px(22f);

        /// <summary>The window sizes itself to its content, so every row is drawn as wide as the widest one needs.</summary>
        private float ContentWidth()
        {
            var width = Theme.Px(230f);
            foreach (var section in sections)
            {
                width = MathF.Max(width, ImGui.CalcTextSize(section.Title).X + Theme.Px(Theme.Space.Xl));
                foreach (var row in section.Rows)
                {
                    var text = MathF.Max(ImGui.CalcTextSize(row.Primary).X, ImGui.CalcTextSize(row.Secondary).X);
                    width = MathF.Max(width, RowPad + IconSize + Theme.Px(Theme.Space.Md) + text + Theme.Px(Theme.Space.Md) + ChevronSlot);
                }
            }

            return width;
        }

        /// <summary>The accent gradient along the top edge, marking the overlay as Artisan's.</summary>
        private static void TopAccent()
        {
            var pos = ImGui.GetWindowPos();
            var size = ImGui.GetWindowSize();
            var inset = MathF.Max(ImGui.GetStyle().WindowRounding, Theme.Px(4f));
            var draw = ImGui.GetWindowDrawList();

            draw.PushClipRect(pos, pos + size, false);
            draw.AddRectFilledMultiColor(
                new Vector2(pos.X + inset, pos.Y + 1f), new Vector2(pos.X + size.X - inset, pos.Y + 1f + Theme.Px(2f)),
                Theme.U32(Theme.AccentFrom), Theme.U32(Theme.AccentTo), Theme.U32(Theme.AccentTo), Theme.U32(Theme.AccentFrom));
            draw.PopClipRect();
        }

        /// <summary>A small accent caption with a hairline fading out to the right.</summary>
        private static void SectionLabel(string text, float width)
        {
            var pos = ImGui.GetCursorScreenPos();
            var size = ImGui.CalcTextSize(text);
            using (ImRaii.PushColor(ImGuiCol.Text, Theme.Accent))
                ImGui.TextUnformatted(text);

            var y = pos.Y + size.Y / 2f;
            var start = pos.X + size.X + Theme.Px(Theme.Space.Sm);
            var end = pos.X + width;
            if (end > start)
            {
                var line = Theme.U32(Theme.BorderStrong);
                var clear = Theme.U32(Theme.BorderStrong with { W = 0f });
                ImGui.GetWindowDrawList().AddRectFilledMultiColor(new Vector2(start, y), new Vector2(end, y + 1f), line, clear, clear, line);
            }
        }

        /// <summary>
        ///     One thing to do: an icon, what it is, and a chevron that lights up on hover. True when clicked.
        ///     A disabled row is dimmed and can't be clicked.
        /// </summary>
        private static bool ActionRow(Row row, float width)
        {
            var size = new Vector2(width, IconSize + RowPad * 2f);
            var pos = ImGui.GetCursorScreenPos();

            var clicked = ImGui.InvisibleButton(row.Id, size) && row.Enabled;
            var hovered = ImGui.IsItemHovered() && row.Enabled;
            var held = hovered && ImGui.IsItemActive();
            if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);

            var focused = Widgets.HasNavFocus();
            var hoverT = Anim.ForItem(Anim.Hover, hovered);
            var alpha = row.Enabled ? 1f : 0.45f;

            var draw = ImGui.GetWindowDrawList();
            var rounding = Theme.Px(Theme.Radius.Md);
            var max = pos + size;

            if (hoverT > 0.01f) Widgets.Shadow(draw, pos, max, rounding, hoverT * 0.8f);
            var fill = held ? Theme.SurfaceActive : Theme.Lerp(Theme.Surface, Theme.SurfaceHover, hoverT);
            draw.AddRectFilled(pos, max, Theme.U32(fill with { W = fill.W * alpha }), rounding);
            draw.AddRect(pos, max, Theme.U32(Theme.Lerp(Theme.Border, Theme.Accent with { W = 0.55f }, hoverT)), rounding, ImDrawFlags.None, 1f);
            Widgets.TopHighlight(draw, pos, max, rounding);

            // Icon: the game's own art where there is some, otherwise a glyph on a soft accent tile
            var iconMin = pos + new Vector2(RowPad);
            var iconMax = iconMin + new Vector2(IconSize);
            var iconRounding = Theme.Px(Theme.Radius.Sm);
            if (GameIcon(row.Icon) is { } texture)
            {
                draw.AddImageRounded(texture.Handle, iconMin, iconMax, Vector2.Zero, Vector2.One,
                    Theme.U32(new Vector4(1f, 1f, 1f, alpha)), iconRounding);
            }
            else
            {
                draw.AddRectFilled(iconMin, iconMax, Theme.U32(Theme.AccentSoft with { W = Theme.AccentSoft.W * alpha }), iconRounding);
                var glyph = row.Glyph.ToIconString();
                using (ImRaii.PushFont(UiBuilder.IconFont))
                {
                    var g = ImGui.CalcTextSize(glyph);
                    draw.AddText(iconMin + (new Vector2(IconSize) - g) / 2f, Theme.U32(Theme.Accent with { W = alpha }), glyph);
                }
            }

            // Text: one line centred against the icon, or two stacked
            var textX = iconMax.X + Theme.Px(Theme.Space.Md);
            var line = ImGui.GetTextLineHeight();
            var primary = Theme.Lerp(Theme.Text, Theme.TextStrong, hoverT) with { W = alpha };
            if (row.Secondary.Length == 0)
            {
                draw.AddText(new Vector2(textX, pos.Y + (size.Y - line) / 2f), Theme.U32(primary), row.Primary);
            }
            else
            {
                var gap = Theme.Px(2f);
                var top = pos.Y + (size.Y - (line * 2f + gap)) / 2f;
                draw.AddText(new Vector2(textX, top), Theme.U32(primary), row.Primary);
                draw.AddText(new Vector2(textX, top + line + gap), Theme.U32(Theme.TextMuted with { W = alpha }), row.Secondary);
            }

            // Chevron, nudging right as the row is hovered
            var chevron = FontAwesomeIcon.ChevronRight.ToIconString();
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var g = ImGui.CalcTextSize(chevron);
                var x = max.X - RowPad - ChevronSlot + (ChevronSlot - g.X) / 2f + Theme.Px(3f) * hoverT;
                draw.AddText(new Vector2(x, pos.Y + (size.Y - g.Y) / 2f),
                    Theme.U32(Theme.Lerp(Theme.TextFaint, Theme.Accent, hoverT) with { W = alpha }), chevron);
            }

            if (focused) Widgets.FocusRing(pos, max, rounding);

            return clicked;
        }

        private static IDalamudTextureWrap? GameIcon(uint icon)
        {
            if (icon == 0) return null;

            var task = P.Icons.TryLoadIconAsync(icon);
            return task.IsCompletedSuccessfully ? task.Result : null;
        }
    }
}
