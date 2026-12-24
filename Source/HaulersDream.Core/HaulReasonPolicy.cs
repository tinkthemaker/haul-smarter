using System.Collections.Generic;

namespace HaulersDream.Core
{
    /// <summary>Why a selected item is still lying where it is. Names double as translation key suffixes.</summary>
    public enum HaulReason
    {
        None = 0,
        Forbidden,
        Burning,
        Reserved,
        NeedsOrder,
        KeptForBill,
        NoStorage,
        WrongState,
        StorageFull,
        StoragePromised,
        Paused,
        NobodyAssigned,
        NoHands,
        ItemOutsideArea,
        ItemUnreachable,
        PrisonerFood,
        StorageOutsideArea,
        StorageUnreachable,
        OnlyUnavailable,
        Waiting,
    }

    /// <summary>What storage could do for the item right now.</summary>
    public enum HaulStorageState
    {
        /// <summary>A better place exists and has room.</summary>
        Open,
        /// <summary>No storage allows this kind of item at a better priority.</summary>
        NoneAccepts,
        /// <summary>Some storage allows the kind of item, but not this one (quality, hit points, rot).</summary>
        KindOnly,
        Full,
        /// <summary>There is room, but haulers already under way have promised to fill it.</summary>
        Promised,
    }

    /// <summary>What stops one hauler, ordered by how close that hauler comes to doing the job.</summary>
    public enum HaulerBlock
    {
        NoHands,
        ItemOutsideArea,
        ItemUnreachable,
        PrisonerFood,
        StorageOutsideArea,
        StorageUnreachable,
        None,
    }

    public readonly struct HaulerVerdict
    {
        public readonly HaulerBlock Block;
        /// <summary>False while drafted, downed, asleep, in a mental state and so on.</summary>
        public readonly bool Available;

        public HaulerVerdict(HaulerBlock block, bool available)
        {
            Block = block;
            Available = available;
        }
    }

    public struct HaulItemFacts
    {
        /// <summary>Already lying in storage that accepts it.</summary>
        public bool Stored;
        public bool Forbidden;
        public bool Burning;
        public bool Reserved;
        public bool NeedsOrder;
        public bool KeptForBill;
        public bool Paused;
        public HaulStorageState Storage;
    }

    /// <summary>Picks the one reason worth showing for an item that is not being hauled.</summary>
    public static class HaulReasonPolicy
    {
        /// <summary>
        /// The reason that lies with the item or with storage. False when neither stands in the way, so the
        /// haulers must be asked; true with <see cref="HaulReason.None"/> when the item is where it belongs.
        /// </summary>
        public static bool TryItemReason(in HaulItemFacts item, out HaulReason reason)
        {
            reason = HaulReason.None;
            if (item.Stored && item.Storage != HaulStorageState.Open)
                return true;
            if (item.Forbidden) reason = HaulReason.Forbidden;
            else if (item.Burning) reason = HaulReason.Burning;
            else if (item.Reserved) reason = HaulReason.Reserved;
            else if (item.NeedsOrder) reason = HaulReason.NeedsOrder;
            else if (item.KeptForBill) reason = HaulReason.KeptForBill;
            else if (item.Storage == HaulStorageState.NoneAccepts) reason = HaulReason.NoStorage;
            else if (item.Storage == HaulStorageState.KindOnly) reason = HaulReason.WrongState;
            else if (item.Storage == HaulStorageState.Full) reason = HaulReason.StorageFull;
            else if (item.Storage == HaulStorageState.Promised) reason = HaulReason.StoragePromised;
            else if (item.Paused) reason = HaulReason.Paused;
            return reason != HaulReason.None;
        }

        /// <summary>
        /// The reason that lies with the haulers. <paramref name="who"/> is the index of the first hauler the
        /// message should name, or -1; <paramref name="able"/> counts the haulers it speaks for.
        /// </summary>
        public static HaulReason HaulersReason(IReadOnlyList<HaulerVerdict> haulers, out int who, out int able)
        {
            who = -1;
            able = 0;
            if (haulers == null || haulers.Count == 0)
                return HaulReason.NobodyAssigned;

            int away = -1, awayCount = 0;
            var closest = HaulerBlock.NoHands;
            for (int i = 0; i < haulers.Count; i++)
            {
                var hauler = haulers[i];
                if (hauler.Block != HaulerBlock.None)
                {
                    if (hauler.Block > closest) closest = hauler.Block;
                }
                else if (hauler.Available)
                {
                    if (able++ == 0) who = i;
                }
                else if (awayCount++ == 0) away = i;
            }
            if (able > 0)
                return HaulReason.Waiting;
            if (awayCount > 0)
            {
                who = away;
                able = awayCount;
                return HaulReason.OnlyUnavailable;
            }
            switch (closest)
            {
                case HaulerBlock.ItemOutsideArea: return HaulReason.ItemOutsideArea;
                case HaulerBlock.ItemUnreachable: return HaulReason.ItemUnreachable;
                case HaulerBlock.PrisonerFood: return HaulReason.PrisonerFood;
                case HaulerBlock.StorageOutsideArea: return HaulReason.StorageOutsideArea;
                case HaulerBlock.StorageUnreachable: return HaulReason.StorageUnreachable;
                default: return HaulReason.NoHands;
            }
        }

        /// <summary>Whether a storage group has room left once every promised load has arrived.</summary>
        /// <param name="topUp">Units that fit on stacks of this item already there.</param>
        /// <param name="freeSlots">Empty stack slots.</param>
        /// <param name="slotsForOthers">Empty slots that promised loads of other items will need.</param>
        /// <param name="stackLimit">Stack size of this item.</param>
        /// <param name="promised">Units of this item already promised.</param>
        public static bool RoomLeft(long topUp, int freeSlots, long slotsForOthers, int stackLimit, long promised)
        {
            long free = freeSlots - slotsForOthers;
            if (free < 0) free = 0;
            return topUp + free * stackLimit > promised;
        }

        /// <summary>Empty slots a promised load needs after topping up the stacks already there.</summary>
        public static long SlotsNeeded(long promised, long topUp, int stackLimit)
        {
            long rest = promised - topUp;
            if (rest <= 0) return 0;
            if (stackLimit < 1) stackLimit = 1;
            return (rest + stackLimit - 1) / stackLimit;
        }
    }
}
