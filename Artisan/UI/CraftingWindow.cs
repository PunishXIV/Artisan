using Artisan.Autocraft;
using Artisan.CraftingLists;
using Artisan.CraftingLogic;
using Artisan.CraftingLogic.Solvers;
using Artisan.GameInterop;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using Dalamud.Game.Gui.Toast;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using ECommons.DalamudServices;
using ECommons.ImGuiMethods;
using ECommons.Logging;
using Dalamud.Bindings.ImGui;
using System;
using ECommons;
using Lumina.Excel.Sheets;

namespace Artisan.UI
{
    internal class CraftingWindow : Window, IDisposable
    {
        public bool RepeatTrial;
        private DateTime _estimatedCraftEnd;
        public int _delay;
        private int _doNextCounter;
        private int _doNextTotal;

        public CraftingWindow() : base("Artisan Crafting Window###MainCraftWindow", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse)
        {
            IsOpen = true;
            ShowCloseButton = false;
            RespectCloseHotkey = false;
            this.SizeConstraints = new()
            {
                MinimumSize = new System.Numerics.Vector2(150f, 0f),
                MaximumSize = new System.Numerics.Vector2(310f, 500f)
            };

            CraftingProcessor.SolverStarted += OnSolverStarted;
            CraftingProcessor.SolverFailed += OnSolverFailed;
            CraftingProcessor.SolverFinished += OnSolverFinished;
            CraftingProcessor.RecommendationReady += OnRecommendationReady;
            Crafting.CraftFinished += OnCraftFinished;
            Crafting.CraftAdvanced += OnCraftAdvanced;

            this.TitleBarButtons.Add(new()
            {
                Icon = FontAwesomeIcon.Cog,
                ShowTooltip = () => ImGuiEx.SetTooltip(CommonStrings.OpenConfig),
                Click = (x) => P.PluginUi.IsOpen = true,
            });

            _delay = P.Config.AutoDelay;
        }

        private void OnCraftAdvanced(Recipe? recipe, CraftState craft, StepState step)
        {
            _doNextCounter--;
        }

        private void OnCraftFinished(Recipe? recipe, CraftState craft, StepState finalStep, bool cancelled)
        {
            _doNextCounter = 0;
        }

        public void Dispose()
        {
            CraftingProcessor.SolverStarted -= OnSolverStarted;
            CraftingProcessor.SolverFailed -= OnSolverFailed;
            CraftingProcessor.SolverFinished -= OnSolverFinished;
            CraftingProcessor.RecommendationReady -= OnRecommendationReady;
            Crafting.CraftFinished -= OnCraftFinished;
            Crafting.CraftAdvanced -= OnCraftAdvanced;
        }

        public override bool DrawConditions()
        {
            bool crafting = Crafting.CurState is Crafting.State.InProgress or Crafting.State.QuickCraft or Crafting.State.WaitAction;
            bool waitingForRaph = RaphaelCache.InProgressAny() && Crafting.CurState is Crafting.State.WaitStart;
            return crafting || waitingForRaph;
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

        public override void Draw()
        {
            try
            {
                if (RaphaelCache.InProgressAny())
                {
                    ImGuiEx.TextWrapped(ImGuiColors.DalamudYellow, CraftingStrings.RaphaelIsGeneratingPleaseWait);
                    if (ImGui.Button(CraftingStrings.EmergencyCancelButton))
                    {
                        foreach (var t in RaphaelCache.Tasks)
                        {
                            try
                            {
                                t.Value.Cancellation.Cancel();
                            }
                            catch (Exception e)
                            {
                                e.Log("Emergency button pushed but couldn't cancel?");
                            }
                        }
                        RaphaelCache.Tasks.Clear();
                    }
                    return;
                }

                if (!P.Config.DisableHighlightedAction)
                    Hotbars.MakeButtonsGlow(CraftingProcessor.NextRec.Action);

                if (Crafting.CurCraft != null && !Crafting.CurCraft.CraftExpert && Crafting.CurRecipe?.SecretRecipeBook.RowId > 0 && Crafting.CurCraft?.CraftLevel == Crafting.CurCraft?.StatLevel && !CraftingProcessor.ActiveSolver.IsType<MacroSolver>())
                {
                    ImGui.Dummy(new System.Numerics.Vector2(12f));
                    ImGuiEx.TextWrapped(ImGuiColors.DalamudYellow, CraftingStrings.ThisIsACurrentLevelMasterRecipe);
                }

                bool autoMode = P.Config.AutoMode;
                if (ImGui.Checkbox(CommonStrings.AutoActionMode, ref autoMode))
                {
                    P.Config.AutoMode = autoMode;
                    P.Config.Save();
                }

                if (autoMode && !P.Config.ReplicateMacroDelay)
                {
                    ImGui.PushItemWidth(200);
                    ImGui.SliderInt(CraftingStrings.SetDelayMs, ref _delay, 0, 1000);
                    if (ImGui.IsItemDeactivatedAfterEdit())
                    {
                        if (_delay < 0) _delay = 0;
                        if (_delay > 1000) _delay = 1000;

                        P.Config.AutoDelay = _delay;
                        P.Config.Save();
                    }
                }

                if (Endurance.RecipeID != 0 && !CraftingListUI.Processing && Endurance.Enable)
                {
                    if (ImGui.Button(CraftingStrings.DisableEndurance))
                    {
                        Endurance.ToggleEndurance(false);
                        P.TM.Abort();
                        CraftingListFunctions.CLTM.Abort();
                        PreCrafting.Tasks.Clear();
                    }
                }

                if (!Endurance.Enable && Crafting.IsTrial)
                    ImGui.Checkbox(CraftingStrings.TrialCraftRepeat, ref RepeatTrial);

                if (CraftingProcessor.ActiveSolver)
                {
                    var text = $"Using {CraftingProcessor.ActiveSolver.Name}";
                    if (CraftingProcessor.NextRec.Comment.Length > 0)
                        text += $" ({CraftingProcessor.NextRec.Comment})";
                    ImGuiEx.TextWrapped(text.Replace("%", ""));
                }

                if (P.Config.CraftingX && Endurance.Enable)
                    ImGui.Text(string.Format(CraftingStrings.RemainingCraftsX, P.Config.CraftX));

                if (_estimatedCraftEnd != default)
                {
                    var diff = _estimatedCraftEnd - DateTime.Now;
                    string duration = string.Format("{0:D2}h {1:D2}m {2:D2}s", diff.Hours, diff.Minutes, diff.Seconds);
                    ImGui.Text(string.Format(CommonStrings.ApproximateRemainingDurationX, duration));
                }

                if (!P.Config.AutoMode)
                {
                    ImGui.Text(CraftingStrings.SemiManualMode);

                    var action = CraftingProcessor.NextRec.Action;
                    using var disable = ImRaii.Disabled(action == Skills.None);

                    if (P.Config.UseDoNextX)
                    {
                        if (_doNextCounter <= 0)
                        {
                            if (ImGui.Button(string.Format(CraftingStrings.DoNextXActions, P.Config.DoNextXAmount)))
                            {
                                _doNextCounter = P.Config.DoNextXAmount;
                                _doNextTotal = P.Config.DoNextXAmount;
                                ActionManagerEx.UseSkill(action);
                            }
                        }
                        else
                        {
                            if (ImGui.Button(CraftingStrings.CancelQueue))
                            {
                                _doNextCounter = 0;
                                _doNextTotal = 0;
                            }
                        }

                        if (_doNextCounter > 0) 
                        {
                            var remaining = _doNextTotal - _doNextCounter;
                            ImGuiEx.Text(string.Format(CraftingStrings.ProcessingActionXX, remaining, _doNextTotal));
                        }
                    }
                    else
                    {
                        if (ImGui.Button(CraftingStrings.ExecuteRecommendedAction))
                        {
                            ActionManagerEx.UseSkill(action);
                        }
                    }
                    if (ImGui.Button(CraftingStrings.FetchRecommendation))
                    {
                        ShowRecommendation(action);
                    }
                }
            }
            catch { } //Idaf about your error windows
        }

        private void ShowRecommendation(Skills action)
        {
            if (!P.Config.DisableToasts)
            {
                QuestToastOptions options = new() { IconId = action.IconOfAction(CharacterInfo.JobID) };
                Svc.Toasts.ShowQuest(string.Format(CraftingStrings.UseX, action.NameOfAction()), options);
            }
        }

        private void OnSolverStarted(Lumina.Excel.Sheets.Recipe recipe, SolverRef solver, CraftState craft, StepState initialStep)
        {
            if (P.Config.AutoMode && solver)
            {
                var estimatedTime = SolverUtils.EstimateCraftTime(solver.Clone()!, craft, initialStep.Quality);
                var count = P.Config.CraftingX && Endurance.Enable ? P.Config.CraftX : 1;
                _estimatedCraftEnd = DateTime.Now + count * estimatedTime;
            }
        }

        private void OnSolverFailed(Lumina.Excel.Sheets.Recipe recipe, string reason)
        {
            var text = $"{reason}. Artisan will not continue.";
            Svc.Toasts.ShowError(text);
            DuoLog.Error(text);
        }

        private void OnSolverFinished(Lumina.Excel.Sheets.Recipe? recipe, SolverRef solver, CraftState craft, StepState finalStep)
        {
            _estimatedCraftEnd = default;
        }

        private void OnRecommendationReady(Lumina.Excel.Sheets.Recipe? recipe, SolverRef solver, CraftState craft, StepState step, Solver.Recommendation recommendation)
        {
            if (!Simulator.CanUseAction(craft, step, recommendation.Action))
            {
                return;
            }
            ShowRecommendation(recommendation.Action);
            if (P.Config.AutoMode || Endurance.IPCOverride || _doNextCounter > 1)
            {
                Svc.Log.Debug($"{_doNextCounter} donext");
                if (!P.Config.ReplicateMacroDelay)
                    P.CTM.DelayNext(P.Config.AutoDelay);
                P.CTM.Enqueue(() => Crafting.CurState == Crafting.State.InProgress, 3000, true, "WaitForStateToUseAction");
                P.CTM.Enqueue(() => ActionManagerEx.UseSkill(recommendation.Action));
                if (P.Config.ReplicateMacroDelay)
                    P.CTM.DelayNext(Calculations.ActionIsLengthyAnimation(recommendation.Action) ? 3000 : 2000);
            }
        }
    }
}
