using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace CodeTogether.VisualStudio.Tests
{
    [TestClass]
    public sealed class OverlayPointTests
    {
        [TestMethod]
        public void CoordinatesCanExtendPastTheEndOfAnEmptyFile()
        {
            Assert.IsTrue(OverlayPoint.TryRead(JArray.Parse("[[0,5920,2480],[0,6064,2420]]"), false, out OverlayPoint[] points));
            Assert.AreEqual(0, points[0].Anchor);
            Assert.AreEqual(370.0, points[0].X / OverlayPoint.UnitsPerDip);
            Assert.AreEqual(155.0, points[0].Y / OverlayPoint.UnitsPerDip);
        }

        [TestMethod]
        public void RejectsInvalidCoordinatesAndMultiPointPings()
        {
            Assert.IsFalse(OverlayPoint.TryRead(JArray.Parse("[[0,0,0],[0,16,16]]"), true, out _));
            Assert.IsFalse(OverlayPoint.TryRead(JArray.Parse("[[131073,0,0]]"), false, out _));
            Assert.IsFalse(OverlayPoint.TryRead(JArray.Parse("[[0,1.5,0]]"), false, out _));
            Assert.IsFalse(OverlayPoint.TryRead(JArray.Parse("[[0,9223372036854775808,0]]"), false, out _));
        }
    }
}
