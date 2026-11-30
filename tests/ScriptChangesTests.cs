using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CodeTogether.VisualStudio.Tests
{
    [TestClass]
    public sealed class ScriptChangesTests
    {
        [TestMethod]
        public void ListsOnlyNewAndChangedScriptsInsideWorkspace()
        {
            var changes = ScriptChanges.ParseStatus(" M game/Foo.cs\0?? game/space name.py\0A  game/Add.ts\0D  game/Deleted.cs\0?? game/.env\0 M elsewhere/Other.cs\0R  game/Renamed.cs\0game/Prior.cs\0", "game/");
            CollectionAssert.AreEquivalent(new[] { "Foo.cs", "space name.py", "Add.ts", "Renamed.cs" }, new System.Collections.Generic.List<string>(changes.Keys));
            Assert.AreEqual("Modified", changes["Foo.cs"]);
            Assert.AreEqual("New", changes["space name.py"]);
            Assert.AreEqual("New", changes["Add.ts"]);
        }

        [TestMethod]
        public void RejectsPathsOutsideTheWorkspaceAndNonScriptFiles()
        {
            Assert.IsFalse(ScriptChanges.IsScript("../script.cs"));
            Assert.IsFalse(ScriptChanges.IsScript("foo\\script.cs"));
            Assert.IsFalse(ScriptChanges.IsScript(".env"));
            Assert.IsTrue(ScriptChanges.IsScript("Scripts/Hello.CS"));
        }
    }
}
