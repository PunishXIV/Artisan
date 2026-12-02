using Artisan.CraftingLogic;
using Artisan.CraftingLogic.Solvers;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using ECommons.DalamudServices;
using ECommons.ExcelServices;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Artisan.UI
{
    // The step list, its live simulation, and the action picker.
    internal partial class MacroEditor
    {
        // Live simulation of the macro against one recipe
        private uint simRecipeId;
        private bool simRecipeChosen;
        private MacroSimulation? sim;
        private int simKey;
        private long simAt;
        private List<uint> simCandidates = new();
        private long simCandidatesAt = long.MinValue / 2;

        // The action picker popup
        private const string PickerPopup = "###macroActionPicker";
        private Action<Skills>? pickerCallback;
        private bool pickerOpenRequested;
        private bool pickerFocusSearch;
        private string pickerSearch = string.Empty;

        private static string ActionName(Skills action) => action switch
        {
            Skills.None => MacrosStrings.ArtisanRecommendation,
            Skills.TouchCombo => MacrosStrings.TouchCombo,
            Skills.TouchComboRefined => MacrosStrings.TouchComboRefinedTouchRoute,
            _ => action.NameOfAction(),
        };

        /// <summary>The job whose action icons to show: the simulated recipe's, or Carpenter without one.</summary>
        private Job IconJob => sim is null ? Job.CRP : (Job)((uint)Job.CRP + LuminaSheets.RecipeSheet![sim.RecipeId].CraftType.RowId);

        private static IDalamudTextureWrap? IconFor(Skills action, Job job)
        {
            // The combos have no action of their own; they start with Basic Touch
            if (action is Skills.TouchCombo or Skills.TouchComboRefined)
                action = Skills.BasicTouch;
            if (action == Skills.None)
                return null;

            try
            {
                var id = action.IconOfAction(job);
                return id == 0 ? null : P.Icons.TryLoadIconAsync(id).Result;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Draws an action's icon in a square slot, or a glyph for "Artisan Recommendation".</summary>
        private static void DrawActionIcon(ImDrawListPtr draw, Skills action, Job job, Vector2 min, float size, float alpha = 1f)
        {
            var icon = IconFor(action, job);
            if (icon is not null)
            {
                draw.AddImageRounded(icon.Handle, min, min + new Vector2(size), Vector2.Zero, Vector2.One,
                    Theme.U32(new Vector4(1f, 1f, 1f, alpha)), Theme.Px(Theme.Radius.Sm));
                return;
            }

            var glyph = FontAwesomeIcon.Magic.ToIconString();
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var g = ImGui.CalcTextSize(glyph);
                draw.AddText(min + (new Vector2(size) - g) / 2f, Theme.U32(Theme.Accent with { W = alpha }), glyph);
            }
        }

        /// <summary>Keeps the simulation current: re-run when the macro changes, and every couple of seconds for gear changes.</summary>
        private void UpdateSimulation()
        {
            var now = Environment.TickCount64;
            if (now - simCandidatesAt > 2000)
            {
                simCandidatesAt = now;
                try
                {
                    simCandidates = MacroSimulation.CandidateRecipes(SelectedMacro);
                }
                catch
                {
                    simCandidates = new();
                }

                if (!simRecipeChosen && simRecipeId == 0 && simCandidates.Count > 0)
                    simRecipeId = simCandidates[0];
            }

            if (simRecipeId == 0)
            {
                sim = null;
                return;
            }

            var key = MacroSimulation.Fingerprint(SelectedMacro, simRecipeId);
            if (key == simKey && now - simAt <= 2000)
                return;

            simKey = key;
            simAt = now;
            try
            {
                sim = MacroSimulation.Run(SelectedMacro, simRecipeId);
                simError = null;
            }
            catch (Exception ex)
            {
                if (simError != ex.Message)
                    Svc.Log.Error(ex, "Macro simulation failed");
                simError = ex.Message;
                sim = null;
            }
        }

        private void DrawStepEditor()
        {
            if (ImGui.Button(MacrosStrings.AddAction))
            {
                OpenPicker(picked =>
                {
                    var at = Math.Clamp(selectedStepIndex + 1, 0, SelectedMacro.Steps.Count);
                    SelectedMacro.Steps.Insert(at, new() { Action = picked });
                    selectedStepIndex = at;
                    P.Config.Save();
                });
            }

            if (selectedStepIndex >= 0 && selectedStepIndex < SelectedMacro.Steps.Count)
            {
                var insertSame = string.Format(MacrosStrings.InsertNewActionSameAsPreviousX, ActionName(SelectedMacro.Steps[selectedStepIndex].Action));
                ImGui.SameLine();
                if (ImGui.GetContentRegionAvail().X < ImGuiHelpers.GetButtonSize(insertSame).X)
                    ImGui.NewLine();
                if (ImGui.Button(insertSame))
                {
                    SelectedMacro.Steps.Insert(selectedStepIndex + 1, new() { Action = SelectedMacro.Steps[selectedStepIndex].Action });
                    ++selectedStepIndex;
                    P.Config.Save();
                }
            }

            ImGui.Spacing();

            // Steps on the left, the selected step's settings on the right; stacked when the window is narrow
            var wide = ImGui.GetContentRegionAvail().X >= Theme.Px(600f);
            using var table = ImRaii.Table("###macroSteps", wide ? 2 : 1, ImGuiTableFlags.NoSavedSettings);
            if (!table)
                return;

            if (wide)
            {
                ImGui.TableSetupColumn("###stepList", ImGuiTableColumnFlags.WidthFixed, Theme.Px(310f));
                ImGui.TableSetupColumn("###stepDetail", ImGuiTableColumnFlags.WidthStretch);
            }

            ImGui.TableNextColumn();
            using (Widgets.Card("macroEditorSteps", Theme.Space.Sm))
            {
                Widgets.SectionHeader(FontAwesomeIcon.ListOl, MacrosStrings.MacroActions);
                DrawSimulationTarget();

                var job = IconJob;
                var spentCp = 0;
                var refinedCombos = 0;
                var previous = Skills.None;
                using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(0, Theme.Px(2f))))
                {
                    for (int i = 0; i < SelectedMacro.Steps.Count; i++)
                    {
                        var step = SelectedMacro.Steps[i];

                        // Running CP total, for when there is no recipe to simulate against
                        if (step.Action == Skills.TouchCombo)
                            spentCp += 18;
                        if (step.Action == Skills.TouchComboRefined)
                            spentCp += refinedCombos++ % 2 == 1 ? 18 : 24;
                        spentCp += Simulator.GetBaseCPCost(step.Action, previous);
                        previous = step.Action;

                        MacroSimulation.StepResult? result = sim is not null && i < sim.Steps.Count ? sim.Steps[i] : null;
                        // The step that completes the craft: everything after it is never run
                        var finishes = sim is not null && result is { Kind: MacroSimulation.StepKind.Used, After: { } after }
                            && after.Progress >= sim.Craft.CraftProgress;
                        if (StepRow(i, step, i == selectedStepIndex, job, result, spentCp, finishes, sim?.Status == Simulator.CraftStatus.FailedDurability))
                            selectedStepIndex = i;
                    }
                }

                DrawSimulationSummary();
            }
            var listBottom = ImGui.GetCursorScreenPos().Y;

            if (selectedStepIndex < 0 || selectedStepIndex >= SelectedMacro.Steps.Count)
                return;

            ImGui.TableNextColumn();
            if (wide)
            {
                // Sticky: the card follows the window's scroll so it stays in view beside a long list. It
                // never rises above its own column, and stops when its bottom reaches the list's bottom.
                // Worked out in screen space: the top of what is visible is the window's top edge plus its
                // title bar and padding, wherever the content has scrolled to.
                var cursor = ImGui.GetCursorScreenPos();
                var natural = cursor.Y;
                var viewTop = ImGui.GetWindowPos().Y + ImGui.GetFrameHeight() + ImGui.GetStyle().WindowPadding.Y;
                var lowest = MathF.Max(natural, listBottom - detailHeight);
                ImGui.SetCursorScreenPos(new Vector2(cursor.X, Math.Clamp(viewTop, natural, lowest)));
            }

            var detailTop = ImGui.GetCursorScreenPos().Y;
            DrawStepDetail(SelectedMacro.Steps[selectedStepIndex]);
            detailHeight = ImGui.GetCursorScreenPos().Y - detailTop;
        }

        /// <summary>Height of the selected-step card as last drawn, used to stop it at the bottom of the list.</summary>
        private float detailHeight;

        private static string RecipeLabel(uint recipeId)
        {
            var recipe = LuminaSheets.RecipeSheet![recipeId];
            return $"{recipeId.NameOfRecipe()} ({LuminaSheets.ClassJobSheet![recipe.CraftType.RowId + 8].Abbreviation})";
        }

        /// <summary>Which recipe the step list is simulated against.</summary>
        private void DrawSimulationTarget()
        {
            Muted(MacrosStrings.SimulateAgainst);
            ImGuiComponents.HelpMarker(MacrosStrings.SimAssumes);
            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
            var preview = simRecipeId != 0 && LuminaSheets.RecipeSheet!.ContainsKey(simRecipeId) ? RecipeLabel(simRecipeId) : MacrosStrings.SimNoRecipe;
            if (ImGui.BeginCombo("###macroSimRecipe", preview, ImGuiComboFlags.HeightLarge))
            {
                // Any recipe can be searched for; the crafting log's recipe and the ones this macro is
                // assigned to are listed first as shortcuts
                if (ImGui.IsWindowAppearing())
                {
                    simRecipeSearch = string.Empty;
                    ImGui.SetKeyboardFocusHere();
                }
                ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                ImGui.InputTextWithHint("###macroSimRecipeSearch", CommonStrings.Search, ref simRecipeSearch, 100);

                void Pick(uint id)
                {
                    simRecipeId = id;
                    simRecipeChosen = true;
                    simKey = 0;
                    simAt = 0;
                    if (id == 0) sim = null;
                }

                if (ImGui.Selectable(MacrosStrings.SimNoRecipe, simRecipeId == 0))
                    Pick(0);

                var search = simRecipeSearch.Trim();
                foreach (var id in simCandidates)
                {
                    if (search.Length > 0 && !id.NameOfRecipe().Contains(search, StringComparison.CurrentCultureIgnoreCase))
                        continue;
                    if (ImGui.Selectable($"{RecipeLabel(id)}###simRecipe{id}", simRecipeId == id))
                        Pick(id);
                }

                if (search.Length >= 2)
                {
                    ImGui.Separator();
                    foreach (var recipe in LuminaSheets.RecipeSheet!.Values
                                 .Where(x => !simCandidates.Contains(x.RowId) && x.RowId.NameOfRecipe().Contains(search, StringComparison.CurrentCultureIgnoreCase))
                                 .Take(100))
                    {
                        if (ImGui.Selectable($"{RecipeLabel(recipe.RowId)}###simRecipe{recipe.RowId}", simRecipeId == recipe.RowId))
                            Pick(recipe.RowId);
                    }
                }

                ImGui.EndCombo();
            }

            // A recipe is chosen but nothing could be simulated: say so rather than showing nothing
            if (simRecipeId != 0 && sim is null && simError is not null)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Theme.Danger);
                ImGui.TextWrapped(simError);
                ImGui.PopStyleColor();
            }
            ImGui.Spacing();
        }

        private string simRecipeSearch = string.Empty;
        private string? simError;

        /// <summary>Where the macro leaves the craft: progress and quality bars, what is left over, and the outcome.</summary>
        private void DrawSimulationSummary()
        {
            if (sim is null)
                return;

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();

            Bar(CommonStrings.Progress, sim.Final.Progress, sim.Craft.CraftProgress, Theme.Info, Theme.Info);
            Bar(RaphaelCacheStrings.Quality, sim.Final.Quality, sim.Craft.CraftQualityMax, Theme.AccentFrom, Theme.AccentTo);

            ImGui.Spacing();
            Muted($"{CommonStrings.CP}: {sim.Final.RemainingCP} / {sim.Craft.StatCP}");
            Muted($"{CommonStrings.Durability2}: {Math.Max(0, sim.Final.Durability)} / {sim.Craft.CraftDurability}");

            var (text, colour) = sim.Status switch
            {
                Simulator.CraftStatus.InProgress when sim.Incomplete => (MacrosStrings.SimUnknownAfterRecommendation, Theme.TextMuted),
                Simulator.CraftStatus.InProgress => (MacrosStrings.SimMacroEndsEarly, Theme.Warning),
                Simulator.CraftStatus.FailedDurability => (SimulatorStrings.FailureDueToDurabilityRunningOut, Theme.Danger),
                Simulator.CraftStatus.FailedMinQuality => (SimulatorStrings.FailureDueToLackOfQuality, Theme.Danger),
                Simulator.CraftStatus.SucceededQ1 => (SimulatorStrings.Breakpoint1Success, Theme.Success),
                Simulator.CraftStatus.SucceededQ2 => (SimulatorStrings.Breakpoint2Success, Theme.Success),
                Simulator.CraftStatus.SucceededQ3 => (SimulatorStrings.Breakpoint3Success, Theme.Success),
                Simulator.CraftStatus.SucceededMaxQuality => (SimulatorStrings.MaxQuality, Theme.Success),
                Simulator.CraftStatus.SucceededSomeQuality => (SimulatorStrings.SuccessSomeQuality, Theme.Success),
                _ => (sim.Status.ToOutputString(), Theme.Success),
            };

            ImGui.Spacing();
            ImGui.PushStyleColor(ImGuiCol.Text, colour);
            ImGui.TextWrapped(text);
            ImGui.PopStyleColor();
        }

        /// <summary>A labelled value with a thin rounded bar beneath it, filled left to right.</summary>
        private static void Bar(string label, int value, int max, Vector4 from, Vector4 to)
        {
            Muted(label);
            var text = $"{value} / {max}";
            ImGui.SameLine();
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize(text).X));
            ImGui.TextUnformatted(text);

            var pos = ImGui.GetCursorScreenPos();
            var size = new Vector2(ImGui.GetContentRegionAvail().X, Theme.Px(6f));
            var fill = max <= 0 ? 0f : Math.Clamp(value / (float)max, 0f, 1f);
            var draw = ImGui.GetWindowDrawList();
            draw.AddRectFilled(pos, pos + size, Theme.U32(Theme.Input), size.Y / 2f);
            if (fill > 0f)
            {
                // Drawn full width and clipped to the filled part, so the gradient doesn't squash as it grows
                draw.PushClipRect(pos, pos + new Vector2(size.X * fill, size.Y), true);
                draw.AddRectFilled(pos, pos + size, Theme.U32(to), size.Y / 2f);
                draw.AddRectFilledMultiColor(pos + new Vector2(size.Y / 2f, 0), pos + size - new Vector2(size.Y / 2f, 0),
                    Theme.U32(from), Theme.U32(to), Theme.U32(to), Theme.U32(from));
                draw.AddRectFilled(pos, pos + new Vector2(size.Y, size.Y), Theme.U32(from), size.Y / 2f);
                draw.PopClipRect();
            }
            ImGui.Dummy(size);
        }

        /// <summary>
        ///     One step in the list: number, icon and action, what it becomes when skipped, and on the right
        ///     what it leaves behind (CP and durability left when simulating, CP spent so far otherwise).
        /// </summary>
        private static bool StepRow(int index, MacroSolverSettings.MacroStep step, bool selected, Job job, MacroSimulation.StepResult? result, int spentCp, bool finishes, bool durabilityFailed)
        {
            var size = new Vector2(ImGui.GetContentRegionAvail().X, Theme.Px(30f));
            var pos = ImGui.GetCursorScreenPos();
            var clicked = ImGui.InvisibleButton($"###selectedAction{index}", size);
            var hovered = ImGui.IsItemHovered();
            if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            var hoverT = Anim.ForItem(Anim.Hover, hovered);
            var selT = Anim.ForItem(Anim.Selected, selected);

            var kind = result?.Kind ?? MacroSimulation.StepKind.Used;
            // After the craft ends: "not run" if it was completed, but an error if durability ran out,
            // since those steps were meant to happen
            var ranOut = kind == MacroSimulation.StepKind.CraftOver && durabilityFailed;
            var notRun = kind == MacroSimulation.StepKind.CraftOver && !durabilityFailed;
            var inactive = kind == MacroSimulation.StepKind.Skipped || notRun;
            var broken = kind == MacroSimulation.StepKind.CantUse || ranOut;

            var draw = ImGui.GetWindowDrawList();
            var rounding = Theme.Px(Theme.Radius.Sm);
            if (hoverT * (1f - selT) > 0.01f)
                draw.AddRectFilled(pos, pos + size, Theme.U32(Theme.SurfaceHover with { W = hoverT * (1f - selT) }), rounding);
            if (selT > 0.01f)
                draw.AddRectFilled(pos, pos + size, Theme.U32(Theme.AccentSoft with { W = Theme.AccentSoft.W * selT }), rounding);
            if (broken)
                draw.AddRectFilled(pos, pos + size, Theme.U32(Theme.Danger with { W = 0.10f }), rounding);

            var textY = pos.Y + (size.Y - ImGui.GetTextLineHeight()) / 2f;
            var pad = Theme.Px(Theme.Space.Sm);
            var number = $"{index + 1}";
            var numberWidth = Theme.Px(20f);
            draw.AddText(new Vector2(pos.X + pad + numberWidth - ImGui.CalcTextSize(number).X - Theme.Px(4f), textY), Theme.U32(Theme.TextFaint), number);

            var iconSize = Theme.Px(22f);
            var x = pos.X + pad + numberWidth;
            DrawActionIcon(draw, step.Action, job, new Vector2(x, pos.Y + (size.Y - iconSize) / 2f), iconSize, inactive ? 0.4f : 1f);
            x += iconSize + Theme.Px(Theme.Space.Sm);

            // Right side: what this step leaves behind
            var right = pos.X + size.X - pad;
            void RightText(string text, Vector4 colour, float width)
            {
                var w = ImGui.CalcTextSize(text).X;
                draw.AddText(new Vector2(right - w, textY), Theme.U32(colour), text);
                right -= MathF.Max(w, width) + Theme.Px(Theme.Space.Sm);
            }

            if (result is null)
            {
                RightText($"{spentCp}", Theme.TextFaint, ImGui.CalcTextSize("0000").X);
            }
            else if (kind == MacroSimulation.StepKind.Used && result.Value.After is { } after)
            {
                RightText($"{Math.Max(0, after.Durability)}", after.Durability <= 0 ? Theme.Danger : Theme.TextMuted, ImGui.CalcTextSize("000").X);
                RightText($"{after.RemainingCP}", Theme.Info, ImGui.CalcTextSize("0000").X);
                if (finishes)
                {
                    // This step completes the craft
                    var check = FontAwesomeIcon.CheckCircle.ToIconString();
                    using (ImRaii.PushFont(UiBuilder.IconFont))
                    {
                        var g = ImGui.CalcTextSize(check);
                        draw.AddText(new Vector2(right - g.X, pos.Y + (size.Y - g.Y) / 2f), Theme.U32(Theme.Success), check);
                        right -= g.X + Theme.Px(Theme.Space.Sm);
                    }
                }
            }
            else if (notRun)
            {
                RightText(MacrosStrings.SimNotRun, Theme.TextFaint, 0f);
            }
            else
            {
                var glyph = (kind switch
                {
                    MacroSimulation.StepKind.CantUse => FontAwesomeIcon.ExclamationTriangle,
                    MacroSimulation.StepKind.CraftOver => FontAwesomeIcon.ExclamationTriangle,
                    MacroSimulation.StepKind.Unknown => FontAwesomeIcon.Question,
                    _ => FontAwesomeIcon.Ban,
                }).ToIconString();
                using (ImRaii.PushFont(UiBuilder.IconFont))
                {
                    var g = ImGui.CalcTextSize(glyph);
                    draw.AddText(new Vector2(right - g.X, pos.Y + (size.Y - g.Y) / 2f), Theme.U32(broken ? Theme.Danger : Theme.TextFaint), glyph);
                    right -= g.X + Theme.Px(Theme.Space.Sm);
                }
            }

            draw.PushClipRect(new Vector2(x, pos.Y), new Vector2(right, pos.Y + size.Y), true);
            var name = ActionName(step.Action);
            var nameColour = broken ? Theme.Danger
                : inactive ? Theme.TextFaint
                : Theme.Lerp(Theme.Lerp(Theme.TextMuted, Theme.Text, hoverT), Theme.Accent, selT);
            draw.AddText(new Vector2(x, textY), Theme.U32(nameColour), name);
            if (notRun)
            {
                // Struck through: the craft is over before the macro gets here
                var strikeY = textY + ImGui.GetTextLineHeight() / 2f;
                draw.AddLine(new Vector2(x, strikeY), new Vector2(x + ImGui.CalcTextSize(name).X, strikeY), Theme.U32(Theme.TextFaint), 1f);
            }

            if (step.HasExcludeCondition)
            {
                // What it becomes on a skipped condition: the replacement, or "Skip"
                var fallback = step.ReplaceOnExclude ? ActionName(step.ReplacementAction) : MacrosStrings.Skip;
                x += ImGui.CalcTextSize(name).X + Theme.Px(Theme.Space.Sm);
                var arrow = FontAwesomeIcon.Random.ToIconString();
                using (ImRaii.PushFont(UiBuilder.IconFont))
                {
                    var g = ImGui.CalcTextSize(arrow);
                    draw.AddText(new Vector2(x, pos.Y + (size.Y - g.Y) / 2f), Theme.U32(Theme.Warning), arrow);
                    x += g.X + Theme.Px(Theme.Space.Xs);
                }
                draw.AddText(new Vector2(x, textY), Theme.U32(Theme.TextMuted), fallback);
            }
            draw.PopClipRect();

            if (hovered && result is { } r)
            {
                using (ImRaii.Tooltip())
                using (ImRaii.TextWrapPos(ImGui.GetFontSize() * 28f))
                {
                    switch (r.Kind)
                    {
                        case MacroSimulation.StepKind.Used when r.After is { } s:
                            if (r.Action != step.Action)
                                ImGui.TextUnformatted(ActionName(r.Action));
                            // Each value with what this step changed it by
                            static string Change(int now, int was) => now == was ? $"{now}" : $"{now} ({now - was:+#;-#})";
                            var was = r.Before ?? s;
                            ImGui.TextUnformatted($"{CommonStrings.Progress}: {Change(s.Progress, was.Progress)}");
                            ImGui.TextUnformatted($"{RaphaelCacheStrings.Quality}: {Change(s.Quality, was.Quality)}");
                            ImGui.TextUnformatted($"{CommonStrings.Durability2}: {Change(Math.Max(0, s.Durability), was.Durability)}");
                            ImGui.TextUnformatted($"{CommonStrings.CP}: {Change(s.RemainingCP, was.RemainingCP)}");

                            if (r.Events is { Count: > 0 } events)
                            {
                                ImGui.Separator();
                                foreach (var e in events)
                                {
                                    ImGui.PushStyleColor(ImGuiCol.Text, e.Tone switch
                                    {
                                        MacroSimulation.EventTone.Good => Theme.Success,
                                        MacroSimulation.EventTone.Warning => Theme.Warning,
                                        _ => Theme.TextMuted,
                                    });
                                    ImGui.TextUnformatted(e.Text);
                                    ImGui.PopStyleColor();
                                }
                            }
                            break;
                        case MacroSimulation.StepKind.CantUse:
                            ImGui.TextUnformatted(string.Format(SimulatorStrings.CannotUseX, ActionName(r.Action)));
                            if (r.Reason.Length > 0)
                                ImGui.TextUnformatted(r.Reason);
                            break;
                        case MacroSimulation.StepKind.Skipped:
                            ImGui.TextUnformatted(MacrosStrings.SimStepSkipped);
                            break;
                        case MacroSimulation.StepKind.CraftOver:
                            ImGui.TextUnformatted(ranOut ? SimulatorStrings.FailureDueToDurabilityRunningOut : MacrosStrings.SimCraftAlreadyOver);
                            break;
                        case MacroSimulation.StepKind.Unknown:
                            ImGui.TextUnformatted(MacrosStrings.SimUnknownAfterRecommendation);
                            break;
                    }
                }
            }

            if (Widgets.HasNavFocus()) Widgets.FocusRing(pos, pos + size, rounding);
            return clicked;
        }

        // ---------------------------------------------------------------- action picker

        private static readonly Skills[] PickerSpecial = [Skills.None, Skills.TouchCombo, Skills.TouchComboRefined];

        private static readonly Skills[] PickerProgress =
        [
            Skills.BasicSynthesis, Skills.CarefulSynthesis, Skills.RapidSynthesis, Skills.Groundwork, Skills.IntensiveSynthesis,
            Skills.PrudentSynthesis, Skills.MuscleMemory, Skills.DelicateSynthesis,
        ];

        private static readonly Skills[] PickerQuality =
        [
            Skills.BasicTouch, Skills.StandardTouch, Skills.AdvancedTouch, Skills.HastyTouch, Skills.DaringTouch, Skills.PreparatoryTouch,
            Skills.PreciseTouch, Skills.PrudentTouch, Skills.RefinedTouch, Skills.TrainedFinesse, Skills.Reflect, Skills.ByregotsBlessing,
            Skills.TrainedEye,
        ];

        private static readonly Skills[] PickerBuffs =
        [
            Skills.Veneration, Skills.Innovation, Skills.GreatStrides, Skills.WasteNot, Skills.WasteNot2, Skills.Manipulation,
            Skills.FinalAppraisal, Skills.TrainedPerfection, Skills.HeartAndSoul, Skills.QuickInnovation, Skills.SteadyHand, Skills.MaterialMiracle,
        ];

        /// <summary>Everything not listed above, so an action added to the game later still shows up.</summary>
        private static readonly Skills[] PickerOther = Enum.GetValues<Skills>()
            .Except(PickerSpecial).Except(PickerProgress).Except(PickerQuality).Except(PickerBuffs).ToArray();

        /// <summary>Opens the action picker; <paramref name="onPick"/> runs with the action chosen.</summary>
        private void OpenPicker(Action<Skills> onPick)
        {
            pickerCallback = onPick;
            pickerOpenRequested = true;
            pickerFocusSearch = true;
            pickerSearch = string.Empty;
        }

        private void DrawPicker()
        {
            if (pickerOpenRequested)
            {
                ImGui.OpenPopup(PickerPopup);
                pickerOpenRequested = false;
            }

            ImGui.SetNextWindowSize(Theme.Px(580f, 470f), ImGuiCond.Appearing);
            using var popup = ImRaii.Popup(PickerPopup);
            if (!popup)
                return;

            Widgets.SearchBox("###macroPickerSearch", CommonStrings.Search, ref pickerSearch, ImGui.GetContentRegionAvail().X, 60, pickerFocusSearch);
            pickerFocusSearch = false;
            var enter = ImGui.IsKeyPressed(ImGuiKey.Enter) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter);
            ImGui.Spacing();

            var job = IconJob;
            Skills? picked = null;
            Skills? firstMatch = null;

            using (ImRaii.Child("###macroPickerList", Vector2.Zero, false))
            {
                PickerGroup(P.Name, PickerSpecial, job, ref picked, ref firstMatch);
                PickerGroup(CommonStrings.Progress, PickerProgress, job, ref picked, ref firstMatch);
                PickerGroup(RaphaelCacheStrings.Quality, PickerQuality, job, ref picked, ref firstMatch);
                PickerGroup(MacrosStrings.PickerBuffs, PickerBuffs, job, ref picked, ref firstMatch);
                PickerGroup(MacrosStrings.PickerOther, PickerOther, job, ref picked, ref firstMatch);
            }

            // Enter takes the first match, so adding an action can be done from the keyboard
            if (picked is null && enter && pickerSearch.Length > 0)
                picked = firstMatch;

            if (picked is { } choice)
            {
                pickerCallback?.Invoke(choice);
                pickerCallback = null;
                ImGui.CloseCurrentPopup();
            }
        }

        private void PickerGroup(string title, Skills[] actions, Job job, ref Skills? picked, ref Skills? firstMatch)
        {
            var matches = actions
                .Where(a => pickerSearch.Length == 0 || ActionName(a).Contains(pickerSearch, StringComparison.CurrentCultureIgnoreCase))
                .ToArray();
            if (matches.Length == 0)
                return;

            Widgets.GroupLabel(title);
            var columns = Math.Clamp((int)(ImGui.GetContentRegionAvail().X / Theme.Px(180f)), 1, 3);
            using var table = ImRaii.Table($"###picker{title}", columns, ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoSavedSettings);
            if (!table)
                return;

            foreach (var action in matches)
            {
                ImGui.TableNextColumn();
                firstMatch ??= action;
                if (PickerEntry(action, job))
                    picked = action;
            }
        }

        /// <summary>An action in the picker: icon and name. True when clicked.</summary>
        private static bool PickerEntry(Skills action, Job job)
        {
            var size = new Vector2(ImGui.GetContentRegionAvail().X, Theme.Px(32f));
            var pos = ImGui.GetCursorScreenPos();
            var clicked = ImGui.InvisibleButton($"###pick{action}", size);
            var hovered = ImGui.IsItemHovered();
            if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            var hoverT = Anim.ForItem(Anim.Hover, hovered);

            var draw = ImGui.GetWindowDrawList();
            var rounding = Theme.Px(Theme.Radius.Sm);
            if (hoverT > 0.01f)
                draw.AddRectFilled(pos, pos + size, Theme.U32(Theme.SurfaceActive with { W = hoverT }), rounding);

            var pad = Theme.Px(Theme.Space.Xs);
            var iconSize = Theme.Px(24f);
            DrawActionIcon(draw, action, job, new Vector2(pos.X + pad, pos.Y + (size.Y - iconSize) / 2f), iconSize);

            draw.PushClipRect(pos, pos + size - new Vector2(pad, 0), true);
            draw.AddText(new Vector2(pos.X + pad + iconSize + Theme.Px(Theme.Space.Sm), pos.Y + (size.Y - ImGui.GetTextLineHeight()) / 2f),
                Theme.U32(Theme.Lerp(Theme.TextMuted, Theme.Text, hoverT)), ActionName(action));
            draw.PopClipRect();

            if (hovered)
            {
                var help = action switch
                {
                    Skills.None => MacrosStrings.UsesARecommendationFromTheAppropriateDefault,
                    Skills.TouchCombo => MacrosStrings.ThisWillUseTheAppropriateStepOf,
                    Skills.TouchComboRefined => MacrosStrings.SimilarToTheOtherTouchComboThis,
                    _ => null,
                };
                if (help is not null)
                {
                    using (ImRaii.Tooltip())
                    using (ImRaii.TextWrapPos(ImGui.GetFontSize() * 28f))
                        ImGui.TextUnformatted(help);
                }
            }

            if (Widgets.HasNavFocus()) Widgets.FocusRing(pos, pos + size, rounding);
            return clicked;
        }

        /// <summary>A field showing an action's icon and name; clicking it opens the picker to change it.</summary>
        private bool ActionField(string id, Skills current)
        {
            var size = new Vector2(ImGui.GetContentRegionAvail().X, Theme.Px(34f));
            var pos = ImGui.GetCursorScreenPos();
            var clicked = ImGui.InvisibleButton(id, size);
            var hovered = ImGui.IsItemHovered();
            if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            var hoverT = Anim.ForItem(Anim.Hover, hovered);

            var draw = ImGui.GetWindowDrawList();
            var rounding = Theme.Px(Theme.Radius.Sm);
            draw.AddRectFilled(pos, pos + size, Theme.U32(Theme.Lerp(Theme.Input, Theme.InputHover, hoverT)), rounding);
            draw.AddRect(pos, pos + size, Theme.U32(Theme.Lerp(Theme.BorderStrong, Theme.Accent, hoverT * 0.6f)), rounding, ImDrawFlags.None, 1f);

            var pad = Theme.Px(Theme.Space.Sm);
            var iconSize = Theme.Px(24f);
            DrawActionIcon(draw, current, IconJob, new Vector2(pos.X + pad, pos.Y + (size.Y - iconSize) / 2f), iconSize);

            var chevron = FontAwesomeIcon.AngleDown.ToIconString();
            float chevronWidth;
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var g = ImGui.CalcTextSize(chevron);
                chevronWidth = g.X;
                draw.AddText(new Vector2(pos.X + size.X - pad - g.X, pos.Y + (size.Y - g.Y) / 2f), Theme.U32(Theme.Lerp(Theme.TextMuted, Theme.Text, hoverT)), chevron);
            }

            draw.PushClipRect(pos, pos + size - new Vector2(pad * 2f + chevronWidth, 0), true);
            draw.AddText(new Vector2(pos.X + pad + iconSize + pad, pos.Y + (size.Y - ImGui.GetTextLineHeight()) / 2f), Theme.U32(Theme.Text), ActionName(current));
            draw.PopClipRect();

            if (Widgets.HasNavFocus()) Widgets.FocusRing(pos, pos + size, rounding);
            return clicked;
        }
    }
}
