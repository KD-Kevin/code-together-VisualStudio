using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CodeTogether.VisualStudio.Tests
{
    [TestClass]
    public sealed class AnnotationHistoryTests
    {
        [TestMethod]
        public void BrushFragmentsAndOriginalStrokeSwapInOneUndoStep()
        {
            var history = new AnnotationHistory<string>();
            history.Record("script.cs", "version", new[] { "original" }, new[] { "left", "right" });
            Assert.IsTrue(history.Take("script.cs", "version", false, out string[] removed, out string[] added));
            CollectionAssert.AreEqual(new[] { "left", "right" }, removed);
            CollectionAssert.AreEqual(new[] { "original" }, added);
            Assert.IsTrue(history.Take("script.cs", "version", true, out removed, out added));
            CollectionAssert.AreEqual(new[] { "original" }, removed);
            CollectionAssert.AreEqual(new[] { "left", "right" }, added);
        }

        [TestMethod]
        public void NewAnnotationClearsOnlyItsOwnRevisionsRedo()
        {
            var history = new AnnotationHistory<string>();
            history.Record("script.cs", "old", Array.Empty<string>(), new[] { "old stroke" });
            history.Record("script.cs", "new", new[] { "new stroke" }, Array.Empty<string>());
            Assert.IsTrue(history.Take("script.cs", "old", false, out _, out _));
            Assert.IsTrue(history.Take("script.cs", "new", false, out _, out _));
            history.Record("script.cs", "new", Array.Empty<string>(), new[] { "replacement" });
            Assert.IsFalse(history.Take("script.cs", "new", true, out _, out _));
            Assert.IsTrue(history.Take("script.cs", "old", true, out _, out _));
        }
    }
}
