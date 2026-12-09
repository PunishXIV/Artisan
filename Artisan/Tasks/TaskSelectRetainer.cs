using Artisan.IPC;
using Artisan.RawInformation;
using ECommons.Automation;
using ECommons.DalamudServices;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System;
using System.Collections.Generic;
using System.Linq;
using static ECommons.GenericHelpers;
using MemoryHelper = Dalamud.Memory.MemoryHelper;


namespace Artisan.Tasks;

internal unsafe static class RetainerListHandlers
{
    internal static bool? SelectRetainerByID(ulong id)
    {
        string retainerName = "";
        for (uint i = 0; i < 10; i++)
        {
            var retainer = RetainerManager.Instance()->GetRetainerBySortedIndex(i);
            if (retainer == null) continue;

            if (retainer->RetainerId == id)
                retainerName = retainer->NameString;

        }

        return SelectRetainerByName(retainerName);
    }


    internal static bool? SelectRetainerByName(string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            throw new Exception($"Name can not be null or empty");
        }
        if (TryGetAddonByName<AtkUnitBase>("RetainerList", out var retainerList) && IsAddonReady(retainerList))
        {
            var list = new AddonMaster.RetainerList(retainerList);
            foreach (var retainer in list.Retainers)
            {
                if (retainer.Name == name)
                {
                    if (RetainerInfo.GenericThrottle)
                    {
                        Svc.Log.Debug($"Selecting retainer {retainer.Name} with index {retainer.Index}");
                        retainer.Select();
                        return true;
                    }
                }
            }
        }

        return false;
    }


    internal static bool? CloseRetainerList()
    {
        if (TryGetAddonByName<AtkUnitBase>("RetainerList", out var retainerList) && IsAddonReady(retainerList))
        {
            if (RetainerInfo.GenericThrottle)
            {
                var v = stackalloc AtkValue[1]
                {
                    new()
                    {
                        Type = AtkValueType.Int,
                        Int = -1
                    }
                };

                retainerList->FireCallback(1, v);
                return true;
            }
        }
        return false;
    }
}


internal unsafe static class RetainerHandlers
{
    internal static bool? SelectQuit()
    {
        var text = LuminaSheets.ClientSheet<Lumina.Excel.Sheets.Addon>().GetRow(2383).Text.ToDalamudString().GetText(true);
        return TrySelectSpecificEntry(text);
    }

    internal static bool? SelectEntrustItems()
    {
        //2378	Entrust or withdraw items.
        var text = LuminaSheets.ClientSheet<Lumina.Excel.Sheets.Addon>().GetRow(2378).Text.ToDalamudString().GetText(true);
        return TrySelectSpecificEntry(text);
    }

    private static readonly InventoryType[] RetainerInventories =
    [
        InventoryType.RetainerPage1,
        InventoryType.RetainerPage2,
        InventoryType.RetainerPage3,
        InventoryType.RetainerPage4,
        InventoryType.RetainerPage5,
        InventoryType.RetainerPage6,
        InventoryType.RetainerPage7,
        InventoryType.RetainerCrystals,
    ];

    /// <summary>
    ///     The retainer's stack of the item to take next: an HQ one first when <paramref name="preferHQ"/>, and
    ///     otherwise (or once no HQ is left) any. Read from the retainer's inventory as it is now, so a withdrawal
    ///     taken in several goes moves on to the normal stacks after the HQ ones are gone.
    /// </summary>
    private static (InventoryType Inventory, int Slot)? FindRetainerStack(uint itemId, bool preferHQ)
    {
        foreach (var wantHQ in preferHQ ? new[] { true, false } : new[] { false })
        {
            foreach (var inv in RetainerInventories)
            {
                var container = InventoryManager.Instance()->GetInventoryContainer(inv);
                if (container == null)
                    continue;
                for (int i = 0; i < container->Size; i++)
                {
                    var slot = container->GetInventorySlot(i);
                    if (slot != null && slot->ItemId == itemId && (!wantHQ || slot->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality)))
                        return (inv, i);
                }
            }
        }
        return null;
    }

    /// <param name="lookingForHQ">Take HQ stacks first. Normal ones are still taken when there's no HQ left.</param>
    internal static bool? OpenItemContextMenu(uint ItemId, bool lookingForHQ, out int quantity)
    {
        quantity = 0;
        if (FindRetainerStack(ItemId, lookingForHQ) is { } found)
        {
            var inv = found.Inventory;
            var i = found.Slot;
            var item = InventoryManager.Instance()->GetInventoryContainer(inv)->GetInventorySlot(i);
            quantity = item->Quantity;
            Svc.Log.Debug($"Found item? {item->Quantity}");
            var ag = AgentInventoryContext.Instance();
            ag->OpenForItemSlot(inv, i, 0, AgentModule.Instance()->GetAgentByInternalId(AgentId.Retainer)->GetAddonId());
            var contextMenu = (AtkUnitBase*)Svc.GameGui.GetAddonByName("ContextMenu", 1).Address;
            var contextAgent = AgentInventoryContext.Instance();
            var indexOfRetrieveAll = -1;
            var indexOfRetrieveQuantity = -1;

            int looper = 0;
            foreach (var contextObj in contextAgent->EventParams)
            {
                if (contextObj.Type == AtkValueType.String)
                {
                    var label = MemoryHelper.ReadSeStringNullTerminated(new IntPtr(contextObj.String));

                    // Compared against the game's own menu text, so this must be the client's language rather than Artisan's.
                    var clientAddon = LuminaSheets.ClientSheet<Lumina.Excel.Sheets.Addon>();
                    if (clientAddon.GetRow(98).Text == label.TextValue) indexOfRetrieveAll = looper;
                    if (clientAddon.GetRow(773).Text == label.TextValue) indexOfRetrieveQuantity = looper;

                    looper++;
                }
            }

            if (contextMenu != null)
            {
                if (item->Quantity == 1 || item->ItemId <= 19)
                {
                    if (indexOfRetrieveAll == -1) return true;
                    Callback.Fire(contextMenu, true, 0, indexOfRetrieveAll, 0, 0, 0);
                }
                else
                {
                    if (indexOfRetrieveQuantity == -1) return true;
                    Callback.Fire(contextMenu, true, 0, indexOfRetrieveQuantity, 0, 0, 0);
                }
                return true;
            }
        }
        return false;
    }

    internal static bool InputNumericValue(int value)
    {
        var numeric = (AtkUnitBase*)Svc.GameGui.GetAddonByName("InputNumeric", 1).Address;
        if (numeric != null)
        {
            Svc.Log.Debug($"{value}");
            Callback.Fire(numeric, true, value);
            return true;
        }
        return false;
    }

    internal static bool? CloseAgentRetainer()
    {
        var a = CSFramework.Instance()->UIModule->GetAgentModule()->GetAgentByInternalId(AgentId.Retainer);
        if (a->IsAgentActive())
        {
            a->Hide();
            return true;
        }
        return false;
    }

    internal static bool TrySelectSpecificEntry(string text)
    {
        return TrySelectSpecificEntry(new string[] { text });
    }

    internal static bool TrySelectSpecificEntry(IEnumerable<string> text)
    {
        if (TryGetAddonByName<AddonSelectString>("SelectString", out var addon) && IsAddonReady(&addon->AtkUnitBase))
        {
            var entry = GetEntries(addon).FirstOrDefault(x => x.StartsWithAny(text));
            if (entry != null)
            {
                var index = GetEntries(addon).IndexOf(entry);
                if (index >= 0 && RetainerInfo.GenericThrottle)
                {
                    new AddonMaster.SelectString((nint)addon).Entries[(ushort)index].Select();
                    return true;
                }
            }
        }
        else
        {
            RetainerInfo.RethrottleGeneric();
        }
        return false;
    }

    internal static List<string> GetEntries(AddonSelectString* addon)
    {
        var list = new List<string>();
        for (int i = 0; i < addon->PopupMenu.PopupMenu.EntryCount; i++)
        {
            list.Add(MemoryHelper.ReadSeStringNullTerminated((nint)addon->PopupMenu.PopupMenu.EntryNames[i].Value).GetText());
        }
        return list;
    }
}