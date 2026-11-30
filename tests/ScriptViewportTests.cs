using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace CodeTogether.VisualStudio.Tests
{
    [TestClass]
    public sealed class ScriptViewportTests
    {
        [TestMethod]
        public void PositionAtEndOfSnapshotIsValid()
        {
            var viewport = ScriptViewport.Parse(JObject.Parse("{\"caret\":10,\"top\":5,\"left\":0}"));
            Assert.IsTrue(viewport.Fits(10));
            Assert.IsFalse(viewport.Fits(9));
        }

        [DataTestMethod]
        [DataRow("{}")]
        [DataRow("{\"caret\":0,\"top\":0}")]
        [DataRow("{\"caret\":-1,\"top\":0,\"left\":0}")]
        [DataRow("{\"caret\":0,\"top\":131073,\"left\":0}")]
        [DataRow("{\"caret\":0,\"top\":0,\"left\":100001}")]
        [DataRow("{\"caret\":1.2,\"top\":0,\"left\":0}")]
        [DataRow("{\"caret\":999999999999999999999999,\"top\":0,\"left\":0}")]
        public void InvalidOrLegacyViewportDoesNotMoveEditor(string message)
        {
            Assert.IsFalse(ScriptViewport.Parse(JObject.Parse(message)).Published);
        }
    }
}
