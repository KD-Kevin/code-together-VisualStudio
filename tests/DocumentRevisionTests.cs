using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CodeTogether.VisualStudio
{
    [TestClass]
    public sealed class DocumentRevisionTests
    {
        [TestMethod]
        public void WorkspaceIdentityUsesRootAndDirectories()
        {
            string root = Path.Combine(Path.GetTempPath(), "layout", "project");
            string other = Path.Combine(Path.GetTempPath(), "second-checkout");
            Assert.AreEqual("game/player.cs", DocumentRevision.Relative(root, Path.Combine(root, "Game", "Player.cs")));
            Assert.AreEqual(DocumentRevision.Relative(root, Path.Combine(root, "Game", "Player.cs")),
                DocumentRevision.Relative(other, Path.Combine(other, "Game", "Player.cs")));
            Assert.AreNotEqual("game/player.cs", DocumentRevision.Relative(root, Path.Combine(root, "Editor", "Player.cs")));
            Assert.IsNull(DocumentRevision.Relative(root, Path.Combine(root + "-sibling", "Game", "Player.cs")));
        }

        [DataTestMethod]
        [DataRow("../assets.cs")]
        [DataRow("content/../assets.cs")]
        [DataRow("content//assets.cs")]
        [DataRow("content/./assets.cs")]
        [DataRow("/absolute.cs")]
        [DataRow("c:/outside.cs")]
        [DataRow("src/file.cs:AlternateStream")]
        [DataRow("src\\assets.cs")]
        public void RejectsAmbiguousOrEscapingPaths(string path) => Assert.IsFalse(DocumentRevision.IsRelative(path));

        [TestMethod]
        public void UnsavedRevisionCannotMatchAnOlderSuggestion()
        {
            string saved = "first\nold\nlast";
            string current = saved + "\nunsaved";
            var edit = Edit(saved);
            Assert.IsNotNull(DocumentRevision.ApplyBlocker(DocumentRevision.Hash(current), false, true, true, true, edit, current));
        }

        [TestMethod]
        public void ValidSuggestionCanTargetAnUnsavedRevision()
        {
            string current = "first\nold\nlocal unsaved changes";
            var edit = Edit(current);
            Assert.IsNull(DocumentRevision.ApplyBlocker(DocumentRevision.Hash(current), false, true, true, true, edit, current));
        }

        [TestMethod]
        public void SyncProtectsUnsavedWorkAndLocalLocksEvenWithAValidRevision()
        {
            string current = "first\nold\nlast";
            var edit = Edit(current);
            edit.Sync = true;
            string revision = DocumentRevision.Hash(current);
            Assert.IsNotNull(DocumentRevision.ApplyBlocker(revision, true, true, true, false, edit, current));
            Assert.IsNotNull(DocumentRevision.ApplyBlocker(revision, false, true, true, true, edit, current));
            Assert.IsNotNull(DocumentRevision.ApplyBlocker(revision, false, true, false, false, edit, current));
            Assert.IsNotNull(DocumentRevision.ApplyBlocker(revision, false, false, true, false, edit, current));
            Assert.IsNull(DocumentRevision.ApplyBlocker(revision, false, true, true, false, edit, current));
        }

        [TestMethod]
        public void CorrectRevisionStillRequiresTheExactRangeAndWritePermission()
        {
            string current = "first\nold\nlast";
            var edit = Edit(current);
            string revision = DocumentRevision.Hash(current);
            Assert.IsNotNull(DocumentRevision.ApplyBlocker(revision, false, false, true, false, edit, current));
            Assert.IsNotNull(DocumentRevision.ApplyBlocker(revision, true, true, true, false, edit, current));
            edit.Start++;
            Assert.IsNotNull(DocumentRevision.ApplyBlocker(revision, false, true, true, false, edit, current));
        }

        private static PendingEdit Edit(string text) => new PendingEdit
        { Start = 6, Before = "old", After = "new", Path = "script.cs", Revision = DocumentRevision.Hash(text), Source = 2 };
    }
}
