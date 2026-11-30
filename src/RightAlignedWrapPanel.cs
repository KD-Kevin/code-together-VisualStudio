using System;
using System.Windows;
using System.Windows.Controls;

namespace CodeTogether.VisualStudio
{
    internal sealed class RightAlignedWrapPanel : Panel
    {
        protected override Size MeasureOverride(Size available)
        {
            for (int i = 0; i < InternalChildren.Count; i++)
                InternalChildren[i].Measure(new Size(available.Width, double.PositiveInfinity));
            return Layout(available.Width, false);
        }

        protected override Size ArrangeOverride(Size size)
        {
            Layout(size.Width, true);
            return size;
        }

        private Size Layout(double width, bool arrange)
        {
            double rowWidth = 0, rowHeight = 0, height = 0, desiredWidth = 0;
            int start = 0;
            for (int i = 0; i <= InternalChildren.Count; i++)
            {
                Size child = i == InternalChildren.Count ? Size.Empty : InternalChildren[i].DesiredSize;
                double childWidth = Math.Min(width, child.Width);
                if (i == InternalChildren.Count || (i > start && rowWidth + childWidth > width))
                {
                    desiredWidth = Math.Max(desiredWidth, rowWidth);
                    if (arrange)
                    {
                        double x = width - rowWidth;
                        for (int j = start; j < i; j++)
                        {
                            UIElement element = InternalChildren[j];
                            double itemWidth = Math.Min(width, element.DesiredSize.Width);
                            element.Arrange(new Rect(x, height, itemWidth, rowHeight));
                            x += itemWidth;
                        }
                    }
                    height += rowHeight;
                    rowWidth = rowHeight = 0;
                    start = i;
                }
                if (i == InternalChildren.Count) break;
                rowWidth += childWidth;
                rowHeight = Math.Max(rowHeight, child.Height);
            }
            return new Size(desiredWidth, height);
        }
    }

    internal sealed class ConnectionActionRow : Panel
    {
        private bool inline;

        protected override Size MeasureOverride(Size available)
        {
            InternalChildren[0].Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            InternalChildren[1].Measure(available);
            inline = InternalChildren[0].DesiredSize.Width + InternalChildren[1].DesiredSize.Width <= available.Width;
            double captionWidth = inline ? available.Width - InternalChildren[1].DesiredSize.Width : available.Width;
            InternalChildren[0].Measure(new Size(captionWidth, available.Height));
            Size caption = InternalChildren[0].DesiredSize, buttons = InternalChildren[1].DesiredSize;
            return new Size(inline ? caption.Width + buttons.Width : Math.Max(caption.Width, buttons.Width),
                inline ? Math.Max(caption.Height, buttons.Height) : caption.Height + buttons.Height);
        }

        protected override Size ArrangeOverride(Size size)
        {
            Size caption = InternalChildren[0].DesiredSize, buttons = InternalChildren[1].DesiredSize;
            double width = Math.Min(size.Width, buttons.Width);
            InternalChildren[0].Arrange(new Rect(0, 0, inline ? size.Width - width : size.Width, inline ? size.Height : caption.Height));
            InternalChildren[1].Arrange(new Rect(size.Width - width, inline ? 0 : caption.Height, width, inline ? size.Height : buttons.Height));
            return size;
        }
    }
}
