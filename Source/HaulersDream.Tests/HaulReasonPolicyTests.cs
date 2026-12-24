using System.Collections.Generic;
using HaulersDream.Core;
using NUnit.Framework;

namespace HaulersDream.Tests
{
    [TestFixture]
    public class HaulReasonPolicyTests
    {
        private static HaulReason Item(HaulItemFacts facts)
        {
            Assert.That(HaulReasonPolicy.TryItemReason(facts, out var reason), Is.True);
            return reason;
        }

        private static HaulerVerdict Hauler(HaulerBlock block, bool available = true)
            => new HaulerVerdict(block, available);

        [TestCase(HaulStorageState.NoneAccepts, HaulReason.NoStorage)]
        [TestCase(HaulStorageState.KindOnly, HaulReason.WrongState)]
        [TestCase(HaulStorageState.Full, HaulReason.StorageFull)]
        [TestCase(HaulStorageState.Promised, HaulReason.StoragePromised)]
        public void LooseItem_NamesTheStorageProblem(HaulStorageState storage, HaulReason expected)
            => Assert.That(Item(new HaulItemFacts { Storage = storage }), Is.EqualTo(expected));

        [Test]
        public void StoredItemWithNowhereBetterToGo_SaysNothing()
        {
            foreach (var storage in new[] { HaulStorageState.NoneAccepts, HaulStorageState.KindOnly,
                HaulStorageState.Full, HaulStorageState.Promised })
                Assert.That(Item(new HaulItemFacts { Stored = true, Forbidden = true, Reserved = true, Storage = storage }),
                    Is.EqualTo(HaulReason.None));
        }

        [Test]
        public void StoredItemWithABetterPlace_IsExplained()
            => Assert.That(Item(new HaulItemFacts { Stored = true, Forbidden = true, Storage = HaulStorageState.Open }),
                Is.EqualTo(HaulReason.Forbidden));

        [Test]
        public void ItemProblemsComeBeforeStorageAndPause()
        {
            var facts = new HaulItemFacts { Forbidden = true, NeedsOrder = true, Paused = true, Storage = HaulStorageState.Full };
            Assert.That(Item(facts), Is.EqualTo(HaulReason.Forbidden));
            facts.Forbidden = false;
            Assert.That(Item(facts), Is.EqualTo(HaulReason.NeedsOrder));
            facts.NeedsOrder = false;
            Assert.That(Item(facts), Is.EqualTo(HaulReason.StorageFull));
            facts.Storage = HaulStorageState.Open;
            Assert.That(Item(facts), Is.EqualTo(HaulReason.Paused));
        }

        [Test]
        public void NothingWrongWithTheItem_AsksTheHaulers()
            => Assert.That(HaulReasonPolicy.TryItemReason(new HaulItemFacts { Storage = HaulStorageState.Open }, out _), Is.False);

        [Test]
        public void NoHaulers_NobodyAssigned()
        {
            Assert.That(HaulReasonPolicy.HaulersReason(new List<HaulerVerdict>(), out int who, out _),
                Is.EqualTo(HaulReason.NobodyAssigned));
            Assert.That(who, Is.EqualTo(-1));
        }

        [Test]
        public void AnyAbleHauler_BeatsEveryBlock_AndIsNamed()
        {
            var haulers = new[] { Hauler(HaulerBlock.StorageUnreachable), Hauler(HaulerBlock.None, available: false),
                Hauler(HaulerBlock.None), Hauler(HaulerBlock.None) };
            Assert.That(HaulReasonPolicy.HaulersReason(haulers, out int who, out int able), Is.EqualTo(HaulReason.Waiting));
            Assert.That(who, Is.EqualTo(2));
            Assert.That(able, Is.EqualTo(2));
        }

        [Test]
        public void OnlySleepersCouldDoIt_SaysSo()
        {
            var haulers = new[] { Hauler(HaulerBlock.ItemOutsideArea), Hauler(HaulerBlock.None, available: false) };
            Assert.That(HaulReasonPolicy.HaulersReason(haulers, out int who, out int able), Is.EqualTo(HaulReason.OnlyUnavailable));
            Assert.That(who, Is.EqualTo(1));
            Assert.That(able, Is.EqualTo(1));
        }

        [Test]
        public void AllBlocked_ReportsTheHaulerWhoCameClosest()
        {
            var haulers = new[] { Hauler(HaulerBlock.ItemUnreachable), Hauler(HaulerBlock.StorageOutsideArea),
                Hauler(HaulerBlock.NoHands) };
            Assert.That(HaulReasonPolicy.HaulersReason(haulers, out int who, out _), Is.EqualTo(HaulReason.StorageOutsideArea));
            Assert.That(who, Is.EqualTo(-1));
        }

        [Test]
        public void EveryBlockHasAReasonOfItsOwn()
        {
            var seen = new HashSet<HaulReason>();
            foreach (HaulerBlock block in System.Enum.GetValues(typeof(HaulerBlock)))
                Assert.That(seen.Add(HaulReasonPolicy.HaulersReason(new[] { Hauler(block) }, out _, out _)), Is.True, block.ToString());
        }

        [Test]
        public void PromisesUseUpRoom()
        {
            Assert.That(HaulReasonPolicy.RoomLeft(topUp: 0, freeSlots: 2, slotsForOthers: 1, stackLimit: 75, promised: 74), Is.True);
            Assert.That(HaulReasonPolicy.RoomLeft(topUp: 0, freeSlots: 2, slotsForOthers: 1, stackLimit: 75, promised: 75), Is.False);
            Assert.That(HaulReasonPolicy.RoomLeft(topUp: 10, freeSlots: 0, slotsForOthers: 5, stackLimit: 75, promised: 9), Is.True);
        }

        [Test]
        public void PromisedLoadsTopUpBeforeTakingSlots()
        {
            Assert.That(HaulReasonPolicy.SlotsNeeded(promised: 20, topUp: 20, stackLimit: 75), Is.EqualTo(0));
            Assert.That(HaulReasonPolicy.SlotsNeeded(promised: 96, topUp: 20, stackLimit: 75), Is.EqualTo(2));
        }
    }
}
