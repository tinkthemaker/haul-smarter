using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using NUnit.Framework;

namespace HaulersDream.Tests
{
    [TestFixture]
    public class BuildTargetMetadataTests
    {
        [Test]
        public void AboutMetadataDeclaresRimWorld17Only()
        {
            string about = File.ReadAllText(Path.Combine(RepoRoot(), "About", "About.xml"));
            Assert.That(about, Does.Contain("<li>1.7</li>"));
            Assert.That(about, Does.Not.Contain("<li>1.6</li>"));
        }

        [Test]
        public void LoadFoldersUsesVersioned17Layout()
        {
            string loadFolders = File.ReadAllText(Path.Combine(RepoRoot(), "LoadFolders.xml"));
            Assert.That(loadFolders, Does.Contain("<v1.7>"));
            Assert.That(loadFolders, Does.Contain("<li>1.7</li>"));
        }

        [TestCase("HaulersDream.dll")]
        [TestCase("HaulersDream.Core.dll")]
        public void ProductionAssemblyTargetsNet10In17Layout(string fileName)
        {
            string assemblyPath = Path.Combine(RepoRoot(), "1.7", "Assemblies", fileName);
            Assert.That(File.Exists(assemblyPath), Is.True, assemblyPath);
            Assert.That(TargetFramework(assemblyPath), Is.EqualTo(".NETCoreApp,Version=v10.0"));
        }

        [Test]
        public void TestProjectDoesNotForkProductionBuildProperties()
        {
            string testProject = File.ReadAllText(Path.Combine(RepoRoot(), "Source", "HaulersDream.Tests", "HaulersDream.Tests.csproj"));
            string sharedProps = File.ReadAllText(Path.Combine(RepoRoot(), "Source", "Directory.Build.props"));
            Assert.That(testProject, Does.Not.Contain("AdditionalProperties=\"SkipRimWorldDeploy=true\""));
            Assert.That(sharedProps, Does.Contain("<SkipRimWorldDeploy"));
        }

        private static string RepoRoot()
        {
            var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "About", "About.xml")))
                directory = directory.Parent;
            Assert.That(directory, Is.Not.Null, "Could not locate the repository root containing About/About.xml");
            return directory.FullName;
        }

        private static string TargetFramework(string assemblyPath)
        {
            var resolver = new PathAssemblyResolver(PlatformAssemblyPaths().Concat(new[] { assemblyPath }));
            using var context = new MetadataLoadContext(resolver);
            var assembly = context.LoadFromAssemblyPath(assemblyPath);
            var attribute = assembly.GetCustomAttributesData().Single(a =>
                a.AttributeType.FullName == "System.Runtime.Versioning.TargetFrameworkAttribute");
            return (string)attribute.ConstructorArguments[0].Value;
        }

        private static string[] PlatformAssemblyPaths()
        {
            if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string trusted && trusted.Length != 0)
                return trusted.Split(Path.PathSeparator);
            return Directory.GetFiles(RuntimeEnvironment.GetRuntimeDirectory(), "*.dll");
        }
    }
}
