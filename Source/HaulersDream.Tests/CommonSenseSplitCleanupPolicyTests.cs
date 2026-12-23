using System.IO;
using HaulersDream.Core;
using NUnit.Framework;

namespace HaulersDream.Tests
{
    /// <summary>
    /// Common Sense 1.7 moved its split-cleanup patch into the Patches namespace. HD must recognise both the
    /// shipped 1.6 type and the shipped 1.7 type without widening the whitelist to arbitrary foreign callbacks.
    /// </summary>
    [TestFixture]
    public class CommonSenseSplitCleanupPolicyTests
    {
        [TestCase("CommonSense.Thing_SplitOff_CommonSensePatch", true)]      // shipped Common Sense 1.6 shape
        [TestCase("CommonSense.Patches.Thing_SplitOff_CommonSensePatch", true)] // shipped Common Sense 1.7 shape
        [TestCase("CommonSense.Patches.Thing_SplitOff_OtherPatch", false)]
        [TestCase("CommonSense.Thing_SplitOff_OtherPatch", false)]
        [TestCase("SomebodyElse.Patches.Thing_SplitOff_CommonSensePatch", false)]
        public void CleanupTypeWhitelist_AcceptsOnlyKnownCommonSenseSplitPatchTypes(string typeName, bool expected)
            => Assert.That(CommonSenseSplitCleanupPolicy.IsSupportedCleanupType(typeName, "CommonSense"), Is.EqualTo(expected));

        [Test]
        public void CleanupTypeWhitelist_RejectsTheSameTypeFromAnotherAssembly()
        {
            Assert.That(CommonSenseSplitCleanupPolicy.IsSupportedCleanupType(
                "CommonSense.Patches.Thing_SplitOff_CommonSensePatch", "NotCommonSense"), Is.False);
        }

        [Test]
        public void ProductionSplitWitness_UsesTheSharedCleanupTypeWhitelist()
        {
            string source = File.ReadAllText(Path.Combine(RepoRoot(), "Source", "HaulersDream", "Patch_RefuelSplitWitness.cs"));
            Assert.That(source, Does.Contain("CommonSenseSplitCleanupPolicy.IsSupportedCleanupType"),
                "The runtime Harmony patch must consume the tested whitelist rather than carrying a divergent inline copy.");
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
