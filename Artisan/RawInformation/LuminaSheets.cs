using Artisan.RawInformation.Character;
using Dalamud.Game;
using ECommons;
using ECommons.DalamudServices;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using Action = Lumina.Excel.Sheets.Action;
using Status = Lumina.Excel.Sheets.Status;

namespace Artisan.RawInformation
{
    public class LuminaSheets
    {

        public static Dictionary<uint, Recipe>? RecipeSheet;
        public static ILookup<string, Recipe>? recipeLookup;
        public static ILookup<uint, Recipe>? RecipesByResultItem;
        public static ILookup<uint, Recipe>? RecipesByIngredient;
        public static Dictionary<uint, uint>? GatheringItemByItemId;
        public static ILookup<uint, GatheringPointBase>? GatheringPointBasesByGatheringItem;
        public static Dictionary<uint, GatheringPoint>? GatheringPointByBase;
        public static HashSet<uint>? FishingSpotItemIds;
        /// <summary>The zone of the first fishing spot found for each fish; fish only caught where there's no zone (ocean fishing) are left out.</summary>
        public static Dictionary<uint, TerritoryType>? FishingZoneByItem;
        public static HashSet<uint>? RetainerVentureItemIds;
        public static Dictionary<uint, GatheringItem>? GatheringItemSheet;
        public static Dictionary<uint, SpearfishingItem>? SpearfishingItemSheet;
        public static Dictionary<uint, GatheringPointBase>? GatheringPointBaseSheet;
        public static Dictionary<uint, FishParameter>? FishParameterSheet;
        public static Dictionary<uint, ClassJob>? ClassJobSheet;
        public static Dictionary<uint, Item>? ItemSheet;
        public static Dictionary<uint, Action>? ActionSheet;
        public static Dictionary<uint, Status>? StatusSheet;
        public static Dictionary<uint, CraftAction>? CraftActions;
        public static Dictionary<uint, RecipeLevelTable>? RecipeLevelTableSheet;
        public static Dictionary<uint, Addon>? AddonSheet;
        public static Dictionary<uint, SpecialShop>? SpecialShopSheet;
        public static Dictionary<uint, LogMessage>? LogMessageSheet;
        public static Dictionary<uint, ItemFood>? ItemFoodSheet;
        public static Dictionary<uint, ENpcResident>? ENPCResidentSheet;
        public static Dictionary<uint, Quest>? QuestSheet;
        public static Dictionary<uint, CompanyCraftPart>? WorkshopPartSheet;
        public static Dictionary<uint, CompanyCraftProcess>? WorkshopProcessSheet;
        public static Dictionary<uint, CompanyCraftSequence>? WorkshopSequenceSheet;
        public static Dictionary<uint, CompanyCraftSupplyItem>? WorkshopSupplyItemSheet;

        /// <summary>Language the cached sheets were loaded in. See <see cref="Configuration.GameLanguage"/>.</summary>
        public static ClientLanguage Language => language ?? Svc.ClientState.ClientLanguage;
        private static ClientLanguage? language;

        /// <summary>A game sheet in <see cref="Language"/>. Use this for anything Artisan displays.</summary>
        public static ExcelSheet<T> Sheet<T>() where T : struct, IExcelRow<T>
            => Svc.Data.GetExcelSheet<T>(Language);

        /// <summary>
        /// A game sheet in the game client's own language. Use this only for text that is compared against,
        /// or written into, the game's own UI and messages.
        /// </summary>
        public static ExcelSheet<T> ClientSheet<T>() where T : struct, IExcelRow<T>
            => Svc.Data.GetExcelSheet<T>();

        /// <summary>Loads (or reloads) every cached sheet in <paramref name="sheetLanguage"/>, defaulting to the game client's language.</summary>
        public static void Init(ClientLanguage? sheetLanguage = null)
        {
            language = sheetLanguage ?? Svc.ClientState.ClientLanguage;

            RecipeSheet = Sheet<Recipe>()?
           .Where(x => x.ItemResult.RowId > 0)
                .DistinctBy(x => x.RowId)
                .OrderBy(x => x.RecipeLevelTable.Value.ClassJobLevel)
                .ThenBy(x => x.ItemResult.Localized().Name.ToDalamudString().ToString())
                .ToDictionary(x => x.RowId, x => x);
            
            recipeLookup = RecipeSheet.Values
                .ToLookup(x => x.ItemResult.Localized().Name.ToDalamudString().ToString());

            GatheringItemSheet = Sheet<GatheringItem>()?
                .Where(x => x.GatheringItemLevel.Value.GatheringItemLevel > 0)
                .ToDictionary(i => i.RowId, i => i);

            SpearfishingItemSheet = Sheet<SpearfishingItem>()?
                .Where(x => x.GatheringItemLevel.Value.GatheringItemLevel > 0)
                .ToDictionary(i => i.RowId, i => i);

            GatheringPointBaseSheet = Sheet<GatheringPointBase>()?
               .Where(x => x.GatheringLevel > 0)
               .ToDictionary(i => i.RowId, i => i);

            FishParameterSheet = Sheet<FishParameter>()?
                 .Where(x => x.GatheringItemLevel.Value.GatheringItemLevel > 0)
                 .ToDictionary(i => i.RowId, i => i);

            ClassJobSheet = Sheet<ClassJob>()?
                       .ToDictionary(i => i.RowId, i => i);

            ItemSheet = Sheet<Item>()?
                       .ToDictionary(i => i.RowId, i => i);

            ActionSheet = Sheet<Action>()?
                        .ToDictionary(i => i.RowId, i => i);

            StatusSheet = Sheet<Status>()?
                       .ToDictionary(i => i.RowId, i => i);

            CraftActions = Sheet<CraftAction>()?
                       .ToDictionary(i => i.RowId, i => i);

            RecipeLevelTableSheet = Sheet<RecipeLevelTable>()?
                       .ToDictionary(i => i.RowId, i => i);

            AddonSheet = Sheet<Addon>()?
                       .ToDictionary(i => i.RowId, i => i);

            SpecialShopSheet = Sheet<SpecialShop>()?
                       .ToDictionary(i => i.RowId, i => i);

            LogMessageSheet = Sheet<LogMessage>()?
                       .ToDictionary(i => i.RowId, i => i);

            ItemFoodSheet = Sheet<ItemFood>()?
                       .ToDictionary(i => i.RowId, i => i);

            ENPCResidentSheet = Sheet<ENpcResident>()?
                       .Where(x => x.Singular.GetText().Length > 0)
                       .ToDictionary(i => i.RowId, i => i);

            QuestSheet = Sheet<Quest>()?
                        .Where(x => x.Id.GetText().Length > 0)
                        .ToDictionary(i => i.RowId, i => i);

            WorkshopPartSheet = Sheet<CompanyCraftPart>()?
                       .ToDictionary(i => i.RowId, i => i);

            WorkshopProcessSheet = Sheet<CompanyCraftProcess>()?
                       .ToDictionary(i => i.RowId, i => i);

            WorkshopSequenceSheet = Sheet<CompanyCraftSequence>()?
                       .ToDictionary(i => i.RowId, i => i);

            WorkshopSupplyItemSheet = Sheet<CompanyCraftSupplyItem>()?
                       .ToDictionary(i => i.RowId, i => i);

            BuildLookups();

            Svc.Log.Debug($"Lumina sheets initialized ({Language})");
        }

        private static void BuildLookups()
        {
            RecipesByResultItem = RecipeSheet!.Values.ToLookup(x => x.ItemResult.RowId);

            RecipesByIngredient = RecipeSheet.Values
                .SelectMany(r => r.Ingredients().Select(i => i.Item.RowId).Where(id => id != 0).Distinct().Select(id => (id, r)))
                .ToLookup(x => x.id, x => x.r);

            GatheringItemByItemId = new();
            foreach (var gi in GatheringItemSheet!.Values)
                GatheringItemByItemId.TryAdd(gi.Item.RowId, gi.RowId);

            GatheringPointBasesByGatheringItem = GatheringPointBaseSheet!.Values
                .SelectMany(b => b.Item.Select(i => i.RowId).Distinct().Select(id => (id, b)))
                .ToLookup(x => x.id, x => x.b);

            GatheringPointByBase = new();
            foreach (var gp in LuminaSheets.Sheet<GatheringPoint>())
            {
                if (gp.TerritoryType.IsValid && gp.TerritoryType.Value.PlaceName.RowId > 0)
                    GatheringPointByBase.TryAdd(gp.GatheringPointBase.RowId, gp);
            }

            FishingSpotItemIds = LuminaSheets.Sheet<FishingSpot>()
                .SelectMany(x => x.Item.Select(y => y.RowId))
                .ToHashSet();

            FishingZoneByItem = new();
            foreach (var spot in LuminaSheets.Sheet<FishingSpot>())
            {
                if (!spot.TerritoryType.IsValid || spot.TerritoryType.Value.PlaceName.RowId == 0)
                    continue;
                foreach (var fish in spot.Item)
                    if (fish.RowId > 0)
                        FishingZoneByItem.TryAdd(fish.RowId, spot.TerritoryType.Value);
            }

            // Spearfishing has its own sheet of fish. Its spots are notebook entries, each with a zone and a
            // gathering point whose items are rows of that sheet
            var spearfish = LuminaSheets.Sheet<SpearfishingItem>();
            foreach (var spear in spearfish)
                if (spear.Item.RowId != 0)
                    FishingSpotItemIds.Add(spear.Item.RowId);
            foreach (var spot in LuminaSheets.Sheet<SpearfishingNotebook>())
            {
                if (!spot.TerritoryType.IsValid || spot.TerritoryType.Value.PlaceName.RowId == 0 || !spot.GatheringPointBase.IsValid)
                    continue;
                foreach (var entry in spot.GatheringPointBase.Value.Item)
                    if (entry.RowId != 0 && spearfish.TryGetRow(entry.RowId, out var spear) && spear.Item.RowId != 0)
                        FishingZoneByItem.TryAdd(spear.Item.RowId, spot.TerritoryType.Value);
            }

            RetainerVentureItemIds = LuminaSheets.Sheet<RetainerTaskNormal>()
                .Where(x => x.GatheringLog.RowId == 0 && x.FishingLog.RowId == 0)
                .Select(x => x.Item.RowId)
                .ToHashSet();
        }

        public static void Dispose()
        {
            var type = typeof(LuminaSheets);
            foreach (var prop in type.GetFields(System.Reflection.BindingFlags.Static))
            {
                prop.SetValue(null, null);
            }
        }
    }

    public static class SheetExtensions
    {
        /// <summary>
        /// The row a link points to, in <see cref="LuminaSheets.Language"/>. Use this rather than the link's own Value
        /// for anything displayed: sheets with no text of their own (recipes, zones, maps, workshop projects) have no
        /// language, so a link from one of them always gives the game client's language instead.
        /// </summary>
        public static T Localized<T>(this RowRef<T> link) where T : struct, IExcelRow<T>
            => LuminaSheets.Sheet<T>().TryGetRow(link.RowId, out var row) ? row : link.Value;

        public static string NameOfAction(this Skills skill, bool raphParseEn = false)
            => skill.NameOfAction(raphParseEn ? ClientLanguage.English : LuminaSheets.Language);

        public static string NameOfAction(this Skills skill, ClientLanguage language)
        {
            if (skill == Skills.TouchCombo) return "Touch Combo";
            if (skill == Skills.TouchComboRefined) return "Touch Combo (Refined Touch Route)";
            var id = skill.ActionId(ECommons.ExcelServices.Job.CRP);
            return id == 0 ? "Artisan Recommendation" : id < 100000 ? Svc.Data.GetExcelSheet<Action>(language)[id].Name.ToString() : Svc.Data.GetExcelSheet<CraftAction>(language)[id].Name.ToString();
        }

        public static ushort IconOfAction(this Skills skill, ECommons.ExcelServices.Job job)
        {
            var id = skill.ActionId(job);
            return id == 0 ? default : id < 100000 ? LuminaSheets.ActionSheet[id].Icon : LuminaSheets.CraftActions[id].Icon;
        }

        public static int StandardCPCost(this Skills skill)
        {
            var id = skill.ActionId(ECommons.ExcelServices.Job.CRP);
            return id == 0 ? 0 : id < 100000 ? LuminaSheets.ActionSheet[id].PrimaryCostValue : LuminaSheets.CraftActions[id].Cost;
        }

        public static string GetSkillDescription(this Skills skill)
        {
            var id = skill.ActionId(ECommons.ExcelServices.Job.CRP);
            string description = id == 0 ? "" : id < 100000 ? Svc.Data.GetExcelSheet<ActionTransient>(LuminaSheets.Language).GetRow(id).Description.ToDalamudString().ToString() : LuminaSheets.CraftActions[id].Description.ToDalamudString().ToString();
            description = skill switch
            {
                Skills.BasicSynthesis => description.Replace($": %", $": 100%/120%").Replace($"効率：", $"効率：100/120").Replace($"Effizienz: ", $"Effizienz: 100/120"),
                Skills.CarefulSynthesis => description.Replace($": %", $": 150%/180%").Replace($"効率：", $"効率：150/180").Replace($"Effizienz: ", $"Effizienz: 150/180"),
                Skills.RapidSynthesis => description.Replace($": %", $": 250%/500%").Replace($"効率：", $"効率：250/500").Replace($"Effizienz: ", "Effizienz: 250/500"),
                Skills.Groundwork => description.Replace($": %", $": 300%/360%").Replace($"効率：", $"効率：300/360").Replace("Effizienz: ", "Effizienz: 300/360"),
                _ => description
            };
            return description;
        }
        public static string NameOfBuff(this ushort id)
        {
            if (id == 0) return "";

            return LuminaSheets.StatusSheet[id].Name.ToString();
        }

        public static string NameOfItem(this uint id)
        {
            if (id == 0) return "";

            return LuminaSheets.ItemSheet[id].Name.GetText();
        }

        public static string NameOfRecipe(this uint id)
        {
            if (id == 0) return "";
            if (!LuminaSheets.RecipeSheet.ContainsKey(id))
                return "";

            return LuminaSheets.RecipeSheet[id].ItemResult.Localized().Name.ToDalamudString().ToString();
        }

        public static string NameOfQuest(this ushort id)
        {
            if (id > 0)
            {
                // Quest sheet rows are the quest ID offset by 0x10000.
                if (LuminaSheets.QuestSheet!.TryGetValue(id + 0x10000u, out var quest))
                {
                    return quest.Name.GetText().Replace("", "").Trim();
                }
            }
            return "";

        }

        public static bool MissionHasExtraAction(this Recipe recipe, out uint action)
        {
            action = 0;
            try
            {
                Svc.Data.GameData.Options.PanicOnSheetChecksumMismatch = false;
                var id = recipe.RowId;
      
                var missionRec = LuminaSheets.Sheet<WKSMissionRecipe>().FirstOrDefault(missionRec => missionRec.Recipe.Any(recipe => recipe.RowId == id));
        
                if (missionRec.RowId == 0)
                    return false;

                var missionUnit = LuminaSheets.Sheet<WKSMissionUnit>().First(missionUnit => missionUnit.WKSMissionRecipe.RowId == (ushort)missionRec.RowId);
                
                var missionToDo = LuminaSheets.Sheet<WKSMissionToDo>().GetRow(missionUnit.MissionToDo[0].RowId);
                
                action = missionToDo.TemporaryAction.RowId;

                return true;
            }
            catch (Exception e)
            {
                Svc.Log.Error($"Error in MissionHasMaterialMiracle: {e}");
                return false;
            }
        }

        extension(MirageStoreSetItem row)
        {
            public unsafe Collection<RowRef<Item>> Items => new(row.ExcelPage, parentOffset: row.RowOffset, offset: row.RowOffset, &ItemCtor, size: 11);
        }

        private static RowRef<Item> ItemCtor(ExcelPage page, uint parentOffset, uint offset, uint i)
            => new(page.Module, page.ReadUInt32(offset + i * 4), page.Language);
    }
}
