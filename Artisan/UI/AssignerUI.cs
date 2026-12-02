using Artisan.CraftingLogic;
using Artisan.CraftingLogic.Solvers;
using Artisan.GameInterop;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using ECommons.ExcelServices;
using ECommons.ImGuiMethods;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;

namespace Artisan.UI
{
    internal class AssignerUI
    {

        private static RecipeConfig DummyConfig = new();
        private static int quickAssignLevel = 1;

        private static IEnumerable<Lumina.Excel.Sheets.Recipe>? filteredRecipes;

        private static List<int> quickAssignPossibleDifficulties = new();
        private static int quickAssignDifficultyIndex;
        private static int quickAssignDifficulty => quickAssignPossibleDifficulties.GetByIndexOrDefault(quickAssignDifficultyIndex);

        private static List<int> quickAssignPossibleQualities = new();
        private static int quickAssignQualityIndex;
        private static int quickAssignQuality => quickAssignPossibleQualities.GetByIndexOrDefault(quickAssignQualityIndex);

        private static bool[] quickAssignJobs = new bool[8];
        private static Dictionary<int, bool> quickAssignDurabilities = new();
        private static bool quickAssignCannotHQ = false;
        private static bool Notification;

        public static void Draw()
        {
            try
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
                ImGui.TextWrapped(AssignerStrings.ThisTabAllowsYouToQuicklyAssign);
                ImGui.PopStyleColor();
                ImGui.Spacing();

                using (Widgets.Card("assignerCriteria"))
                    DrawCriteria();

                if (matchingRecipes.Count > 0)
                {
                    using (Widgets.Card("assignerAssign"))
                        DrawAssignables();
                }
            }
            catch { }
        }

        /// <summary>The recipes matching the criteria, worked out once per frame by <see cref="DrawCriteria"/>.</summary>
        private static List<Lumina.Excel.Sheets.Recipe> matchingRecipes = new();

        private static void Heading(string text)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
            ImGui.TextUnformatted(text);
            ImGui.PopStyleColor();
        }

        /// <summary>A heading at the top of a table cell, on the same baseline in every cell of the row.</summary>
        private static void CellHeading(string text)
        {
            ImGui.AlignTextToFramePadding();
            Heading(text);
        }

        /// <summary>Starts a new line when the next chip would run past the right edge; otherwise stays on this one.</summary>
        private static void FlowChip(string label, float right, ref bool first)
        {
            if (!first)
            {
                ImGui.SameLine(0, Theme.Px(Theme.Space.Xs));
                if (ImGui.GetCursorPosX() + ImGui.CalcTextSize(label).X + Theme.Px(Theme.Space.Md) * 2f > right)
                    ImGui.NewLine();
            }
            first = false;
        }

        private static void DrawCriteria()
        {
            // Title on the left, the number of matching recipes on the right (filled in at the end)
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(AssignerStrings.Criteria);
            var titleRight = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;
            var titleY = ImGui.GetCursorPosY() - ImGui.GetFrameHeightWithSpacing();
            ImGui.Spacing();

            DrawAssignOptions();
            matchingRecipes = filteredRecipes!.ToList();
            filteredRecipes = matchingRecipes;

            var end = ImGui.GetCursorPos();
            var count = $"{ListsStrings.Recipes}: {matchingRecipes.Count}";
            ImGui.SetCursorPos(new Vector2(titleRight - Widgets.BadgeWidth(count), titleY + (ImGui.GetFrameHeight() - ImGui.GetTextLineHeight() - Theme.Px(4f)) / 2f));
            Widgets.Badge(count, matchingRecipes.Count > 0 ? Theme.Accent : Theme.TextMuted);
            ImGui.SetCursorPos(end);
        }

        private static void DrawAssignables()
        {
            var recipe = matchingRecipes[0];
            var stats = CharacterStats.GetBaseStatsForClassHeuristic((Job)((uint)Job.CRP + recipe.CraftType.RowId));
            stats.AddConsumables(new(DummyConfig.RequiredFood, DummyConfig.RequiredFoodHQ), new(DummyConfig.RequiredPotion, DummyConfig.RequiredPotionHQ), CharacterInfo.FCCraftsmanshipbuff);
            var c = Crafting.BuildCraftStateForRecipe(stats, (Job)((uint)Job.CRP + recipe.CraftType.RowId), recipe);

            DummyConfig.DrawFood();
            DummyConfig.DrawPotion();
            DummyConfig.DrawManual();
            DummyConfig.DrawSquadronManual();
            DummyConfig.DrawSolver(c, false, false);
            if (P.Config.ExpertSolverConfig.EnableExpertProfiles)
                DummyConfig.DrawExpertProfiles(c);
            DummyConfig.DrawWarnings(c);
            RaphaelCache.DrawRaphaelDropdown(c, false);

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();

            Widgets.ToggleSwitchLabeled(AssignerStrings.ShowWhichCraftsHaveBeenAssignedAs, ref Notification);
            ImGui.Spacing();
            if (ImGui.Button($"{AssignerStrings.AssignToAll} ({matchingRecipes.Count})", new Vector2(ImGui.GetContentRegionAvail().X, Theme.Px(32f))))
            {
                foreach (var rec in matchingRecipes)
                {
                    P.Config.RecipeConfigs[rec.RowId] = new()
                    {
                        requiredFood = DummyConfig.requiredFood,
                        requiredFoodHQ = DummyConfig.requiredFoodHQ,
                        requiredPotion = DummyConfig.requiredPotion,
                        requiredPotionHQ = DummyConfig.requiredPotionHQ,
                        requiredManual = DummyConfig.requiredManual,
                        requiredSquadronManual = DummyConfig.requiredSquadronManual,
                        SolverFlavour = DummyConfig.SolverFlavour,
                        SolverType = DummyConfig.SolverType,
                        expertProfileID = DummyConfig.expertProfileID,
                    };
                    if (Notification)
                    {
                        P.TM.Enqueue(() => Notify.Success(string.Format(AssignerStrings.AssignedXX, rec.CraftType.Value.Name, rec.ItemResult.Value.Name)));
                        P.TM.DelayNext(75);
                    }
                }
                P.Config.Save();
            }
        }

        private static void DrawAssignOptions()
        {
            filteredRecipes = LuminaSheets.RecipeSheet.Values;

            // Level, difficulty and quality narrow each other in that order, so they sit side by side when there is room
            var columns = Math.Clamp((int)(ImGui.GetContentRegionAvail().X / Theme.Px(220f)), 1, 3);
            var hasQualities = false;
            using (var table = ImRaii.Table("###AssignerRanges", columns, ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoSavedSettings))
            {
                if (!table)
                    return;

                ImGui.TableNextColumn();
                CellHeading($"{LuminaSheets.AddonSheet[335].Text}");
                ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                if (ImGui.SliderInt($"###QuickAssignLevel", ref quickAssignLevel, 1, 100))
                {
                    quickAssignPossibleDifficulties.Clear();
                    quickAssignDifficultyIndex = 0;
                    quickAssignPossibleQualities.Clear();
                    quickAssignQualityIndex = 0;
                    quickAssignDurabilities.Clear();
                }
                filteredRecipes = filteredRecipes.Where(x => x.RecipeLevelTable.Value.ClassJobLevel == quickAssignLevel);

                if (quickAssignPossibleDifficulties.Count == 0)
                {
                    quickAssignPossibleDifficulties.AddRange(filteredRecipes
                        .Select(Calculations.RecipeDifficulty)
                        .Where(difficulty => difficulty > 0)
                        .OrderBy(difficulty => difficulty)
                        .Distinct());
                }

                ImGui.TableNextColumn();
                CellHeading($"{LuminaSheets.AddonSheet[1431].Text}");
                ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                if (ImGui.SliderInt("###RecipeDiff", ref quickAssignDifficultyIndex, 0, Math.Max(0, quickAssignPossibleDifficulties.Count - 1), quickAssignDifficulty.ToString(CultureInfo.InvariantCulture), ImGuiSliderFlags.NoInput))
                {
                    quickAssignPossibleQualities.Clear();
                    quickAssignQualityIndex = 0;
                    quickAssignDurabilities.Clear();
                }

                filteredRecipes = filteredRecipes.Where(x => Calculations.RecipeDifficulty(x) == quickAssignDifficulty);

                if (quickAssignPossibleQualities.Count == 0)
                {
                    quickAssignPossibleQualities.AddRange(filteredRecipes
                        .Select(Calculations.RecipeMaxQuality)
                        .Where(quality => quality > 0)
                        .OrderBy(quality => quality)
                        .Distinct());
                }

                hasQualities = quickAssignPossibleQualities.Any();
                if (hasQualities)
                {
                    ImGui.TableNextColumn();
                    CellHeading($"{LuminaSheets.AddonSheet[216].Text}");
                    ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                    if (ImGui.SliderInt("###RecipeQuality", ref quickAssignQualityIndex, 0, quickAssignPossibleQualities.Count - 1, quickAssignQuality.ToString(CultureInfo.InvariantCulture), ImGuiSliderFlags.NoInput))
                    {
                        quickAssignDurabilities.Clear();
                    }

                    filteredRecipes = filteredRecipes.Where(x => Calculations.RecipeMaxQuality(x) == quickAssignQuality);
                }
            }

            if (!hasQualities)
                return;

            var chipSpacing = new Vector2(Theme.Px(Theme.Space.Xs));

            // Jobs
            ImGui.Spacing();
            Heading($"{LuminaSheets.AddonSheet[5400].Text}");
            using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, chipSpacing))
            {
                var right = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;
                var first = true;
                for (var job = Job.CRP; job <= Job.CUL; ++job)
                {
                    var label = job.ToString();
                    FlowChip(label, right, ref first);
                    if (Widgets.Chip($"###assignJob{job}", label, quickAssignJobs[job - Job.CRP]))
                        quickAssignJobs[job - Job.CRP] = !quickAssignJobs[job - Job.CRP];
                }
            }
            filteredRecipes = filteredRecipes.Where(x => quickAssignJobs[x.CraftType.RowId]);

            if (!filteredRecipes.Any())
                return;

            // Durability: only the values the remaining recipes actually have
            foreach (var recipe in filteredRecipes)
                quickAssignDurabilities.TryAdd(Calculations.RecipeDurability(recipe), false);

            if (quickAssignDurabilities.Count == 1)
                quickAssignDurabilities[quickAssignDurabilities.First().Key] = true;

            ImGui.Spacing();
            Heading($"{LuminaSheets.AddonSheet[1430].Text}");
            using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, chipSpacing))
            {
                var right = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;
                var first = true;
                int? clicked = null;
                foreach (var dur in quickAssignDurabilities)
                {
                    var label = $"{dur.Key}";
                    FlowChip(label, right, ref first);
                    if (Widgets.Chip($"###assignDur{dur.Key}", label, dur.Value))
                        clicked = dur.Key;
                }

                if (clicked is { } key)
                    quickAssignDurabilities[key] = !quickAssignDurabilities[key];
            }
            filteredRecipes = filteredRecipes.Where(x => quickAssignDurabilities[Calculations.RecipeDurability(x)]);

            // HQ: one or the other, and only the choices the remaining recipes allow
            var anyHQ = filteredRecipes.Any(recipe => recipe.CanHq);
            var anyNonHQ = filteredRecipes.Any(recipe => !recipe.CanHq);
            if (anyNonHQ && !anyHQ) quickAssignCannotHQ = true;
            if (anyHQ && !anyNonHQ) quickAssignCannotHQ = false;

            ImGui.Spacing();
            Heading($"{LuminaSheets.AddonSheet[1419].Text}");
            using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, chipSpacing))
            {
                var right = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;
                var first = true;
                if (anyNonHQ)
                {
                    var label = LuminaSheets.AddonSheet[3].Text.ToString().Replace(".", "");
                    FlowChip(label, right, ref first);
                    if (Widgets.Chip("###assignCannotHQ", label, quickAssignCannotHQ))
                        quickAssignCannotHQ = true;
                }
                if (anyHQ)
                {
                    var label = LuminaSheets.AddonSheet[4].Text.ToString().Replace(".", "");
                    FlowChip(label, right, ref first);
                    if (Widgets.Chip("###assignCanHQ", label, !quickAssignCannotHQ))
                        quickAssignCannotHQ = false;
                }
            }
            filteredRecipes = filteredRecipes.Where(x => x.CanHq != quickAssignCannotHQ);
        }

        private static void UnassignSolvers()
        {

        }
    }
}
