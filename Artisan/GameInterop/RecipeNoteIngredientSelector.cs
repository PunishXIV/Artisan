// Automates RecipeNote's "choose an inventory item for this ingredient" picker.
//
// Reverse-engineered from ffxiv_dx11-46760214719.i64. Every offset and signature
// below is specific to that build and must be checked again after a game patch.
//
// How the game does it:
//   AddonRecipeNote ingredient icon (left click)
//     -> addon callback [11, slot, itemId]
//     -> AgentRecipeNote.ReceiveEvent case 11 -> BuildCandidates (sub_140C96180)
//          scans Inventory1-4, blocks each matching stack, fills a list at agent+0x30
//     -> OpenPicker (sub_140C94EF0) opens addon 0x87 with that list
//          (or AgentRecipeNote.Update calls OpenPicker later, once item names load)
//     -> picker result -> AgentRecipeNote.ReceiveEvent(eventKind 3, [0, index, _, itemId])
//          stores the chosen InventoryItemRef at agent+0x48 and frees the list
//
// What this class does:
//   * Hooks OpenPicker. If a Chooser is set and picks a candidate, the picker never
//     opens: the class sends the eventKind 3 result itself, exactly as the picker would.
//   * RequestSelection(slot) sends the same addon callback that a click on the
//     ingredient icon sends, so no mouse input is needed.

using System;
using System.Collections.Generic;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Artisan.GameInterop;

/// <summary>One inventory stack that the game offers for the ingredient.</summary>
public readonly record struct IngredientCandidate(int Index, InventoryType Container, ushort Slot, uint RawItemId)
{
    public bool IsHq => RawItemId is > 1_000_000 and < 2_000_000;
    public uint BaseItemId => IsHq ? RawItemId - 1_000_000 : RawItemId;
}

public sealed unsafe class RecipeNoteIngredientSelector : IDisposable
{
    // sub_140C94EF0: builds the AtkValues and opens the picker addon (id 0x87).
    private const string OpenPickerSignature = "41 54 41 55 48 81 EC 88 00 00 00 4C 8D 61";

    // AgentRecipeNote fields (ClientStructs has no names for these).
    private const int CandidatesBegin   = 0x30;  // std::vector<InventoryItemRef-like, 0x10 bytes>
    private const int CandidatesEnd     = 0x38;
    private const int CandidateStride   = 0x10;  // +0 InventoryType, +4 slot, +8 item id (HQ = +1,000,000)
    private const int ChosenRef         = 0x48;  // same 0x10-byte layout; ItemId == 0 means nothing chosen
    private const int PendingFlags      = 0x16D; // bit0 NQ names pending, bit1 HQ names pending
    private const int SelectionActive   = 0x16E; // the current recipe uses item selection
    private const int PickerAddonId     = 0x38C; // nonzero while the picker is open

    // AddonRecipeNote.Ingredients[6] (IngredientNodes, 0x90 bytes each).
    private const int IngredientsOffset = 0x540;
    private const int IngredientStride  = 0x90;
    private const int IngItemId         = 0x80;  // int
    private const int IngSelectable     = 0x84;  // byte: left click starts a selection
    private const int IngHasItemId      = 0x85;  // byte: IngItemId is valid

    private const int SelectIngredientCallback = 11;
    private const ulong PickerResultEventKind  = 3;

    private delegate void OpenPickerDelegate(AgentInterface* agent);

    private readonly Hook<OpenPickerDelegate> openPickerHook;
    private readonly IPluginLog log;

    /// <summary>
    /// Picks which candidate to use. Return an index into the list, or -1 to show the
    /// normal picker. Set to null to turn automation off.
    /// </summary>
    public Func<IReadOnlyList<IngredientCandidate>, int>? Chooser { get; set; }

    public RecipeNoteIngredientSelector(IGameInteropProvider interop, IPluginLog log)
    {
        this.log = log;
        openPickerHook = interop.HookFromSignature<OpenPickerDelegate>(OpenPickerSignature, OpenPickerDetour);
        openPickerHook.Enable();
    }

    public void Dispose() => openPickerHook.Dispose();

    private static AgentInterface* Agent =>
        AgentModule.Instance()->GetAgentByInternalId(AgentId.RecipeNote);

    /// <summary>
    /// Does what a left click on ingredient slot 0-5 does. Call it on the framework thread.
    /// With a Chooser set, the selection finishes without any picker UI.
    /// </summary>
    public bool RequestSelection(int slot)
    {
        if (slot is < 0 or > 5)
            return false;

        var addon = RaptureAtkUnitManager.Instance()->GetAddonByName("RecipeNote");
        if (addon == null || !addon->IsVisible)
            return false;

        var ingredient = (byte*)addon + IngredientsOffset + slot * IngredientStride;
        if (ingredient[IngSelectable] == 0 || ingredient[IngHasItemId] == 0)
            return false;

        var itemId = *(int*)(ingredient + IngItemId);
        if (itemId <= 0)
            return false;

        // The addon sends 4 values, the last one unused.
        var values = stackalloc AtkValue[4];
        values[0].SetInt(SelectIngredientCallback);
        values[1].SetInt(slot);
        values[2].SetInt(itemId);
        values[3].SetInt(0);
        addon->FireCallback(4, values);
        return true;
    }

    /// <summary>The stack the agent currently has chosen, or null.</summary>
    public (InventoryType Container, ushort Slot, uint RawItemId)? CurrentSelection
    {
        get
        {
            var agent = (byte*)Agent;
            if (agent == null)
                return null;
            var itemId = *(uint*)(agent + ChosenRef + 8);
            if (itemId == 0)
                return null;
            return ((InventoryType)(*(int*)(agent + ChosenRef)), *(ushort*)(agent + ChosenRef + 4), itemId);
        }
    }

    private static List<IngredientCandidate> ReadCandidates(byte* agent)
    {
        var begin = *(byte**)(agent + CandidatesBegin);
        var end = *(byte**)(agent + CandidatesEnd);
        var list = new List<IngredientCandidate>();
        if (begin == null || end <= begin)
            return list;

        var count = (int)((end - begin) / CandidateStride);
        for (var i = 0; i < count; i++)
        {
            var entry = begin + i * CandidateStride;
            list.Add(new IngredientCandidate(
                i,
                (InventoryType)(*(int*)entry),
                *(ushort*)(entry + 4),
                *(uint*)(entry + 8)));
        }
        return list;
    }

    private void OpenPickerDetour(AgentInterface* agentInterface)
    {
        try
        {
            var chooser = Chooser;
            var agent = (byte*)agentInterface;
            if (chooser != null
                && agent[SelectionActive] != 0
                && *(int*)(agent + PickerAddonId) == 0)
            {
                var candidates = ReadCandidates(agent);
                if (candidates.Count > 0)
                {
                    var index = chooser(candidates);
                    if (index >= 0 && index < candidates.Count)
                    {
                        // The original clears this first. Otherwise Update keeps calling OpenPicker.
                        agent[PendingFlags] = 0;
                        SendPickerResult(agentInterface, candidates[index]);
                        return;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            log.Error(ex, "RecipeNote auto-select failed; falling back to the picker.");
        }

        openPickerHook.Original(agentInterface);
    }

    // Matches what AgentRecipeNote.ReceiveEvent reads for eventKind 3:
    //   values[0] = 0 (confirm; -1/-2 = cancel), values[1] = list index, values[3] = item id.
    // It then checks that the item id (HQ offset removed) matches the one it was looking for.
    private static void SendPickerResult(AgentInterface* agent, IngredientCandidate candidate)
    {
        var values = stackalloc AtkValue[4];
        values[0].SetInt(0);
        values[1].SetInt(candidate.Index);
        values[2].SetInt(0);
        values[3].SetUInt(candidate.RawItemId);

        AtkValue result;
        agent->ReceiveEvent(&result, values, 4, PickerResultEventKind);
    }
}
