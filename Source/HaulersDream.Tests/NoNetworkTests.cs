using System.IO;
using System.Linq;
using NUnit.Framework;

namespace HaulersDream.Tests
{
    /// <summary>The mod talks to no server: nothing in the shipped source opens a web connection.</summary>
    [TestFixture]
    public class NoNetworkTests
    {
        [Test]
        public void ShippedSourceOpensNoWebConnection()
        {
            var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "About", "About.xml")))
                directory = directory.Parent;
            Assert.That(directory, Is.Not.Null);
            string[] banned = { "UnityWebRequest", "UnityEngine.Networking", "System.Net", "refzlund.com" };
            var files = new[] { "HaulersDream", "HaulersDream.Core" }
                .SelectMany(p => Directory.GetFiles(Path.Combine(directory.FullName, "Source", p), "*.cs"))
                .ToArray();
            Assert.That(files, Is.Not.Empty);
            var offenders = files.Where(f => { string text = File.ReadAllText(f); return banned.Any(text.Contains); })
                .Select(Path.GetFileName);
            Assert.That(offenders, Is.Empty);
        }
    }
}
