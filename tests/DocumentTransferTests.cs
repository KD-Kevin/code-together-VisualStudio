using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CodeTogether.VisualStudio
{
    [TestClass]
    public sealed class DocumentTransferTests
    {
        [TestMethod]
        public void LargeUnicodeVersionRoundTripsWithinSharedPerspectiveFrameLimit()
        {
            string original = string.Concat(Enumerable.Repeat("引数→🚀\u0001", 18000));
            var payload = new JObject { ["path"] = "src/script.cs", ["revision"] = DocumentRevision.Hash(original), ["text"] = original };
            JObject[] parts = DocumentTransfer.Parts(payload).ToArray();
            Assert.IsTrue(parts.Length > 1);
            var receiver = new DocumentTransfer();
            for (int i = 0; i < parts.Length; i++)
            {
                Assert.IsTrue(parts[i].ToString(Formatting.None).Length < 65000);
                JObject received = receiver.Receive(1, "version", parts[i]);
                if (i == parts.Length - 1) Assert.IsTrue(JToken.DeepEquals(payload, received));
                else Assert.IsNull(received);
            }
        }

        [TestMethod]
        public void IncompleteVersionsAndChunksFromOtherClientsCannotAssemble()
        {
            var payload = new JObject { ["text"] = new string('a', 50000) };
            JObject[] parts = DocumentTransfer.Parts(payload).ToArray();
            var receiver = new DocumentTransfer();
            Assert.IsNull(receiver.Receive(1, "version", parts[0]));
            Assert.IsNull(receiver.Receive(2, "version", parts[1]));
            Assert.IsNull(receiver.Receive(1, "sync", parts[1]));
            Assert.IsNull(receiver.Receive(1, "version", parts[2]));
            Assert.IsNull(receiver.Receive(1, "version", parts[1]));
        }
    }
}
