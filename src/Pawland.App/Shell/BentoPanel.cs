using System.Windows;
using System.Windows.Controls;
using Pawland.App.Capsules;
using Pawland.Core.Capsules;

namespace Pawland.App.Shell;

/// <summary>
/// Bento 积木网格面板
/// </summary>
internal sealed class BentoPanel : Panel
{
    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing),
        typeof(double),
        typeof(BentoPanel),
        new FrameworkPropertyMetadata(6.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

    public double Spacing
    {
        get => (double)GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        int count = InternalChildren.Count;
        if (count == 0)
        {
            return new Size(0.0, 0.0);
        }

        double width = double.IsFinite(availableSize.Width) ? availableSize.Width : 0.0;
        double spacing = Math.Max(Spacing, 0.0);
        double columnWidth = ColumnWidth(width, spacing);

        double height = 0.0;
        double rowHeight = 0.0;
        int column = 0;

        foreach (UIElement child in InternalChildren)
        {
            int span = SpanOf(child);

            if (column + span > BentoLayout.ColumnCount)
            {
                height += rowHeight + spacing;
                rowHeight = 0.0;
                column = 0;
            }

            child.Measure(new Size((columnWidth * span) + (spacing * (span - 1)), double.PositiveInfinity));
            rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
            column += span;
        }

        return new Size(width, height + rowHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        int count = InternalChildren.Count;
        if (count == 0)
        {
            return finalSize;
        }

        double spacing = Math.Max(Spacing, 0.0);
        double columnWidth = ColumnWidth(finalSize.Width, spacing);

        double top = 0.0;
        int column = 0;
        int rowStart = 0;

        for (int index = 0; index < count; index++)
        {
            int span = SpanOf(InternalChildren[index]);

            if (column + span > BentoLayout.ColumnCount)
            {
                double rowHeight = RowHeight(rowStart, index);
                ArrangeRow(rowStart, index, top, columnWidth, spacing, rowHeight);
                top += rowHeight + spacing;
                column = 0;
                rowStart = index;
            }

            column += span;
        }

        double lastRowHeight = RowHeight(rowStart, count);
        ArrangeRow(rowStart, count, top, columnWidth, spacing, lastRowHeight);

        return finalSize;
    }

    private static double ColumnWidth(double width, double spacing)
        => Math.Max((width - (spacing * (BentoLayout.ColumnCount - 1))) / BentoLayout.ColumnCount, 0.0);

    // 容器是内容宿主，跨度取自其承载的卡片模型。
    private static int SpanOf(UIElement child)
        => child is ContentPresenter { Content: BentoCardModel card }
            ? Math.Clamp(card.Span, 1, BentoLayout.ColumnCount)
            : BentoLayout.DefaultSpan;

    private void ArrangeRow(int start, int end, double top, double columnWidth, double spacing, double rowHeight)
    {
        int column = 0;

        for (int index = start; index < end; index++)
        {
            UIElement child = InternalChildren[index];
            int span = SpanOf(child);

            child.Arrange(new Rect(
                column * (columnWidth + spacing),
                top,
                (columnWidth * span) + (spacing * (span - 1)),
                rowHeight));

            column += span;
        }
    }

    private double RowHeight(int start, int end)
    {
        double height = 0.0;

        for (int index = start; index < end; index++)
        {
            height = Math.Max(height, InternalChildren[index].DesiredSize.Height);
        }

        return height;
    }
}
