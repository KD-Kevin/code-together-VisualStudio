using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CodeTogether.VisualStudio.Tests
{
    [TestClass]
    public sealed class SessionSoundRosterTests
    {
        [TestMethod]
        public void OpeningAndClosingASecondLocalAdapterIsSilent()
        {
            var roster = new SessionSoundRoster();
            Assert.AreEqual(SessionSound.None, roster.Observe(2, Array.Empty<int>()));
            Assert.AreEqual(SessionSound.None, roster.Leave(false));
        }

        [TestMethod]
        public void RemoteAdapterChangesAreSilentUntilThatDeveloperLeaves()
        {
            var roster = new SessionSoundRoster();
            Assert.AreEqual(SessionSound.Join, roster.Observe(1, Array.Empty<int>()));
            Assert.AreEqual(SessionSound.Join, roster.Observe(1, new[] { 42 }));
            Assert.AreEqual(SessionSound.None, roster.Observe(2, new[] { 42, 42 }));
            Assert.AreEqual(SessionSound.None, roster.Observe(1, new[] { 42 }));
            Assert.AreEqual(SessionSound.Disconnect, roster.Observe(1, Array.Empty<int>()));
            Assert.AreEqual(SessionSound.Disconnect, roster.Leave(false));
        }
    }
}
