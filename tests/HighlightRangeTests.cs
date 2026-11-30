using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CodeTogether.VisualStudio
{
    [TestClass]
    public sealed class HighlightRangeTests
    {
        [TestMethod]
        public void EarlierHighlightsKeepTheirCoverage()
        {
            var remaining = new List<HighlightRange> { new HighlightRange(20, 2) };
            HighlightRange.Subtract(remaining, new HighlightRange(8, 14));
            HighlightRange.Subtract(remaining, new HighlightRange(6, 10));
            CollectionAssert.AreEqual(new[] { (2, 6), (14, 20) }, remaining.Select(range => (range.Start, range.End)).ToArray());
            HighlightRange.Subtract(remaining, new HighlightRange(0, 30));
            Assert.AreEqual(0, remaining.Count);
        }

        [TestMethod]
        public void OnlyEditsWithinTheRangeTriggerRemoval()
        {
            var range = new HighlightRange(8, 14);
            Assert.IsFalse(range.EditedInside(8, 0));
            Assert.IsFalse(range.EditedInside(14, 0));
            Assert.IsFalse(range.EditedInside(2, 6));
            Assert.IsTrue(range.EditedInside(10, 0));
            Assert.IsTrue(range.EditedInside(7, 2));
        }
    }
}
