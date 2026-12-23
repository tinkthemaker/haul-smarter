using System.IO;
using HaulersDream.Core;
using NUnit.Framework;

namespace HaulersDream.Tests
{
    [TestFixture]
    public class HaulToStackPolicyTests
    {
        [Test]
        public void StackCell_BeatsNonStack_EvenWhenFarther()
        {
            Assert.That(HaulToStackPolicy.IsBetter(true, 100f, false, 1f), Is.True);
            Assert.That(HaulToStackPolicy.IsBetter(false, 1f, true, 100f), Is.False);
        }

        [Test]
        public void EqualKind_NearerWins()
        {
            Assert.That(HaulToStackPolicy.IsBetter(true, 4f, true, 9f), Is.True);
            Assert.That(HaulToStackPolicy.IsBetter(true, 9f, true, 4f), Is.False);
            Assert.That(HaulToStackPolicy.IsBetter(false, 4f, false, 9f), Is.True);
        }

        [Test]
        public void EqualDistance_DoesNotChurn()
        {
            // Not strictly better -> keep the incumbent (stable choice).
            Assert.That(HaulToStackPolicy.IsBetter(true, 5f, true, 5f), Is.False);
        }

        [Test]
        public void RadiusScan_OnlyForRoomlessOrMapEdgeRooms()
        {
            Assert.That(HaulToStackPolicy.UseRadiusScan(hasRoom: false, roomTouchesMapEdge: false), Is.True, "no room at all");
            Assert.That(HaulToStackPolicy.UseRadiusScan(hasRoom: true, roomTouchesMapEdge: true), Is.True, "the open outdoors");
            Assert.That(HaulToStackPolicy.UseRadiusScan(hasRoom: true, roomTouchesMapEdge: false), Is.False, "a real room (or enclosed courtyard)");
        }

        [Test]
        public void SameCellMerge_DoesNotRequireAdditionalCapacity()
        {
            Assert.That(HaulToStackPolicy.RequiresAdditionalCapacity(sourceAlreadyAtDestinationCell: true), Is.False);
        }

        [Test]
        public void DifferentCellStorageHaul_RequiresAdditionalCapacity()
        {
            Assert.That(HaulToStackPolicy.RequiresAdditionalCapacity(sourceAlreadyAtDestinationCell: false), Is.True);
        }

        [Test]
        public void ProductionNoCellReservation_InPlaceMergeKeepsNativeReservationBeforeAdmission()
        {
            string source = File.ReadAllText(Path.Combine(RepoRoot(), "Source", "HaulersDream", "HaulToStack.cs"));
            const string gate = "if (!HaulToStackPolicy.RequiresAdditionalCapacity(hauled.Spawned && hauled.Position == job.targetB.Cell))";
            const string admission = "StorageCommitments.ResourceUnitsFor(pawn, group, hauled";
            Assert.That(source, Does.Contain(gate),
                "A merge whose source already occupies its destination cell must not ask the capacity allocator for new room.");
            Assert.That(source.IndexOf(gate, System.StringComparison.Ordinal),
                Is.LessThan(source.IndexOf(admission, System.StringComparison.Ordinal)),
                "The in-place merge gate must run before storage admission can reject the zero-net-capacity job.");
        }

        private static string RepoRoot()
        {
            var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Source", "HaulersDream.sln")))
                directory = directory.Parent;
            Assert.That(directory, Is.Not.Null, "Could not locate the repository root from the test output directory.");
            return directory.FullName;
        }
    }
}
