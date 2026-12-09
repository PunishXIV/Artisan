using Artisan.CraftingLogic;
using Artisan.CraftingLogic.Solvers;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility.Raii;
using ECommons.ExcelServices;
using ECommons.ImGuiMethods;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Condition = Artisan.CraftingLogic.CraftData.Condition;

namespace Artisan.UI
{
    // The simulated craft on screen: what drives it, the steps taken, where they leave it, and mass runs.
    public static partial class SimulatorUI
    {
        private const string UntilPopup = "###simSolveUntil";

        /// <summary>The action under the mouse in the palette and the state it would lead to, for this frame only.</summary>
        private static (Skills Action, StepState State)? _preview;
        private static string _macroName = string.Empty;

        private static readonly Skills[] PaletteProgress =
        [
            Skills.BasicSynthesis, Skills.CarefulSynthesis, Skills.PrudentSynthesis, Skills.RapidSynthesis, Skills.Groundwork,
            Skills.IntensiveSynthesis, Skills.MuscleMemory, Skills.DelicateSynthesis,
        ];

        private static readonly Skills[] PaletteQuality =
        [
            Skills.BasicTouch, Skills.StandardTouch, Skills.AdvancedTouch, Skills.HastyTouch, Skills.DaringTouch, Skills.ByregotsBlessing,
            Skills.PreciseTouch, Skills.PrudentTouch, Skills.PreparatoryTouch, Skills.RefinedTouch, Skills.TrainedFinesse, Skills.Reflect,
            Skills.TrainedEye,
        ];

        private static readonly Skills[] PaletteBuffs =
        [
            Skills.WasteNot, Skills.WasteNot2, Skills.GreatStrides, Skills.Innovation, Skills.Veneration, Skills.FinalAppraisal,
            Skills.Manipulation, Skills.TrainedPerfection, Skills.HeartAndSoul, Skills.QuickInnovation,
        ];

        private static readonly Skills[] PaletteOther =
        [
            Skills.MastersMend, Skills.ImmaculateMend, Skills.Observe, Skills.CarefulObservation, Skills.TricksOfTrade,
        ];

        private static IDalamudTextureWrap? ActionIcon(Skills action, Job job)
        {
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

        // ---------------------------------------------------------------- simulation card

        private static void DrawSimulationCard()
        {
            using var card = Widgets.Card("simRun");
            var craft = _craft!;

            if (Widgets.Chip("###simModeSolver", SimulatorStrings.SolverMode, _mode == Mode.Solver))
                _mode = Mode.Solver;
            ImGui.SameLine(0, Theme.Px(Theme.Space.Xs));
            if (Widgets.Chip("###simModeManual", SimulatorStrings.ManualMode, _mode == Mode.Manual))
                _mode = Mode.Manual;

            var reset = SimulatorStrings.Reset;
            var resetWidth = IconTextButtonWidth(reset);
            ImGui.SameLine();
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, ImGui.GetContentRegionAvail().X - resetWidth));
            using (ImRaii.Disabled(Searching))
            {
                if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Undo, reset))
                    Restart(_seedRng.Next());
            }

            Theme.GradientDivider();

            if (_mode == Mode.Solver)
                DrawSolverControls(craft);
            else
                DrawPalette(craft);

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();

            DrawTimeline(craft);
            ImGui.Spacing();
            DrawResult(craft);
            DrawExport();
        }

        private static void DrawSolverControls(CraftState craft)
        {
            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
            using (var combo = ImRaii.Combo("###simSolver", _solverDesc?.Name ?? SimulatorStrings.SelectSolver, ImGuiComboFlags.HeightLarge))
            {
                if (combo)
                {
                    foreach (var option in CraftingProcessor.GetAvailableSolversForRecipe(craft, false))
                    {
                        if (option == default)
                            continue;

                        var selected = _solverDesc is { } current && current.Def == option.Def && current.Flavour == option.Flavour;
                        if (ImGui.Selectable($"{option.Name}###simSolver{option.Def.GetType().Name}{option.Flavour}", selected))
                        {
                            _solverDesc = option;
                            _setupDirty = true;
                            _autoRunPending = true;
                            ClearSession();
                        }
                    }
                }
            }

            if (_solverDesc is null)
                return;

            if (SolverIsRaphael && !_raphReady)
            {
                DrawRaphaelGenerate(craft);
                return;
            }

            if (!SolverReady)
                return;

            if (Searching)
            {
                using (ImRaii.Disabled())
                    ImGui.Button(SimulatorStrings.PleaseWait);
                ImGui.SameLine();
                if (ImGui.Button(SimulatorStrings.StopRunning))
                    StopSearch();
                return;
            }

            if (PrimaryButton(SimulatorStrings.RunSimulatedSolver, FontAwesomeIcon.Play))
                Run(_seedRng.Next());

            Flow(IconTextButtonWidth(SimulatorStrings.SolveNext));
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.StepForward, SimulatorStrings.SolveNext))
                StepOnce();

            Flow(IconTextButtonWidth(SimulatorStrings.SolveAll));
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.FastForward, SimulatorStrings.SolveAll))
                SolveAll();

            Flow(IconTextButtonWidth(SimulatorStrings.RestartAndSolveUntil));
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Crosshairs, SimulatorStrings.RestartAndSolveUntil))
                ImGui.OpenPopup(UntilPopup);
            DrawUntilPopup(craft);

            if (Widgets.ToggleSwitchLabeled(SimulatorStrings.AssumeNormalConditionOnly, ref _normalOnly))
                _setupDirty = true;

            if (!_normalOnly)
                DrawConditionOdds();

            DrawSuggestion(craft);
        }

        private static void DrawRaphaelGenerate(CraftState craft)
        {
            var config = RaphaelCache.GetRaphConfig(craft, true);
            var key = RaphaelCache.GetOptions(craft, config);
            if (!RaphaelCache.Tasks.ContainsKey(key))
            {
                if (PrimaryButton(SimulatorStrings.GenerateSolution, FontAwesomeIcon.Magic) && RaphaelCache.CLIExists())
                {
                    RaphaelCache.Build(craft, config);
                    _autoRunPending = true;
                }
                return;
            }

            ImGui.AlignTextToFramePadding();
            Muted(SimulatorStrings.GeneratingSolutionPleaseWait);
            ImGui.SameLine();
            if (ImGui.Button(CommonStrings.CancelRaphaelGeneration) && RaphaelCache.Tasks.TryRemove(key, out var task))
                task.Cancellation.Cancel();
        }

        private static void DrawUntilPopup(CraftState craft)
        {
            using var popup = ImRaii.Popup(UntilPopup);
            if (!popup)
                return;

            var graded = craft.CraftCollectible || craft.CraftExpert;
            for (var status = Simulator.CraftStatus.InProgress; status < Simulator.CraftStatus.Count; status++)
            {
                var applies = status switch
                {
                    Simulator.CraftStatus.SucceededQ1 or Simulator.CraftStatus.SucceededQ2 or Simulator.CraftStatus.SucceededQ3 => graded,
                    Simulator.CraftStatus.SucceededSomeQuality or Simulator.CraftStatus.SucceededNoQualityReq => !graded,
                    Simulator.CraftStatus.SucceededMetQualityReq => craft.CraftRequiredQuality > 0,
                    _ => true,
                };
                if (!applies)
                    continue;

                // A run that never finishes is the solver giving up, which is what's being hunted for here
                var label = status == Simulator.CraftStatus.InProgress ? SimulatorStrings.SolverError : StatusLabel(status);
                if (ImGui.MenuItem($"{label}###simUntil{status}"))
                    StartSearch(status);
            }
        }

        /// <summary>The chance of each condition coming up next, adjustable for this recipe.</summary>
        private static void DrawConditionOdds()
        {
            Widgets.ChevronButton("###simOddsToggle", ref _oddsOpen);
            ImGui.SameLine(0, Theme.Px(Theme.Space.Xs));
            ImGui.AlignTextToFramePadding();
            Muted(SimulatorStrings.ConditionOdds);
            if (ImGui.IsItemClicked())
                _oddsOpen = !_oddsOpen;

            if (!_oddsOpen)
                return;

            var odds = _odds ?? _defaultOdds;
            var columns = ImGui.GetContentRegionAvail().X >= Theme.Px(640f) ? 2 : 1;
            using (ImRaii.PushIndent(Theme.Space.Lg))
            {
                using (var table = ImRaii.Table("###simOdds", columns, ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoSavedSettings))
                {
                    if (table)
                    {
                        for (var i = 1; i < odds.Length; i++)
                        {
                            if (odds[i] <= 0f && _defaultOdds[i] <= 0f)
                                continue;

                            var condition = (Condition)i;
                            ImGui.TableNextColumn();
                            var percent = odds[i] * 100f;
                            ImGui.SetNextItemWidth(Theme.Px(170f));
                            if (ImGui.SliderFloat($"###simOdd{i}", ref percent, 0f, 100f, "%.0f%%"))
                            {
                                _odds ??= (float[])_defaultOdds.Clone();
                                _odds[i] = Math.Clamp(percent / 100f, 0f, 1f);
                                _setupDirty = true;
                            }
                            if (ImGui.IsItemHovered())
                            {
                                using (ImRaii.Tooltip())
                                    ImGui.TextUnformatted(string.Format(SimulatorStrings.TransitionProbabilityToX, condition.ToLocalizedString()));
                            }
                            ImGui.SameLine();
                            using (ImRaii.PushColor(ImGuiCol.Text, ConditionColour(condition)))
                                ImGui.TextUnformatted(condition.ToLocalizedString());
                        }
                    }
                }

                using (ImRaii.Disabled(_odds is null))
                {
                    if (ImGui.Button(SimulatorStrings.ResetToDefault))
                    {
                        _odds = null;
                        _setupDirty = true;
                    }
                }
            }
        }

        /// <summary>What the solver would do next from where the craft stands.</summary>
        private static void DrawSuggestion(CraftState craft)
        {
            if (_solver is null || _nextRec.Action == Skills.None || CurrentStatus != Simulator.CraftStatus.InProgress)
                return;

            ImGui.AlignTextToFramePadding();
            Muted($"{SimulatorStrings.NextAction}:");
            ImGui.SameLine();

            var size = ImGui.GetFrameHeight();
            var pos = ImGui.GetCursorScreenPos();
            ImGui.Dummy(new Vector2(size));
            if (ActionIcon(_nextRec.Action, RecipeJob) is { } icon)
                ImGui.GetWindowDrawList().AddImageRounded(icon.Handle, pos, pos + new Vector2(size), Vector2.Zero, Vector2.One, 0xFFFFFFFF, Theme.Px(Theme.Radius.Sm));

            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(_nextRec.Action.NameOfAction());
            if (!string.IsNullOrEmpty(_nextRec.Comment))
            {
                ImGui.SameLine();
                ImGui.AlignTextToFramePadding();
                Muted($"({_nextRec.Comment})");
                if (_nextRec.Explain != null)
                    Widgets.HelpMarker(_nextRec.Explain());
            }
        }

        // ---------------------------------------------------------------- action palette

        private static void DrawPalette(CraftState craft)
        {
            Muted(string.Format(SimulatorStrings.ManualModeNote, Condition.Normal.ToLocalizedString()), true);

            var step = Current!;
            var job = RecipeJob;
            var columns = ImGui.GetContentRegionAvail().X >= Theme.Px(700f) ? 2 : 1;
            using var padding = ImRaii.PushStyle(ImGuiStyleVar.CellPadding, new Vector2(Theme.Px(Theme.Space.Md), Theme.Px(2f)));
            using var table = ImRaii.Table("###simPalette", columns, ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoSavedSettings);
            if (!table)
                return;

            ImGui.TableNextColumn();
            PaletteGroup(CommonStrings.Progress, PaletteProgress, craft, step, job);
            ImGui.TableNextColumn();
            PaletteGroup(RaphaelCacheStrings.Quality, PaletteQuality, craft, step, job);
            ImGui.TableNextColumn();
            PaletteGroup(MacrosStrings.PickerBuffs, PaletteBuffs, craft, step, job);
            ImGui.TableNextColumn();

            // Cosmic Exploration's extra actions, on the missions that grant them
            var other = PaletteOther.AsEnumerable();
            if (craft.MissionHasMaterialMiracle)
                other = other.Append(Skills.MaterialMiracle);
            if (craft.MissionHasSteadyHand)
                other = other.Append(Skills.SteadyHand);
            PaletteGroup(MacrosStrings.PickerOther, other, craft, step, job);
        }

        private static void PaletteGroup(string title, IEnumerable<Skills> actions, CraftState craft, StepState step, Job job)
        {
            Widgets.GroupLabel(title);

            var size = ActionSize;
            var spacing = Theme.Px(6f);
            var available = ImGui.GetContentRegionAvail().X;
            var x = 0f;
            foreach (var action in actions)
            {
                if (x > 0f)
                {
                    if (x + size > available)
                        x = 0f;
                    else
                        ImGui.SameLine(0, spacing);
                }
                x += size + spacing;
                PaletteAction(action, craft, step, job, size);
            }
        }

        private static void PaletteAction(Skills action, CraftState craft, StepState step, Job job, float size)
        {
            var pos = ImGui.GetCursorScreenPos();
            var clicked = ImGui.InvisibleButton($"###simPalette{action}", new Vector2(size));
            var hovered = ImGui.IsItemHovered();
            var usable = CurrentStatus == Simulator.CraftStatus.InProgress && Simulator.CanUseAction(craft, step, action);
            if (hovered && usable)
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            var hoverT = Anim.ForItem(Anim.Hover, hovered && usable);

            var draw = ImGui.GetWindowDrawList();
            var rounding = Theme.Px(Theme.Radius.Sm);
            var max = pos + new Vector2(size);
            if (ActionIcon(action, job) is { } icon)
                draw.AddImageRounded(icon.Handle, pos, max, Vector2.Zero, Vector2.One, Theme.U32(new Vector4(1f, 1f, 1f, usable ? 1f : 0.3f)), rounding);
            else
                draw.AddRectFilled(pos, max, Theme.U32(Theme.SurfaceActive), rounding);
            Widgets.GradientOutline(pos, max, rounding, Theme.Px(2f), hoverT);
            if (Widgets.HasNavFocus())
                Widgets.FocusRing(pos, max, rounding);

            if (hovered)
            {
                if (!P.Config.DisableSimulatorActionTooltips)
                {
                    using (ImRaii.Tooltip())
                    using (ImRaii.TextWrapPos(ImGui.GetFontSize() * 28f))
                    {
                        ImGui.TextUnformatted(string.Format(SimulatorStrings.XXCP, action.NameOfAction(), Simulator.GetCPCost(step, action)));
                        Muted(action.GetSkillDescription());
                        if (!usable && Simulator.CannotUseAction(craft, step, action, out var reason) && reason.Length > 0)
                        {
                            using (ImRaii.PushColor(ImGuiCol.Text, Theme.Danger))
                                ImGui.TextUnformatted(reason);
                        }
                    }
                }

                if (usable && P.Config.SimulatorHoverMode)
                {
                    var (result, next) = Simulator.Execute(craft, step, action, 0f, 1f);
                    if (result != Simulator.ExecuteResult.CantUse)
                        _preview = (action, next);
                }
            }

            if (clicked)
                AddManual(action);
        }

        // ---------------------------------------------------------------- timeline

        /// <summary>The actions taken so far as a row of icons, wrapping to the width available.</summary>
        private static void DrawTimeline(CraftState craft)
        {
            var size = ActionSize;
            var spacing = Theme.Px(6f);
            var strip = Theme.Px(3f);
            var tile = new Vector2(size, size + strip + Theme.Px(2f));
            var available = ImGui.GetContentRegionAvail().X;
            var job = RecipeJob;
            var draw = ImGui.GetWindowDrawList();
            var rounding = Theme.Px(Theme.Radius.Sm);

            var remove = -1;
            var rewind = -1;
            var x = 0f;

            void Place()
            {
                if (x > 0f)
                {
                    if (x + size > available)
                        x = 0f;
                    else
                        ImGui.SameLine(0, spacing);
                }
                x += size + spacing;
            }

            for (var i = 0; i < _steps.Count; i++)
            {
                var step = _steps[i];
                var before = StateBefore(i)!;
                Place();

                var pos = ImGui.GetCursorScreenPos();
                ImGui.InvisibleButton($"###simStep{i}", tile);
                var hovered = ImGui.IsItemHovered();
                if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                if (ImGui.IsItemClicked(ImGuiMouseButton.Left)) remove = i;
                if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) rewind = i;
                var hoverT = Anim.ForItem(Anim.Hover, hovered);

                var max = pos + new Vector2(size);
                if (ActionIcon(step.Action, job) is { } icon)
                    draw.AddImageRounded(icon.Handle, pos, max, Vector2.Zero, Vector2.One, Theme.U32(step.Failed ? new Vector4(1f, 0.45f, 0.45f, 0.75f) : Vector4.One), rounding);
                else
                    draw.AddRectFilled(pos, max, Theme.U32(Theme.SurfaceActive), rounding);

                if (step.Failed)
                    draw.AddRect(pos, max, Theme.U32(Theme.Danger), rounding, ImDrawFlags.None, Theme.Px(2f));
                if (hoverT > 0.01f)
                    draw.AddRect(pos, max, Theme.U32(Theme.Text with { W = 0.6f * hoverT }), rounding, ImDrawFlags.None, Theme.Px(1.5f));

                // The condition the action was used under, when it wasn't Normal
                if (before.Condition != Condition.Normal)
                    draw.AddRectFilled(new Vector2(pos.X, max.Y + Theme.Px(2f)), new Vector2(max.X, max.Y + Theme.Px(2f) + strip), Theme.U32(ConditionColour(before.Condition)), strip / 2f);

                StepNumber(draw, pos, i + 1);

                if (hovered)
                    StepTooltip(craft, i, step, before);
            }

            if (_preview is { } preview)
            {
                Place();
                var pos = ImGui.GetCursorScreenPos();
                ImGui.Dummy(tile);
                var max = pos + new Vector2(size);
                if (ActionIcon(preview.Action, job) is { } icon)
                    draw.AddImageRounded(icon.Handle, pos, max, Vector2.Zero, Vector2.One, Theme.U32(new Vector4(1f, 1f, 1f, 0.55f)), rounding);
                Widgets.GradientOutline(pos, max, rounding, Theme.Px(2f));
                StepNumber(draw, pos, _steps.Count + 1);
            }
            else if (_steps.Count == 0)
            {
                // An empty slot, so the card keeps its shape before the first action
                var pos = ImGui.GetCursorScreenPos();
                ImGui.Dummy(tile);
                draw.AddRect(pos, pos + new Vector2(size), Theme.U32(Theme.BorderStrong), rounding, ImDrawFlags.None, 1f);
            }

            if (remove >= 0)
                RemoveStep(remove);
            else if (rewind >= 0)
                RewindTo(rewind);
        }

        private static void StepNumber(ImDrawListPtr draw, Vector2 pos, int number)
        {
            var text = $"{number}";
            var fontSize = ImGui.GetFontSize() * 0.8f;
            var textSize = ImGui.CalcTextSize(text) * 0.8f;
            var pad = Theme.Px(2f);
            draw.AddRectFilled(pos, pos + textSize + new Vector2(pad * 2f, 0f), Theme.U32(new Vector4(0f, 0f, 0f, 0.7f)), Theme.Px(Theme.Radius.Sm));
            draw.AddText(ImGui.GetFont(), fontSize, pos + new Vector2(pad, 0f), Theme.U32(Theme.Paper), text);
        }

        private static void StepTooltip(CraftState craft, int index, SimStep step, StepState before)
        {
            static string Change(int now, int was) => now == was ? $"{now}" : $"{now} ({now - was:+#;-#})";

            using var tooltip = ImRaii.Tooltip();
            using var wrap = ImRaii.TextWrapPos(ImGui.GetFontSize() * 28f);
            var after = step.State;

            ImGui.TextUnformatted($"{index + 1}. {step.Action.NameOfAction()}");
            if (step.Failed)
            {
                using (ImRaii.PushColor(ImGuiCol.Text, Theme.Danger))
                    ImGui.TextUnformatted(string.Format(SimulatorStrings.XHasFailed, step.Action.NameOfAction()));
            }

            ImGui.Separator();
            ImGui.TextUnformatted($"{CommonStrings.Progress}: {Change(after.Progress, before.Progress)} / {craft.CraftProgress}");
            ImGui.TextUnformatted($"{RaphaelCacheStrings.Quality}: {Change(after.Quality, before.Quality)} / {craft.CraftQualityMax}");
            ImGui.TextUnformatted($"{CommonStrings.Durability2}: {Change(Math.Max(0, after.Durability), before.Durability)} / {craft.CraftDurability}");
            ImGui.TextUnformatted($"{CommonStrings.CP}: {Change(after.RemainingCP, before.RemainingCP)} / {craft.StatCP}");
            ImGui.TextUnformatted(string.Format(SimulatorStrings.ConditionXX, before.Condition.ToLocalizedString(), after.Condition.ToLocalizedString()));

            var events = MacroSimulation.DescribeEvents(craft, before, after, step.Action);
            if (events.Count > 0)
            {
                ImGui.Separator();
                foreach (var e in events)
                {
                    using (ImRaii.PushColor(ImGuiCol.Text, e.Tone switch
                    {
                        MacroSimulation.EventTone.Good => Theme.Success,
                        MacroSimulation.EventTone.Warning => Theme.Warning,
                        _ => Theme.TextMuted,
                    }))
                        ImGui.TextUnformatted(e.Text);
                }
            }

            if (step.Comment.Length > 0)
            {
                ImGui.Separator();
                Muted(step.Comment);
            }

            ImGui.Separator();
            using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextFaint))
                ImGui.TextUnformatted(SimulatorStrings.StepClickHint);
        }

        // ---------------------------------------------------------------- result

        /// <summary>Where the craft stands: the outcome, the four bars, and the buffs still running.</summary>
        private static void DrawResult(CraftState craft)
        {
            var real = Current!;
            var shown = _preview?.State ?? real;
            var status = Simulator.Status(craft, shown);

            Widgets.Badge(StatusLabel(status), StatusColour(status));
            ImGui.SameLine(0, Theme.Px(Theme.Space.Xs));
            Widgets.Badge(shown.Condition.ToLocalizedString(), ConditionColour(shown.Condition));
            if (craft.CraftHQ && !craft.CraftCollectible && craft.CraftQualityMax > 0)
            {
                var hq = Calculations.GetHQChance(Math.Min(shown.Quality * 100.0 / craft.CraftQualityMax, 100.0));
                ImGui.SameLine(0, Theme.Px(Theme.Space.Xs));
                Widgets.Badge(string.Format(SimulatorStrings.HQChanceX, hq), hq >= 100 ? Theme.Success : Theme.TextMuted);
            }
            ImGui.Spacing();

            var columns = ImGui.GetContentRegionAvail().X >= Theme.Px(620f) ? 4 : 2;
            using (ImRaii.PushStyle(ImGuiStyleVar.CellPadding, new Vector2(Theme.Px(Theme.Space.Sm), Theme.Px(2f))))
            using (var table = ImRaii.Table("###simMeters", columns, ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoSavedSettings))
            {
                if (table)
                {
                    ImGui.TableNextColumn();
                    Meter(CommonStrings.Progress, shown.Progress, real.Progress, craft.CraftProgress, Theme.Info, Theme.Info);

                    ImGui.TableNextColumn();
                    Span<int> marks = [craft.CraftRequiredQuality, craft.CraftQualityMin1, craft.CraftQualityMin2, craft.CraftQualityMin3];
                    Meter(string.Format(SimulatorStrings.QualityIQX, shown.IQStacks), shown.Quality, real.Quality, craft.CraftQualityMax, Theme.AccentFrom, Theme.AccentTo, marks);

                    ImGui.TableNextColumn();
                    var durability = shown.Durability * 4 <= craft.CraftDurability ? Theme.Danger : Theme.Success;
                    Meter(CommonStrings.Durability2, Math.Max(0, shown.Durability), Math.Max(0, real.Durability), craft.CraftDurability, durability, durability);

                    ImGui.TableNextColumn();
                    Meter(CommonStrings.CP, shown.RemainingCP, real.RemainingCP, craft.StatCP, Theme.AccentPresets[3], Theme.AccentPresets[3]);
                }
            }

            DrawBuffs(craft, shown);
        }

        /// <summary>
        ///     A labelled value over a thin bar. While an action is being previewed, the change it would
        ///     make is shown beside the value. Marks are thresholds drawn as ticks on the bar.
        /// </summary>
        private static void Meter(string label, int value, int current, int max, Vector4 from, Vector4 to, ReadOnlySpan<int> marks = default)
        {
            Muted(label);

            var text = $"{value} / {max}";
            var delta = value != current ? $"{value - current:+#;-#}  " : "";
            var textWidth = ImGui.CalcTextSize(delta + text).X;
            ImGui.SameLine();
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, ImGui.GetContentRegionAvail().X - textWidth));
            if (delta.Length > 0)
            {
                using (ImRaii.PushColor(ImGuiCol.Text, Theme.Accent))
                    ImGui.TextUnformatted(delta);
                ImGui.SameLine(0, 0);
            }
            ImGui.TextUnformatted(text);

            var pos = ImGui.GetCursorScreenPos();
            var size = new Vector2(ImGui.GetContentRegionAvail().X, Theme.Px(6f));
            var draw = ImGui.GetWindowDrawList();
            FillBar(draw, pos, size, max <= 0 ? 0f : value / (float)max, from, to);

            foreach (var mark in marks)
            {
                if (mark <= 0 || mark >= max)
                    continue;
                var markX = pos.X + size.X * mark / max;
                draw.AddLine(new Vector2(markX, pos.Y - Theme.Px(2f)), new Vector2(markX, pos.Y + size.Y + Theme.Px(2f)),
                    Theme.U32(value >= mark ? Theme.Text : Theme.TextMuted), 1f);
            }

            ImGui.Dummy(size);
        }

        private static readonly List<(string Text, Vector4 Colour)> BuffBadges = new();

        private static void CollectBuffs(CraftState craft, StepState step)
        {
            BuffBadges.Clear();
            void Timed(ushort buff, int left, Vector4 colour)
            {
                if (left > 0)
                    BuffBadges.Add(($"{buff.NameOfBuff()} {left}", colour));
            }
            void Active(ushort buff, bool on, Vector4 colour)
            {
                if (on)
                    BuffBadges.Add((buff.NameOfBuff(), colour));
            }

            Timed(Buffs.MuscleMemory, step.MuscleMemoryLeft, Theme.Info);
            Timed(Buffs.Veneration, step.VenerationLeft, Theme.Info);
            Timed(Buffs.FinalAppraisal, step.FinalAppraisalLeft, Theme.Info);
            Timed(Buffs.Innovation, step.InnovationLeft, Theme.Accent);
            Timed(Buffs.GreatStrides, step.GreatStridesLeft, Theme.Accent);
            Timed(Buffs.Expedience, step.ExpedienceLeft, Theme.Accent);
            Timed(Buffs.WasteNot, step.WasteNotLeft, Theme.Success);
            Timed(Buffs.Manipulation, step.ManipulationLeft, Theme.Success);
            Timed(Buffs.SteadyHand, step.SteadyHandLeft, Theme.Warning);
            Active(Buffs.TrainedPerfection, step.TrainedPerfectionActive, Theme.Success);
            Active(Buffs.HeartAndSoul, step.HeartAndSoulActive, Theme.Warning);
            Active(Buffs.MaterialMiracle, step.MaterialMiracleActive, Theme.Warning);
            if (craft.Specialist && step.CarefulObservationLeft > 0)
                BuffBadges.Add(($"{Skills.CarefulObservation.NameOfAction()} ×{step.CarefulObservationLeft}", Theme.TextMuted));
        }

        private static void DrawBuffs(CraftState craft, StepState step)
        {
            CollectBuffs(craft, step);
            if (BuffBadges.Count == 0)
                return;

            ImGui.Spacing();
            var first = true;
            foreach (var (text, colour) in BuffBadges)
            {
                if (!first)
                    Flow(Widgets.BadgeWidth(text), Theme.Px(Theme.Space.Xs));
                first = false;
                Widgets.Badge(text, colour);
            }
        }

        // ---------------------------------------------------------------- export

        /// <summary>
        ///     A sequence is worth saving as a macro when it doesn't lean on lucky conditions: one built by
        ///     hand, or a solver run made with only the Normal condition. A macro's own run is the macro already.
        /// </summary>
        private static bool CanExport =>
            _steps.Count > 0
            && (_steps.All(s => s.Manual) || _normalOnly)
            && !(_pure && _solver is MacroSolver);

        private static void DrawExport()
        {
            if (_steps.Count == 0 || (_pure && _solver is MacroSolver))
                return;

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();

            var canExport = CanExport;
            var buttonWidth = ImGuiHelpers.GetButtonSize(SimulatorStrings.ExportAsMacro).X;
            ImGui.AlignTextToFramePadding();
            Muted(CommonStrings.MacroName);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(MathF.Max(Theme.Px(120f), ImGui.GetContentRegionAvail().X - buttonWidth - ImGui.GetStyle().ItemSpacing.X));
            ImGui.InputText("###simMacroName", ref _macroName, 300);
            ImGui.SameLine();
            using (ImRaii.Disabled(!canExport))
            {
                if (ImGui.Button(SimulatorStrings.ExportAsMacro))
                    Export();
            }

            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            {
                using (ImRaii.Tooltip())
                using (ImRaii.TextWrapPos(ImGui.GetFontSize() * 28f))
                    ImGui.TextUnformatted(canExport ? SimulatorStrings.ThisWillAlsoAutomaticallyAssignTheMacro : string.Format(SimulatorStrings.ExportNeedsNormal, SimulatorStrings.AssumeNormalConditionOnly));
            }
        }

        private static void Export()
        {
            if (_recipe is not { } recipe)
                return;

            if (string.IsNullOrWhiteSpace(_macroName))
            {
                Notify.Error(SimulatorStrings.PleaseProvideANameForTheMacro);
                return;
            }

            var macro = new MacroSolverSettings.Macro { Name = _macroName };
            foreach (var step in _steps)
                macro.Steps.Add(new MacroSolverSettings.MacroStep { Action = step.Action });
            P.Config.MacroSolverConfig.AddNewMacro(macro);

            var config = P.Config.RecipeConfigs.GetValueOrDefault(recipe.RowId) ?? new RecipeConfig();
            config.SolverType = typeof(MacroSolverDefinition).FullName!;
            config.SolverFlavour = macro.ID;
            P.Config.RecipeConfigs[recipe.RowId] = config;
            P.Config.Save();
        }

        // ---------------------------------------------------------------- step log

        /// <summary>Every step in full: what was used, under which condition, and the state it left.</summary>
        private static void DrawStepLog()
        {
            using var log = Widgets.CollapsibleCard("simStepLog", FontAwesomeIcon.ListOl, SimulatorStrings.StepLog);
            if (!log.Open || _craft is not { } craft)
                return;

            static string Change(int now, int was) => now == was ? $"{now}" : $"{now} ({now - was:+#;-#})";

            var job = RecipeJob;
            using var table = ImRaii.Table("###simStepLogTable", 8, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoSavedSettings);
            if (!table)
                return;

            ImGui.TableSetupColumn("#", ImGuiTableColumnFlags.WidthFixed, Theme.Px(26f));
            ImGui.TableSetupColumn(SimulatorStrings.Action, ImGuiTableColumnFlags.WidthStretch, 2.2f);
            ImGui.TableSetupColumn(AddonExtensions.ConditionString, ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableSetupColumn(CommonStrings.Progress, ImGuiTableColumnFlags.WidthStretch, 1.2f);
            ImGui.TableSetupColumn(RaphaelCacheStrings.Quality, ImGuiTableColumnFlags.WidthStretch, 1.2f);
            ImGui.TableSetupColumn(CommonStrings.Durability2, ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableSetupColumn(CommonStrings.CP, ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableSetupColumn(SimulatorStrings.Note, ImGuiTableColumnFlags.WidthStretch, 3f);
            ImGui.TableHeadersRow();

            var iconSize = ImGui.GetTextLineHeight();
            for (var i = 0; i < _steps.Count; i++)
            {
                var step = _steps[i];
                var before = StateBefore(i)!;
                var after = step.State;

                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                Muted($"{i + 1}");

                ImGui.TableNextColumn();
                var pos = ImGui.GetCursorScreenPos();
                ImGui.Dummy(new Vector2(iconSize));
                if (ActionIcon(step.Action, job) is { } icon)
                    ImGui.GetWindowDrawList().AddImageRounded(icon.Handle, pos, pos + new Vector2(iconSize), Vector2.Zero, Vector2.One, 0xFFFFFFFF, Theme.Px(2f));
                ImGui.SameLine(0, Theme.Px(Theme.Space.Xs));
                using (ImRaii.PushColor(ImGuiCol.Text, Theme.Danger, step.Failed))
                    ImGui.TextUnformatted(step.Action.NameOfAction());

                ImGui.TableNextColumn();
                using (ImRaii.PushColor(ImGuiCol.Text, ConditionColour(before.Condition)))
                    ImGui.TextUnformatted(before.Condition.ToLocalizedString());

                ImGui.TableNextColumn();
                ImGui.TextUnformatted(Change(after.Progress, before.Progress));
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(Change(after.Quality, before.Quality));
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(Change(Math.Max(0, after.Durability), before.Durability));
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(Change(after.RemainingCP, before.RemainingCP));

                ImGui.TableNextColumn();
                CollectBuffs(craft, after);
                var note = string.Join(", ", BuffBadges.Select(b => b.Text));
                if (step.Comment.Length > 0)
                    note = note.Length > 0 ? $"{step.Comment} · {note}" : step.Comment;
                using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted))
                    ImGui.TextWrapped(note);
            }
        }

        // ---------------------------------------------------------------- mass simulation

        /// <summary>The solver run many times over, and how often each outcome came up.</summary>
        private static void DrawMassCard()
        {
            if (_solverDesc is null || _craft is null)
                return;

            using var card = Widgets.Card("simMass");
            Header(FontAwesomeIcon.ChartBar, SimulatorStrings.MassSimulation, SimulatorStrings.MassSimulationHelp);

            ImGui.AlignTextToFramePadding();
            Muted(SimulatorStrings.NumIterations);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(Theme.Px(170f));
            using (ImRaii.Disabled(MassRunning))
            {
                ImGui.InputInt("###simMassIterations", ref _massIterations, 10000, 100000);
                _massIterations = Math.Clamp(_massIterations, 100, 10_000_000);
            }

            ImGui.SameLine();
            if (MassRunning)
            {
                if (ImGui.Button(SimulatorStrings.StopRunning))
                    StopMass();

                var done = Math.Min(_massDone, _massTotal);
                ImGui.SameLine();
                ImGui.AlignTextToFramePadding();
                Muted(string.Format(SimulatorStrings.XOfXRuns, done.ToString("N0"), _massTotal.ToString("N0")));
                ThinBar(_massTotal > 0 ? done / (float)_massTotal : 0f, Theme.AccentFrom, Theme.AccentTo);
            }
            else
            {
                using (ImRaii.Disabled(!SolverReady))
                {
                    if (PrimaryButton(SimulatorStrings.Run, FontAwesomeIcon.Play))
                        StartMass();
                }
            }

            if (_mass is not { Runs: > 0 } mass || mass.Craft is not { } craft)
                return;

            ImGui.Spacing();
            Muted($"{mass.Solver}  ·  {string.Format(SimulatorStrings.XOfXRuns, mass.Runs.ToString("N0"), _massTotal.ToString("N0"))}");
            if (mass.SetupKey != _solverKey)
            {
                using (ImRaii.PushColor(ImGuiCol.Text, Theme.Warning))
                    ImGui.TextWrapped(SimulatorStrings.SetupChangedSinceRun);
            }
            ImGui.Spacing();

            using (ImRaii.PushStyle(ImGuiStyleVar.CellPadding, new Vector2(Theme.Px(Theme.Space.Sm), Theme.Px(3f))))
            using (var table = ImRaii.Table("###simMassOutcomes", 3, ImGuiTableFlags.NoSavedSettings))
            {
                if (table)
                {
                    ImGui.TableSetupColumn("###outcome", ImGuiTableColumnFlags.WidthFixed);
                    ImGui.TableSetupColumn("###share", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("###count", ImGuiTableColumnFlags.WidthFixed);

                    for (var status = Simulator.CraftStatus.InProgress; status < Simulator.CraftStatus.Count; status++)
                    {
                        var count = mass.Outcomes[(int)status];
                        if (count == 0)
                            continue;

                        // A run still in progress at the end is one the solver gave up on
                        var failed = status is Simulator.CraftStatus.InProgress or Simulator.CraftStatus.FailedDurability or Simulator.CraftStatus.FailedMinQuality;
                        var colour = failed ? Theme.Danger : StatusColour(status);
                        var share = count / (float)mass.Runs;

                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(status == Simulator.CraftStatus.InProgress ? SimulatorStrings.SolverError : StatusLabel(status));

                        ImGui.TableNextColumn();
                        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (ImGui.GetTextLineHeight() - Theme.Px(6f)) / 2f);
                        ThinBar(share, colour, colour);

                        ImGui.TableNextColumn();
                        var text = $"{count:N0} ({share * 100f:f2}%)";
                        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize(text).X));
                        ImGui.TextUnformatted(text);
                    }
                }
            }

            ImGui.Spacing();
            if (craft.CraftCollectible)
            {
                // What the hand-ins pay out: one step up for every distinct threshold reached
                var yieldQ1 = 1;
                var yieldQ2 = yieldQ1 + (craft.CraftQualityMin2 > craft.CraftQualityMin1 ? 1 : 0);
                var yieldQ3 = yieldQ2 + (craft.CraftQualityMin3 > craft.CraftQualityMin2 ? 1 : 0);
                var total = mass.Outcomes[(int)Simulator.CraftStatus.SucceededQ1] * yieldQ1
                            + mass.Outcomes[(int)Simulator.CraftStatus.SucceededQ2] * yieldQ2
                            + mass.Outcomes[(int)Simulator.CraftStatus.SucceededQ3] * yieldQ3;
                ImGui.TextUnformatted(string.Format(SimulatorStrings.AverageYieldX, (double)total / mass.Runs));
            }

            ImGui.TextUnformatted(string.Format(SimulatorStrings.AverageQualityX, Math.Round(mass.QualityPercentSum / mass.Runs, 1)));
            Muted(string.Format(SimulatorStrings.QualityRangeXX, Math.Round(mass.MinQuality, 1), Math.Round(mass.MaxQuality, 1)));
            if (craft.CraftHQ && !craft.CraftCollectible)
                ImGui.TextUnformatted(string.Format(SimulatorStrings.AverageHQChanceX, Math.Round(mass.HqChanceSum / mass.Runs, 1)));
            Muted(string.Format(SimulatorStrings.AverageStepsX, Math.Round((double)mass.Steps / mass.Runs, 1)));
        }

        /// <summary>A thin rounded bar across the available width, filled to the given fraction.</summary>
        private static void ThinBar(float fill, Vector4 from, Vector4 to)
        {
            var pos = ImGui.GetCursorScreenPos();
            var size = new Vector2(ImGui.GetContentRegionAvail().X, Theme.Px(6f));
            FillBar(ImGui.GetWindowDrawList(), pos, size, fill, from, to);
            ImGui.Dummy(size);
        }

        /// <summary>A rounded track with a gradient fill from the left.</summary>
        private static void FillBar(ImDrawListPtr draw, Vector2 pos, Vector2 size, float fill, Vector4 from, Vector4 to)
        {
            draw.AddRectFilled(pos, pos + size, Theme.U32(Theme.Input), size.Y / 2f);

            fill = Math.Clamp(fill, 0f, 1f);
            if (fill <= 0f || size.X <= size.Y)
                return;

            // Drawn full width and clipped to the filled part, so the gradient doesn't squash as it grows
            draw.PushClipRect(pos, pos + new Vector2(MathF.Max(size.Y / 2f, size.X * fill), size.Y), true);
            draw.AddRectFilled(pos, pos + size, Theme.U32(to), size.Y / 2f);
            draw.AddRectFilledMultiColor(pos + new Vector2(size.Y / 2f, 0), pos + size - new Vector2(size.Y / 2f, 0),
                Theme.U32(from), Theme.U32(to), Theme.U32(to), Theme.U32(from));
            draw.AddRectFilled(pos, pos + new Vector2(size.Y, size.Y), Theme.U32(from), size.Y / 2f);
            draw.PopClipRect();
        }
    }
}
