using Artisan.CraftingLists;
using Artisan.CraftingLogic;
using Artisan.CraftingLogic.Solvers;
using Artisan.GameInterop;
using Artisan.UI.Tables;
using Dalamud.Configuration;
using ECommons.DalamudServices;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Artisan
{
    [Serializable]
    public class Configuration : IPluginConfiguration
    {
        /// <summary>The config layout this build writes; older files are brought up to it by <see cref="ConvertConfig"/>.</summary>
        public const int CurrentVersion = 5;
        public int Version { get; set; } = CurrentVersion;
        public bool AutoMode
        {
            get => autoMode;
            set
            {
                if (value)
                {
                    ActionManagerEx.UseSkill(CraftingProcessor.NextRec.Action);
                }
                autoMode = value;
            }
        }

        public int MaxMaterialMiracles = 0;
        public int MinimumStepsBeforeMiracle = 10;
        [NonSerialized]
        public int? TempMaxMaterialMiracles = null;
        [NonSerialized]
        public int? TempMinimumStepsBeforeMiracle = null;
        public int StandardMMUses => TempMaxMaterialMiracles ?? MaxMaterialMiracles;
        public int StandardMMSteps => TempMinimumStepsBeforeMiracle ?? MinimumStepsBeforeMiracle;
        public int MaxPercentage = 100;
        /// <summary>The standard solver tries other actions and plays each craft out before choosing, rather than going by its rules alone.</summary>
        public bool StandardSolverLookahead = true;
        /// <summary>How the standard solver starts a craft that goes for quality.</summary>
        public StandardOpener StandardOpener = StandardOpener.MuscleMemory;
        public bool ExpertSolverLookahead = true;
        public bool UseTricksGood = false;
        public int MaxIQPrepTouch = 10;
        public bool UseTricksExcellent = false;
        public bool UseSpecialist = false;
        public bool DisableHighlightedAction = false;
        public bool AcknowledgeExpertSettings = false;
        //public bool UseNativeButtons = true;

        public ExpertSolverSettings ExpertSolverConfig = new(); // the global expert profile/settings
        public ExpertSolverProfiles ExpertSolverProfiles = new(); // handles all expert profiles, including the global one
        public MacroSolverSettings MacroSolverConfig = new();

        public Dictionary<uint, RecipeConfig> RecipeConfigs = new();

        public List<CraftingList> CraftingLists { get; set; } = new();
        public List<NewCraftingList> NewCraftingLists { get; set; } = new();

        public bool ReplicateMacroDelay = false;
        public int AutoDelay = 0;
        public bool DelayRecommendation = false;
        public int RecommendationDelay = 0;
        public bool AbortIfNoFoodPot = false;
        public bool Repair = false;
        public bool PrioritizeRepairNPC = false;
        public bool DisableEnduranceNoRepair = false;
        public bool DisableListsNoRepair = false;
        public bool QuickSynthMode = false;
        /// <summary>How strongly the hotbar highlight animates: 0 is a still frame, 1 the standard, up to 4.</summary>
        public float HighlightIntensity = 1f;
        public bool DisableToasts = false;
        /// <summary>Where the recommendation toast sits: the middle of its top edge, as a fraction of the screen.</summary>
        public System.Numerics.Vector2 ToastAnchor = new(0.5f, 0.18f);
        /// <summary>How many seconds the recommendation toast stays on screen.</summary>
        public float ToastDuration = 2.2f;
        /// <summary>The size the list editor was last left at, before UI scaling. New editors open at it.</summary>
        public System.Numerics.Vector2 ListEditorSize = new(1000, 600);

        /// <summary>Language code for Artisan's own text. Empty follows Dalamud's UI language.</summary>
        public string Language = string.Empty;
        /// <summary>Language code for text taken from the game's own data. Empty follows Artisan's language.</summary>
        public string GameLanguage = string.Empty;
        public bool ShowOnlyCraftable = false;
        public bool ShowOnlyCraftableRetainers = false;
        public bool Materia = false;
        public bool LockMiniMenuR = true;
        public int ConsumableLevelGapDifference = 10;

        public bool EnduranceStopFail = false;
        public bool EnduranceStopNQ = false;

        public int RepairPercent = 50;

        public Dictionary<ulong, ulong> RetainerIDs = new Dictionary<ulong, ulong>();
        public HashSet<ulong> UnavailableRetainerIDs = new HashSet<ulong>();

        [NonSerialized]
        public bool CraftingX = false;

        public bool MaxQuantityMode = false;
        public bool HideQuestHelper = false;
        /// <summary>The accent colour of Artisan's theme; one of <see cref="UI.Theme.AccentPresets"/> unless edited by hand.</summary>
        public System.Numerics.Vector4 AccentColor = new(1f, 0.451f, 0.345f, 1f); // coral #FF7358
        /// <summary>Use the light palette of Artisan's theme instead of the dark one.</summary>
        public bool LightMode = false;
        /// <summary>How tightly Artisan's windows are laid out.</summary>
        public UI.UiSpacing UiSpacing = UI.UiSpacing.Comfortable;
        public bool RequestToStopDuty = false;
        public bool RequestToResumeDuty = false;
        public int RequestToResumeDelay = 5;
        public bool UseDoNextX = true;
        public int DoNextXAmount = 15;

        public bool UseConsumablesTrial = false;
        public bool UseConsumablesQuickSynth = false;
        /// <summary>
        ///     When something set to quick synth can't be yet (the recipe has never been crafted), make that first
        ///     normal craft with the Progress Only solver rather than the item's own, then quick synth the rest.
        /// </summary>
        public bool ProgressOnlyToUnlockQuickSynth = false;

        /// <summary>A box around a crystal in the crafting log when there aren't enough of it for the selected recipe.</summary>
        public bool HighlightMissingCrystals = true;

        // How long quick synthesis has been taking, kept by QuickSynthTiming so estimates start from them (0 until measured)
        public double QuickSynthGapSeconds = 0; // between batches of one run (an earlier version also counted the player's own restarts)
        public double QuickSynthFirstSeconds = 0;
        public double QuickSynthItemSeconds = 0;
        public double QuickSynthTailSeconds = 0;

        // How crafts with a solver have been going against prediction, kept by CraftTiming (0 until measured)
        public double CraftPace = 0;
        public double CraftGapSeconds = 0;
        public RecipeConfig DefaultConsumables = new(){
            requiredFood = RecipeConfig.Disabled,
            requiredPotion = RecipeConfig.Disabled,
            requiredManual = RecipeConfig.Disabled,
            requiredSquadronManual = RecipeConfig.Disabled,
            requiredFoodHQ = false,
            requiredPotionHQ = false
        };


        public bool PlaySoundFinishEndurance = false;
        public bool PlaySoundFinishList = false;
        public bool PlaySoundError = false;

        public float SoundVolume = 0.25f;

        public bool DefaultListMateria = false;
        public bool DefaultListSkip = false;
        public bool DefaultListRepair = false;
        public int DefaultListRepairPercent = 50;
        public bool DefaultListQuickSynth = false;
        public bool DefaultAdjustQuantities = true;
        public bool ResetTimesToAdd = false;
        public bool ListProgressBarsFinishedOnly = false;
        public bool SkipMacroStepIfUnable = false;
        public bool DisableAllaganTools = false;
        public bool DisableMacroArtisanRecommendation = false;
        public bool HideContextMenus = false;
        public int ContextMenuLoops = 1;
        public float ListCraftThrottle2 = 1f;

        public bool DefaultHideInventoryColumn = false;
        public bool DefaultHideRetainerColumn = false;
        public bool DefaultHideRemainingColumn = false;
        public bool DefaultHideCraftableColumn = false;
        public bool DefaultHideCraftableCountColumn = false;
        public bool DefaultHideCraftItemsColumn = false;
        public bool DefaultHideCategoryColumn = false;
        public bool DefaultHideGatherLocationColumn = false;
        public bool DefaultHideIdColumn = false;

        /// <summary>Show the list editor's ingredients as the classic table rather than grouped cards.</summary>
        public bool IngredientsTableView = false;
        /// <summary>Group the ingredients view's gathered items under the zone they're gathered in.</summary>
        public bool IngredientsGatheredByLocation = false;
        /// <summary>Group the ingredients view's fish under the zone they're caught in.</summary>
        public bool IngredientsFishByLocation = false;
        /// <summary>Show only the header and status card in the window shown while crafting.</summary>
        public bool CraftingWindowCompact = false;

        public bool DefaultColourValidation = false;
        public bool DefaultHQCrafts = false;

        public bool UseUniversalis = false;
        public bool UniversalisOnDemand = false;

        public int SolverCollectibleMode = 3;
        public ItemFilter ShowItemsV1 { get; set; } = ItemFilter.All;

        public bool PinMiniMenu = false;

        public bool DontEquipItems = false;

        [NonSerialized]
        public int CraftX = 0;

        [NonSerialized]
        private bool autoMode = false;

        public bool ViewedEnduranceMessage = false;

        public float SimulatorActionSize = 40f;
        public bool SimulatorHoverMode = true;
        public bool HideRecipeWindowSimulator = false;
        public bool CompactMiniMenu = false;
        /// <summary>The <see cref="UI.PatchNotesWindow.NotesId"/> of the newest patch notes read; the pop-up shows when it isn't the newest listed.</summary>
        public string PatchNotesSeen = string.Empty;
        /// <summary>Open the patch notes by themselves the first time Artisan loads after an update with new notes.</summary>
        public bool ShowPatchNotesOnUpdate = true;
        public bool DisableSimulatorActionTooltips = false;

        public bool ReplaceSearch = true;
        public RaphaelSolverSettings RaphaelSolverConfig = new();
        public ConcurrentDictionary<string, MacroSolverSettings.Macro> RaphaelSolverCacheV5 = [];
        public bool RaphaelV5Converted = false;
        public bool ShowLevelingRecipeProgress = true;
        public bool ShowOtherRecipeProgress = true;
        public bool ExitCraftStanceEndurance = true;

        [NonSerialized]
        public TrackConditions DebugTrackConditions = new TrackConditions();
        public bool DebugTrackConditionData = false;

        [NonSerialized]
        public readonly DirectoryInfo ConfigDirectory;

        public Configuration()
        {
            ConfigDirectory = Svc.PluginInterface.ConfigDirectory;
            try
            {
                Directory.CreateDirectory(ConfigDirectory.FullName);
            }
            catch (Exception e)
            {
                Svc.Log.Error($"Could not create config directory \"{ConfigDirectory.FullName}\":\n{e}");
            }
        }

        private const int SaveDelayMs = 250;
        private const int SaveRetryMs = 2000;
        private const int SaveRetries = 3;

        [NonSerialized]
        private long saveAt; // when to save, or 0
        [NonSerialized]
        private bool savePending; // to go with the next save
        [NonSerialized]
        private Task saving = Task.CompletedTask;
        [NonSerialized]
        private int saveFailures;

        // Written in the background shortly after, so several in a row (a slider being dragged) make one
        public void Save()
        {
            if (saveAt == 0)
                saveAt = Environment.TickCount64 + SaveDelayMs;
        }

        /// <summary>For changes that can wait: saved along with the next that can't, or at logout or unload.</summary>
        public void SaveLater() => savePending = true;

        /// <summary>Starts a save that's due. Every frame, on the game thread.</summary>
        public void UpdateSaving()
        {
            if (saveAt == 0 || Environment.TickCount64 < saveAt || !saving.IsCompleted)
                return;
            if (TakeSnapshot() is { } write)
                saving = Task.Run(() => TryWrite(write));
        }

        /// <summary>Saves anything outstanding before returning.</summary>
        public void FlushSaves()
        {
            saving.Wait();
            if ((saveAt != 0 || savePending) && TakeSnapshot() is { } write)
                TryWrite(write);
        }

        /// <summary>Copies what's to be saved, so it can be written while the game goes on changing it.</summary>
        private Action? TakeSnapshot()
        {
            saveAt = 0;
            savePending = false;
            try
            {
                // The collections are copied, as one changing partway through would fail the save. What's in them isn't: a
                // value changing just means it's saved again.
                var copy = (Configuration)MemberwiseClone();
                copy.RecipeConfigs = new(RecipeConfigs);
                copy.CraftingLists = CraftingLists.ToList();
                copy.NewCraftingLists = NewCraftingLists.Select(x => x.Copy()).ToList();
                copy.MacroSolverConfig = new() { Macros = MacroSolverConfig.Macros.Select(x => x.Copy()).ToList() };
                copy.ExpertSolverProfiles = new() { ExpertProfiles = ExpertSolverProfiles.ExpertProfiles.ToList() };
                copy.RetainerIDs = new(RetainerIDs);
                copy.UnavailableRetainerIDs = new(UnavailableRetainerIDs);
                var writeRaphael = RaphaelCache.PrepareWrite(this);
                return () =>
                {
                    Svc.PluginInterface.SavePluginConfig(copy);
                    writeRaphael?.Invoke();
                };
            }
            catch (Exception e)
            {
                SaveFailed(e);
                return null;
            }
        }

        private void TryWrite(Action write)
        {
            try
            {
                write();
                saveFailures = 0;
            }
            catch (Exception e)
            {
                SaveFailed(e);
            }
        }

        private void SaveFailed(Exception e)
        {
            Svc.Log.Error(e, "Failed to save the config");
            if (++saveFailures <= SaveRetries)
                saveAt = Environment.TickCount64 + SaveRetryMs;
        }

        public static Configuration Load()
        {
            var fallback = Svc.PluginInterface.GetPluginConfig() as Configuration ?? new();

            // Fresh install: nothing to read yet, the file gets written on the first save.
            if (!File.Exists(Svc.PluginInterface.ConfigFile.FullName))
            {
                // Nothing has changed for someone who has only just arrived
                fallback.PatchNotesSeen = UI.PatchNotesWindow.NotesId;
                return fallback;
            }

            try
            {
                var contents = File.ReadAllText(Svc.PluginInterface.ConfigFile.FullName);
                var json = JObject.Parse(contents);
                var version = (int?)json["Version"] ?? 0;
                ConvertConfig(json, version);
                // Converted once: saved from here on as the current layout, so the steps above don't run again
                json["Version"] = Math.Max(version, CurrentVersion);
                var loadedConfig = json.ToObject<Configuration>() ?? new();

                RaphaelCache.LoadRaphaelCache(loadedConfig, false);

                return loadedConfig;
            }
            catch (Exception e)
            {
                Svc.Log.Error($"Failed to load config from {Svc.PluginInterface.ConfigFile.FullName}: {e}");
                // The next save writes the fallback over the file, so keep a copy of what couldn't be read
                try
                {
                    var backup = $"{Svc.PluginInterface.ConfigFile.FullName}.{DateTime.Now:yyyyMMdd-HHmmss}.bak";
                    File.Copy(Svc.PluginInterface.ConfigFile.FullName, backup, false);
                    Svc.Log.Warning($"Kept a copy of the unreadable config at {backup}");
                }
                catch (Exception copyError)
                {
                    Svc.Log.Error($"Could not back up the unreadable config: {copyError}");
                }
                return fallback;
            }
        }

        private static void ConvertConfig(JObject json, int version)
        {
            if (version <= 0)
            {
                var userMacros = json["UserMacros"] as JArray;
                if (userMacros != null)
                {
                    foreach (var m in userMacros)
                    {
                        m["Options"] = m["MacroOptions"];
                        var actions = m["MacroActions"] as JArray;
                        if (actions != null)
                        {
                            var stepopts = m["MacroStepOptions"] as JArray;
                            var steps = new JArray();
                            for (int i = 0; i < actions.Count; ++i)
                            {
                                var step = stepopts != null && i < stepopts.Count ? stepopts[i] : new JObject();
                                step["Action"] = actions[i];
                                steps.Add(step);
                            }
                            m["Steps"] = steps;
                        }
                    }
                    json["MacroSolverConfig"] = new JObject() { { "Macros", userMacros } };
                }

                var irm = json["IRM"] as JObject;
                if (irm != null)
                {
                    var cvt = new JObject();
                    foreach (var (k, v) in irm)
                    {
                        if (k == "$type")
                            continue;
                        var c = new JObject();
                        c["SolverType"] = typeof(MacroSolverDefinition).FullName;
                        c["SolverFlavour"] = v;
                        cvt[k] = c;
                    }
                    json["RecipeConfigs"] = cvt;
                }
            }

            if (version <= 2)
            {
                // The ingredients table gained a Desynthesis source filter; saved filters from before it should show it
                if (json["ShowItemsV1"] is JValue { Type: JTokenType.Integer } filter)
                    json["ShowItemsV1"] = (long)filter | (long)UI.Tables.ItemFilter.Desynthesis;
            }

            if (version <= 3)
            {
                // ...and then Gardening, Other sources and Special content
                if (json["ShowItemsV1"] is JValue { Type: JTokenType.Integer } filter)
                    json["ShowItemsV1"] = (long)filter | (long)(UI.Tables.ItemFilter.Gardening | UI.Tables.ItemFilter.OtherSources | UI.Tables.ItemFilter.SpecialContent);
            }

            if (version <= 4)
            {
                // "Start crafts with Reflect" became one of the three opener choices
                if ((bool?)json["UseQualityStarter"] == true)
                    json["StandardOpener"] = (int)StandardOpener.Reflect;
                json.Remove("UseQualityStarter");
            }
        }
    }

    /// <summary>The action the standard solver opens a quality craft with.</summary>
    public enum StandardOpener
    {
        MuscleMemory,
        Reflect,
        /// <summary>Plays the craft out after both and picks whichever reaches the quality target more often.</summary>
        Dynamic,
    }
}
