using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;

namespace CodeTogether.VisualStudio
{
    internal sealed partial class EditorOverlay
    {
        private const int MaxSplineControls = 64;
        private readonly List<(OverlayPoint Anchor, Point Document)> splineControls = new List<(OverlayPoint, Point)>(8);
        private readonly List<Point> splinePixels = new List<Point>(8);
        private Point? splineCursor;

        private void AddSplinePoint(OverlayPoint point, Point cursor, int clickCount)
        {
            if (splineControls.Count > 0 && (strokePath != Path || strokeRevision != Revision)) Cancel();
            if (clickCount > 1 && splineControls.Count >= 2) { FinishSpline(); return; }
            if (splineControls.Count == 0)
            {
                strokePath = Path;
                strokeRevision = Revision;
            }
            if (splineControls.Count >= MaxSplineControls) return;
            var document = new Point(cursor.X + View.ViewportLeft, cursor.Y + View.ViewportTop);
            if (splineControls.Count == 0 || (splineControls[splineControls.Count - 1].Document - document).LengthSquared >= 1)
                splineControls.Add((point, document));
            splineCursor = cursor;
            BuildSpline(cursor);
            surface.InvalidateVisual();
        }

        private void BuildSpline(Point? cursor)
        {
            stroke.Clear();
            splinePixels.Clear();
            for (int i = 0; i < splineControls.Count; i++)
            {
                var control = splineControls[i];
                splinePixels.Add(Project(control.Anchor) ?? new Point(control.Document.X - View.ViewportLeft, control.Document.Y - View.ViewportTop));
            }
            if (splinePixels.Count == 0) return;
            if (cursor.HasValue && (splinePixels[splinePixels.Count - 1] - cursor.Value).LengthSquared >= 1) splinePixels.Add(cursor.Value);

            Append(splinePixels[0]);
            int count = splinePixels.Count;
            int steps = Math.Min(12, 255 / Math.Max(1, count - 1));
            for (int i = 0; i < count - 1; i++)
            {
                Point a = splinePixels[Math.Max(0, i - 1)], b = splinePixels[i], c = splinePixels[i + 1], d = splinePixels[Math.Min(i + 2, count - 1)];
                for (int j = 1; j <= steps; j++)
                {
                    double t = (double)j / steps;
                    Append(new Point(SplineCoordinate(a.X, b.X, c.X, d.X, t), SplineCoordinate(a.Y, b.Y, c.Y, d.Y, t)));
                }
            }

            void Append(Point point)
            {
                OverlayPoint? sample = OverlayPosition(point);
                if (sample.HasValue) stroke.Add(sample.Value);
            }
        }

        private static double SplineCoordinate(double a, double b, double c, double d, double t) =>
            0.5 * (2 * b + t * ((c - a) + t * ((2 * a - 5 * b + 4 * c - d) + t * (-a + 3 * b - 3 * c + d))));

        private void FinishSpline()
        {
            if (splineControls.Count >= 2 && strokePath == Path && strokeRevision == Revision)
            {
                BuildSpline(null);
                if (stroke.Count >= 2) CommitStroke(stroke.ToArray());
            }
            Cancel();
        }

        private void CancelPlacement(object sender, MouseButtonEventArgs args)
        {
            if (!pressing && splineControls.Count == 0) return;
            Cancel();
            args.Handled = true;
        }
    }
}
