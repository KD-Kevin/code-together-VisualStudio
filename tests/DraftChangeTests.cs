using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CodeTogether.VisualStudio
{
    [TestClass]
    public sealed class DraftChangeTests
    {
        [DataTestMethod]
        [DataRow("abc", "abXYZc", 2, "", "XYZ")]
        [DataRow("abc", "ac", 1, "b", "")]
        [DataRow("abc", "aXC", 1, "bc", "XC")]
        [DataRow("", "abc", 0, "", "abc")]
        [DataRow("abc", "", 0, "abc", "")]
        [DataRow("abc", "abc", 3, "", "")]
        public void ComputesTheChangedRange(string baseline, string draft, int start, string before, string after)
        {
            DraftChange change = DraftChange.Between(baseline, draft);
            Assert.AreEqual(start, change.Start);
            Assert.AreEqual(before, change.Before);
            Assert.AreEqual(after, change.After);
            Assert.AreEqual(draft, baseline.Remove(change.Start, change.Before.Length).Insert(change.Start, change.After));
        }
    }
}
