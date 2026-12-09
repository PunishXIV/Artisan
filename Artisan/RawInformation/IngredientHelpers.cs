using Artisan.CraftingLists;
using Artisan.RawInformation;
using ECommons.DalamudServices;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

public class IngredientHelpers
{
    /// <summary>The steps of building an ingredient table, in order.</summary>
    public enum LoadStage
    {
        /// <summary>Adding up what the list's recipes use.</summary>
        Materials,
        /// <summary>Waiting for the vendor, drop and other source data (downloaded the first time).</summary>
        Sources,
        /// <summary>Reading each ingredient: where it comes from, what uses it.</summary>
        Ingredients,
        /// <summary>Counting what's held and what subcrafts already cover.</summary>
        Holdings,
    }

    /// <summary>How much of the whole each stage takes: an estimate, to be tuned from the timings in the debug log.</summary>
    private static readonly float[] StageWeights = [0.04f, 0.04f, 0.72f, 0.20f];

    private volatile LoadStage stage;
    /// <summary>Items through the stage, for the count shown.</summary>
    private int done, total;
    /// <summary>
    ///     Work through the stage, for the bar. Usually one per item, but an ingredient's holdings check costs
    ///     one per recipe using it, and a crystal is used by thousands while most things are used by a few.
    /// </summary>
    private long work, workTotal;

    public LoadStage Stage => stage;
    public int Done => Volatile.Read(ref done);
    public int Total => Volatile.Read(ref total);

    /// <summary>How far through the whole build, from 0 to 1, with each stage given its share.</summary>
    public float Fraction
    {
        get
        {
            var current = (int)stage;
            var before = 0f;
            for (var i = 0; i < current; i++)
                before += StageWeights[i];
            var t = Interlocked.Read(ref workTotal);
            var within = t > 0 ? Math.Clamp(Interlocked.Read(ref work) / (float)t, 0f, 1f) : 0f;
            return Math.Clamp(before + StageWeights[current] * within, 0f, 1f);
        }
    }

    /// <param name="workCount">The stage's work, when it isn't one per item.</param>
    private void Begin(LoadStage next, int count, long? workCount = null)
    {
        Volatile.Write(ref done, 0);
        Volatile.Write(ref total, count);
        Interlocked.Exchange(ref work, 0);
        Interlocked.Exchange(ref workTotal, workCount ?? count);
        stage = next;
    }

    /// <summary>One more item finished, which took <paramref name="units"/> of the stage's work.</summary>
    private void Advance(long units = 1)
    {
        Interlocked.Add(ref work, units);
        Interlocked.Increment(ref done);
    }

    /// <summary>The holdings check's work for an ingredient: a lookup per recipe using it, and its own counts.</summary>
    private static long HoldingsWork(Ingredient ingredient) => ingredient.UsedInCrafts.Count + 1;

    public List<Ingredient> HelperList = new List<Ingredient>();

    public Dictionary<uint, Ingredient> HelperLookup = new();

    /// <summary>For each item, the recipes on the list that use it, in list order. Built once per table.</summary>
    public Dictionary<uint, List<uint>> RecipesUsing = new();

    /// <summary>The items the list's recipes make.</summary>
    public HashSet<uint> ResultsOnList = new();

    /// <summary>The list's entries by recipe (the first, if one is on it twice).</summary>
    public Dictionary<uint, ListItem> EntryByRecipe = new();

    /// <summary>
    ///     Indexes the list once, so each ingredient can look up what uses it rather than walking every recipe
    ///     on the list (which, on a list of thousands, was most of the time spent building the table).
    /// </summary>
    private void IndexList(NewCraftingList list)
    {
        RecipesUsing = new();
        ResultsOnList = new();
        EntryByRecipe = new();
        // A recipe on the list twice is only counted once (a crystal can be used by thousands, so this is a set, not a search)
        var seen = new HashSet<(uint Item, uint Recipe)>();
        foreach (var entry in list.Recipes)
        {
            EntryByRecipe.TryAdd(entry.ID, entry);
            if (!LuminaSheets.RecipeSheet!.TryGetValue(entry.ID, out var recipe))
                continue;
            ResultsOnList.Add(recipe.ItemResult.RowId);
            foreach (var ingredient in recipe.Ingredients())
            {
                if (!seen.Add((ingredient.Item.RowId, entry.ID)))
                    continue;
                if (!RecipesUsing.TryGetValue(ingredient.Item.RowId, out var users))
                    RecipesUsing[ingredient.Item.RowId] = users = new();
                users.Add(entry.ID);
            }
        }
    }
    
    public List<Ingredient>? GenerateList(NewCraftingList originList, CancellationToken token)
    {
        var timer = Stopwatch.StartNew();
        Begin(LoadStage.Materials, 0);
        var materials = originList.ListMaterials();
        IndexList(originList);

        // Each ingredient asks the source data about itself, which waits until it's loaded; waiting here
        // instead shows it as its own step rather than the first ingredient taking forever
        Begin(LoadStage.Sources, 4);
        foreach (var wait in new Action[] { () => Vendors.Sells(0), () => MonsterDrops.HasDrop(0), () => Desynthesis.Gives(0), () => OtherSources.For(0) })
        {
            if (token.IsCancellationRequested) return null;
            wait();
            Advance();
        }
        var materialsMs = timer.ElapsedMilliseconds;

        List<Ingredient> output = new();
        Begin(LoadStage.Ingredients, materials.Count);
        foreach (var item in materials.OrderBy(x => x.Key))
        {
            if (token.IsCancellationRequested) return null;
            output.Add(new Ingredient(item.Key, item.Value, originList, materials, this));
            Advance();
        }
        var buildMs = timer.ElapsedMilliseconds - materialsMs;

        HelperLookup = output.ToDictionary(x => x.Data.RowId);
        HelperList = output;

        if (P.Config.UseUniversalis && !P.Config.UniversalisOnDemand)
            Task.Run(() => FetchMarketData(output, token));
        
        var owned = new Dictionary<uint, int>();
        Begin(LoadStage.Holdings, output.Count, output.Sum(HoldingsWork));
        foreach (var ingredient in output)
        {
            if (token.IsCancellationRequested) return null;
            ingredient.AmountUsedForSubcrafts = ingredient.GetSubCraftCount(owned);
            _ = ingredient.Remaining;
            Advance(HoldingsWork(ingredient));
        }
        var warmMs = timer.ElapsedMilliseconds - materialsMs - buildMs;

        Svc.Log.Debug($"[IngredientTable] {originList.Name}: {output.Count} ingredients in {timer.ElapsedMilliseconds} ms (materials and source data {materialsMs} ms, build {buildMs} ms, inventory/retainers {warmMs} ms)");
        return output;
    }
    
    private static void FetchMarketData(List<Ingredient> ingredients, CancellationToken token)
    {
        var timer = Stopwatch.StartNew();
        var results = P.UniversalsisClient.GetBulkData(ingredients.Select(x => (ulong)x.Data.RowId), token);
        foreach (var ingredient in ingredients)
        {
            if (results.TryGetValue(ingredient.Data.RowId, out var data))
                ingredient.MarketboardData = data;
        }

        Svc.Log.Debug($"[IngredientTable] Universalis: prices for {results.Count}/{ingredients.Count} items in {timer.ElapsedMilliseconds} ms");
    }
}
