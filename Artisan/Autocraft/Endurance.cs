using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface;
using Artisan.UI;
using Artisan.CraftingLists;
using Artisan.CraftingLogic.Solvers;
using Artisan.GameInterop;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using Artisan.Sounds;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Components;
using ECommons;
using ECommons.CircularBuffers;
using ECommons.DalamudServices;
using ECommons.ExcelServices;
using ECommons.ImGuiMethods;
using ECommons.Logging;
using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using static ECommons.GenericHelpers;

namespace Artisan.Autocraft
{
    public class EnduranceIngredients
    {
        public int HQSet { get; set; }
        public int IngredientSlot { get; set; }
        public int NQSet { get; set; }
    }

    internal static unsafe class Endurance
    {
        internal static bool IPCOverride = false;
        internal static bool SkipBuffs = false;
        internal static CircularBuffer<long> Errors = new(5);
        static CircularBuffer<long> FailedStarts = new(5);

        internal static List<int>? HQData = null;

        internal static ushort RecipeID
        {
            get;
            set
            {
                if (field != value)
                {
                    P.Config.CraftingX = false;
                    P.Config.CraftX = 0;
                }
                field = value;
            }
        }

        internal static EnduranceIngredients[] SetIngredients = new EnduranceIngredients[6];

        internal static readonly List<uint> UnableToCraftErrors = new List<uint>()
        {
            1134,1135,1136,1137,1138,1139,1140,1141,1142,1143,1144,1145,1146,1148,1149,1198,1199,1222,1223,1224,
        };

        internal static bool Enable
        {
            get => enable;
            set
            {
                enable = value;
            }
        }

        internal static string RecipeName
        {
            get => RecipeID == 0 ? "No Recipe Selected" : LuminaSheets.RecipeSheet[RecipeID].ItemResult.Value.Name.ToDalamudString().ToString().Trim();
        }

        internal static void ToggleEndurance(bool enable)
        {
            if (RecipeID > 0 && enable)
            {
                Enable = enable;
            }
            else if (Enable)
            {
                Svc.Log.Debug("Endurance toggled off");
                Enable = false;
                IPCOverride = false;
                PreCrafting.Tasks.Clear();
            }
        }

        internal static void Dispose()
        {
            Svc.Toasts.ErrorToast -= Toasts_ErrorToast;
            Svc.Toasts.ErrorToast -= CheckNonMaxQuantityModeFinished;
        }

        internal static void Draw()
        {
            try
            {
                if (CraftingListUI.Processing)
                {
                    using (Widgets.Card("enduranceProcessing"))
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
                        ImGui.TextWrapped(EnduranceStrings.ProcessingList);
                        ImGui.PopStyleColor();
                    }
                    return;
                }

                ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
                ImGui.TextWrapped(EnduranceStrings.EnduranceModeIsArtisansWayToRepeat);
                ImGui.PopStyleColor();
                ImGui.Spacing();

                DrawStatusCard();

                using (Widgets.Card("enduranceAutomation"))
                {
                    Widgets.SectionHeader(FontAwesomeIcon.Robot, SettingsStrings.Automation);

                    bool repairs = P.Config.Repair;
                    if (Widgets.ToggleSwitchLabeled(CommonStrings.AutomaticRepairs, ref repairs))
                    {
                        P.Config.Repair = repairs;
                        P.Config.Save();
                    }
                    ImGuiComponents.HelpMarker(string.Format(CommonStrings.IfEnabledArtisanWillAutomaticallyRepairYour, RepairManager.GetMinEquippedPercent(), RepairManager.GetNPCRepairPrice()));
                    if (P.Config.Repair)
                    {
                        using (SubOption())
                        {
                            ImGui.SetNextItemWidth(MathF.Min(Theme.Px(260f), ImGui.GetContentRegionAvail().X));
                            int percent = P.Config.RepairPercent;
                            if (ImGui.SliderInt("##repairp", ref percent, 10, 100, $"%d%%"))
                            {
                                P.Config.RepairPercent = percent;
                                P.Config.Save();
                            }
                        }
                    }

                    var materiaUnlocked = CharacterInfo.MateriaExtractionUnlocked();
                    using (ImRaii.Disabled(!materiaUnlocked))
                    {
                        bool materia = P.Config.Materia;
                        if (Widgets.ToggleSwitchLabeled(CommonStrings.AutomaticallyExtractMateria, ref materia))
                        {
                            P.Config.Materia = materia;
                            P.Config.Save();
                        }
                    }
                    ImGuiComponents.HelpMarker(materiaUnlocked
                        ? CommonStrings.WillAutomaticallyExtractMateriaFromAnyEquipped
                        : CommonStrings.ThisCharacterHasNotUnlockedMateriaExtraction);

                    if (Widgets.ToggleSwitchLabeled(EnduranceStrings.UseQuickSynthesisWherePossible, ref P.Config.QuickSynthMode))
                    {
                        P.Config.Save();
                    }

                    if (Widgets.ToggleSwitchLabeled(EnduranceStrings.MaxQuantityMode, ref P.Config.MaxQuantityMode))
                    {
                        P.Config.Save();
                    }
                    ImGuiComponents.HelpMarker(EnduranceStrings.WillSetIngredientsForYouToMaximise);
                }

                using (Widgets.Card("enduranceLimits"))
                {
                    Widgets.SectionHeader(FontAwesomeIcon.StopCircle, SettingsStrings.Misc);

                    Widgets.ToggleSwitchLabeled(EnduranceStrings.CraftOnlyXTimes, ref P.Config.CraftingX);
                    if (P.Config.CraftingX)
                    {
                        using (SubOption())
                        {
                            ImGui.AlignTextToFramePadding();
                            ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
                            ImGui.TextUnformatted(EnduranceStrings.NumberOfTimes);
                            ImGui.PopStyleColor();
                            ImGui.SameLine();
                            ImGui.SetNextItemWidth(MathF.Min(Theme.Px(160f), ImGui.GetContentRegionAvail().X));
                            if (ImGui.InputInt("###TimesRepeat", ref P.Config.CraftX))
                            {
                                if (P.Config.CraftX < 0)
                                    P.Config.CraftX = 0;
                            }
                        }
                    }

                    bool stopIfFail = P.Config.EnduranceStopFail;
                    if (Widgets.ToggleSwitchLabeled(EnduranceStrings.DisableEnduranceModeUponFailedCraft, ref stopIfFail))
                    {
                        P.Config.EnduranceStopFail = stopIfFail;
                        P.Config.Save();
                    }

                    bool stopIfNQ = P.Config.EnduranceStopNQ;
                    if (Widgets.ToggleSwitchLabeled(EnduranceStrings.DisableEnduranceModeUponCraftingAnNQ, ref stopIfNQ))
                    {
                        P.Config.EnduranceStopNQ = stopIfNQ;
                        P.Config.Save();
                    }

                    if (Widgets.ToggleSwitchLabeled(EnduranceStrings.ExitCraftingStanceAfterCompletion, ref P.Config.ExitCraftStanceEndurance))
                    {
                        P.Config.Save();
                    }
                }
            }
            catch { }
        }

        /// <summary>Indents a control so it sits under the label of the toggle above it; dispose to undo.</summary>
        private static IDisposable SubOption() =>
            ImRaii.PushIndent(ImGui.GetFrameHeight() * 0.8f * 1.8f + Theme.Px(Theme.Space.Sm), false);

        /// <summary>
        ///     The selected recipe and the main on/off switch. Tinted red with nothing selected, and ringed
        ///     with the accent gradient while Endurance is running.
        /// </summary>
        private static void DrawStatusCard()
        {
            if (RecipeID == 0)
            {
                using (Widgets.Card("enduranceStatus", Theme.Space.Md, Theme.Danger with { W = 0.10f }, Theme.Danger with { W = 0.40f }, raised: false))
                {
                    using (ImRaii.PushColor(ImGuiCol.Text, Theme.Danger))
                    {
                        using (ImRaii.PushFont(UiBuilder.IconFont))
                            ImGui.TextUnformatted(FontAwesomeIcon.ExclamationTriangle.ToIconString());
                        ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
                        ImGui.TextUnformatted(EnduranceStrings.NoRecipeSelected);
                    }
                    ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
                    ImGui.TextWrapped(EnduranceStrings.InOrderToBeginEnduranceModeCrafting);
                    ImGui.PopStyleColor();
                }
                return;
            }

            using (Widgets.Card("enduranceStatus", Theme.Space.Lg))
            {
                // Recipe name with its job as a badge
                using (ImRaii.PushFont(UiBuilder.IconFont))
                using (ImRaii.PushColor(ImGuiCol.Text, Theme.Accent))
                    ImGui.TextUnformatted(FontAwesomeIcon.Hammer.ToIconString());
                ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
                ImGui.TextUnformatted(string.Format(EnduranceStrings.RecipeNameAndJob, RecipeName, "").TrimEnd());
                ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() - Theme.Px(2f));
                Widgets.Badge(LuminaSheets.ClassJobSheet[LuminaSheets.RecipeSheet[RecipeID].CraftType.RowId + 8].Abbreviation.ToString());

                ImGui.Spacing();
                ImGui.Separator();
                ImGui.Spacing();

                var hasItems = CraftingListFunctions.HasItemsForRecipe(RecipeID);
                using (ImRaii.Disabled(!hasItems))
                {
                    if (Widgets.ToggleSwitchLabeled(EnduranceStrings.EnableEnduranceMode, ref enable))
                    {
                        ToggleEndurance(enable);
                    }
                }

                if (!hasItems && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                {
                    ImGui.BeginTooltip();
                    ImGui.Text(EnduranceStrings.YouCannotStartEnduranceAsYouDo);
                    ImGui.EndTooltip();
                }

                ImGuiComponents.HelpMarker(EnduranceStrings.InOrderToBeginEnduranceModeCrafting);

                if (!hasItems)
                {
                    ImGui.PushStyleColor(ImGuiCol.Text, Theme.Warning);
                    ImGui.TextWrapped(EnduranceStrings.YouCannotStartEnduranceAsYouDo);
                    ImGui.PopStyleColor();
                }

                // Running: an accent ring around the card, easing in and out
                var running = Anim.Ease(ImGui.GetID("###enduranceRunning"), Enable ? 1f : 0f, 8f);
                var min = ImGui.GetWindowPos();
                Widgets.GradientOutline(min, min + ImGui.GetWindowSize(), Theme.Px(Theme.Radius.Md), Theme.Px(2f), running);
            }
        }

        internal static void DrawRecipeData()
        {
            var curRec = Operations.GetSelectedRecipeEntry();
            if (curRec is null || curRec->RecipeId == 0)
                return;

            RecipeID = curRec->RecipeId;
            try
            {
                for (int i = 0; i < curRec->IngredientsSpan.Length; i++)
                {
                    var ing = curRec->IngredientsSpan[i];
                    if (ing.ItemId == 0)
                        break;
                    var nq = ing.NumAssignedNQ;
                    var hq = ing.NumAssignedHQ;

                    SetIngredients[i] = new EnduranceIngredients()
                    {
                        NQSet = nq,
                        HQSet = hq,
                    };

                    //Svc.Log.Debug($"Assigned {nq}NQ, {hq}HQ {ing.ItemId.NameOfItem()}");
                }
            }
            catch (Exception ex)
            {
                Svc.Log.Error(ex, "Setting Recipe ID");
                RecipeID = 0;
            }


        }

        internal static void Init()
        {
            Svc.Toasts.ErrorToast += Toasts_ErrorToast;
            Svc.Toasts.ErrorToast += CheckNonMaxQuantityModeFinished;
        }

        private static bool enable = false;
        private static void CheckNonMaxQuantityModeFinished(ref SeString message, ref bool isHandled)
        {
            if (!P.Config.MaxQuantityMode && Enable &&
                (message.GetText() == LuminaSheets.ClientSheet<LogMessage>()?.First(x => x.RowId == 1147).Text.GetText() ||
                 message.GetText() == LuminaSheets.ClientSheet<LogMessage>()?.First(x => x.RowId == 1146).Text.GetText() ||
                 message.GetText() == LuminaSheets.ClientSheet<LogMessage>()?.First(x => x.RowId == 1145).Text.GetText() ||
                 message.GetText() == LuminaSheets.ClientSheet<LogMessage>()?.First(x => x.RowId == 1144).Text.GetText()))
            {
                if (P.Config.PlaySoundFinishEndurance)
                    SoundPlayer.PlaySound();

                ToggleEndurance(false);

                if (P.Config.ExitCraftStanceEndurance)
                    PreCrafting.Tasks.Add((() => PreCrafting.TaskExitCraft(), default));
            }
        }

        public static void Update()
        {
            if (!Enable) return;
            var needToRepair = P.Config.Repair && RepairManager.GetMinEquippedPercent() < P.Config.RepairPercent && (RepairManager.CanRepairAny() || RepairManager.RepairNPCNearby(out _));
            if ((Crafting.CurState == Crafting.State.QuickCraft && Crafting.QuickSynthCompleted) || needToRepair ||
                (P.Config.Materia && Spiritbond.IsSpiritbondReadyAny() && CharacterInfo.MateriaExtractionUnlocked()))
            {
                Operations.CloseQuickSynthWindow();
            }

            if (!P.TM.IsBusy && Crafting.CurState is Crafting.State.IdleNormal or Crafting.State.IdleBetween)
            {
                var isCrafting = Svc.Condition[ConditionFlag.Crafting];
                var preparing = Svc.Condition[ConditionFlag.PreparingToCraft];
                var recipe = LuminaSheets.RecipeSheet[RecipeID];
                if (PreCrafting.Tasks.Count > 0)
                {
                    return;
                }

                if ((P.Config.CraftingX && P.Config.CraftX == 0) || PreCrafting.GetNumberCraftable(recipe) == 0)
                {
                    Svc.Log.Debug($"Run out items to craft {P.Config.CraftingX} {P.Config.CraftX} {PreCrafting.GetNumberCraftable(recipe)}");
                    ToggleEndurance(false);
                    P.Config.CraftingX = false;
                    if (P.Config.PlaySoundFinishEndurance)
                        SoundPlayer.PlaySound();
                    if (P.Config.ExitCraftStanceEndurance)
                        PreCrafting.Tasks.Add((() => PreCrafting.TaskExitCraft(), default));

                    return;
                }

                if (RecipeID == 0)
                {
                    Svc.Toasts.ShowError(EnduranceStrings.NoRecipeHasBeenSetForEndurance);
                    DuoLog.Error(EnduranceStrings.NoRecipeHasBeenSetForEndurance);
                    ToggleEndurance(false);
                    return;
                }

                if ((Job)LuminaSheets.RecipeSheet[RecipeID].CraftType.RowId + 8 != CharacterInfo.JobID)
                {
                    PreCrafting.equipGearsetLoops = 0;
                    PreCrafting.Tasks.Add((() => PreCrafting.TaskExitCraft(), TimeSpan.FromMilliseconds(200)));
                    PreCrafting.Tasks.Add((() => PreCrafting.TaskClassChange((Job)LuminaSheets.RecipeSheet[RecipeID].CraftType.RowId + 8), TimeSpan.FromMilliseconds(200)));
                    return;
                }

                bool needEquipItem = recipe.ItemRequired.RowId > 0 && !PreCrafting.IsItemEquipped(recipe.ItemRequired.RowId);
                if (needEquipItem)
                {
                    PreCrafting.equipAttemptLoops = 0;
                    PreCrafting.Tasks.Add((() => PreCrafting.TaskEquipItem(recipe.ItemRequired.RowId), TimeSpan.FromMilliseconds(200)));
                    return;
                }

                if (!Spiritbond.ExtractMateriaTask(P.Config.Materia))
                {
                    PreCrafting.Tasks.Add((() => PreCrafting.TaskExitCraft(), TimeSpan.FromMilliseconds(200)));
                    return;
                }

                if (P.Config.Repair && !RepairManager.ProcessRepair())
                {
                    PreCrafting.Tasks.Add((() => PreCrafting.TaskExitCraft(), TimeSpan.FromMilliseconds(200)));
                    return;
                }

                var config = P.Config.RecipeConfigs.GetValueOrDefault(RecipeID) ?? new();
                PreCrafting.CraftType type = P.Config.QuickSynthMode && recipe.CanQuickSynth && P.ri.HasRecipeCrafted(recipe.RowId) ? PreCrafting.CraftType.Quick : PreCrafting.CraftType.Normal;
                bool needConsumables = PreCrafting.NeedsConsumablesCheck(type, config, recipe);
                bool hasConsumables = PreCrafting.HasConsumablesCheck(config);

                if (P.Config.AbortIfNoFoodPot && needConsumables && !hasConsumables)
                {
                    PreCrafting.MissingConsumablesMessage(recipe, config);
                    ToggleEndurance(false);
                    return;
                }

                var skipping = ConsumableChecker.SkippingConsumablesByConfig(recipe);

                if (!skipping)
                {
                    bool needFood = config != default && ConsumableChecker.HasItem(config.RequiredFood, config.RequiredFoodHQ) && !ConsumableChecker.IsFooded(config);
                    bool needPot = config != default && ConsumableChecker.HasItem(config.RequiredPotion, config.RequiredPotionHQ) && !ConsumableChecker.IsPotted(config);
                    bool needManual = config != default && ConsumableChecker.HasItem(config.RequiredManual, false) && !ConsumableChecker.IsManualled(config);
                    bool needSquadronManual = config != default && ConsumableChecker.HasItem(config.RequiredSquadronManual, false) && !ConsumableChecker.IsSquadronManualled(config);

                    if (needFood || needPot || needManual || needSquadronManual)
                    {
                        if (!P.TM.IsBusy && !PreCrafting.Occupied())
                        {
                            if (needManual || needSquadronManual)
                                P.TM.Enqueue(() => PreCrafting.Tasks.Add((() => PreCrafting.TaskExitCraft(), TimeSpan.FromMilliseconds(200))));
                            P.TM.Enqueue(() => PreCrafting.Tasks.Add((() => PreCrafting.TaskUseConsumables(config, type), TimeSpan.FromMilliseconds(200))));
                            P.TM.DelayNext(100);
                        }
                        return;
                    }
                }

                if (Crafting.CurState is Crafting.State.IdleBetween or Crafting.State.IdleNormal && !PreCrafting.Occupied())
                {
                    if (!P.TM.IsBusy)
                    {
                        PreCrafting.Tasks.Add((() => PreCrafting.TaskSelectRecipe(recipe), TimeSpan.FromMilliseconds(500)));

                        if (!CraftingListFunctions.RecipeWindowOpen() && !CraftingListFunctions.CosmicLogOpen()) return;

                        if (type == PreCrafting.CraftType.Quick)
                        {
                            P.TM.Enqueue(() => Operations.QuickSynthItem(P.Config.CraftingX ? P.Config.CraftX : 99), "EnduranceQSStart");
                            P.TM.Enqueue(() => Crafting.CurState is Crafting.State.WaitStart, 5000, "EnduranceQSWaitStart");
                        }
                        else if (type == PreCrafting.CraftType.Normal)
                        {
                            P.TM.DelayNext(200);

                            if (P.Config.MaxQuantityMode)
                                P.TM.Enqueue(() => CraftingListFunctions.SetIngredients(), "EnduranceSetIngredientsNonLayout");
                            else
                                P.TM.Enqueue(() => CraftingListFunctions.SetIngredients(SetIngredients), "EnduranceSetIngredientsLayout");

                            P.TM.Enqueue(() => Operations.RepeatActualCraft(), 500, "EnduranceNormalStart");
                            P.TM.Enqueue(() => Crafting.CurState is Crafting.State.WaitStart, 500, "EnduranceNormalWaitStart");
                            P.TM.Enqueue(() =>
                            {
                                if (!RaphaelCache.InProgressAny())
                                {
                                    if (FailedStarts.Count() >= 5 && FailedStarts.All(x => x > Environment.TickCount64 - (10 * 1000)))
                                    {
                                        FailedStarts.Clear();
                                        if (Crafting.CurState is not Crafting.State.QuickCraft and not Crafting.State.InProgress and not Crafting.State.WaitStart)
                                        {
                                            if (!IPCOverride)
                                            {
                                                DuoLog.Error(EnduranceStrings.UnableToStartCraftingDisablingEndurance + (!P.Config.MaxQuantityMode ? " " + EnduranceStrings.PleaseEnableMaxQuantityModeOrSetIngredients : ""));
                                            }
                                            else
                                            {
                                                DuoLog.Error(EnduranceStrings.SomethingHasGoneWrongWhilstAnotherPlugin);
                                            }
                                            ToggleEndurance(false);
                                        }
                                    }
                                    else
                                    {
                                        FailedStarts.PushBack(Environment.TickCount64);
                                    }
                                }
                            });

                        }
                    }

                }
            }
        }

        private static void Toasts_ErrorToast(ref SeString message, ref bool isHandled)
        {
            if (Enable || (CraftingListUI.Processing && !CraftingListFunctions.Paused))
            {
                //foreach (uint errorId in UnableToCraftErrors)
                //{
                //    if (message.GetText() == LuminaSheets.ClientSheet<LogMessage>()?.First(x => x.RowId == errorId).Text.GetText())
                //    {
                //        Svc.Toasts.ShowError($"Current crafting mode has been {(Enable ? "disabled" : "paused")} due to unable to craft error.");
                //        DuoLog.Error($"Current crafting mode has been {(Enable ? "disabled" : "paused")} due to unable to craft error.");
                //        if (enable)
                //            ToggleEndurance(false);
                //        if (CraftingListUI.Processing)
                //            CraftingListFunctions.Paused = true;
                //        PreCrafting.Tasks.Add((() => PreCrafting.TaskExitCraft(), default));

                //        P.TM.Abort();
                //        CraftingListFunctions.CLTM.Abort();
                //    }
                //}

                Errors.PushBack(Environment.TickCount64);
                Svc.Log.Warning($"Error Warnings [{Errors.Count(x => x > Environment.TickCount64 - 10 * 1000)}]: {message}");
                if (Errors.Count() >= 5 && Errors.All(x => x > Environment.TickCount64 - 10 * 1000))
                {
                    Svc.Toasts.ShowError(Enable ? EnduranceStrings.CraftingModeDisabledTooManyErrors : EnduranceStrings.CraftingModePausedTooManyErrors);
                    DuoLog.Error(Enable ? EnduranceStrings.CraftingModeDisabledTooManyErrors : EnduranceStrings.CraftingModePausedTooManyErrors);
                    if (enable)
                        ToggleEndurance(false);
                    if (CraftingListUI.Processing)
                        CraftingListFunctions.Paused = true;
                    if (P.Config.PlaySoundError)
                        SoundPlayer.PlaySound();
                    Errors.Clear();
                    PreCrafting.Tasks.Add((() => PreCrafting.TaskExitCraft(), default));

                    P.TM.Abort();
                    CraftingListFunctions.CLTM.Abort();
                }
            }
        }
    }
}
