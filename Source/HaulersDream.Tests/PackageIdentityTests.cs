using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using NUnit.Framework;

namespace HaulersDream.Tests
{
    /// <summary>
    /// This rewrite must never be mistaken for the original mod, by the game, by Harmony or by Steam.
    /// The original's package ID appears in one place only, the metadata that stops both being enabled together;
    /// its author is credited wherever this version describes itself.
    /// </summary>
    [TestFixture]
    public class PackageIdentityTests
    {
        private const string OriginalPackageId = "giwaffed.HaulersDream";

        [Test]
        public void PackageIdMatchesTheIdCompiledIntoTheMod()
        {
            string packageId = About().Element("packageId")?.Value;
            Assert.That(packageId, Is.Not.EqualTo(OriginalPackageId).IgnoreCase);
            string source = File.ReadAllText(Path.Combine(RepoRoot(), "Source", "HaulersDream", "HaulersDreamMod.cs"));
            Assert.That(Constant(source, "PackageId"), Is.EqualTo(packageId));
            Assert.That(Constant(source, "HarmonyId"), Is.EqualTo(packageId));
        }

        [Test]
        public void MetadataDeclaresTheOriginalIncompatible()
        {
            var incompatible = About().Element("incompatibleWith")?.Elements("li").Select(e => e.Value).ToArray();
            Assert.That(incompatible, Does.Contain(OriginalPackageId));
        }

        [Test]
        public void SourceNeverNamesTheOriginalPackageId()
        {
            string root = Path.Combine(RepoRoot(), "Source", "HaulersDream");
            var offenders = Directory.GetFiles(root, "*.cs", SearchOption.TopDirectoryOnly)
                .Where(f => File.ReadAllText(f).ToLowerInvariant().Contains(OriginalPackageId.ToLowerInvariant()))
                .Select(Path.GetFileName);
            Assert.That(offenders, Is.Empty);
        }

        [Test]
        public void WorkshopIdIsNotTheOriginals()
        {
            string path = Path.Combine(RepoRoot(), "About", "PublishedFileId.txt");
            if (File.Exists(path)) // absent until this mod has its own Workshop page
                Assert.That(File.ReadAllText(path).Trim(), Is.Not.EqualTo("3742459652"));
        }

        // The CC BY-NC-SA license asks for this credit wherever the mod is shared, so an edit must not lose it.
        [TestCase("About/About.xml")]
        [TestCase("About/SteamDescription.txt")]
        [TestCase("About/Disclaimer.md")]
        [TestCase("README.md")]
        public void TheOriginalAuthorIsCredited(string file)
        {
            string text = File.ReadAllText(Path.Combine(RepoRoot(), file));
            Assert.That(text, Does.Contain("I'm A Giraffe").And.Contain("https://github.com/Refzlund/haulers-dream")
                .And.Contain("tinkthemaker"));
        }

        [Test]
        public void TheOriginalAuthorIsNotListedAsThisVersionsAuthor()
            => Assert.That(About().Element("author")?.Value, Is.EqualTo("tinkthemaker"));

        private static string Constant(string source, string name)
            => Regex.Match(source, "const string " + name + " = \"([^\"]+)\"").Groups[1].Value;

        private static XElement About()
            => XDocument.Load(Path.Combine(RepoRoot(), "About", "About.xml")).Root;

        private static string RepoRoot()
        {
            var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "About", "About.xml")))
                directory = directory.Parent;
            Assert.That(directory, Is.Not.Null, "Could not locate the repository root containing About/About.xml");
            return directory.FullName;
        }
    }
}
