using Artisan.RawInformation;
using Dalamud.Plugin.Ipc;
using ECommons;
using ECommons.DalamudServices;
using ECommons.ImGuiMethods;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Artisan.IPC
{
    // https://github.com/Knightmore/Knightshopper/blob/main/docs/IPC.md
    internal static class Knightshopper
    {
        internal enum CurrencyId
        {
            BicolorGemstone = 0,
            CompanySeal = 1,
            Gil = 2,
            Hunt = 3,
            MGP = 4,
            PVP = 5,
            Scrip = 6,
            Tomestone = 7,
            Firmament = 8,
            Cosmocredits = 9,
            OccultCrescent = 10,
        }

        private const int Started = 0, NotAllowed = 6;
        private const int PreviewQueued = 0;
        private const int Succeeded = 3, Failed = 4, Cancelled = 5;

        private const int MaxItems = 500, MaxName = 100;

        private static ICallGateSubscriber<int, (uint ItemId, uint Quantity)[], (int Result, Guid OperationId, string Message)>? _startItems;
        private static ICallGateSubscriber<string, (uint ItemId, uint AmountToBuy)[], Task<(int Result, string Message)>>? _openImportPreview;
        private static ICallGateSubscriber<Guid, (int State, int CurrentIndex, int TotalItems, uint CurrentItemId, string Message)>? _getStatus;
        private static ICallGateSubscriber<Guid, bool>? _isRunning;
        private static ICallGateSubscriber<Guid, bool>? _cancel;
        private static ICallGateSubscriber<Guid, int, string, object>? _finished;

        private static Guid _operation;

        internal static void Init()
        {
            var pi = Svc.PluginInterface;
            _startItems = pi.GetIpcSubscriber<int, (uint ItemId, uint Quantity)[], (int Result, Guid OperationId, string Message)>("Knightshopper.Purchase.StartItems");
            _openImportPreview = pi.GetIpcSubscriber<string, (uint ItemId, uint AmountToBuy)[], Task<(int Result, string Message)>>("Knightshopper.List.OpenImportPreview");
            _getStatus = pi.GetIpcSubscriber<Guid, (int State, int CurrentIndex, int TotalItems, uint CurrentItemId, string Message)>("Knightshopper.Purchase.GetStatus");
            _isRunning = pi.GetIpcSubscriber<Guid, bool>("Knightshopper.Purchase.IsRunning");
            _cancel = pi.GetIpcSubscriber<Guid, bool>("Knightshopper.Purchase.Cancel");
            _finished = pi.GetIpcSubscriber<Guid, int, string, object>("Knightshopper.Purchase.Finished");
            _finished.Subscribe(OnFinished);
        }

        internal static void Dispose()
        {
            _finished?.Unsubscribe(OnFinished);
            Cancel();
        }

        internal static bool CanImport => _openImportPreview?.HasFunction == true;

        internal static bool CanBuy => _startItems?.HasFunction == true;

        internal static bool IsBuying
        {
            get
            {
                if (_operation == Guid.Empty)
                    return false;

                try
                {
                    return _isRunning!.InvokeFunc(_operation);
                }
                catch
                {
                    _operation = Guid.Empty;
                    return false;
                }
            }
        }

        internal static void Cancel()
        {
            if (!IsBuying)
                return;

            try
            {
                _cancel!.InvokeFunc(_operation);
            }
            catch (Exception e)
            {
                e.Log();
            }
        }

        /// <param name="target">How many to hold in total, not how many to buy.</param>
        internal static void Buy(CurrencyId currency, uint itemId, uint target, int amount)
        {
            var name = itemId.NameOfItem();
            try
            {
                var (result, operation, message) = _startItems!.InvokeFunc((int)currency, [(itemId, target)]);
                if (result != Started)
                {
                    Notify.Error(result == NotAllowed ? ListsStrings.KnightshopperNotAllowed : string.Format(ListsStrings.KnightshopperCouldNotBuyX, name, message));
                    return;
                }

                _operation = operation;
                Notify.Success(string.Format(ListsStrings.KnightshopperBuyingXX, amount, name));

                // May have finished before we knew its id
                var status = _getStatus!.InvokeFunc(operation);
                if (status.State is Succeeded or Failed or Cancelled)
                    OnFinished(operation, status.State, status.Message);
            }
            catch (Exception e)
            {
                e.Log();
                Notify.Error(string.Format(ListsStrings.KnightshopperCouldNotBuyX, name, e.Message));
            }
        }

        internal static async void OpenImportPreview(string name, (uint ItemId, uint AmountToBuy)[] items)
        {
            string? error = null;
            try
            {
                name = name.Trim();
                if (name.Length == 0) name = "Artisan";
                if (name.Length > MaxName) name = name[..MaxName].Trim();
                items = GroupByVendor(items);
                if (items.Length > MaxItems)
                {
                    Svc.Log.Warning($"Knightshopper takes {MaxItems} items at most, so {items.Length - MaxItems} were left out");
                    items = items[..MaxItems];
                }

                var (result, message) = await _openImportPreview!.InvokeFunc(name, items);
                if (result != PreviewQueued)
                    error = message;
            }
            catch (Exception e)
            {
                e.Log();
                error = e.Message;
            }

            if (error is not null)
                _ = Svc.Framework.RunOnFrameworkThread(() => Notify.Error(string.Format(ListsStrings.KnightshopperPreviewFailed, error)));
        }

        private static (uint ItemId, uint AmountToBuy)[] GroupByVendor((uint ItemId, uint AmountToBuy)[] items)
        {
            var stock = items
                .SelectMany(i => Vendors.OffersFor(i.ItemId)
                    .Where(o => o.Prices.Length == 1)
                    .Select(o => (o.NpcId, Currency: CurrencyOf(o.Prices[0].Currency), i.ItemId)))
                .Where(x => x.Currency is not null)
                .GroupBy(x => (x.NpcId, Currency: x.Currency!.Value), x => x.ItemId)
                .Select(g => (g.Key.NpcId, g.Key.Currency, Items: g.ToHashSet(),
                    Territory: Vendors.TryGetSpot(g.Key.NpcId, out var spot) ? spot.Territory : uint.MaxValue))
                .OrderBy(v => v.Currency != CurrencyId.Gil)
                .ThenBy(v => v.Currency)
                .ThenBy(v => v.Territory)
                .ThenBy(v => v.NpcId)
                .ToList();

            // Keep taking the vendor that covers the most of what's left
            var left = items.Select(i => i.ItemId).ToHashSet();
            var vendorOf = new Dictionary<uint, int>();
            while (stock.Count > 0)
            {
                var best = Enumerable.Range(0, stock.Count).MaxBy(i => stock[i].Items.Count(left.Contains));
                var covered = stock[best].Items.Where(left.Contains).ToList();
                if (covered.Count == 0)
                    break;

                foreach (var item in covered)
                    vendorOf[item] = best;
                left.ExceptWith(covered);
            }

            return items.OrderBy(i => vendorOf.GetValueOrDefault(i.ItemId, int.MaxValue)).ToArray();
        }

        internal static List<(CurrencyId Id, string Name)> CurrenciesFor(uint itemId)
            => Vendors.OffersFor(itemId)
                .Where(o => o.Prices.Length == 1)
                .Select(o => o.Prices[0].Currency)
                .Distinct()
                .Select(item => (Id: CurrencyOf(item), Item: item))
                .Where(x => x.Id is not null)
                .GroupBy(x => x.Id!.Value, x => x.Item.NameOfItem())
                .OrderBy(g => g.Key != CurrencyId.Gil)
                .ThenBy(g => g.Key)
                .Select(g => (g.Key, string.Join(" / ", g)))
                .ToList();

        private static unsafe CurrencyId? CurrencyOf(uint itemId)
        {
            switch (itemId)
            {
                case Vendors.Gil:
                    return CurrencyId.Gil;
                // Grand Company seals
                case 20 or 21 or 22:
                    return itemId == 19u + PlayerState.Instance()->GrandCompany ? CurrencyId.CompanySeal : null;
                // Wolf Marks, Trophy Crystals
                case 25 or 36656:
                    return CurrencyId.PVP;
                // Allied Seals, Centurio Seals, Sacks of Nuts
                case 27 or 10307 or 26533:
                    return CurrencyId.Hunt;
                case 29:
                    return CurrencyId.MGP;
                case 26807:
                    return CurrencyId.BicolorGemstone;
                case 28063:
                    return CurrencyId.Firmament;
                // White, purple, orange scrips
                case 25199 or 25200 or 33913 or 33914 or 41784 or 41785:
                    return CurrencyId.Scrip;
                // Enlightenment pieces
                case 45043 or 45044:
                    return CurrencyId.OccultCrescent;
                case 45690:
                    return CurrencyId.Cosmocredits;
                default:
                    return LuminaSheets.Sheet<TomestonesItem>().Any(t => t.Item.RowId == itemId && t.Tomestones.RowId != 0) ? CurrencyId.Tomestone : null;
            }
        }

        private static void OnFinished(Guid operation, int state, string message)
        {
            // Fires for other plugins' purchases too
            if (operation == Guid.Empty || operation != _operation)
                return;

            _operation = Guid.Empty;
            _ = Svc.Framework.RunOnFrameworkThread(() =>
            {
                if (state == Succeeded)
                    Notify.Success(ListsStrings.KnightshopperFinished);
                else if (state == Cancelled)
                    Notify.Info(ListsStrings.KnightshopperStopped);
                else
                    Notify.Error(string.Format(ListsStrings.KnightshopperFailed, message));
            });
        }
    }
}
