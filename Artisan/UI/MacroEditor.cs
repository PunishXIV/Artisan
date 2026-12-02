using Artisan.CraftingLogic;
using Artisan.CraftingLogic.Solvers;
using Artisan.GameInterop;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using ECommons.ImGuiMethods;
using ECommons.Logging;
using Dalamud.Bindings.ImGui;
using Newtonsoft.Json;
using System;
using System.Linq;
using System.Numerics;

namespace Artisan.UI
{
    internal partial class MacroEditor : Window
    {
        private MacroSolverSettings.Macro SelectedMacro;
        private bool renameMode = false;
        private string renameMacro = "";
        private int selectedStepIndex = -1;
        private bool Raweditor = false;
        private static string _rawMacro = string.Empty;
        private bool raphael_cache = false;

        public MacroEditor(MacroSolverSettings.Macro macro, bool raphael_cache = false) : base($"Macro Editor###{macro.ID}", ImGuiWindowFlags.None)
        {
            this.raphael_cache = raphael_cache;
            SelectedMacro = macro;
            selectedStepIndex = macro.Steps.Count - 1;
            this.IsOpen = true;
            P.ws.AddWindow(this);
            // Wide enough for the step list and the selected-step card to sit side by side (they stack below about 632)
            this.Size = new Vector2(840, 700);
            this.SizeCondition = ImGuiCond.Appearing;
            ShowCloseButton = true;

            Crafting.CraftStarted += OnCraftStarted;
        }

        public override void PreDraw() => Theme.PushForWindow();

        public override void PostDraw() => Theme.PopForWindow();

        public override void OnClose()
        {
            Crafting.CraftStarted -= OnCraftStarted;
            base.OnClose();
            P.ws.RemoveWindow(this);
        }

        private bool focusRename;

        public override void Draw()
        {
            try
            {
                if (SelectedMacro.ID == 0)
                {
                    selectedStepIndex = -1;
                    return;
                }

                Theme.TitleBarAccent();
                UpdateSimulation();

                DrawHeaderCard();
                DrawOptionsCard();

                if (Raweditor)
                    DrawRawEditor();
                else
                    DrawStepEditor();

                // Drawn at window level: a popup only opens from the window that asked for it, and the
                // buttons that ask for this one live inside cards
                DrawPicker();
            }
            catch { }
        }

        private static void Muted(string text)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
            ImGui.TextUnformatted(text);
            ImGui.PopStyleColor();
        }

        /// <summary>A heading at the top of a table cell, on the same baseline in every cell of the row.</summary>
        private static void CellHeading(string text)
        {
            ImGui.AlignTextToFramePadding();
            Muted(text);
        }

        /// <summary>A red-tinted button for destructive actions.</summary>
        private static bool DangerButton(string label)
        {
            using var c1 = ImRaii.PushColor(ImGuiCol.Button, Theme.Danger with { W = 0.16f });
            using var c2 = ImRaii.PushColor(ImGuiCol.ButtonHovered, Theme.Danger with { W = 0.30f });
            using var c3 = ImRaii.PushColor(ImGuiCol.ButtonActive, Theme.Danger with { W = 0.42f });
            using var c4 = ImRaii.PushColor(ImGuiCol.Border, Theme.Danger with { W = 0.45f });
            using var c5 = ImRaii.PushColor(ImGuiCol.Text, Theme.Danger);
            return ImGui.Button(label);
        }

        /// <summary>Name (with rename), step and CP badges, estimated length, and the macro-wide buttons.</summary>
        private void DrawHeaderCard()
        {
            using var card = Widgets.Card("macroEditorHeader", Theme.Space.Lg);

            if (!renameMode)
            {
                using (ImRaii.PushFont(UiBuilder.IconFont))
                using (ImRaii.PushColor(ImGuiCol.Text, Theme.Accent))
                {
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted(FontAwesomeIcon.ListOl.ToIconString());
                }
                ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(SelectedMacro.Name ?? string.Empty);
                ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
                if (ImGuiComponents.IconButton(FontAwesomeIcon.Pen))
                {
                    renameMode = true;
                    focusRename = true;
                }
            }
            else
            {
                renameMacro = SelectedMacro.Name!;
                if (focusRename)
                {
                    ImGui.SetKeyboardFocusHere();
                    focusRename = false;
                }
                ImGui.SetNextItemWidth(MathF.Min(Theme.Px(320f), ImGui.GetContentRegionAvail().X));
                if (ImGui.InputText("###renameMacro", ref renameMacro, 64, ImGuiInputTextFlags.EnterReturnsTrue))
                {
                    SelectedMacro.Name = renameMacro;
                    P.Config.Save();

                    renameMode = false;
                    renameMacro = String.Empty;
                }
            }

            // Steps, CP cost and how long it takes to run
            var steps = SelectedMacro.Steps.Count;
            Widgets.Badge(string.Format(steps == 1 ? MacrosStrings.XStep : MacrosStrings.XSteps, steps), Theme.Info);
            ImGui.SameLine(0, Theme.Px(Theme.Space.Xs));
            Widgets.Badge($"{MacroUI.GetCPCost(SelectedMacro)} {CommonStrings.CP}");

            ImGui.Spacing();
            Muted(MacrosStrings.EstimatedMacroLength);
            ImGui.TextUnformatted(string.Format(MacrosStrings.ArtisanXSeconds, MacroUI.GetMacroLength(SelectedMacro)));
            ImGui.SameLine(0, Theme.Px(Theme.Space.Lg));
            ImGui.TextUnformatted(string.Format(MacrosStrings.NormalMacroXSeconds, MacroUI.GetTeamcraftMacroLength(SelectedMacro)));

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();

            if (ImGui.Button(MacrosStrings.RawEditor))
            {
                _rawMacro = string.Join("\r\n", SelectedMacro.Steps.Select(x => $"{x.Action.NameOfAction()}"));
                Raweditor = !Raweditor;
            }

            ImGui.SameLine();
            if (ImGui.Button(MacrosStrings.ExportMacro + "###ExportButton"))
            {
                ImGui.SetClipboardText(JsonConvert.SerializeObject(SelectedMacro));
                Notify.Success(MacrosStrings.MacroCopiedToClipboard);
            }

            // Delete sits apart on the right when there is room for it
            ImGui.SameLine();
            var deleteWidth = ImGuiHelpers.GetButtonSize(MacrosStrings.DeleteMacroHoldCtrl).X;
            var rightEdge = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;
            if (ImGui.GetContentRegionAvail().X >= deleteWidth)
                ImGui.SetCursorPosX(rightEdge - deleteWidth);
            else
                ImGui.NewLine();

            if (DangerButton(MacrosStrings.DeleteMacroHoldCtrl) && ImGui.GetIO().KeyCtrl)
            {
                if (raphael_cache)
                {
                    var copy = RaphaelCache.CurrentCache.Where(kv => kv.Value == SelectedMacro);
                    //really should be just one but is it for sure??
                    foreach (var kv in copy)
                    {
                        RaphaelCache.CurrentCache.TryRemove(kv);
                    }
                }
                else
                {
                    P.Config.MacroSolverConfig.Macros.Remove(SelectedMacro);
                    foreach (var e in P.Config.RecipeConfigs)
                        if (e.Value.SolverType == typeof(MacroSolverDefinition).FullName && e.Value.SolverFlavour == SelectedMacro.ID)
                            P.Config.RecipeConfigs.Remove(e.Key); // TODO: do we want to preserve other configs?..
                }
                P.Config.Save();
                SelectedMacro = new();
                selectedStepIndex = -1;

                this.IsOpen = false;
            }
        }

        /// <summary>The macro-wide switches and stat requirements.</summary>
        private void DrawOptionsCard()
        {
            using var card = Widgets.Card("macroEditorOptions");
            Widgets.SectionHeader(FontAwesomeIcon.SlidersH, CommonStrings.Settings);

            var columns = Math.Clamp((int)(ImGui.GetContentRegionAvail().X / Theme.Px(280f)), 1, 2);
            using (var table = ImRaii.Table("###macroToggles", columns, ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoSavedSettings))
            {
                if (table)
                {
                    ImGui.TableNextColumn();
                    if (Widgets.ToggleSwitchLabeled(MacrosStrings.SkipQualityActionsIfAt100, ref SelectedMacro.Options.SkipQualityIfMet))
                        P.Config.Save();
                    ImGuiComponents.HelpMarker(MacrosStrings.OnceYoureAt100QualityTheMacro);

                    ImGui.TableNextColumn();
                    if (Widgets.ToggleSwitchLabeled(MacrosStrings.SkipObservesIfNotPoor, ref SelectedMacro.Options.SkipObservesIfNotPoor))
                        P.Config.Save();

                    ImGui.TableNextColumn();
                    if (Widgets.ToggleSwitchLabeled(MacrosStrings.UpgradeQualityActions, ref SelectedMacro.Options.UpgradeQualityActions))
                        P.Config.Save();
                    ImGuiComponents.HelpMarker(MacrosStrings.IfYouGetAGoodOrExcellent);

                    ImGui.TableNextColumn();
                    if (Widgets.ToggleSwitchLabeled(MacrosStrings.UpgradeProgressActions, ref SelectedMacro.Options.UpgradeProgressActions))
                        P.Config.Save();
                    ImGuiComponents.HelpMarker(MacrosStrings.IfYouGetAGoodOrExcellent2);
                }
            }

            ImGui.Spacing();
            var statColumns = Math.Clamp((int)(ImGui.GetContentRegionAvail().X / Theme.Px(180f)), 1, 3);
            using (var table = ImRaii.Table("###macroStats", statColumns, ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoSavedSettings))
            {
                if (table)
                {
                    ImGui.TableNextColumn();
                    CellHeading(MacrosStrings.MinimumCraftsmanship);
                    ImGuiComponents.HelpMarker(MacrosStrings.ArtisanWillNotStartCraftingIfYou);
                    ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                    if (ImGui.InputInt("###macroMinCraftsmanship", ref SelectedMacro.Options.MinCraftsmanship))
                        P.Config.Save();

                    ImGui.TableNextColumn();
                    CellHeading(MacrosStrings.MinimumControl);
                    ImGuiComponents.HelpMarker(MacrosStrings.ArtisanWillNotStartCraftingIfYou2);
                    ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                    if (ImGui.InputInt("###macroMinControl", ref SelectedMacro.Options.MinControl))
                        P.Config.Save();

                    ImGui.TableNextColumn();
                    CellHeading(MacrosStrings.MinimumCP);
                    ImGuiComponents.HelpMarker(MacrosStrings.ArtisanWillNotStartCraftingIfYou3);
                    ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                    if (ImGui.InputInt("###macroMinCP", ref SelectedMacro.Options.MinCP))
                        P.Config.Save();
                }
            }
        }

        private void DrawRawEditor()
        {
            using var card = Widgets.Card("macroEditorRaw");
            Widgets.SectionHeader(FontAwesomeIcon.Code, MacrosStrings.RawEditor);

            Muted(MacrosStrings.MacroActionsLinePerAction);
            ImGuiComponents.HelpMarker(MacrosStrings.YouCanEitherCopyPasteMacrosDirectly);
            ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextFaint);
            ImGui.TextWrapped(MacrosStrings.RawKeepsSettings);
            ImGui.PopStyleColor();

            var height = MathF.Max(Theme.Px(220f), ImGui.GetContentRegionAvail().Y - ImGui.GetFrameHeightWithSpacing() - Theme.Px(Theme.Space.Xl));
            ImGui.InputTextMultiline("###MacroEditor", ref _rawMacro, 10000000, new Vector2(ImGui.GetContentRegionAvail().X, height));

            void Apply()
            {
                var parsed = MacroUI.ParseMacro(_rawMacro);
                if (parsed.Count > 0 && !SelectedMacro.Steps.Select(x => x.Action).SequenceEqual(parsed.Select(x => x.Action)))
                {
                    // Parsing gives brand new steps; carry skip conditions and the like over from the old ones
                    var steps = MacroSimulation.KeepSettings(SelectedMacro.Steps, parsed);
                    selectedStepIndex = steps.Count - 1;
                    SelectedMacro.Steps = steps;
                    P.Config.Save();
                    DuoLog.Information(MacrosStrings.MacroUpdated);
                }
            }

            if (ImGui.Button(MacrosStrings.Save))
                Apply();
            ImGui.SameLine();
            if (ImGui.Button(MacrosStrings.SaveAndClose))
            {
                Apply();
                Raweditor = !Raweditor;
            }
            ImGui.SameLine();
            if (ImGui.Button(CommonStrings.Close))
                Raweditor = !Raweditor;
        }

        private void DrawStepDetail(MacroSolverSettings.MacroStep step)
        {
            using var card = Widgets.Card("macroEditorDetail");

            // Title, with previous / next on the right
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(string.Format(MacrosStrings.SelectedActionX, ActionName(step.Action)));

            var arrowWidth = ImGui.GetFrameHeight();
            var gap = Theme.Px(Theme.Space.Xs);
            ImGui.SameLine();
            var arrowsLeft = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - arrowWidth * 2f - gap;
            if (arrowsLeft > ImGui.GetCursorPosX())
                ImGui.SetCursorPosX(arrowsLeft);
            else
                ImGui.NewLine();

            using (ImRaii.Disabled(selectedStepIndex <= 0))
            {
                if (ImGuiComponents.IconButton("###stepPrev", FontAwesomeIcon.ArrowLeft))
                    selectedStepIndex--;
            }
            ImGui.SameLine(0, gap);
            using (ImRaii.Disabled(selectedStepIndex >= SelectedMacro.Steps.Count - 1))
            {
                if (ImGuiComponents.IconButton("###stepNext", FontAwesomeIcon.ArrowRight))
                    selectedStepIndex++;
            }
            ImGui.Separator();
            ImGui.Spacing();

            Muted(MacrosStrings.ReplaceAction);
            if (ActionField("###ReplaceAction", step.Action))
            {
                OpenPicker(picked =>
                {
                    step.Action = picked;
                    P.Config.Save();
                });
            }

            ImGui.Spacing();
            if (Widgets.ToggleSwitchLabeled(MacrosStrings.SkipUpgradesForThisAction, ref step.ExcludeFromUpgrade))
                P.Config.Save();

            // Conditions on which this step is skipped, as chips that wrap to the width
            ImGui.Spacing();
            Muted(MacrosStrings.SkipOnTheseConditions);
            using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(Theme.Px(Theme.Space.Xs))))
            {
                var right = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;
                var first = true;
                void Condition(string label, ref bool value)
                {
                    if (!first)
                    {
                        ImGui.SameLine(0, Theme.Px(Theme.Space.Xs));
                        if (ImGui.GetCursorPosX() + ImGui.CalcTextSize(label).X + Theme.Px(Theme.Space.Md) * 2f > right)
                            ImGui.NewLine();
                    }
                    first = false;

                    if (Widgets.Chip($"###exclude{label}", label, value))
                    {
                        value = !value;
                        P.Config.Save();
                    }
                }

                Condition(MacrosStrings.Normal, ref step.ExcludeNormal);
                Condition(MacrosStrings.Poor, ref step.ExcludePoor);
                Condition(MacrosStrings.Good, ref step.ExcludeGood);
                Condition(MacrosStrings.Excellent, ref step.ExcludeExcellent);
                Condition(MacrosStrings.Centered, ref step.ExcludeCentered);
                Condition(MacrosStrings.Sturdy, ref step.ExcludeSturdy);
                Condition(MacrosStrings.Pliant, ref step.ExcludePliant);
                Condition(MacrosStrings.Malleable, ref step.ExcludeMalleable);
                Condition(MacrosStrings.Primed, ref step.ExcludePrimed);
                Condition(MacrosStrings.GoodOmen, ref step.ExcludeGoodOmen);
                Condition(MacrosStrings.Robust, ref step.ExcludeRobust);
            }

            if (step.HasExcludeCondition)
            {
                ImGui.Spacing();
                Muted(MacrosStrings.ExcludeOptions);
                if (Widgets.ToggleSwitchLabeled(MacrosStrings.InsteadOfSkippingReplaceWith, ref step.ReplaceOnExclude))
                    P.Config.Save();

                if (step.ReplaceOnExclude)
                {
                    if (ActionField("###Select Replacement", step.ReplacementAction))
                    {
                        OpenPicker(picked =>
                        {
                            step.ReplacementAction = picked;
                            P.Config.Save();
                        });
                    }
                }
            }

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();

            // Move up / down, with delete apart on the right
            ImGui.AlignTextToFramePadding();
            Muted(MacrosStrings.ReOrderAction);
            ImGui.SameLine();
            using (ImRaii.Disabled(selectedStepIndex <= 0))
            {
                if (ImGuiComponents.IconButton("###stepUp", FontAwesomeIcon.ArrowUp))
                {
                    SelectedMacro.Steps.Reverse(selectedStepIndex - 1, 2);
                    selectedStepIndex--;
                    P.Config.Save();
                }
            }
            ImGui.SameLine(0, gap);
            using (ImRaii.Disabled(selectedStepIndex >= SelectedMacro.Steps.Count - 1))
            {
                if (ImGuiComponents.IconButton("###stepDown", FontAwesomeIcon.ArrowDown))
                {
                    SelectedMacro.Steps.Reverse(selectedStepIndex, 2);
                    selectedStepIndex++;
                    P.Config.Save();
                }
            }

            ImGui.SameLine();
            var deleteWidth = ImGuiHelpers.GetButtonSize(MacrosStrings.DeleteActionHoldCtrl).X;
            if (ImGui.GetContentRegionAvail().X >= deleteWidth)
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - deleteWidth);
            else
                ImGui.NewLine();

            if (DangerButton(MacrosStrings.DeleteActionHoldCtrl) && ImGui.GetIO().KeyCtrl)
            {
                SelectedMacro.Steps.RemoveAt(selectedStepIndex);
                P.Config.Save();
                if (selectedStepIndex == SelectedMacro.Steps.Count)
                    selectedStepIndex--;
            }
        }

        private void OnCraftStarted(Lumina.Excel.Sheets.Recipe recipe, CraftState craft, StepState initialStep, bool trial) => IsOpen = false;
    }
}
