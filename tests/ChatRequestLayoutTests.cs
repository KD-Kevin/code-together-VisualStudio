using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CodeTogether.VisualStudio.Tests
{
    [TestClass]
    public sealed class ChatRequestLayoutTests
    {
        [TestMethod]
        public void ChatTabCombinesBothEnabledComposersWithoutDuplicatingChat()
        {
            var layout = new ChatRequestLayout(true, true, true, true, true, false);
            Assert.IsTrue(layout.FooterChat);
            Assert.IsTrue(layout.FooterRequest);
            Assert.IsFalse(layout.ChatPage);
        }

        [TestMethod]
        public void AiTabUsesItsOwnComposersWhenPrimaryIsReady()
        {
            var ready = new ChatRequestLayout(true, true, true, true, false, true);
            Assert.IsTrue(ready.AiPageRequest);
            Assert.IsTrue(ready.AiPageChat);
            Assert.IsFalse(ready.FooterChat);
            Assert.IsFalse(ready.FooterRequest);

            var unavailable = new ChatRequestLayout(true, true, true, false, false, true);
            Assert.IsFalse(unavailable.AiPageRequest);
            Assert.IsFalse(unavailable.FooterRequest);
            Assert.IsTrue(unavailable.FooterChat);
        }

        [TestMethod]
        public void ReadyAiComposerCanAppearWithoutAnActiveSession()
        {
            var layout = new ChatRequestLayout(false, true, true, true, false, false);
            Assert.IsTrue(layout.FooterRequest);
            Assert.IsFalse(layout.FooterChat);
        }
    }
}
