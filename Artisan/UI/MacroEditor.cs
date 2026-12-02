using Artisan.CraftingLogic;
using Artisan.CraftingLogic.Solvers;
using Artisan.GameInterop;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using Dalamud.Interface;
using Dalamud.Interface.Components;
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
    internal class MacroEditor : Window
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
            this.Size = new Vector2(600, 600);
            this.SizeCondition = ImGuiCond.Appearing;
            ShowCloseButton = true;

            Crafting.CraftStarted += OnCraftStarted;
        }

        public override void PreDraw()
        {
            if (!P.Config.DisableTheme)
            {
                P.Style.Push();
                P.StylePushed = true;
            }

        }

        public override void PostDraw()
        {
            if (P.StylePushed)
            {
                P.Style.Pop();
                P.StylePushed = false;
            }
        }

        public override void OnClose()
        {
            Crafting.CraftStarted -= OnCraftStarted;
            base.OnClose();
            P.ws.RemoveWindow(this);
        }

        public override void Draw()
        {
            try
            {
                if (SelectedMacro.ID != 0)
                {
                    if (!renameMode)
                    {
                        ImGui.TextUnformatted(string.Format(MacrosStrings.SelectedMacroX, SelectedMacro.Name));
                        ImGui.SameLine();
                        if (ImGuiComponents.IconButton(FontAwesomeIcon.Pen))
                        {
                            renameMode = true;
                        }
                    }
                    else
                    {
                        renameMacro = SelectedMacro.Name!;
                        if (ImGui.InputText("", ref renameMacro, 64, ImGuiInputTextFlags.EnterReturnsTrue))
                        {
                            SelectedMacro.Name = renameMacro;
                            P.Config.Save();

                            renameMode = false;
                            renameMacro = String.Empty;
                        }
                    }
                    if (ImGui.Button(MacrosStrings.DeleteMacroHoldCtrl) && ImGui.GetIO().KeyCtrl)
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
                    ImGui.SameLine();
                    if (ImGui.Button(MacrosStrings.RawEditor))
                    {
                        _rawMacro = string.Join("\r\n", SelectedMacro.Steps.Select(x => $"{x.Action.NameOfAction()}"));
                        Raweditor = !Raweditor;
                    }

                    ImGui.SameLine();
                    var exportButton = ImGuiHelpers.GetButtonSize(MacrosStrings.ExportMacro);
                    ImGui.SetCursorPosX(ImGui.GetContentRegionMax().X - exportButton.X);

                    if (ImGui.Button(MacrosStrings.ExportMacro + "###ExportButton"))
                    {
                        ImGui.SetClipboardText(JsonConvert.SerializeObject(SelectedMacro));
                        Notify.Success(MacrosStrings.MacroCopiedToClipboard);
                    }

                    ImGui.Spacing();
                    if (ImGui.Checkbox(MacrosStrings.SkipQualityActionsIfAt100, ref SelectedMacro.Options.SkipQualityIfMet))
                    {
                        P.Config.Save();
                    }
                    ImGuiComponents.HelpMarker(MacrosStrings.OnceYoureAt100QualityTheMacro);
                    ImGui.SameLine();
                    if (ImGui.Checkbox(MacrosStrings.SkipObservesIfNotPoor, ref SelectedMacro.Options.SkipObservesIfNotPoor))
                    {
                        P.Config.Save();
                    }


                    if (ImGui.Checkbox(MacrosStrings.UpgradeQualityActions, ref SelectedMacro.Options.UpgradeQualityActions))
                        P.Config.Save();
                    ImGuiComponents.HelpMarker(MacrosStrings.IfYouGetAGoodOrExcellent);
                    ImGui.SameLine();

                    if (ImGui.Checkbox(MacrosStrings.UpgradeProgressActions, ref SelectedMacro.Options.UpgradeProgressActions))
                        P.Config.Save();
                    ImGuiComponents.HelpMarker(MacrosStrings.IfYouGetAGoodOrExcellent2);

                    ImGui.PushItemWidth(150f);
                    if (ImGui.InputInt(MacrosStrings.MinimumCraftsmanship, ref SelectedMacro.Options.MinCraftsmanship))
                        P.Config.Save();
                    ImGuiComponents.HelpMarker(MacrosStrings.ArtisanWillNotStartCraftingIfYou);

                    ImGui.PushItemWidth(150f);
                    if (ImGui.InputInt(MacrosStrings.MinimumControl, ref SelectedMacro.Options.MinControl))
                        P.Config.Save();
                    ImGuiComponents.HelpMarker(MacrosStrings.ArtisanWillNotStartCraftingIfYou2);

                    ImGui.PushItemWidth(150f);
                    if (ImGui.InputInt(MacrosStrings.MinimumCP, ref SelectedMacro.Options.MinCP))
                        P.Config.Save();
                    ImGuiComponents.HelpMarker(MacrosStrings.ArtisanWillNotStartCraftingIfYou3);

                    if (!Raweditor)
                    {
                        if (ImGui.Button(string.Format(MacrosStrings.InsertNewActionX, Skills.BasicSynthesis.NameOfAction())))
                        {
                            SelectedMacro.Steps.Insert(selectedStepIndex + 1, new() { Action = Skills.BasicSynthesis });
                            ++selectedStepIndex;
                            P.Config.Save();
                        }

                        if (selectedStepIndex >= 0)
                        {
                            if (ImGui.Button(string.Format(MacrosStrings.InsertNewActionSameAsPreviousX, SelectedMacro.Steps[selectedStepIndex].Action.NameOfAction())))
                            {
                                SelectedMacro.Steps.Insert(selectedStepIndex + 1, new() { Action = SelectedMacro.Steps[selectedStepIndex].Action });
                                ++selectedStepIndex;
                                P.Config.Save();
                            }
                        }


                        ImGui.Columns(2, "actionColumns", true);
                        ImGui.SetColumnWidth(0, 220f.Scale());
                        ImGuiEx.LineCentered("###MacroActions", () => ImGuiEx.TextUnderlined(MacrosStrings.MacroActions));
                        ImGui.Indent();
                        for (int i = 0; i < SelectedMacro.Steps.Count; i++)
                        {
                            var step = SelectedMacro.Steps[i];
                            var selectedAction = ImGui.Selectable($"{i + 1}. {(step.Action == Skills.None ? MacrosStrings.ArtisanRecommendation : step.Action.NameOfAction())}{(step.HasExcludeCondition ? " | " : "")}{(step.HasExcludeCondition && step.ReplaceOnExclude ? step.ReplacementAction.NameOfAction() : step.HasExcludeCondition ? MacrosStrings.Skip : "")}###selectedAction{i}", i == selectedStepIndex);
                            if (selectedAction)
                                selectedStepIndex = i;
                        }
                        ImGui.Unindent();
                        if (selectedStepIndex >= 0)
                        {
                            var step = SelectedMacro.Steps[selectedStepIndex];

                            ImGui.NextColumn();
                            ImGuiEx.CenterColumnText(string.Format(MacrosStrings.SelectedActionX, step.Action == Skills.None ? MacrosStrings.ArtisanRecommendation : step.Action.NameOfAction()), true);
                            if (selectedStepIndex > 0)
                            {
                                ImGui.SameLine();
                                if (ImGuiComponents.IconButton(FontAwesomeIcon.ArrowLeft))
                                {
                                    selectedStepIndex--;
                                }
                            }

                            if (selectedStepIndex < SelectedMacro.Steps.Count - 1)
                            {
                                ImGui.SameLine();
                                if (ImGuiComponents.IconButton(FontAwesomeIcon.ArrowRight))
                                {
                                    selectedStepIndex++;
                                }
                            }

                            ImGui.Dummy(new Vector2(0, 0));
                            ImGui.SameLine();
                            if (ImGui.Checkbox(MacrosStrings.SkipUpgradesForThisAction, ref step.ExcludeFromUpgrade))
                                P.Config.Save();

                            ImGui.Spacing();
                            ImGuiEx.CenterColumnText(MacrosStrings.SkipOnTheseConditions, true);

                            ImGui.BeginChild("ConditionalExcludes", new Vector2(ImGui.GetContentRegionAvail().X, step.HasExcludeCondition ? 200f : 100f), false, ImGuiWindowFlags.AlwaysAutoResize);
                            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(0, 0));
                            ImGui.Columns(3, border: false);
                            if (ImGui.Checkbox(MacrosStrings.Normal, ref step.ExcludeNormal))
                                P.Config.Save();
                            if (ImGui.Checkbox(MacrosStrings.Poor, ref step.ExcludePoor))
                                P.Config.Save();
                            if (ImGui.Checkbox(MacrosStrings.Good, ref step.ExcludeGood))
                                P.Config.Save();
                            if (ImGui.Checkbox(MacrosStrings.Excellent, ref step.ExcludeExcellent))
                                P.Config.Save();

                            ImGui.NextColumn();

                            if (ImGui.Checkbox(MacrosStrings.Centered, ref step.ExcludeCentered))
                                P.Config.Save();
                            if (ImGui.Checkbox(MacrosStrings.Sturdy, ref step.ExcludeSturdy))
                                P.Config.Save();
                            if (ImGui.Checkbox(MacrosStrings.Pliant, ref step.ExcludePliant))
                                P.Config.Save();
                            if (ImGui.Checkbox(MacrosStrings.Malleable, ref step.ExcludeMalleable))
                                P.Config.Save();

                            ImGui.NextColumn();

                            if (ImGui.Checkbox(MacrosStrings.Primed, ref step.ExcludePrimed))
                                P.Config.Save();
                            if (ImGui.Checkbox(MacrosStrings.GoodOmen, ref step.ExcludeGoodOmen))
                                P.Config.Save();
                            if (ImGui.Checkbox(MacrosStrings.Robust, ref step.ExcludeRobust))
                                P.Config.Save();

                            ImGui.Columns(1);
                            ImGui.PopStyleVar();

                            if (step.HasExcludeCondition)
                            {
                                ImGuiEx.CenterColumnText(MacrosStrings.ExcludeOptions, true);
                                if (ImGui.Checkbox(MacrosStrings.InsteadOfSkippingReplaceWith, ref step.ReplaceOnExclude))
                                    P.Config.Save();

                                if (step.ReplaceOnExclude)
                                {
                                    if (ImGui.BeginCombo("###Select Replacement", step.ReplacementAction.NameOfAction()))
                                    {
                                        if (ImGui.Selectable(MacrosStrings.ArtisanRecommendation))
                                        {
                                            step.ReplacementAction = Skills.None;
                                            P.Config.Save();
                                        }

                                        ImGuiComponents.HelpMarker(MacrosStrings.UsesARecommendationFromTheAppropriateDefault);

                                        if (ImGui.Selectable(MacrosStrings.TouchCombo))
                                        {
                                            step.ReplacementAction = Skills.TouchCombo;
                                            P.Config.Save();
                                        }

                                        ImGuiComponents.HelpMarker(MacrosStrings.ThisWillUseTheAppropriateStepOf);

                                        if (ImGui.Selectable(MacrosStrings.TouchComboRefinedTouchRoute))
                                        {
                                            step.ReplacementAction = Skills.TouchComboRefined;
                                            P.Config.Save();
                                        }

                                        ImGuiComponents.HelpMarker(MacrosStrings.SimilarToTheOtherTouchComboThis);

                                        ImGui.Separator();

                                        foreach (var opt in Enum.GetValues(typeof(Skills)).Cast<Skills>().OrderBy(y => y.NameOfAction()))
                                        {
                                            if (ImGui.Selectable(opt.NameOfAction()))
                                            {
                                                step.ReplacementAction = opt;
                                                P.Config.Save();
                                            }
                                        }

                                        ImGui.EndCombo();
                                    }
                                }
                            }
                            ImGui.EndChild();

                            if (ImGui.Button(MacrosStrings.DeleteActionHoldCtrl) && ImGui.GetIO().KeyCtrl)
                            {
                                SelectedMacro.Steps.RemoveAt(selectedStepIndex);
                                P.Config.Save();
                                if (selectedStepIndex == SelectedMacro.Steps.Count)
                                    selectedStepIndex--;
                            }

                            if (ImGui.BeginCombo("###ReplaceAction", MacrosStrings.ReplaceAction))
                            {
                                if (ImGui.Selectable(MacrosStrings.ArtisanRecommendation))
                                {
                                    step.Action = Skills.None;
                                    P.Config.Save();
                                }

                                ImGuiComponents.HelpMarker(MacrosStrings.UsesARecommendationFromTheAppropriateDefault);

                                if (ImGui.Selectable(MacrosStrings.TouchCombo))
                                {
                                    step.Action = Skills.TouchCombo;
                                    P.Config.Save();
                                }

                                ImGuiComponents.HelpMarker(MacrosStrings.ThisWillUseTheAppropriateStepOf);

                                if (ImGui.Selectable(MacrosStrings.TouchComboRefinedTouchRoute))
                                {
                                    step.Action = Skills.TouchComboRefined;
                                    P.Config.Save();
                                }

                                ImGuiComponents.HelpMarker(MacrosStrings.SimilarToTheOtherTouchComboThis);

                                ImGui.Separator();

                                foreach (var opt in Enum.GetValues(typeof(Skills)).Cast<Skills>().OrderBy(y => y.NameOfAction()))
                                {
                                    if (ImGui.Selectable(opt.NameOfAction()))
                                    {
                                        step.Action = opt;
                                        P.Config.Save();
                                    }
                                }

                                ImGui.EndCombo();
                            }

                            ImGui.Text(MacrosStrings.ReOrderAction);
                            if (selectedStepIndex > 0)
                            {
                                ImGui.SameLine();
                                if (ImGuiComponents.IconButton(FontAwesomeIcon.ArrowUp))
                                {
                                    SelectedMacro.Steps.Reverse(selectedStepIndex - 1, 2);
                                    selectedStepIndex--;
                                    P.Config.Save();
                                }
                            }

                            if (selectedStepIndex < SelectedMacro.Steps.Count - 1)
                            {
                                ImGui.SameLine();
                                if (selectedStepIndex == 0)
                                {
                                    ImGui.Dummy(new Vector2(22));
                                    ImGui.SameLine();
                                }

                                if (ImGuiComponents.IconButton(FontAwesomeIcon.ArrowDown))
                                {
                                    SelectedMacro.Steps.Reverse(selectedStepIndex, 2);
                                    selectedStepIndex++;
                                    P.Config.Save();
                                }
                            }

                        }
                        ImGui.Columns(1);
                    }
                    else
                    {
                        ImGui.Text(MacrosStrings.MacroActionsLinePerAction);
                        ImGuiComponents.HelpMarker(MacrosStrings.YouCanEitherCopyPasteMacrosDirectly);
                        ImGui.InputTextMultiline("###MacroEditor", ref _rawMacro, 10000000, new Vector2(ImGui.GetContentRegionAvail().X - 30f, ImGui.GetContentRegionAvail().Y - 30f));
                        if (ImGui.Button(MacrosStrings.Save))
                        {
                            var steps = MacroUI.ParseMacro(_rawMacro);
                            if (steps.Count > 0 && !SelectedMacro.Steps.SequenceEqual(steps))
                            {
                                selectedStepIndex = steps.Count - 1;
                                SelectedMacro.Steps = steps;
                                P.Config.Save();
                                DuoLog.Information(MacrosStrings.MacroUpdated);
                            }
                        }
                        ImGui.SameLine();
                        if (ImGui.Button(MacrosStrings.SaveAndClose))
                        {
                            var steps = MacroUI.ParseMacro(_rawMacro);
                            if (steps.Count > 0 && !SelectedMacro.Steps.SequenceEqual(steps))
                            {
                                selectedStepIndex = steps.Count - 1;
                                SelectedMacro.Steps = steps;
                                P.Config.Save();
                                DuoLog.Information(MacrosStrings.MacroUpdated);
                            }

                            Raweditor = !Raweditor;
                        }
                        ImGui.SameLine();
                        if (ImGui.Button(CommonStrings.Close))
                        {
                            Raweditor = !Raweditor;
                        }
                    }


                    ImGuiEx.LineCentered("MTimeHead", delegate
                    {
                        ImGuiEx.TextUnderlined(MacrosStrings.EstimatedMacroLength);
                    });
                    ImGuiEx.LineCentered("MTimeArtisan", delegate
                    {
                        ImGuiEx.Text(string.Format(MacrosStrings.ArtisanXSeconds, MacroUI.GetMacroLength(SelectedMacro)));
                    });
                    ImGuiEx.LineCentered("MTimeTeamcraft", delegate
                    {
                        ImGuiEx.Text(string.Format(MacrosStrings.NormalMacroXSeconds, MacroUI.GetTeamcraftMacroLength(SelectedMacro)));
                    });
                }
                else
                {
                    selectedStepIndex = -1;
                }
            }
            catch { }
        }

        private void OnCraftStarted(Lumina.Excel.Sheets.Recipe recipe, CraftState craft, StepState initialStep, bool trial) => IsOpen = false;
    }
}
