using Artisan.Autocraft;
using Artisan.CraftingLists;
using Artisan.CraftingLogic;
using Artisan.GameInterop;
using Artisan.RawInformation;
using ECommons;
using ECommons.DalamudServices;
using ECommons.ExcelServices;
using ECommons.Logging;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Artisan.IPC
{
    internal static class IPC
    {
        private static bool stopCraftingRequest;

        public static bool StopCraftingRequest
        {
            get => stopCraftingRequest;
            set
            {
                if (value)
                {
                    StopCrafting();
                }
                else
                {
                    if (!Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.WaitingForDutyFinder] && !Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BoundByDuty])
                        ResumeCrafting();
                }
                stopCraftingRequest = value;
            }
        }

        public static ArtisanMode CurrentMode;
        internal static void Init()
        {
            Svc.PluginInterface.GetIpcProvider<bool>("Artisan.GetEnduranceStatus").RegisterFunc(GetEnduranceStatus);
            Svc.PluginInterface.GetIpcProvider<bool, object>("Artisan.SetEnduranceStatus").RegisterAction(SetEnduranceStatus);

            Svc.PluginInterface.GetIpcProvider<bool>("Artisan.IsListRunning").RegisterFunc(IsListRunning);
            Svc.PluginInterface.GetIpcProvider<bool>("Artisan.IsListPaused").RegisterFunc(IsListPaused);
            Svc.PluginInterface.GetIpcProvider<bool, object>("Artisan.SetListPause").RegisterAction(SetListPause);

            Svc.PluginInterface.GetIpcProvider<bool>("Artisan.GetStopRequest").RegisterFunc(GetStopRequest);
            Svc.PluginInterface.GetIpcProvider<bool, object>("Artisan.SetStopRequest").RegisterAction(SetStopRequest);

            Svc.PluginInterface.GetIpcProvider<ushort, int, object>("Artisan.CraftItem").RegisterAction(CraftX);
            Svc.PluginInterface.GetIpcProvider<bool>("Artisan.IsBusy").RegisterFunc(IsBusy);

            Svc.PluginInterface.GetIpcProvider<uint, string, bool, object>("Artisan.ChangeSolver").RegisterAction(ChangeSolver);
            Svc.PluginInterface.GetIpcProvider<uint, object>("Artisan.SetTempSolverBackToNormal").RegisterAction(SetTempSolverBackToNormal);

            Svc.PluginInterface.GetIpcProvider<uint, uint, bool, bool, object>("Artisan.ChangeFood").RegisterAction(ChangeFood);
            Svc.PluginInterface.GetIpcProvider<uint, object>("Artisan.SetTempFoodBackToNormal").RegisterAction(SetTempFoodBackToNormal);

            Svc.PluginInterface.GetIpcProvider<uint, uint, bool, bool, object>("Artisan.ChangePotion").RegisterAction(ChangePotion);
            Svc.PluginInterface.GetIpcProvider<uint, object>("Artisan.SetTempPotionBackToNormal").RegisterAction(SetTempPotionBackToNormal);

            Svc.PluginInterface.GetIpcProvider<uint, uint, bool, object>("Artisan.ChangeManual").RegisterAction(ChangeManual);
            Svc.PluginInterface.GetIpcProvider<uint, object>("Artisan.SetTempManualBackToNormal").RegisterAction(SetTempManualBackToNormal);

            Svc.PluginInterface.GetIpcProvider<uint, uint, bool, object>("Artisan.ChangeSquadronManual").RegisterAction(ChangeSquadronManual);
            Svc.PluginInterface.GetIpcProvider<uint, object>("Artisan.SetTempSquadronManualBackToNormal").RegisterAction(SetTempSquadronManualBackToNormal);

            Svc.PluginInterface.GetIpcProvider<Dictionary<int, string>>("Artisan.GetLists").RegisterFunc(GetLists);
            Svc.PluginInterface.GetIpcProvider<int, object>("Artisan.StartListById").RegisterAction(StartListById);
            Svc.PluginInterface.GetIpcProvider<int, uint, uint>("Artisan.GetRelicToolListId").RegisterFunc(GetRelicToolListId);

            Svc.PluginInterface.GetIpcProvider<uint, uint, bool, object>("Artisan.ChangeExpertProfileID").RegisterAction(ChangeExpertProfileID);
            Svc.PluginInterface.GetIpcProvider<uint, object>("Artisan.SetTempExpertProfileIDBackToNormal").RegisterAction(SetTempExpertProfileIDBackToNormal);

            Svc.PluginInterface.GetIpcProvider<uint, uint, bool, object>("Artisan.ChangeExpertMaxSteadyUses").RegisterAction(ChangeExpertMaxSteadyUses);
            Svc.PluginInterface.GetIpcProvider<uint, object>("Artisan.SetTempExpertMaxSteadyUsesBackToNormal").RegisterAction(SetTempExpertMaxSteadyUsesBackToNormal);

            Svc.PluginInterface.GetIpcProvider<uint, uint, bool, object>("Artisan.ChangeExpertMaxMaterialMiracleUses").RegisterAction(ChangeExpertMaxMaterialMiracleUses);
            Svc.PluginInterface.GetIpcProvider<uint, object>("Artisan.SetTempExpertMaxMaterialMiracleUsesBackToNormal").RegisterAction(SetTempExpertMaxMaterialMiracleUsesBackToNormal);

            Svc.PluginInterface.GetIpcProvider<uint, uint, bool, object>("Artisan.ChangeExpertMinimumStepsBeforeMiracle").RegisterAction(ChangeExpertMinimumStepsBeforeMiracle);
            Svc.PluginInterface.GetIpcProvider<uint, object>("Artisan.SetTempExpertMinimumStepsBeforeMiracleBackToNormal").RegisterAction(SetTempExpertMinimumStepsBeforeMiracleBackToNormal);

            Svc.PluginInterface.GetIpcProvider<uint, bool, object>("Artisan.ChangeStandardMaxMaterialMiracleUses").RegisterAction(ChangeStandardMaxMaterialMiracleUses);
            Svc.PluginInterface.GetIpcProvider<object>("Artisan.SetTempStandardMaxMaterialMiracleUsesBackToNormal").RegisterAction(SetTempStandardMaxMaterialMiracleUsesBackToNormal);

            Svc.PluginInterface.GetIpcProvider<uint, bool, object>("Artisan.ChangeStandardMinimumStepsBeforeMiracle").RegisterAction(ChangeStandardMinimumStepsBeforeMiracle);
            Svc.PluginInterface.GetIpcProvider<object>("Artisan.SetTempStandardMinimumStepsBeforeMiracleBackToNormal").RegisterAction(SetTempStandardMinimumStepsBeforeMiracleBackToNormal);

            Svc.PluginInterface.GetIpcProvider<List<(string, int)>>("Artisan.ReturnMacroInfo").RegisterFunc(ReturnMacroInfo);
        }

        internal static void Dispose()
        {
            Svc.PluginInterface.GetIpcProvider<bool>("Artisan.GetEnduranceStatus").UnregisterFunc();
            Svc.PluginInterface.GetIpcProvider<bool, object>("Artisan.SetEnduranceStatus").UnregisterAction();

            Svc.PluginInterface.GetIpcProvider<bool>("Artisan.IsListRunning").UnregisterFunc();
            Svc.PluginInterface.GetIpcProvider<bool>("Artisan.IsListPaused").UnregisterFunc();
            Svc.PluginInterface.GetIpcProvider<bool, object>("Artisan.SetListPause").UnregisterAction();

            Svc.PluginInterface.GetIpcProvider<bool>("Artisan.GetStopRequest").UnregisterFunc();
            Svc.PluginInterface.GetIpcProvider<bool, object>("Artisan.SetStopRequest").UnregisterAction();

            Svc.PluginInterface.GetIpcProvider<ushort, int, object>("Artisan.CraftItem").UnregisterAction();
            Svc.PluginInterface.GetIpcProvider<ushort, int, object>("Artisan.IsBusy").UnregisterFunc();

            Svc.PluginInterface.GetIpcProvider<uint, string, bool, object>("Artisan.ChangeSolver").UnregisterAction();
            Svc.PluginInterface.GetIpcProvider<uint, object>("Artisan.SetTempSolverBackToNormal").UnregisterAction();

            Svc.PluginInterface.GetIpcProvider<uint, uint, bool, bool, object>("Artisan.ChangeFood").UnregisterAction();
            Svc.PluginInterface.GetIpcProvider<uint>("Artisan.SetTempFoodBackToNormal").UnregisterAction();

            Svc.PluginInterface.GetIpcProvider<uint, uint, bool, bool, object>("Artisan.ChangePotion").UnregisterAction();
            Svc.PluginInterface.GetIpcProvider<uint, object>("Artisan.SetTempPotionBackToNormal").UnregisterAction();

            Svc.PluginInterface.GetIpcProvider<uint, uint, bool, object>("Artisan.ChangeManual").UnregisterAction();
            Svc.PluginInterface.GetIpcProvider<uint, object>("Artisan.SetTempManualBackToNormal").UnregisterAction();

            Svc.PluginInterface.GetIpcProvider<uint, uint, bool, object>("Artisan.ChangeSquadronManual").UnregisterAction();
            Svc.PluginInterface.GetIpcProvider<uint, object>("Artisan.SetTempSquadronManualBackToNormal").UnregisterAction();

            Svc.PluginInterface.GetIpcProvider<Dictionary<int, string>>("Artisan.GetLists").UnregisterFunc();
            Svc.PluginInterface.GetIpcProvider<int, object>("Artisan.StartListById").UnregisterAction();
            Svc.PluginInterface.GetIpcProvider<int, uint, uint>("Artisan.GetRelicToolListId").UnregisterFunc();

            Svc.PluginInterface.GetIpcProvider<uint, uint, bool, object>("Artisan.ChangeExpertProfileID").UnregisterAction();
            Svc.PluginInterface.GetIpcProvider<uint, object>("Artisan.SetTempExpertProfileIDBackToNormal").UnregisterAction();

            Svc.PluginInterface.GetIpcProvider<uint, uint, bool, object>("Artisan.ChangeExpertMaxSteadyUses").UnregisterAction();
            Svc.PluginInterface.GetIpcProvider<uint, object>("Artisan.SetTempExpertMaxSteadyUsesBackToNormal").UnregisterAction();

            Svc.PluginInterface.GetIpcProvider<uint, uint, bool, object>("Artisan.ChangeExpertMaxMaterialMiracleUses").UnregisterAction();
            Svc.PluginInterface.GetIpcProvider<uint, object>("Artisan.SetTempExpertMaxMaterialMiracleUsesBackToNormal").UnregisterAction();

            Svc.PluginInterface.GetIpcProvider<uint, uint, bool, object>("Artisan.ChangeExpertMaxMaterialMiracleUses").UnregisterAction();
            Svc.PluginInterface.GetIpcProvider<uint, object>("Artisan.SetTempExpertMaxMaterialMiracleUsesBackToNormal").UnregisterAction();

            Svc.PluginInterface.GetIpcProvider<uint, uint, bool, object>("Artisan.ChangeExpertMinimumStepsBeforeMiracle").UnregisterAction();
            Svc.PluginInterface.GetIpcProvider<uint, object>("Artisan.SetTempExpertMinimumStepsBeforeMiracleBackToNormal").UnregisterAction();

            Svc.PluginInterface.GetIpcProvider<uint, bool, object>("Artisan.ChangeStandardMaxMaterialMiracleUses").UnregisterAction();
            Svc.PluginInterface.GetIpcProvider<object>("Artisan.SetTempStandardMaxMaterialMiracleUsesBackToNormal").UnregisterAction();

            Svc.PluginInterface.GetIpcProvider<uint, bool, object>("Artisan.ChangeStandardMinimumStepsBeforeMiracle").UnregisterAction();
            Svc.PluginInterface.GetIpcProvider<object>("Artisan.SetTempStandardMinimumStepsBeforeMiracleBackToNormal").UnregisterAction();

            Svc.PluginInterface.GetIpcProvider<List<(string, uint)>>("Artisan.ReturnMacroInfo").UnregisterFunc();
        }

        static bool GetEnduranceStatus()
        {
            return Endurance.Enable;
        }

        static void SetEnduranceStatus(bool s)
        {
            Endurance.ToggleEndurance(s);
        }

        static bool IsListRunning()
        {
            return CraftingListUI.Processing;
        }

        static bool IsListPaused()
        {
            return CraftingListUI.Processing && CraftingListFunctions.Paused;
        }

        static void SetListPause(bool s)
        {
            if (IsListPaused())
                CraftingListFunctions.Paused = s;
        }

        static bool GetStopRequest()
        {
            return StopCraftingRequest;
        }

        static void SetStopRequest(bool s)
        {
            if (s)
                DuoLog.Information(CraftingStrings.ArtisanHasBeenRequestedToStopBy);
            else
                DuoLog.Information(CraftingStrings.ArtisanHasBeenRequestedToRestartBy);

            StopCraftingRequest = s;
        }

        public unsafe static void CraftX(ushort recipeId, int amount)
        {
            if (LuminaSheets.RecipeSheet!.TryGetFirst(x => x.Value.RowId == recipeId, out var recipe))
            {
                PreCrafting.Tasks.Add((() => PreCrafting.TaskSelectRecipe(recipe.Value), TimeSpan.FromMilliseconds(500)));
                P.TM.Enqueue(() => PreCrafting.Tasks.Count == 0);
                P.TM.DelayNext(100);
                P.TM.Enqueue(() =>
                {
                    Endurance.IPCOverride = true;
                    Endurance.RecipeID = recipeId;
                    P.Config.CraftX = amount;
                    P.Config.CraftingX = true;
                    Endurance.ToggleEndurance(true);
                });
            }
            else
            {
                throw new Exception("RecipeID not found.");
            }
        }

        public static bool IsBusy()
        {
            return Endurance.Enable || CraftingListUI.Processing || P.TM.NumQueuedTasks > 0 || P.CTM.NumQueuedTasks > 0 || !(Crafting.CurState is Crafting.State.IdleBetween or Crafting.State.IdleNormal);
        }


        /// <summary>
        /// Changes the solver for a given recipe.
        /// </summary>
        /// <param name="recipeId">The recipe ID</param>
        /// <param name="solverName">Name of the solver as displayed in the UI. Note, if changing to a macro, you must include the "Macro: " part too.</param>
        /// <param name="temporary">If you only want the change to work until the plugin is reloaded.</param>
        public static void ChangeSolver(uint recipeId, string solverName, bool temporary)
        {
            var config = P.Config.RecipeConfigs.GetValueOrDefault(recipeId) ?? new();
            if (LuminaSheets.RecipeSheet.TryGetValue(recipeId, out var recipe))
            {
                var job = (Job)((uint)Job.CRP + recipe.CraftType.RowId);
                var stats = CharacterStats.GetBaseStatsForClassHeuristic(job);
                var craft = Crafting.BuildCraftStateForRecipe(stats, job, recipe);
                var solvers = CraftingProcessor.GetAvailableSolversForRecipe(craft, false);

                foreach (var solver in solvers)
                {
                    // The built-in solvers are shown under translated names, but callers know them by the English ones
                    var englishName = solver.Def switch
                    {
                        CraftingLogic.Solvers.StandardSolverDefinition => CraftingLogic.Solvers.StandardSolverDefinition.EnglishName,
                        CraftingLogic.Solvers.ExpertSolverDefinition => CraftingLogic.Solvers.ExpertSolverDefinition.EnglishName,
                        CraftingLogic.Solvers.RaphaelSolverDefintion => CraftingLogic.Solvers.RaphaelSolverDefintion.EnglishName,
                        CraftingLogic.Solvers.ProgressOnlySolverDefinition => CraftingLogic.Solvers.ProgressOnlySolverDefinition.EnglishName,
                        _ => solver.Name,
                    };
                    if (solver.Name == solverName || englishName == solverName)
                    {
                        if (temporary)
                        {
                            config.TempSolverType = solver.Def.GetType().FullName!;
                            config.TempSolverFlavour = solver.Flavour;
                            P.Config.RecipeConfigs[recipeId] = config;
                        }
                        else
                        {
                            config.SolverType = solver.Def.GetType().FullName!;
                            config.SolverFlavour = solver.Flavour;
                            P.Config.RecipeConfigs[recipeId] = config;
                            P.Config.Save();
                        }
                    }
                }
            }

        }

        /// <summary>
        /// Changes the food for a given recipe.
        /// </summary>
        /// <param name="recipeId">The RecipeId</param>
        /// <param name="FoodId">The Food ID of the item</param>
        /// <param name="HighQuality">High Quality Requirement</param>
        /// <param name="temporary">If you only want the change to work until the plugin is reloaded.</param>
        public static void ChangeFood(uint recipeId, uint FoodId, bool HighQuality, bool temporary)
        {
            var config = P.Config.RecipeConfigs.GetValueOrDefault(recipeId) ?? new();
            if (temporary)
            {
                config.TempRequiredFood = FoodId;
                config.TempFoodHQ = HighQuality;
                P.Config.RecipeConfigs[recipeId] = config;
            }
            else
            {
                config.requiredFood = FoodId;
                config.requiredFoodHQ = HighQuality;
                P.Config.RecipeConfigs[recipeId] = config;
                P.Config.Save();
            }

            var newConfig = P.Config.RecipeConfigs[recipeId];
            PluginLog.Debug($"Temp FoodId {newConfig.TempRequiredFood}\n" +
                            $"Temp HQ: {newConfig.TempFoodHQ}\n" +
                            $"FoodId: {newConfig.requiredFood}\n" +
                            $"Food HQ: {newConfig.requiredFoodHQ}\n" +
                            $"Actual Values:" +
                            $"Food Enabled: {newConfig.FoodEnabled}\n" +
                            $"Food ID: {newConfig.FoodName}\n" +
                            $"Food HQ: {newConfig.RequiredFoodHQ}");
        }

        /// <summary>
        /// Changes the Potion for a given recipe.
        /// </summary>
        /// <param name="recipeId">The RecipeId</param>
        /// <param name="PotionId">The Potion ID of the item</param>
        /// <param name="HighQuality">High Quality Requirement</param>
        /// <param name="temporary">If you only want the change to work until the plugin is reloaded.</param>
        public static void ChangePotion(uint recipeId, uint PotionId, bool HighQuality, bool temporary)
        {
            var config = P.Config.RecipeConfigs.GetValueOrDefault(recipeId) ?? new();
            if (temporary)
            {
                config.TempRequiredPotion = PotionId;
                config.TempPotionHQ = HighQuality;
                P.Config.RecipeConfigs[recipeId] = config;
            }
            else
            {
                config.requiredPotion = PotionId;
                config.requiredPotionHQ = HighQuality;
                P.Config.RecipeConfigs[recipeId] = config;
                P.Config.Save();
            }
        }

        /// <summary>
        /// Changes the Manual for a given recipe.
        /// </summary>
        /// <param name="recipeId">The RecipeId</param>
        /// <param name="ManualId">The Manual ID of the item</param>
        /// <param name="temporary">If you only want the change to work until the plugin is reloaded.</param>
        public static void ChangeManual(uint recipeId, uint ManualId, bool temporary)
        {
            var config = P.Config.RecipeConfigs.GetValueOrDefault(recipeId) ?? new();
            if (temporary)
            {
                config.TempRequiredManual = ManualId;
                P.Config.RecipeConfigs[recipeId] = config;
            }
            else
            {
                config.requiredManual = ManualId;
                P.Config.RecipeConfigs[recipeId] = config;
                P.Config.Save();
            }
        }

        /// <summary>
        /// Change the Squadron Manual for a given recipe
        /// </summary>
        /// <param name="recipeId"></param>
        /// <param name="SquadronManualId"></param>
        /// <param name="temporary"></param>
        public static void ChangeSquadronManual(uint recipeId, uint SquadronManualId, bool temporary)
        {
            var config = P.Config.RecipeConfigs.GetValueOrDefault(recipeId) ?? new();
            if (temporary)
            {
                config.TempRequiredSquadronManual = SquadronManualId;
                P.Config.RecipeConfigs[recipeId] = config;
            }
            else
            {
                config.requiredSquadronManual = SquadronManualId;
                P.Config.RecipeConfigs[recipeId] = config;
                P.Config.Save();
            }
        }

        /// <summary>
        /// Change the expert solver profile ID for a given recipe
        /// </summary>
        /// <param name="recipeId">The ID of the recipe to be changed</param>
        /// <param name="expertProfileId">The expert solver profile ID (or 0 to use global)</param>
        /// <param name="temporary">Whether to save this change to the config file</param>
        public static void ChangeExpertProfileID(uint recipeId, uint expertProfileId, bool temporary)
        {
            var config = P.Config.RecipeConfigs.GetValueOrDefault(recipeId) ?? new();
            if (temporary)
            {
                config.TempExpertProfileID = (int)expertProfileId;
                P.Config.RecipeConfigs[recipeId] = config;
            }
            else
            {
                config.expertProfileID = (int)expertProfileId;
                P.Config.RecipeConfigs[recipeId] = config;
                P.Config.Save();
            }
        }

        /// <summary>
        /// Change the expert solver's maximum Stellar Steady Hand uses for a given recipe
        /// </summary>
        /// <param name="recipeId">The ID of the recipe to be changed</param>
        /// <param name="maxSteadyUses">Number of Steady Hand uses (0 to disable)</param>
        /// <param name="temporary">Whether to save this change to the config file</param>
        public static void ChangeExpertMaxSteadyUses(uint recipeId, uint maxSteadyUses, bool temporary)
        {
            var config = P.Config.RecipeConfigs.GetValueOrDefault(recipeId) ?? new();
            if (temporary)
            {
                config.TempExpertMaxSteadyUses = maxSteadyUses;
                P.Config.RecipeConfigs[recipeId] = config;
            }
            else
            {
                config.expertMaxSteadyUses = maxSteadyUses;
                P.Config.RecipeConfigs[recipeId] = config;
                P.Config.Save();
            }
        }

        /// <summary>
        /// DEPRECATED: Please use ChangeExpertMaxMaterialMiracleUses
        /// </summary>
        /// <param name="recipeId">The ID of the recipe to be changed</param>
        /// <param name="useMiracle">Whether to use Material Miracle</param>
        /// <param name="temporary">Whether to save this change to the config file</param>
        [Obsolete("Deprecated; please use ChangeExpertMaxMaterialMiracleUses")]
        public static void ChangeExpertUseMaterialMiracle(uint recipeId, bool useMiracle, bool temporary)
        {
            var config = P.Config.RecipeConfigs.GetValueOrDefault(recipeId) ?? new();
            config.TempExpertUseMaterialMiracle = useMiracle;
            P.Config.RecipeConfigs[recipeId] = config;
            if (!temporary)
                P.Config.Save();
        }

        /// <summary>
        /// Change the expert solver's maximum Material Miracle uses for a given recipe
        /// </summary>
        /// <param name="recipeId">The ID of the recipe to be changed</param>
        /// <param name="maxMMUses">Number of Material Miracle uses (0 to disable)</param>
        /// <param name="temporary">Whether to save this change to the config file</param>
        public static void ChangeExpertMaxMaterialMiracleUses(uint recipeId, uint maxMMUses, bool temporary)
        {
            var config = P.Config.RecipeConfigs.GetValueOrDefault(recipeId) ?? new();
            if (temporary)
            {
                config.TempExpertMaxMaterialMiracleUses = maxMMUses;
                P.Config.RecipeConfigs[recipeId] = config;
            }
            else
            {
                config.expertMaxMaterialMiracleUses = maxMMUses;
                P.Config.RecipeConfigs[recipeId] = config;
                P.Config.Save();
            }
        }

        /// <summary>
        /// Change how many steps the expert solver should wait before using Material Miracle on a given recipe
        /// </summary>
        /// <param name="recipeId">The ID of the recipe to be changed</param>
        /// <param name="minMiracleSteps">How many steps the expert solver should wait before using Material Miracle</param>
        /// <param name="temporary">Whether to save this change to the config file</param>
        public static void ChangeExpertMinimumStepsBeforeMiracle(uint recipeId, uint minMiracleSteps, bool temporary)
        {
            var config = P.Config.RecipeConfigs.GetValueOrDefault(recipeId) ?? new();
            if (temporary)
            {
                config.TempExpertMinimumStepsBeforeMiracle = minMiracleSteps;
                P.Config.RecipeConfigs[recipeId] = config;
            }
            else
            {
                config.expertMinimumStepsBeforeMiracle = minMiracleSteps;
                P.Config.RecipeConfigs[recipeId] = config;
                P.Config.Save();
            }
        }

        /// <summary>
        /// Change the standard solver's maximum Material Miracle uses (applies to all recipes)
        /// </summary>
        /// <param name="maxMMUses">Number of Material Miracle uses (0 to disable)</param>
        /// <param name="temporary">Whether to save this change to the config file</param>
        public static void ChangeStandardMaxMaterialMiracleUses(uint maxMMUses, bool temporary)
        {
            if (temporary)
                P.Config.TempMaxMaterialMiracles = (int)maxMMUses;
            else
            {
                P.Config.MaxMaterialMiracles = (int)maxMMUses;
                P.Config.Save();
            }
        }

        /// <summary>
        /// Change how many steps the standard solver should wait before using Material Miracle (applies to all recipes)
        /// </summary>
        /// <param name="minMiracleSteps">How many steps the standard solver should wait before using Material Miracle</param>
        /// <param name="temporary">Whether to save this change to the config file</param>
        public static void ChangeStandardMinimumStepsBeforeMiracle(uint minMiracleSteps, bool temporary)
        {
            if (temporary)
                P.Config.TempMinimumStepsBeforeMiracle = (int)minMiracleSteps;
            else
            {
                P.Config.MinimumStepsBeforeMiracle = (int)minMiracleSteps;
                P.Config.Save();
            }
        }

        public static void SetTempSolverBackToNormal(uint recipeId)
        {
            var config = P.Config.RecipeConfigs.GetValueOrDefault(recipeId) ?? new();
            if (config.TempSolverFlavour != -1)
            {
                config.TempSolverFlavour = -1;
                config.TempSolverType = "";
            }
        }

        public static void SetTempFoodBackToNormal(uint recipeId)
        {
            var config = P.Config.RecipeConfigs.GetValueOrDefault(recipeId) ?? new();
            if (config.TempRequiredFood != 0)
            {
                config.TempRequiredFood = 0;
                config.TempFoodHQ = true;
            }
        }

        public static void SetTempPotionBackToNormal(uint recipeId)
        {
            var config = P.Config.RecipeConfigs.GetValueOrDefault(recipeId) ?? new();
            if (config.TempRequiredPotion != 0)
            {
                config.TempRequiredPotion = 0;
                config.TempPotionHQ = true;
            }
        }

        public static void SetTempManualBackToNormal(uint recipeId)
        {
            var config = P.Config.RecipeConfigs.GetValueOrDefault(recipeId) ?? new();
            if (config.TempRequiredManual != 0)
            {
                config.TempRequiredManual = 0;
            }
        }

        public static void SetTempSquadronManualBackToNormal(uint recipeId)
        {
            var config = P.Config.RecipeConfigs.GetValueOrDefault(recipeId) ?? new();
            if (config.TempRequiredSquadronManual != 0)
            {
                config.TempRequiredSquadronManual = 0;
            }
        }

        /// <summary>
        /// Returns a dictionary mapping each crafting list ID to its name.
        /// </summary>
        public static Dictionary<int, string> GetLists()
        {
            Dictionary<int, string> dict = P.Config.NewCraftingLists.ToDictionary(x => x.ID, x => x.Name ?? string.Empty);
            foreach (NewCraftingList premade in P.PremadeLists.PremadeCraftingLists)
            {
                dict.TryAdd(premade.ID, premade.Name ?? string.Empty);
            }

            return dict;
        }

        public static uint GetRelicToolListId(int stepOrdinal, uint craftTypeSlot)
        {
            return RelicToolPremadeLists.TryGetListId(stepOrdinal, craftTypeSlot, out uint listId) ? listId : 0;
        }

        public static void StartListById(int listId)
        {
            if (CraftingListUI.Processing)
                throw new Exception("Unable to process list while already processing.");

            var list = P.Config.NewCraftingLists.FirstOrDefault(x => x.ID == listId) ?? P.PremadeLists.PremadeCraftingLists.FirstOrDefault(x => x.ID == listId) ?? null;
            if (list == null)
                throw new Exception("List ID does not exist.");

            if (Endurance.Enable)
                throw new Exception("Cannot start list while Repeat Crafting (Endurance) is active. Please stop it and try again.");

            CraftingListUI.selectedList = list;
            CraftingListUI.StartList();
        }

        public static void SetTempExpertProfileIDBackToNormal(uint recipeId)
        {
            var config = P.Config.RecipeConfigs.GetValueOrDefault(recipeId) ?? new();
            if (config.TempExpertProfileID != null)
                config.TempExpertProfileID = null;
        }

        public static void SetTempExpertMaxSteadyUsesBackToNormal(uint recipeId)
        {
            var config = P.Config.RecipeConfigs.GetValueOrDefault(recipeId) ?? new();
            if (config.TempExpertMaxSteadyUses != null)
                config.TempExpertMaxSteadyUses = null;
        }

        [Obsolete("Deprecated; please use SetTempExpertMaxMaterialMiracleUsesBackToNormal")]
        public static void SetTempExpertUseMaterialMiracleBackToNormal(uint recipeId)
        {
            var config = P.Config.RecipeConfigs.GetValueOrDefault(recipeId) ?? new();
            if (config.TempExpertUseMaterialMiracle != null)
                config.TempExpertUseMaterialMiracle = null;
        }

        public static void SetTempExpertMaxMaterialMiracleUsesBackToNormal(uint recipeId)
        {
            var config = P.Config.RecipeConfigs.GetValueOrDefault(recipeId) ?? new();
            if (config.TempExpertMaxMaterialMiracleUses != null)
                config.TempExpertMaxMaterialMiracleUses = null;
        }

        public static void SetTempExpertMinimumStepsBeforeMiracleBackToNormal(uint recipeId)
        {
            var config = P.Config.RecipeConfigs.GetValueOrDefault(recipeId) ?? new();
            if (config.TempExpertMinimumStepsBeforeMiracle != null)
                config.TempExpertMinimumStepsBeforeMiracle = null;
        }

        public static void SetTempStandardMaxMaterialMiracleUsesBackToNormal()
        {
            if (P.Config.TempMaxMaterialMiracles != null)
                P.Config.TempMaxMaterialMiracles = null;
        }

        public static void SetTempStandardMinimumStepsBeforeMiracleBackToNormal()
        {
            if (P.Config.TempMinimumStepsBeforeMiracle != null)
                P.Config.TempMinimumStepsBeforeMiracle = null;
        }

        /// <summary>
        /// Returns a list of all currently existing macro's, with the Id + Name attached to them. 
        /// </summary>
        /// <returns></returns>
        public static List<(string, int)> ReturnMacroInfo()
        {
            List<(string, int)> macros = new();

            var macroList = P.Config.MacroSolverConfig.Macros;
            if (macroList.Count > 0)
            {
                foreach (var macro in macroList)
                    macros.Add(new(macro.Name, macro.ID));
            }

            return macros;
        }

        public enum ArtisanMode
        {
            None = 0,
            Endurance = 1,
            Lists = 2,
        }
    }
}
