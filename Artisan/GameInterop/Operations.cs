using Artisan.Autocraft;
using Artisan.CraftingLogic.Solvers;
using Artisan.GameInterop.CSExt;
using ECommons;
using ECommons.Automation;
using ECommons.Automation.UIInput;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System;
using static ECommons.GenericHelpers;

namespace Artisan.GameInterop;

public static unsafe class Operations
{
    public unsafe static void RepeatTrialCraft()
    {
        try
        {
            if (Throttler.Throttle(500))
            {
                if (TryGetAddonByName<AtkUnitBase>("RecipeNotePraticeSetting", out var recipenote))
                {
                    Callback.Fire(recipenote, true, 0, 0, false);
                }
            }
        }
        catch (Exception ex)
        {
            Svc.Log.Error(ex, "RepeatTrialCraft");
        }
    }

    public unsafe static void QuickSynthItem(int crafts)
    {
        if (Crafting.CurState is not Crafting.State.IdleBetween and not Crafting.State.IdleNormal)
            return;

        try
        {
            var recipeWindow = Svc.GameGui.GetAddonByName("RecipeNote", 1);
            if (recipeWindow == nint.Zero)
                return;

            TryGetAddonByName<AddonRecipeNote>("RecipeNote", out var addon);

            if (addon->SelectedRecipeQuantityCraftableFromMaterialsInInventory == null || !int.TryParse(addon->SelectedRecipeQuantityCraftableFromMaterialsInInventory->NodeText.ToString(), out int trueNumberCraftable) || trueNumberCraftable == 0)
            {
                return;
            }

            var addonPtr = (AddonRecipeNote*)recipeWindow.Address;
            if (addonPtr == null)
                return;

            Svc.Log.Debug($"Starting quick craft");
            Callback.Fire(&addon->AtkUnitBase, true, 9);

            var quickSynthWindow = (AtkUnitBase*)Svc.GameGui.GetAddonByName("SynthesisSimpleDialog", 1).Address;

            if (quickSynthWindow != null)
            {
                var values = stackalloc AtkValue[3];
                values[0] = new()
                {
                    Type = AtkValueType.Int,
                    Int = Math.Min(trueNumberCraftable, Math.Min(crafts, 99)),
                };
                values[1] = new()
                {
                    Type = AtkValueType.Bool,
                    Byte = 1,
                };
                values[2] = new()
                {
                    Type = AtkValueType.Bool,
                    Byte = 1
                };
                Callback.Fire(quickSynthWindow, true, values[0], values[1], values[2]);
            }

        }
        catch (Exception ex)
        {
            ex.Log();
        }
    }

    /// <summary>The quick synthesis window's Quit button (its node id, as the window sets it up).</summary>
    private const uint QuickSynthQuitButton = 22;

    /// <summary>
    ///     Quits the quick synthesis under way by clicking the window's Quit button, so the game handles it as
    ///     if the player had: it disables the button once clicked, sends the quit and says so in the log. Does
    ///     nothing if the window isn't up, or the button is already disabled (it's been clicked).
    /// </summary>
    /// <returns>Whether Quit was clicked.</returns>
    public unsafe static bool CloseQuickSynthWindow()
    {
        try
        {
            if (!Crafting.CanCancelQS)
                return false;
            if (!TryGetAddonByName<AtkUnitBase>("SynthesisSimple", out var addon) || !IsAddonReady(addon))
                return false;

            var quit = addon->GetComponentButtonById(QuickSynthQuitButton);
            if (quit == null || !quit->IsEnabled)
                return false;

            quit->ClickAddonButton(addon);
            Crafting.CanCancelQS = false;
            return true;
        }
        catch (Exception e)
        {
            e.Log();
            return false;
        }
    }

    public unsafe static bool RepeatActualCraft()
    {
        if (Crafting.CurState is not Crafting.State.IdleBetween and not Crafting.State.IdleNormal)
            return false;

        if (PreCrafting.Occupied())
            return false;

        var recipe = GetSelectedRecipeEntry();
        if (recipe == null)
            return false;

        foreach (var ing in recipe->IngredientsSpan)
        {
            if (ing.NumAssignedNQ + ing.NumAssignedHQ != ing.NumTotal)
                return false;
        }

        if (RaphaelCache.InProgressAny())
            return false;

        if (TryGetAddonByName<AtkUnitBase>("WKSRecipeNotebook", out var cosmicAddon))
        {
            if (cosmicAddon == null)
                return false;

            Svc.Log.Debug($"Starting actual cosmic craft");
            Callback.Fire(cosmicAddon, true, 6);
            PreCrafting.Tasks.Clear();
            return true;

        }
        else
        {
            var addon = (AddonRecipeNote*)Svc.GameGui.GetAddonByName("RecipeNote").Address;
            if (addon == null)
                return false;

            Svc.Log.Debug($"Starting actual craft");
            Callback.Fire(&addon->AtkUnitBase, true, 8);
            PreCrafting.Tasks.Clear();
            return true;
        }
    }

    // get recipe currently selected in recipenote, with all the necessary safety checks
    // returns null if data is not fully ready
    public unsafe static RecipeNoteRecipeEntry* GetSelectedRecipeEntry()
    {
        var rd = RecipeNoteRecipeData.Ptr();
        return rd != null && rd->Recipes != null && rd->SelectedIndex < rd->RecipesCount ? rd->Recipes + rd->SelectedIndex : null;
    }
}
