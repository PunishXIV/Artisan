using Artisan.CraftingLogic;
using Artisan.GameInterop;
using Artisan.RawInformation.Character;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System;
using static FFXIVClientStructs.FFXIV.Client.UI.Misc.RaptureHotbarModule;

namespace Artisan.RawInformation
{
    internal class Hotbars : AtkResNodeFunctions, IDisposable
    {
        private static Skills[] HotBarSkills = new Skills[10 * 12];

        public void Dispose()
        {

        }

        public unsafe Hotbars()
        {
            PopulateHotbarDict();
        }

        public static unsafe void PopulateHotbarDict()
        {
            var raptureHotbarModule = Framework.Instance()->GetUIModule()->GetRaptureHotbarModule();
            int index = 0;
            foreach (ref var hotbar in raptureHotbarModule->Hotbars.Slice(0, 10))
            {
                foreach (ref var slot in hotbar.Slots.Slice(0, 12))
                {
                    HotBarSkills[index++] = slot.CommandType is HotbarSlotType.Action or HotbarSlotType.CraftAction ? SkillActionMap.ActionToSkill(slot.CommandId) : Skills.None;
                }
            }
        }

        /// <summary>
        ///     Lights the hotbar slots holding the recommended action. Call every frame it should show: the
        ///     highlight is part of the game's hotbar (see <see cref="UI.KTK.NativeActionHighlight"/>) and goes
        ///     out by itself shortly after the calls stop.
        /// </summary>
        internal unsafe static void MakeButtonsGlow(Skills rec)
        {
            if (rec == Skills.None || Crafting.CurCraft == null) return;

            if (!Simulator.CanUseAction(Crafting.CurCraft, Crafting.CurStep!, CraftingProcessor.NextRec.Action))
                return;

            var highlights = P.ActionHighlights;
            if (highlights is null) return;

            PopulateHotbarDict();
            highlights.BeginRequest();
            for (int i = 0; i < HotBarSkills.Length; ++i)
                if (HotBarSkills[i] == rec)
                    highlights.Want(i);
        }
    }
}
