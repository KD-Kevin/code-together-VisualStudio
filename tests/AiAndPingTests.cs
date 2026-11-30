using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace CodeTogether.VisualStudio.Tests
{
    [TestClass]
    public sealed class AiAndPingTests
    {
        [TestMethod]
        public void OfflineUnityProfileRetainsSettingsAndItsIdentityWhenRenamed()
        {
            var profiles = JArray.Parse("[{\"nickname\":\"Cody\",\"model\":\"Codex\",\"mode\":\"off\",\"allowEdits\":true,\"dailyRequests\":12}]");
            var offline = (JObject)LocalAiProfiles.Display(profiles, null)[0];
            string id = (string)offline["id"];
            Assert.AreEqual("Default", (string)offline["model"]);
            Assert.IsTrue((bool)offline["allowEdits"]);
            Assert.AreEqual(12, (int)offline["dailyRequests"]);
            Assert.IsFalse((bool)offline["ready"]);

            offline["mode"] = "on-request";
            offline["nickname"] = "Renamed";
            LocalAiProfiles.Save(profiles, id, offline);
            var connected = new JArray(new JObject { ["id"] = id, ["model"] = "Default", ["mode"] = "on-request", ["ready"] = true });
            var ready = (JObject)LocalAiProfiles.Display(profiles, connected)[0];
            Assert.AreEqual(id, (string)ready["id"]);
            Assert.AreEqual("Renamed", (string)ready["nickname"]);
            Assert.IsTrue((bool)ready["ready"]);
        }

        [TestMethod]
        public void SavingLegacyAgentRemovesNullBudgetFieldsAndAcceptsBlankLimits()
        {
            var profiles = JArray.Parse("[{\"nickname\":\"Cody\",\"model\":\"Codex\",\"modelId\":\"Default\",\"mode\":\"off\",\"allowEdits\":true,\"dailyRequests\":null,\"dailyOutputTokens\":null}]");
            var displayed = (JObject)LocalAiProfiles.Display(profiles, null)[0];
            displayed["mode"] = "on-request";
            LocalAiProfiles.Save(profiles, (string)displayed["id"], displayed);
            Assert.IsNull(profiles[0]["dailyRequests"]);
            Assert.IsNull(profiles[0]["dailyOutputTokens"]);
            Assert.IsTrue((bool)profiles[0]["allowEdits"]);
            Assert.IsTrue(LocalAiProfiles.TryReadBudget(" ", out int budget));
            Assert.AreEqual(0, budget);
            Assert.IsFalse(LocalAiProfiles.TryReadBudget("-1", out _));
            Assert.IsFalse(LocalAiProfiles.TryReadBudget("1.5", out _));
            Assert.IsFalse(LocalAiProfiles.TryReadBudget("100000001", out _));
        }

        [TestMethod]
        public void PingFlashChangesTintInTheCorrectDirection()
        {
            Assert.AreEqual("#555555", PingFlash.Tint("#000000"));
            Assert.AreEqual("#AAAAAA", PingFlash.Tint("#FFFFFF"));
            Assert.IsFalse(PingFlash.IsTinted(0, 2, false));
            Assert.IsTrue(PingFlash.IsTinted(0.3, 2, false));
            Assert.IsFalse(PingFlash.IsTinted(0.3, 2, true));
            Assert.IsFalse(PingFlash.IsTinted(2, 2, false));
            Assert.IsFalse(PingFlash.IsTinted(0, 0, false));
        }
    }
}
