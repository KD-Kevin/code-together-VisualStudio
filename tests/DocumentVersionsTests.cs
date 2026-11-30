using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CodeTogether.VisualStudio
{
    [TestClass]
    public sealed class DocumentVersionsTests
    {
        [TestMethod]
        public void MissingLocalFileDoesNotPreventRemoteVersionOrSwitchingScripts()
        {
            var versions = new DocumentVersions();
            string first = "teammate buffer that does not exist locally";
            string firstRevision = DocumentRevision.Hash(first);
            Assert.IsTrue(versions.Advertise(18, "src/missing.cs", firstRevision));
            Assert.IsNotNull(versions.Store(18, "src/missing.cs", firstRevision, first));

            Assert.IsTrue(versions.Advertise(18, "tests/missing.cs", "another revision"));
            Assert.AreEqual("tests/missing.cs", versions.Find(18).Path);
            Assert.AreEqual(first, versions.Find(18, "src/missing.cs").Text);
            Assert.AreEqual("src/missing.cs", versions.All.First().Path);
            Assert.IsNull(versions.Store(18, "tests/missing.cs", "wrong revision", "ignored"));
            Assert.IsNull(versions.Find(18).Text);
        }

        [TestMethod]
        public void AFollowedContextDoesNotAdvertiseItsOwnerAsCurrentlyViewingTheScript()
        {
            var versions = new DocumentVersions();
            versions.Remember(11, "src/remote.cs", "original", 5);
            Assert.AreEqual(5u, versions.Find(11, "src/remote.cs").Scope);
            Assert.IsNull(versions.Find(11));
            Assert.IsTrue(versions.Advertise(11, "src/remote.cs", "new", 5));
            Assert.AreEqual("new", versions.Find(11).Revision);
            Assert.IsTrue(versions.StopViewing(11));
            Assert.AreEqual("new", versions.Find(11, "src/remote.cs").Revision);
        }

        [TestMethod]
        public void LosingProjectAccessRemovesEveryRemoteVersion()
        {
            var versions = new DocumentVersions();
            versions.Advertise(2, "src/one.cs", "previous");
            versions.Advertise(2, "src/two.cs", "current");
            versions.RemoveClient(2);
            Assert.IsFalse(versions.All.Any());
            Assert.IsFalse(versions.Viewing.Any());
            versions.Advertise(4, "src/three.cs", "current");
            versions.Clear();
            Assert.IsFalse(versions.All.Any());
        }
    }
}
