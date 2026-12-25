using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Pawland.Core.Capsules;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 模型用量卡片拖拽排序控制器
/// </summary>
internal sealed class ProviderCardDragController
{
    private const double DragClampMargin = 8.0;
    private const double DragAutoScrollThreshold = 36.0;
    private const double DragAutoScrollStep = 12.0;
    private static readonly Duration SiblingShiftDuration = new(TimeSpan.FromMilliseconds(150));

    private readonly Panel _container;
    private readonly Func<ScrollViewer?> _resolveScrollViewer;
    private readonly Action<QuotaEntryKey, int> _onReorder;
    private readonly Action<bool>? _onDragStateChanged;
    private readonly Func<bool> _canDrag;

    private ProviderCard? _dragCandidateCard;
    private Point _dragStartPanelPoint;
    private bool _isDragging;
    private int _dragSourceIndex = -1;
    private int _dragTargetIndex = -1;
    private List<ProviderCard>? _dragSnapshotCards;
    private double[]? _dragCardTops;
    private double[]? _dragCardHeights;
    private double _draggedSlotHeight;
    private ScrollViewer? _dragScrollViewer;
    private Window? _dragHostWindow;

    public ProviderCardDragController(
        Panel container,
        Func<ScrollViewer?> resolveScrollViewer,
        Action<QuotaEntryKey, int> onReorder,
        Action<bool>? onDragStateChanged = null,
        Func<bool>? canDrag = null)
    {
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(resolveScrollViewer);
        ArgumentNullException.ThrowIfNull(onReorder);

        _container = container;
        _resolveScrollViewer = resolveScrollViewer;
        _onReorder = onReorder;
        _onDragStateChanged = onDragStateChanged;
        _canDrag = canDrag ?? (() => _container.Children.Count > 1);
    }

    public bool IsDragging => _isDragging;

    public void AttachCard(ProviderCard card)
    {
        ArgumentNullException.ThrowIfNull(card);

        card.PreviewMouseLeftButtonDown += OnCardPreviewMouseLeftButtonDown;
        card.PreviewMouseMove += OnCardPreviewMouseMove;
        card.PreviewMouseLeftButtonUp += OnCardPreviewMouseLeftButtonUp;
    }

    public void DetachCard(ProviderCard card)
    {
        ArgumentNullException.ThrowIfNull(card);

        if (ReferenceEquals(_dragCandidateCard, card))
        {
            _dragCandidateCard = null;
        }

        if (_isDragging && _dragSnapshotCards is not null && _dragSnapshotCards.Contains(card))
        {
            CancelDrag();
        }

        card.PreviewMouseLeftButtonDown -= OnCardPreviewMouseLeftButtonDown;
        card.PreviewMouseMove -= OnCardPreviewMouseMove;
        card.PreviewMouseLeftButtonUp -= OnCardPreviewMouseLeftButtonUp;
    }

    public void CancelDrag()
    {
        if (!_isDragging && _dragCandidateCard is null)
        {
            return;
        }

        bool wasDragging = _isDragging;
        EndCardDrag();

        if (wasDragging)
        {
            _onDragStateChanged?.Invoke(false);
        }
    }

    private void OnCardPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ProviderCard card)
        {
            return;
        }

        if (!_isDragging)
        {
            card.SuppressNextClick = false;
        }

        if (!_canDrag() || _isDragging || !card.IsDragInitiationArea(e.OriginalSource as DependencyObject))
        {
            _dragCandidateCard = null;
            return;
        }

        _dragCandidateCard = card;
        _dragStartPanelPoint = e.GetPosition(_container);
    }

    private void OnCardPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            if (_isDragging)
            {
                CancelDrag();
            }
            else
            {
                _dragCandidateCard = null;
            }

            return;
        }

        if (!_isDragging)
        {
            if (_dragCandidateCard is not ProviderCard candidate || !ReferenceEquals(sender, candidate))
            {
                return;
            }

            Point current = e.GetPosition(_container);
            if (Math.Abs(current.Y - _dragStartPanelPoint.Y) < SystemParameters.MinimumVerticalDragDistance
                && Math.Abs(current.X - _dragStartPanelPoint.X) < SystemParameters.MinimumHorizontalDragDistance)
            {
                return;
            }

            if (!BeginCardDrag(candidate))
            {
                _dragCandidateCard = null;
                return;
            }
        }

        if (_dragSnapshotCards is not { Count: > 1 }
            || _dragCardTops is null
            || _dragCardHeights is null
            || _dragSourceIndex < 0
            || _dragSourceIndex >= _dragSnapshotCards.Count)
        {
            return;
        }

        ProviderCard draggedCard = _dragSnapshotCards[_dragSourceIndex];
        double deltaY = e.GetPosition(_container).Y - _dragStartPanelPoint.Y;
        if (!double.IsFinite(deltaY))
        {
            return;
        }

        double totalHeight = _dragCardTops[^1] + _dragCardHeights[^1];
        double minDelta = -_dragCardTops[_dragSourceIndex] - DragClampMargin;
        double maxDelta = Math.Max(minDelta, totalHeight - (_dragCardTops[_dragSourceIndex] + _draggedSlotHeight) + DragClampMargin);
        double clampedDeltaY = Math.Clamp(deltaY, minDelta, maxDelta);

        if (draggedCard.RenderTransform is TranslateTransform draggedTransform)
        {
            draggedTransform.Y = clampedDeltaY;
        }

        double draggedTop = _dragCardTops[_dragSourceIndex] + clampedDeltaY;
        double draggedBottom = draggedTop + _draggedSlotHeight;

        int count = _dragSnapshotCards.Count;
        int newTarget = _dragSourceIndex;

        if (clampedDeltaY < 0.0)
        {
            while (newTarget > 0
                   && draggedTop < _dragCardTops[newTarget - 1] + (_dragCardHeights[newTarget - 1] * 0.5))
            {
                newTarget--;
            }
        }
        else if (clampedDeltaY > 0.0)
        {
            while (newTarget < count - 1
                   && draggedBottom > _dragCardTops[newTarget + 1] + (_dragCardHeights[newTarget + 1] * 0.5))
            {
                newTarget++;
            }
        }

        if (newTarget != _dragTargetIndex)
        {
            _dragTargetIndex = newTarget;
            AnimateSiblingOffsets();
        }

        AutoScrollDuringDrag(e);
    }

    private void OnCardPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _dragCandidateCard = null;

        if (!_isDragging
            || _dragSnapshotCards is null
            || _dragSourceIndex < 0
            || _dragSourceIndex >= _dragSnapshotCards.Count)
        {
            return;
        }

        e.Handled = true;

        ProviderCard draggedCard = _dragSnapshotCards[_dragSourceIndex];
        draggedCard.SuppressNextClick = true;

        QuotaEntryKey sourceKey = draggedCard.EntryKey;
        int sourceIndex = _dragSourceIndex;
        int targetIndex = _dragTargetIndex;

        EndCardDrag();

        if (targetIndex != sourceIndex)
        {
            _onReorder(sourceKey, targetIndex);
        }

        _onDragStateChanged?.Invoke(false);
    }

    private bool BeginCardDrag(ProviderCard card)
    {
        var snapshot = new List<ProviderCard>(_container.Children.Count);
        foreach (UIElement child in _container.Children)
        {
            if (child is ProviderCard item)
            {
                snapshot.Add(item);
            }
        }

        int sourceIndex = snapshot.IndexOf(card);
        if (snapshot.Count <= 1 || sourceIndex < 0)
        {
            return false;
        }

        var tops = new double[snapshot.Count];
        var heights = new double[snapshot.Count];
        for (int i = 0; i < snapshot.Count; i++)
        {
            ProviderCard item = snapshot[i];
            tops[i] = item.TranslatePoint(new Point(0, 0), _container).Y;
            heights[i] = item.ActualHeight;
            if (!double.IsFinite(tops[i]) || !double.IsFinite(heights[i]) || heights[i] <= 0.0)
            {
                return false;
            }
        }

        for (int i = 0; i < snapshot.Count; i++)
        {
            snapshot[i].RenderTransform = new TranslateTransform();
        }

        double slotHeight;
        if (sourceIndex + 1 < snapshot.Count)
        {
            slotHeight = tops[sourceIndex + 1] - tops[sourceIndex];
        }
        else if (sourceIndex > 0 && tops[sourceIndex] - tops[sourceIndex - 1] > heights[sourceIndex - 1])
        {
            double gap = (tops[sourceIndex] - tops[sourceIndex - 1]) - heights[sourceIndex - 1];
            slotHeight = heights[sourceIndex] + gap;
        }
        else
        {
            slotHeight = heights[sourceIndex] + card.Margin.Top + card.Margin.Bottom;
        }

        if (!double.IsFinite(slotHeight) || slotHeight <= 0.0)
        {
            slotHeight = heights[sourceIndex];
        }

        _dragCandidateCard = null;
        _isDragging = true;
        _dragSourceIndex = sourceIndex;
        _dragTargetIndex = sourceIndex;
        _dragSnapshotCards = snapshot;
        _dragCardTops = tops;
        _dragCardHeights = heights;
        _draggedSlotHeight = slotHeight;
        _dragScrollViewer = _resolveScrollViewer();
        _dragHostWindow = Window.GetWindow(card);

        Panel.SetZIndex(card, 100);
        card.SetDragging(true);

        if (!card.CaptureMouse())
        {
            EndCardDrag();
            return false;
        }

        card.LostMouseCapture += OnDraggedCardLostMouseCapture;
        card.Unloaded += OnDraggedCardUnloaded;
        if (_dragHostWindow is not null)
        {
            _dragHostWindow.PreviewKeyDown += OnDraggedCardPreviewKeyDown;
        }

        _onDragStateChanged?.Invoke(true);
        return true;
    }

    private void AnimateSiblingOffsets()
    {
        if (_dragSnapshotCards is null)
        {
            return;
        }

        for (int i = 0; i < _dragSnapshotCards.Count; i++)
        {
            if (i == _dragSourceIndex)
            {
                continue;
            }

            double targetY = 0.0;
            if (_dragSourceIndex < _dragTargetIndex && i > _dragSourceIndex && i <= _dragTargetIndex)
            {
                targetY = -_draggedSlotHeight;
            }
            else if (_dragSourceIndex > _dragTargetIndex && i >= _dragTargetIndex && i < _dragSourceIndex)
            {
                targetY = _draggedSlotHeight;
            }

            if (_dragSnapshotCards[i].RenderTransform is TranslateTransform transform)
            {
                var animation = new DoubleAnimation(targetY, SiblingShiftDuration)
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                };
                transform.BeginAnimation(TranslateTransform.YProperty, animation);
            }
        }
    }

    private void AutoScrollDuringDrag(MouseEventArgs e)
    {
        if (_dragScrollViewer is null || _dragScrollViewer.ScrollableHeight <= 0.0)
        {
            return;
        }

        double y = e.GetPosition(_dragScrollViewer).Y;
        double viewportHeight = _dragScrollViewer.ViewportHeight;

        if (y < DragAutoScrollThreshold && _dragScrollViewer.VerticalOffset > 0.0)
        {
            _dragScrollViewer.ScrollToVerticalOffset(Math.Max(0.0, _dragScrollViewer.VerticalOffset - DragAutoScrollStep));
        }
        else if (y > viewportHeight - DragAutoScrollThreshold
                 && _dragScrollViewer.VerticalOffset < _dragScrollViewer.ScrollableHeight)
        {
            _dragScrollViewer.ScrollToVerticalOffset(
                Math.Min(_dragScrollViewer.ScrollableHeight, _dragScrollViewer.VerticalOffset + DragAutoScrollStep));
        }
    }

    private void OnDraggedCardLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_isDragging)
        {
            CancelDrag();
        }
    }

    private void OnDraggedCardPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _isDragging)
        {
            e.Handled = true;
            CancelDrag();
        }
    }

    private void OnDraggedCardUnloaded(object sender, RoutedEventArgs e)
    {
        if (_isDragging)
        {
            CancelDrag();
        }
    }

    private void EndCardDrag()
    {
        _dragCandidateCard = null;

        ProviderCard? draggedCard = _dragSnapshotCards is not null
            && _dragSourceIndex >= 0
            && _dragSourceIndex < _dragSnapshotCards.Count
            ? _dragSnapshotCards[_dragSourceIndex]
            : null;

        Window? hostWindow = _dragHostWindow;
        _dragHostWindow = null;
        _isDragging = false;

        if (hostWindow is not null)
        {
            hostWindow.PreviewKeyDown -= OnDraggedCardPreviewKeyDown;
        }

        if (draggedCard is not null)
        {
            draggedCard.LostMouseCapture -= OnDraggedCardLostMouseCapture;
            draggedCard.Unloaded -= OnDraggedCardUnloaded;
            if (draggedCard.IsMouseCaptured)
            {
                draggedCard.ReleaseMouseCapture();
            }

            Panel.SetZIndex(draggedCard, 0);
            draggedCard.SetDragging(false);
        }

        if (_dragSnapshotCards is not null)
        {
            foreach (ProviderCard card in _dragSnapshotCards)
            {
                if (card.RenderTransform is TranslateTransform transform)
                {
                    transform.BeginAnimation(TranslateTransform.YProperty, null);
                }

                card.RenderTransform = null;
            }
        }

        _dragSourceIndex = -1;
        _dragTargetIndex = -1;
        _dragSnapshotCards = null;
        _dragCardTops = null;
        _dragCardHeights = null;
        _draggedSlotHeight = 0.0;
        _dragScrollViewer = null;
    }

    public static ScrollViewer? FindParentScrollViewer(DependencyObject? node)
    {
        DependencyObject? current = node;
        while (current is not null)
        {
            if (current is ScrollViewer viewer)
            {
                return viewer;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }
}
