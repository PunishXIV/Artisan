using Artisan.CraftingLists;
using Artisan.RawInformation;
using Artisan.Tasks;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Ipc;
using ECommons;
using ECommons.Automation.LegacyTaskManager;
using ECommons.DalamudServices;
using ECommons.ExcelServices.TerritoryEnumeration;
using ECommons.Logging;
using ECommons.Reflection;
using ECommons.Throttlers;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using static ECommons.GenericHelpers;
using RetainerManager = FFXIVClientStructs.FFXIV.Client.Game.RetainerManager;

namespace Artisan.IPC
{
    public static class RetainerInfo
    {
        private static ICallGateSubscriber<ulong?, bool>? _OnRetainerChanged;
        private static ICallGateSubscriber<(uint, InventoryItem.ItemFlags, ulong, uint), bool>? _OnItemAdded;
        private static ICallGateSubscriber<(uint, InventoryItem.ItemFlags, ulong, uint), bool>? _OnItemRemoved;
        private static ICallGateSubscriber<uint, ulong, uint, uint>? _ItemCount;
        private static ICallGateSubscriber<uint, ulong, uint, uint>? _ItemCountHQ;
        private static ICallGateSubscriber<bool, bool>? _Initialized;
        private static ICallGateSubscriber<bool>? _IsInitialized;
        private static bool _InventoryChanged;

        public static TaskManager TM = new TaskManager();
        internal static bool GenericThrottle => EzThrottler.Throttle("RetainerInfoThrottler", 100);
        internal static void RethrottleGeneric() => EzThrottler.Throttle("RetainerInfoThrottler", 100, true);

        public static bool AToolsInstalled
        {
            get
            {
                return Svc.PluginInterface.InstalledPlugins.Any(x => x.InternalName is "Allagan Tools" or "InventoryTools");
            }
        }

        public static bool AToolsEnabled
        {
            get
            {
                return AToolsInstalled && (DalamudReflector.TryGetDalamudPlugin("Allagan Tools", out var at, false, true) || DalamudReflector.TryGetDalamudPlugin("InventoryTools", out var it, false, true)) && _IsInitialized != null && _IsInitialized.InvokeFunc();
            }
        }

        /// <summary>
        ///     Whether Allagan Tools is installed, enabled, and ready. Asked many times a frame by the UI (once per
        ///     ingredient row, for one), and finding the plugin goes through reflection, so the answer is kept for
        ///     a second at a time. Turning the setting off still takes effect at once.
        /// </summary>
        public static bool ATools
        {
            get
            {
                if (P.Config.DisableAllaganTools)
                    return false;

                var now = Environment.TickCount64;
                if (now - aToolsCheckedAt >= 1000)
                {
                    aToolsCheckedAt = now;
                    try
                    {
                        aToolsEnabled = AToolsEnabled;
                    }
                    catch
                    {
                        aToolsEnabled = false;
                    }
                }
                return aToolsEnabled;
            }
        }

        private static bool aToolsEnabled;
        private static long aToolsCheckedAt = long.MinValue / 2;

        private static int firstFoundQuantity = 0;

        public static bool CacheBuilt = ATools ? false : true;

        internal static void Init()
        {
            _Initialized = Svc.PluginInterface.GetIpcSubscriber<bool, bool>("AllaganTools.Initialized");
            _IsInitialized = Svc.PluginInterface.GetIpcSubscriber<bool>("AllaganTools.IsInitialized");
            _Initialized.Subscribe(SetupIPC);
            Svc.ClientState.Logout += LogoutCacheClear;
            SetupIPC(true);
        }

        private static void LogoutCacheClear(int t, int c)
        {
            lock (CacheLock)
                RetainerData.Clear();
        }

        private static void SetupIPC(bool obj)
        {

            _OnRetainerChanged = Svc.PluginInterface.GetIpcSubscriber<ulong?, bool>("AllaganTools.RetainerChanged");
            _OnItemAdded = Svc.PluginInterface.GetIpcSubscriber<(uint, InventoryItem.ItemFlags, ulong, uint), bool>("AllaganTools.ItemAdded");
            _OnItemRemoved = Svc.PluginInterface.GetIpcSubscriber<(uint, InventoryItem.ItemFlags, ulong, uint), bool>("AllaganTools.ItemRemoved");

            _ItemCount = Svc.PluginInterface.GetIpcSubscriber<uint, ulong, uint, uint>("AllaganTools.ItemCount");
            _ItemCountHQ = Svc.PluginInterface.GetIpcSubscriber<uint, ulong, uint, uint>("AllaganTools.ItemCountHQ");
            _OnItemAdded.Subscribe(OnItemAdded);
            _OnItemRemoved.Subscribe(OnItemRemoved);
            TM.TimeoutSilently = true;
        }

        public async static Task<bool?> LoadCache(bool onLoad = false)
        {
            if (onLoad)
            {
                CraftingListUI.CraftableItems.Clear();
                lock (CacheLock)
                    RetainerData.Clear();
            }

            CacheBuilt = false;
            CraftingListUI.CraftableItems.Clear();

            if (P.Config.ShowOnlyCraftable || onLoad)
            {
                foreach (var recipe in LuminaSheets.RecipeSheet.Values)
                {
                    if (ATools && P.Config.ShowOnlyCraftableRetainers || onLoad)
                        await Task.Run(() => Safe(() => CraftingListUI.CheckForIngredients(recipe, false, true)));
                    else
                        await Task.Run(() => Safe(() => CraftingListUI.CheckForIngredients(recipe, false, false)));
                }
            }

            ClearCache(null);
            CacheBuilt = true;
            return true;
        }

        private static void OnItemAdded((uint, InventoryItem.ItemFlags, ulong, uint) tuple)
        {
            if (Svc.Condition[ConditionFlag.OccupiedSummoningBell])
            {
                Svc.Log.Debug($"Item Added: Clearing cache");
                ClearCache(null);
                _InventoryChanged = true;
            }
        }

        private static void OnItemRemoved((uint, InventoryItem.ItemFlags, ulong, uint) tuple)
        {
            if (Svc.Condition[ConditionFlag.OccupiedSummoningBell])
            {
                Svc.Log.Debug($"Item Removed: Clearing cache");
                ClearCache(null);
                _InventoryChanged = true;
            }
        }

        internal static void Dispose()
        {
            _Initialized?.Unsubscribe(SetupIPC);
            _OnItemAdded?.Unsubscribe(OnItemAdded);
            _OnItemRemoved?.Unsubscribe(OnItemRemoved);
            Svc.ClientState.Logout -= LogoutCacheClear;
            _Initialized = null;
            _IsInitialized = null;
            _OnRetainerChanged = null;
            _OnItemAdded = null;
            _OnItemRemoved = null;
            _ItemCount = null;
        }

        public static Dictionary<ulong, Dictionary<uint, ItemInfo>> RetainerData = new Dictionary<ulong, Dictionary<uint, ItemInfo>>();
        
        private static readonly object CacheLock = new();
        public class ItemInfo
        {
            public uint ItemId { get; set; }

            public uint Quantity { get; set; }

            public uint HQQuantity { get; set; }

            public ItemInfo(uint itemId, uint quantity, uint hqQuantity)
            {
                ItemId = itemId;
                Quantity = quantity;
                HQQuantity = hqQuantity;
            }
        }

        public static void ClearCache(ulong? RetainerId)
        {
            lock (CacheLock)
                RetainerData.Each(x => x.Value.Clear());
        }

        public static unsafe uint GetRetainerInventoryItem(uint ItemId, ulong retainerId, bool hqonly = false)
        {
            if (ATools)
            {
                if (!hqonly)
                {
                    return _ItemCount.InvokeFunc(ItemId, retainerId, 10000) +
                            _ItemCount.InvokeFunc(ItemId, retainerId, 10001) +
                            _ItemCount.InvokeFunc(ItemId, retainerId, 10002) +
                            _ItemCount.InvokeFunc(ItemId, retainerId, 10003) +
                            _ItemCount.InvokeFunc(ItemId, retainerId, 10004) +
                            _ItemCount.InvokeFunc(ItemId, retainerId, 10005) +
                            _ItemCount.InvokeFunc(ItemId, retainerId, 10006) +
                            _ItemCount.InvokeFunc(ItemId, retainerId, (uint)InventoryType.RetainerCrystals);
                }
                else
                {
                    // Nothing to count for items that can't be HQ (crystals, most materials): saves seven calls a retainer
                    if (LuminaSheets.ItemSheet!.TryGetValue(ItemId, out var item) && !item.CanBeHq)
                        return 0;
                    return _ItemCountHQ.InvokeFunc(ItemId, retainerId, 10000) +
                            _ItemCountHQ.InvokeFunc(ItemId, retainerId, 10001) +
                            _ItemCountHQ.InvokeFunc(ItemId, retainerId, 10002) +
                            _ItemCountHQ.InvokeFunc(ItemId, retainerId, 10003) +
                            _ItemCountHQ.InvokeFunc(ItemId, retainerId, 10004) +
                            _ItemCountHQ.InvokeFunc(ItemId, retainerId, 10005) +
                            _ItemCountHQ.InvokeFunc(ItemId, retainerId, 10006);
                }
            }
            return 0;
        }
        private static bool TryGetCachedCount(uint itemId, bool hqOnly, out int count)
        {
            var found = false;
            long total = 0;
            foreach (var retainer in RetainerData.Values)
            {
                if (!retainer.TryGetValue(itemId, out var info))
                    continue;

                found = true;
                total += hqOnly ? info.HQQuantity : info.Quantity;
            }

            count = (int)total;
            return found;
        }

        public static unsafe int GetRetainerItemCount(uint ItemId, bool tryCache = true, bool hqOnly = false)
        {

            if (ATools)
            {
                if (!Svc.ClientState.IsLoggedIn || Svc.Condition[ConditionFlag.OnFreeTrial]) return 0;

                lock (CacheLock)
                    try
                    {
                        if (tryCache && TryGetCachedCount(ItemId, hqOnly, out var cached))
                            return cached;

                        // This character's known retainers, looked up once rather than twice for each of the ten
                        // slots (it's read for every item not yet counted, thousands on a big list). Looked up
                        // again if a retainer is added below, as that can change which one a later slot is
                        var contentId = Svc.PlayerState.ContentId;
                        ulong[] KnownRetainers() => P.Config.RetainerIDs.Where(x => x.Value == contentId).Select(x => x.Key).ToArray();
                        var known = KnownRetainers();

                        for (int i = 0; i < 10; i++)
                        {
                            ulong retainerId = 0;
                        var retainer = RetainerManager.Instance()->GetRetainerBySortedIndex((uint)i);

                        if (known.Length > i)
                        {
                            retainerId = known[i];
                        }
                        else
                        {
                            if (retainer->Available)
                                retainerId = retainer->RetainerId;
                        }

                        if (retainer->RetainerId > 0 && !P.Config.RetainerIDs.Any(x => x.Key == retainer->RetainerId && x.Value == Svc.PlayerState.ContentId))
                        {
                            if (retainer->Available)
                            {
                                P.Config.RetainerIDs.Add(retainer->RetainerId, Svc.PlayerState.ContentId);
                                P.Config.Save();
                                known = KnownRetainers();
                            }
                        }

                        if (!retainer->Available)
                        {
                            if (retainer->RetainerId > 0 && !P.Config.UnavailableRetainerIDs.Contains(retainer->RetainerId))
                            {
                                P.Config.UnavailableRetainerIDs.Add(retainer->RetainerId);
                                P.Config.Save();
                            }
                        }
                        else
                        {
                            if (P.Config.UnavailableRetainerIDs.Contains(retainer->RetainerId))
                            {
                                P.Config.UnavailableRetainerIDs.RemoveWhere(x => x == retainer->RetainerId);
                                P.Config.Save();
                            }
                        }

                        if (retainerId > 0 && !P.Config.UnavailableRetainerIDs.Any(x => x == retainerId))
                        {
                            if (RetainerData.ContainsKey(retainerId))
                            {
                                var ret = RetainerData[retainerId];
                                if (ret.ContainsKey(ItemId))
                                {
                                    var item = ret[ItemId];
                                    item.ItemId = ItemId;
                                    item.Quantity = GetRetainerInventoryItem(ItemId, retainerId); item.HQQuantity = GetRetainerInventoryItem(ItemId, retainerId, true);

                                }
                                else
                                {
                                    ret.TryAdd(ItemId, new ItemInfo(ItemId, GetRetainerInventoryItem(ItemId, retainerId), GetRetainerInventoryItem(ItemId, retainerId, true)));
                                }
                            }
                            else
                            {
                                RetainerData.TryAdd(retainerId, new Dictionary<uint, ItemInfo>());
                                var ret = RetainerData[retainerId];
                                if (ret.ContainsKey(ItemId))
                                {
                                    var item = ret[ItemId];
                                    item.ItemId = ItemId;
                                    item.Quantity = GetRetainerInventoryItem(ItemId, retainerId); item.HQQuantity = GetRetainerInventoryItem(ItemId, retainerId, true);

                                }
                                else
                                {
                                    ret.TryAdd(ItemId, new ItemInfo(ItemId, GetRetainerInventoryItem(ItemId, retainerId), GetRetainerInventoryItem(ItemId, retainerId, true)));
                                }
                            }
                        }
                    }

                    TryGetCachedCount(ItemId, hqOnly, out var count);
                    return count;
                }
                catch
                {
                    //Svc.Log.Error(ex, "RetainerInfoItemCount");
                    return 0;
                }
            }

            return 0;
        }

        public static void RestockFromRetainers(uint ItemId, int howManyToGet)
        {
            if (RetainerData.SelectMany(x => x.Value).Any(x => x.Value.ItemId == ItemId && x.Value.Quantity > 0))
            {
                TM.Enqueue(() => Svc.Framework.Update += Tick, "AddTick");
                TM.Enqueue(() => AutoRetainerIPC.Suppress(), "AutoRetainerSuppress");
                TM.EnqueueBell();
                TM.DelayNext("BellInteracted", 200);

                var retainerListSorted = RetainerData.Where(x => x.Value.Values.Any(y => y.ItemId == ItemId && y.HQQuantity > 0)).ToDictionary(x => x.Key, x => x.Value);
                RetainerData.Where(x => x.Value.Values.Any(y => y.ItemId == ItemId && y.Quantity > 0)).ToList().ForEach(x => retainerListSorted.TryAdd(x.Key, x.Value));

                foreach (var retainer in retainerListSorted)
                {
                    TM.Enqueue(() => RetainerListHandlers.SelectRetainerByID(retainer.Key), 5000, true, "SelectRetainer");
                    TM.DelayNext("WaitToSelectEntrust", 200);
                    TM.Enqueue(() => RetainerHandlers.SelectEntrustItems(), "SelectEntrustItems");
                    TM.DelayNext("EntrustSelected", 200);
                    TM.Enqueue(() =>
                    {
                        ExtractSingular(ItemId, howManyToGet, retainer.Key);
                    }, "ExtractSingularEntry");

                    TM.DelayNext("CloseRetainer", 200);
                    TM.Enqueue(() => RetainerHandlers.CloseAgentRetainer(), "CloseRetainer");
                    TM.DelayNext("ClickQuit", 200);
                    TM.Enqueue(() => RetainerHandlers.SelectQuit(), "SelectQuit");
                    TM.Enqueue(() =>
                    {
                        if (CraftingListUI.NumberOfIngredient(ItemId) >= howManyToGet)
                        {
                            TM.DelayNextImmediate("CloseRetainerList", 200);
                            TM.EnqueueImmediate(() => RetainerListHandlers.CloseRetainerList(), "CloseRetainerListEarly");
                            TM.EnqueueImmediate(() => YesAlready.Unlock(), "YesAlreadyUnlockEarly");
                            TM.EnqueueImmediate(() => AutoRetainerIPC.Unsuppress(), "AutoRetainerUnsuppressEarly");
                            TM.EnqueueImmediate(() => Svc.Framework.Update -= Tick, "RemoveTickEarly");
                            TM.EnqueueImmediate(() => TM.Abort(), "AbortRestockEarly");
                        }
                    }, "CheckRestockComplete");
                }

                TM.DelayNext("CloseRetainerList", 200);
                TM.Enqueue(() => RetainerListHandlers.CloseRetainerList(), "CloseRetainerList");
                TM.Enqueue(() => YesAlready.Unlock(), "YesAlreadyUnlock");
                TM.Enqueue(() => AutoRetainerIPC.Unsuppress(), "AutoRetainerUnsuppress");
                TM.Enqueue(() => Svc.Framework.Update -= Tick, "RemoveTick");
            }
        }

        public static void RestockFromRetainers(List<(uint itemId, int amount)> ingredients)
        {
            var requests = ingredients
                .Where(x => x.itemId != 0 && x.amount > 0)
                .GroupBy(x => x.itemId)
                .Select(x => (ItemId: x.Key, Amount: x.Sum(y => (long)y.amount)))
                .ToList();

            foreach (var request in requests)
            {
                if (GetRetainerItemCount(request.ItemId, false) <= 0)
                    Svc.Log.Warning($"No retainer stock available for item {request.ItemId}.");
            }

            // Inventory quantity we want to end up with for each item.
            var targets = requests.ToDictionary(x => x.ItemId, x => (long)CraftingListUI.NumberOfIngredient(x.ItemId) + x.Amount);

            List<(ulong RetainerId, List<uint> ItemIds)> visits;
            lock (CacheLock)
                visits = PlanRetainerVisits(requests);

            if (visits.Count == 0)
            {
                Svc.Log.Debug("No requested items are available from retainers.");
                return;
            }

            if (TM.IsBusy)
            {
                DuoLog.Error(CraftingStrings.UnableToRestockFromRetainersAnotherRetainer);
                return;
            }

            if (GetReachableRetainerBell() == null)
            {
                DuoLog.Error(CraftingStrings.UnableToRestockFromRetainersNoSummoning);
                return;
            }

            Svc.Log.Debug($"Restocking {requests.Count} item(s) from {visits.Count} retainer(s).");

            // Every step below aborts the whole queue (and cleans up) if it throws or times out.
            EnqueueRestockStep("AddTick", () =>
            {
                Svc.Framework.Update -= Tick;
                Svc.Framework.Update += Tick;
                return true;
            });
            EnqueueRestockStep("AutoRetainerSuppress", () => { AutoRetainerIPC.Suppress(); return true; });
            EnqueueRestockStep("YesAlreadyLock", () => { YesAlready.Lock(); return true; });
            EnqueueRestockStep("SelectNearestBell", PlayerWorldHandlers.SelectNearestBell);
            EnqueueRestockStep("InteractWithBell", PlayerWorldHandlers.InteractWithTargetedBell);
            EnqueueRestockStep("WaitForBell", () => Svc.Condition[ConditionFlag.OccupiedSummoningBell]);
            TM.DelayNext("BellInteracted", 200);

            // One trip per retainer, withdrawing every requested item it holds while we're there.
            foreach (var visit in visits)
            {
                var shouldVisit = false;
                EnqueueRestockStep("CheckRetainerRestockNeeded", () =>
                {
                    shouldVisit = visit.ItemIds.Any(id => CraftingListUI.NumberOfIngredient(id) < targets[id]);
                    return true;
                });
                EnqueueRestockStep("SelectRetainer", () => !shouldVisit || RetainerListHandlers.SelectRetainerByID(visit.RetainerId) == true);
                TM.DelayNext("WaitToSelectEntrust", 200);
                EnqueueRestockStep("SelectEntrustItems", () => !shouldVisit || RetainerHandlers.SelectEntrustItems() == true);
                TM.DelayNext("EntrustSelected", 200);

                for (var i = 0; i < visit.ItemIds.Count; i++)
                {
                    var itemId = visit.ItemIds[i];
                    long expected = 0;
                    if (i > 0)
                        TM.DelayNext("SwitchItems", 200);

                    // ExtractSingular queues immediate tasks, which all finish before the verify step starts.
                    EnqueueRestockStep("ExtractIngredientEntry", () =>
                    {
                        expected = 0;
                        if (!shouldVisit) return true;

                        GetRetainerItemCount(itemId, false);
                        if (RetainerData.TryGetValue(visit.RetainerId, out var items) &&
                            items.TryGetValue(itemId, out var item) && item.Quantity > 0)
                        {
                            var have = (long)CraftingListUI.NumberOfIngredient(itemId);
                            var remaining = targets[itemId] - have;
                            if (remaining > 0)
                            {
                                var amount = (int)Math.Min(Math.Min(remaining, item.Quantity), int.MaxValue);
                                expected = have + amount;
                                ExtractSingular(itemId, amount, visit.RetainerId);
                            }
                        }

                        return true;
                    });

                    EnqueueRestockStep("VerifyIngredientWithdrawn",
                        () => expected == 0 || CraftingListUI.NumberOfIngredient(itemId) >= expected,
                        onTimeout: () => $"expected to have {expected} of {itemId.NameOfItem()} after withdrawing, but only have {CraftingListUI.NumberOfIngredient(itemId)}. Is your inventory full?");
                }

                TM.DelayNext("CloseRetainer", 200);
                EnqueueRestockStep("CloseRetainer", () => !shouldVisit || RetainerHandlers.CloseAgentRetainer() == true);
                TM.DelayNext("ClickQuit", 200);
                EnqueueRestockStep("SelectQuit", () => !shouldVisit || RetainerHandlers.SelectQuit() == true);
            }

            TM.DelayNext("CloseRetainerList", 200);
            EnqueueRestockStep("CloseRetainerList", RetainerListHandlers.CloseRetainerList);
            TM.Enqueue(FinishRestock, "FinishRestock");
        }

        /// <summary>
        /// Queues a restock step that is retried until it returns true. If it throws, or hasn't succeeded
        /// within <paramref name="timeoutMs"/>, the remaining queue is aborted via <see cref="AbortRestock"/>.
        /// </summary>
        private static void EnqueueRestockStep(string name, Func<bool?> step, int timeoutMs = 5000, Func<string>? onTimeout = null)
        {
            long deadline = 0;
            Func<bool?> task = () =>
            {
                try
                {
                    if (deadline == 0)
                        deadline = Environment.TickCount64 + timeoutMs;

                    if (step() == true)
                        return true;

                    if (Environment.TickCount64 <= deadline)
                        return false;

                    AbortRestock(onTimeout?.Invoke() ?? $"step \"{name}\" timed out.");
                }
                catch (Exception ex)
                {
                    ex.Log();
                    AbortRestock($"step \"{name}\" failed: {ex.Message}");
                }

                return true;
            };

            // Keep the task manager's own limit above ours so our abort (with cleanup) always fires first.
            TM.Enqueue(task, timeoutMs + 5000, false, name);
        }

        /// <summary>
        /// Drops every queued restock task, then backs out of the retainer menus as far as possible
        /// and restores Yes Already / AutoRetainer.
        /// </summary>
        private static void AbortRestock(string reason)
        {
            DuoLog.Error(string.Format(CraftingStrings.RetainerRestockAbortedX, reason));
            TM.Abort();

            EnqueueRestockCleanupStep("AbortCloseRetainer", () => RetainerHandlers.CloseAgentRetainer() == true, 500);
            TM.DelayNext("AbortClickQuit", 300);
            EnqueueRestockCleanupStep("AbortSelectQuit", () => RetainerHandlers.SelectQuit() == true, 1500);
            TM.DelayNext("AbortCloseRetainerList", 300);
            EnqueueRestockCleanupStep("AbortCloseRetainerList", () => RetainerListHandlers.CloseRetainerList() == true, 1500);
            TM.Enqueue(FinishRestock, "FinishRestock");
        }

        /// <summary>Best-effort cleanup step: gives up quietly instead of aborting, and is skipped when not at a bell.</summary>
        private static void EnqueueRestockCleanupStep(string name, Func<bool> step, int timeoutMs)
        {
            long deadline = 0;
            Func<bool?> task = () =>
            {
                try
                {
                    if (deadline == 0)
                        deadline = Environment.TickCount64 + timeoutMs;

                    return !Svc.Condition[ConditionFlag.OccupiedSummoningBell] || step() || Environment.TickCount64 > deadline;
                }
                catch (Exception ex)
                {
                    ex.Log();
                    return true;
                }
            };

            TM.Enqueue(task, timeoutMs + 5000, false, name);
        }

        private static void FinishRestock()
        {
            try { YesAlready.Unlock(); } catch (Exception ex) { ex.Log(); }
            try { AutoRetainerIPC.Unsuppress(); } catch (Exception ex) { ex.Log(); }
            Svc.Framework.Update -= Tick;
        }

        /// <summary>
        /// Picks the smallest set of retainers that can supply as much of every request as the cached stock allows.
        /// Ties are broken in favour of the set holding the most HQ. Caller must hold <see cref="CacheLock"/>.
        /// </summary>
        private static List<(ulong RetainerId, List<uint> ItemIds)> PlanRetainerVisits(List<(uint ItemId, long Amount)> requests)
        {
            var candidates = RetainerData
                .Select(x => (
                    RetainerId: x.Key,
                    Stock: requests
                        .Where(r => x.Value.TryGetValue(r.ItemId, out var item) && item.Quantity > 0)
                        .ToDictionary(r => r.ItemId, r => (Quantity: (long)x.Value[r.ItemId].Quantity, HQ: (long)x.Value[r.ItemId].HQQuantity))))
                .Where(x => x.Stock.Count > 0)
                .ToList();

            List<(ulong RetainerId, List<uint> ItemIds)> ToVisits(Func<int, bool> selected) => candidates
                .Where((_, i) => selected(i))
                .Select(c => (c.RetainerId, requests.Select(r => r.ItemId).Where(c.Stock.ContainsKey).ToList()))
                .ToList();

            // A character has at most 10 retainers, so checking every combination is cheap. Bail out if that ever stops being true.
            var n = candidates.Count;
            if (n <= 1 || n > 16)
                return ToVisits(_ => true);

            // The most of each item we can get: what was asked for, or everything the retainers have if that's less.
            var goals = requests
                .Select(r => (r.ItemId, Goal: Math.Min(r.Amount, candidates.Sum(c => c.Stock.TryGetValue(r.ItemId, out var s) ? s.Quantity : 0))))
                .Where(g => g.Goal > 0)
                .ToList();

            var bestMask = (1 << n) - 1;
            var bestCount = int.MaxValue;
            long bestHq = -1;
            for (var mask = 1; mask < 1 << n; mask++)
            {
                var count = BitOperations.PopCount((uint)mask);
                if (count > bestCount) continue;

                var covers = true;
                long hq = 0;
                foreach (var (itemId, goal) in goals)
                {
                    long quantity = 0;
                    for (var i = 0; i < n; i++)
                    {
                        if ((mask & (1 << i)) == 0 || !candidates[i].Stock.TryGetValue(itemId, out var s)) continue;
                        quantity += s.Quantity;
                        hq += s.HQ;
                    }

                    if (quantity < goal)
                    {
                        covers = false;
                        break;
                    }
                }

                if (!covers) continue;

                if (count < bestCount || hq > bestHq)
                {
                    bestMask = mask;
                    bestCount = count;
                    bestHq = hq;
                }
            }

            return ToVisits(i => (bestMask & (1 << i)) != 0);
        }

        public static bool ExtractSingular(uint ItemId, int howManyToGet, ulong retainerKey)
        {
            Svc.Log.Debug($"{howManyToGet}");
            if (howManyToGet != 0)
            {
                bool lookingForHQ = RetainerData[retainerKey].Values.Any(x => x.ItemId == ItemId && x.HQQuantity > 0);
                TM.DelayNextImmediate("WaitOnRetainerInventory", 500);
                TM.EnqueueImmediate(() => RetainerHandlers.OpenItemContextMenu(ItemId, lookingForHQ, out firstFoundQuantity), 300);
                TM.DelayNextImmediate("WaitOnNumericPopup", 200);
                TM.EnqueueImmediate(() =>
                {
                    var value = Math.Min(howManyToGet, (int)firstFoundQuantity);
                    if (value == 0) return true;
                    Svc.Log.Debug($"Min withdrawing: {value}, found {firstFoundQuantity}");
                    if (firstFoundQuantity == 1)
                    {
                        howManyToGet -= (int)firstFoundQuantity;
                        TM.EnqueueImmediate(() =>
                        {
                            ExtractSingular(ItemId, howManyToGet, retainerKey);
                        });
                        return true;
                    }
                    if (RetainerHandlers.InputNumericValue(value))
                    {
                        howManyToGet -= value;

                        TM.EnqueueImmediate(() =>
                        {
                            ExtractSingular(ItemId, howManyToGet, retainerKey);
                        });
                        return true;
                    }
                    else
                    {
                        return false;
                    }
                }, 1000);
            }

            return true;
        }

        /// <summary>
        ///     Brings a list's ingredients up to what the list uses. Works out what is short, then hands over
        ///     to the planned restock above: the fewest retainer visits that cover it, each retainer opened
        ///     once, every withdrawal checked, and the whole thing backed out cleanly if a step fails.
        /// </summary>
        public static void RestockFromRetainers(NewCraftingList list)
        {
            var requests = new List<(uint itemId, int amount)>();
            foreach (var material in list.ListMaterials())
            {
                if (list.OnlyRestockNonCrafted && CraftingListHelpers.GetIngredientRecipe(material.Key) is not null)
                    continue;

                var shortBy = material.Value - CraftingListUI.NumberOfIngredient(material.Key);
                if (shortBy > 0)
                    requests.Add((material.Key, shortBy));
            }

            Svc.Log.Debug($"[Restock] {list.Name}: {requests.Count} ingredient(s) short.");
            if (requests.Count == 0)
                return;

            // Callers run this off the main thread; the restock itself reads game state and must not
            Svc.Framework.RunOnFrameworkThread(() => RestockFromRetainers(requests));
        }

        private static unsafe void Tick(IFramework framework)
        {
            if (Svc.Condition[ConditionFlag.OccupiedSummoningBell])
            {
                if (TryGetAddonByName<AddonTalk>("Talk", out var addon) && addon->AtkUnitBase.IsVisible)
                {
                    new AddonMaster.Talk((IntPtr)addon).Click();
                }
            }
        }

        private static bool ExtractItem(Dictionary<int, int> requiredItems, KeyValuePair<int, int> item, ulong key)
        {
            if (requiredItems[item.Key] != 0)
            {
                _InventoryChanged = false;
                TM.EnqueueImmediate(() => GetRetainerItemCount((uint)item.Key));
                bool lookingForHQ = RetainerData[key].Values.Any(x => x.ItemId == item.Key && x.HQQuantity > 0);
                Svc.Log.Debug($"HQ?: {lookingForHQ}");
                TM.DelayNextImmediate("WaitOnRetainerInventory", 500);
                TM.EnqueueImmediate(() => RetainerHandlers.OpenItemContextMenu((uint)item.Key, lookingForHQ, out firstFoundQuantity), 300);
                TM.DelayNextImmediate("WaitOnNumericPopup", 200);
                TM.EnqueueImmediate(() =>
                {
                    var value = Math.Min(requiredItems[item.Key], (int)firstFoundQuantity);
                    if (value == 0) return true;
                    Svc.Log.Debug($"Min withdrawing: {value}, found {firstFoundQuantity}/{requiredItems[item.Key]}");
                    if (firstFoundQuantity == 1) { requiredItems[item.Key] -= (int)firstFoundQuantity; return true; }
                    if (RetainerHandlers.InputNumericValue(value))
                    {
                        requiredItems[item.Key] -= value;
                        TM.EnqueueImmediate(() => _InventoryChanged);
                        TM.EnqueueImmediate(() =>
                        {
                            ExtractItem(requiredItems, item, key);
                        }, "RecursiveExtract");
                        return true;
                    }
                    else
                    {
                        return false;
                    }
                }, 1000);
            }

            return true;
        }

        internal static IGameObject? GetReachableRetainerBell()
        {
            foreach (var x in Svc.Objects)
            {
                if ((x.ObjectKind == ObjectKind.HousingEventObject || x.ObjectKind == ObjectKind.EventObj) && x.Name.ToString().EqualsIgnoreCaseAny(BellName, "リテイナーベル"))
                {
                    if (Vector3.Distance(x.Position, Svc.Objects.LocalPlayer.Position) < GetValidInteractionDistance(x) && x.IsTargetable())
                    {
                        return x;
                    }
                }
            }
            return null;
        }

        /// <summary>The closest summoning bell the client knows about, however far away it is.</summary>
        internal static IGameObject? GetNearestRetainerBell()
        {
            if (Svc.Objects.LocalPlayer is not { } player)
                return null;

            IGameObject? nearest = null;
            var best = float.MaxValue;
            foreach (var x in Svc.Objects)
            {
                if ((x.ObjectKind == ObjectKind.HousingEventObject || x.ObjectKind == ObjectKind.EventObj) && x.Name.ToString().EqualsIgnoreCaseAny(BellName, "リテイナーベル") && x.IsTargetable())
                {
                    var distance = Vector3.Distance(x.Position, player.Position);
                    if (distance < best)
                    {
                        best = distance;
                        nearest = x;
                    }
                }
            }
            return nearest;
        }

        internal static float GetValidInteractionDistance(IGameObject bell)
        {
            if (bell.ObjectKind == ObjectKind.HousingEventObject)
            {
                return 6.5f;
            }
            else if (Inns.List.Contains((ushort)Svc.ClientState.TerritoryType))
            {
                return 4.75f;
            }
            else
            {
                return 4.6f;
            }
        }

        internal static string BellName
        {
            get => LuminaSheets.ClientSheet<EObjName>().GetRow(2000401).Singular.ToString();
        }

        public unsafe static bool IsTargetable(this IGameObject o)
        {
            return o.Struct()->GetIsTargetable();
        }

        public unsafe static FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject* Struct(this IGameObject o)
        {
            return (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)o.Address;
        }
    }
}
