global using Player = ECommons.GameHelpers.Player;
using Artisan.Autocraft;
using Artisan.ContextMenus;
using Artisan.CraftingLists;
using Artisan.CraftingLogic;
using Artisan.CraftingLogic.Solvers;
using Artisan.GameInterop;
using Artisan.IPC;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using Artisan.UI;
using Artisan.UI.KTK;
using Artisan.Universalis;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using ECommons;
using ECommons.Automation.LegacyTaskManager;
using ECommons.DalamudServices;
using ECommons.Logging;
using KamiToolKit;
using PunishLib;
using System;
using System.Linq;

namespace Artisan;

public unsafe class Artisan : IDalamudPlugin
{
    public string Name => "Artisan";
    private const string commandName = "/artisan";
    internal static Artisan P = null!;
    internal PluginUI? PluginUi;
    internal RecipeNoteIngredientSelector? IngredientSelector;
    internal WindowSystem ws;
    internal Configuration Config;
    internal CraftingWindow cw;
    internal RecipeInformation ri;
    internal TaskManager TM;
    internal TaskManager CTM;
    internal UI.IconCache Icons;
    internal UniversalisClient UniversalsisClient;
    internal NativeCraftAll? NCA;
    internal NativeListButtons? NLB;
    internal NativeActionHighlight? ActionHighlights;
    internal NativeCrystalHighlight? CrystalHighlights;
    internal PremadeLists PremadeLists;
    internal AutoRetainerIPC? AutoRetainerIPC;


    public Artisan(IDalamudPluginInterface pluginInterface)
    {
        ECommonsMain.Init(pluginInterface, this, Module.DalamudReflector);
        PunishLibMain.Init(pluginInterface, "Artisan", new AboutPlugin() { Sponsor = "https://ko-fi.com/taurenkey" });
        KamiToolKitLibrary.InitializeAsync(pluginInterface);
        P = this;

        LuminaSheets.Init();
        Vendors.Warm();
        MonsterDrops.Warm();
        Desynthesis.Warm();
        OtherSources.Warm();
        P.Config = Configuration.Load();
        Localization.Init();

        TM = new();
        CTM = new();
#if !DEBUG
        TM.ShowDebug = false;
        CTM.ShowDebug = false;
#endif
        ws = new();
        ri = new();
        Icons = new(Svc.Texture);
        Config = P.Config;
        PluginUi = new();
        PremadeLists = new();
        AutoRetainerIPC = new();

        Svc.Commands.AddHandler(commandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Opens the Artisan menu.\n" +
            "/artisan lists → Open Lists.\n" +
            "/artisan lists <ID> → Opens specific list by ID.\n" +
            "/artisan lists <ID> start → Starts specific list by ID.\n" +
            "/artisan macros → Open Macros.\n" +
            "/artisan macros <ID> → Opens specific macro by ID.\n" +
            "/artisan repeat → Open Repeat Crafting.\n" +
            "/artisan repeat start|stop → Starts or stops Repeat Crafting (also works as /artisan endurance).\n" +
            "/artisan settings → Open Settings.\n" +
            "/artisan workshops → Open FC Workshops.\n" +
            "/artisan builder → Open List Builder.\n" +
            "/artisan automode → Toggles Automatic Action Execution Mode on/off.",
            ShowInHelp = true,
        });

        Svc.PluginInterface.UiBuilder.Draw += ws.Draw;
        Svc.PluginInterface.UiBuilder.OpenConfigUi += DrawConfigUI;
        Svc.PluginInterface.UiBuilder.OpenMainUi += DrawConfigUI;

        CraftingProcessor.Setup();
        ConsumableChecker.Init();
        Endurance.Init();
        try
        {
            IngredientSelector = new RecipeNoteIngredientSelector(Svc.Hook, Svc.Log);
        }
        catch (Exception ex)
        {
            // The signature is build-specific; without it only item-selection ingredients are affected.
            Svc.Log.Error(ex, "Failed to set up the RecipeNote ingredient selector.");
        }
        IPC.IPC.Init();
        Feesh.Init();
        Knightshopper.Init();
        VNavmesh.Init();
        RetainerInfo.Init();
        CraftingListContextMenu.Init();
        UniversalsisClient = new();

        EnduranceCraftWatcher.Setup();
        QuickSynthTiming.Setup();
        ws.AddWindow(RecipeWindowUI.Create());
        ws.AddWindow(RecipeWindowUI.AddCraftMenuWindow());
        ws.AddWindow(RecipeWindowUI.AddCosmicCraftMenuWindow());
        ws.AddWindow(new ProcessingWindow());
        ws.AddWindow(new ListPreflightWindow());
        ws.AddWindow(new BellPromptWindow());
        ws.AddWindow(new PatchNotesWindow());
        ws.AddWindow(new VendorWindow());
        UI.Fonts.Init();
        ws.AddWindow(new MonsterWindow());
        ws.AddWindow(new DesynthWindow());
        ws.AddWindow(new SourcesWindow());
        ws.AddWindow(new QuestHelper());
        cw = new();
        ws.AddWindow(cw);

        Svc.Framework.Update += OnFrameworkUpdate;
        Svc.ClientState.Logout += OnLogout;
        Svc.ClientState.Login += OnLogin;
        Svc.Condition.ConditionChange += Condition_ConditionChange;

        PluginUi.OpenWindow = OpenWindow.Main;  
        Svc.Framework.RunOnFrameworkThread(() => { NCA = new(); NLB = new(); ActionHighlights = new(); CrystalHighlights = new(); });
        ConvertCraftingLists();
    }

    private void OnLogout(int type, int code)
    {
        P.Config.FlushSaves();
        Endurance.ToggleEndurance(false);
        CraftingListUI.Processing = false;
        RaphaelCache.Clear();
        Crafting.CurState = Crafting.State.InvalidState;

        Svc.Log.Debug($"Cleared out states due to logging in/out. Type: {type}, Code: {code}");
    }

    private void ConvertCraftingLists()
    {
        foreach (var list in P.Config.CraftingLists)
        {
            if (!P.Config.NewCraftingLists.Any(x => x.ID == list.ID))
            {
                NewCraftingList nl = new()
                {
                    ID = list.ID,
                    Name = list.Name,
                    Materia = list.Materia,
                    AddAsQuickSynth = list.AddAsQuickSynth,
                    Repair = list.Repair,
                    RepairPercent = list.RepairPercent,
                    SkipIfEnough = list.SkipIfEnough,
                    SkipLiteral = list.SkipLiteral,
                };

                foreach (var item in list.Items.Distinct())
                {
                    ListItem listItem = new ListItem();
                    var qty = list.Items.Count(x => x == item);
                    listItem.ID = item;
                    listItem.Quantity = qty;
                    if (list.ListItemOptions.TryGetValue(item, out var opts))
                    {
                        listItem.ListItemOptions = opts;
                    }
                    nl.Recipes.Add(listItem);
                }

                P.Config.NewCraftingLists.Add(nl);
                P.Config.Save();
            }
        }

        P.Config.CraftingLists.Clear();
        P.Config.Save();
    }


    private void Condition_ConditionChange(ConditionFlag flag, bool value)
    {

        if (P.Config.RequestToStopDuty)
        {
            if (flag == ConditionFlag.WaitingForDutyFinder && value)
            {
                IPC.IPC.StopCraftingRequest = true;
                PreCrafting.Tasks.Clear();
                PreCrafting.Tasks.Add((() => PreCrafting.TaskExitCraft(), default));
            }

            if (flag == ConditionFlag.BoundByDuty && !value && IPC.IPC.StopCraftingRequest && P.Config.RequestToResumeDuty)
            {
                var resumeDelay = P.Config.RequestToResumeDelay;
                Svc.Framework.RunOnTick(() => { IPC.IPC.StopCraftingRequest = false; }, TimeSpan.FromSeconds(resumeDelay));
            }
        }
    }

    private void OnLogin()
    {
        OnLogout(0, 0);
        P.TM.Enqueue(() => Player.Available);
        P.TM.Enqueue(() => RaphaelCache.LoadRaphaelCache(P.Config, false));
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        P.Config.UpdateSaving();

        if (!Svc.ClientState.IsLoggedIn)
        {
            Endurance.ToggleEndurance(false);
            CraftingListUI.Processing = false;
            return;
        }

        CharacterInfo.UpdateCharaStats();
        Crafting.Update();
        //SimpleTweaks.DisableImprovedLogTweak();
        PreCrafting.Update();
        Endurance.Update();

        if (cw.RepeatTrial && !Endurance.Enable)
        {
            Operations.RepeatTrialCraft();
        }

        PluginUi.CraftingVisible = Crafting.CurState is not Crafting.State.IdleNormal and not Crafting.State.IdleBetween;

        if (!Endurance.Enable)
            Endurance.DrawRecipeData();

        var raphFinishedTasks = RaphaelCache.Tasks
            .Where(x => x.Value.Task.IsCompleted || x.Value.Task.IsFaulted || x.Value.Task.IsCanceled)
            .ToList();

        foreach (var key in raphFinishedTasks)
        {
            RaphaelCache.Tasks.Remove(key);
        }
    }

    public void Dispose()
    {
        Config?.FlushSaves();
        PluginUi.Dispose();
        Localization.Dispose();
        UI.AccentLogo.Dispose();
        Icons?.Dispose();

        Svc.Commands.RemoveHandler(commandName);
        Svc.PluginInterface.UiBuilder.OpenConfigUi -= DrawConfigUI;
        Svc.PluginInterface.UiBuilder.Draw -= ws.Draw;
        Svc.PluginInterface.UiBuilder.OpenMainUi -= DrawConfigUI;
        cw?.Dispose();
        ri?.Dispose();
        UI.Fonts.Dispose();
        ws?.RemoveAllWindows();
        ws = null!;

        AutoRetainerIPC?.Dispose();

        EnduranceCraftWatcher.Dispose();
        QuickSynthTiming.Dispose();
        PreCrafting.Dispose();
        CraftingProcessor.Dispose();
        Crafting.Dispose();

        LuminaSheets.Dispose();

        CraftingListContextMenu.Dispose();
        UniversalsisClient.Dispose();

        Svc.Condition.ConditionChange -= Condition_ConditionChange;
        Svc.Framework.Update -= OnFrameworkUpdate;
        Svc.ClientState.Logout -= OnLogout;
        Svc.ClientState.Login -= OnLogin;
        Endurance.Dispose();
        IngredientSelector?.Dispose();
        RetainerInfo.Dispose();
        IPC.IPC.Dispose();
        Feesh.Dispose();
        Knightshopper.Dispose();
        BellPromptWindow.Cancel();
        ListPreflightWindow.StopWatchingRestock();

        ECommonsMain.Dispose();
        NCA?.Dispose(true);
        NLB?.Dispose();
        ActionHighlights?.Dispose();
        ActionHighlights = null;
        CrystalHighlights?.Dispose();
        CrystalHighlights = null;
        KamiToolKitLibrary.Dispose();
        P = null!;
    }

    private void OnCommand(string command, string args)
    {
        var subcommands = args.Split(' ');

        if (subcommands.Length == 0)
        {
            PluginUi.IsOpen = !PluginUi.IsOpen;
            return;
        }

        var firstArg = subcommands[0];

        if (firstArg.ToLower() == "automode")
        {
            P.Config.AutoMode = !P.Config.AutoMode;
            P.Config.Save();
            return;
        }
        if (subcommands.Length >= 2)
        {
            if (firstArg.ToLower() == "lists")
            {
                if (!CraftingListUI.Processing)
                {
                    if (int.TryParse(subcommands[1], out int id))
                    {
                        if (P.Config.NewCraftingLists.TryGetFirst(x => x.ID == id, out var list))
                        {
                            if (subcommands.Length >= 3 && subcommands[2].ToLower() == "start")
                            {
                                if (!Endurance.Enable)
                                {
                                    CraftingListUI.selectedList = P.Config.NewCraftingLists.First(x => x.ID == id);
                                    CraftingListUI.StartList();
                                    return;
                                }
                            }
                            else
                            {
                                ListEditor editor = new(list);
                                return;
                            }
                        }
                        else
                        {
                            DuoLog.Error(CraftingStrings.ListIDDoesNotExist);
                            return;
                        }
                    }
                    else
                    {
                        DuoLog.Error(CraftingStrings.UnableToParseIDAsANumber);
                        return;
                    }
                }
                else
                {
                    DuoLog.Error(CraftingStrings.UnableToOpenListWhilstProcessing);
                    return;
                }
            }

            if (firstArg.ToLower() == "macros")
            {
                if (Crafting.CurState is Crafting.State.IdleNormal or Crafting.State.IdleBetween)
                {
                    if (int.TryParse(subcommands[1], out int id))
                    {
                        var macro = P.Config.MacroSolverConfig.FindMacro(id);
                        if (macro != null)
                        {
                            MacroEditor editor = new(macro);
                            return;
                        }
                        else
                        {
                            DuoLog.Error(CraftingStrings.MacroIDDoesNotExist);
                            return;
                        }
                    }
                    else
                    {
                        DuoLog.Error(CraftingStrings.UnableToParseIDAsANumber);
                        return;
                    }
                }
                else
                {
                    DuoLog.Error(CraftingStrings.UnableToOpenEditMacrosWhilstCrafting);
                    return;
                }
            }

            if (firstArg.ToLower() is "endurance" or "repeat")
            {
                if (subcommands[1].ToLower() is "start")
                {
                    if (CraftingListUI.Processing)
                    {
                        DuoLog.Error(CraftingStrings.CannotStartEnduranceWhilstProcessingAList);
                        return;
                    }
                    if (Endurance.RecipeID == 0)
                    {
                        DuoLog.Error(CraftingStrings.CannotStartEnduranceWithoutSettingARecipe);
                        return;
                    }
                    if (!CraftingListFunctions.HasItemsForRecipe(Endurance.RecipeID))
                    {
                        DuoLog.Error(CraftingStrings.CannotStartEnduranceAsYouDoNot);
                        return;
                    }

                    if (!CraftingListUI.Processing && Endurance.RecipeID != 0)
                    {
                        Endurance.ToggleEndurance(true);
                        return;
                    }
                }

                if (subcommands[1].ToLower() is "stop")
                {
                    if (!Endurance.Enable)
                    {
                        DuoLog.Error(CraftingStrings.EnduranceIsNotRunningSoCannotBe);
                        return;
                    }
                    if (Endurance.Enable)
                    {
                        Endurance.StopByPlayer();
                        return;
                    }
                }
            }
        }

        PluginUi.IsOpen = !PluginUi.IsOpen;
        PluginUi.OpenWindow = firstArg.ToLower() switch
        {
            "lists" => OpenWindow.Lists,
            "endurance" or "repeat" => OpenWindow.Endurance,
            "settings" => OpenWindow.Main,
            "macros" => OpenWindow.Macro,
            "builder" => OpenWindow.SpecialList,
            "workshop" or "workshops" => OpenWindow.FCWorkshop,
            "sim" => OpenWindow.Simulator,
            _ => PluginUi.OpenWindow
        };
    }

    private void DrawConfigUI()
    {
        PluginUi.IsOpen = true;
    }

    internal static void StopCrafting()
    {
        SetMode();

        switch (IPC.IPC.CurrentMode)
        {
            case IPC.IPC.ArtisanMode.Endurance:
                Endurance.ToggleEndurance(false);
                break;
            case IPC.IPC.ArtisanMode.Lists:
                CraftingListFunctions.Paused = true;
                break;
        }

        if (Crafting.CurState == Crafting.State.QuickCraft)
            Operations.CloseQuickSynthWindow();

        PreCrafting.Tasks.Clear();
        PreCrafting.Tasks.Add((() => PreCrafting.TaskExitCraft(), default));

    }

    private static void SetMode()
    {
        if (Endurance.Enable)
        {
            IPC.IPC.CurrentMode = IPC.IPC.ArtisanMode.Endurance;
            return;
        }

        if (CraftingListUI.Processing)
        {
            IPC.IPC.CurrentMode = IPC.IPC.ArtisanMode.Lists;
            return;
        }

        IPC.IPC.CurrentMode = IPC.IPC.ArtisanMode.None;
    }

    internal static void ResumeCrafting()
    {
        switch (IPC.IPC.CurrentMode)
        {
            case IPC.IPC.ArtisanMode.Endurance:
                Endurance.ToggleEndurance(true);
                break;
            case IPC.IPC.ArtisanMode.Lists:
                CraftingListFunctions.Paused = false;
                break;
        }
    }
}

