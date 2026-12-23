using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using AwgTunnels.Core.Models;
using AwgTunnels.Core.Services;
using AwgTunnels.UI.ViewModels;

namespace AwgTunnels.UI.Controls;

public sealed class TopologyCanvas : Control
{
    private const double NodeWidth = 166;
    private const double NodeHeight = 64;
    private const double HalfW = NodeWidth / 2.0;
    private const double HalfH = NodeHeight / 2.0;
    private const double MinZoom = 0.4;
    private const double MaxZoom = 2.5;
    private const double EdgeHitDistance = 12.0;

    public static readonly StyledProperty<IEnumerable<ServerItemViewModel>?> ServersProperty =
        AvaloniaProperty.Register<TopologyCanvas, IEnumerable<ServerItemViewModel>?>(nameof(Servers));

    public static readonly StyledProperty<IEnumerable<TunnelItemViewModel>?> TunnelsProperty =
        AvaloniaProperty.Register<TopologyCanvas, IEnumerable<TunnelItemViewModel>?>(nameof(Tunnels));

    public static readonly StyledProperty<ServerItemViewModel?> SelectedServerProperty =
        AvaloniaProperty.Register<TopologyCanvas, ServerItemViewModel?>(
            nameof(SelectedServer), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<TunnelItemViewModel?> SelectedTunnelProperty =
        AvaloniaProperty.Register<TopologyCanvas, TunnelItemViewModel?>(
            nameof(SelectedTunnel), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<IReadOnlySet<Guid>?> IngressServerIdsProperty =
        AvaloniaProperty.Register<TopologyCanvas, IReadOnlySet<Guid>?>(nameof(IngressServerIds));

    public static readonly StyledProperty<IReadOnlySet<Guid>?> ExitServerIdsProperty =
        AvaloniaProperty.Register<TopologyCanvas, IReadOnlySet<Guid>?>(nameof(ExitServerIds));

    public static readonly StyledProperty<RouteChainHighlight?> HighlightedRouteProperty =
        AvaloniaProperty.Register<TopologyCanvas, RouteChainHighlight?>(nameof(HighlightedRoute));

    public IEnumerable<ServerItemViewModel>? Servers
    {
        get => GetValue(ServersProperty);
        set => SetValue(ServersProperty, value);
    }

    public IEnumerable<TunnelItemViewModel>? Tunnels
    {
        get => GetValue(TunnelsProperty);
        set => SetValue(TunnelsProperty, value);
    }

    public ServerItemViewModel? SelectedServer
    {
        get => GetValue(SelectedServerProperty);
        set => SetValue(SelectedServerProperty, value);
    }

    public TunnelItemViewModel? SelectedTunnel
    {
        get => GetValue(SelectedTunnelProperty);
        set => SetValue(SelectedTunnelProperty, value);
    }

    public IReadOnlySet<Guid>? IngressServerIds
    {
        get => GetValue(IngressServerIdsProperty);
        set => SetValue(IngressServerIdsProperty, value);
    }

    public IReadOnlySet<Guid>? ExitServerIds
    {
        get => GetValue(ExitServerIdsProperty);
        set => SetValue(ExitServerIdsProperty, value);
    }

    public RouteChainHighlight? HighlightedRoute
    {
        get => GetValue(HighlightedRouteProperty);
        set => SetValue(HighlightedRouteProperty, value);
    }

    public event Action<ServerItemViewModel>? ServerClicked;
    public event Action<TunnelItemViewModel>? TunnelClicked;
    public event Action<ServerItemViewModel, double, double>? NodePositionChanged;
    public event Action? LayoutResetRequested;

    private readonly Dictionary<Guid, Point> _nodePositions = [];
    private readonly List<RenderedEdge> _renderedEdges = [];
    private readonly List<ServerItemViewModel> _subscribedServers = [];
    private readonly List<TunnelItemViewModel> _subscribedTunnels = [];
    private INotifyCollectionChanged? _serversNotify;
    private INotifyCollectionChanged? _tunnelsNotify;

    private Point _panOffset = new(0, 0);
    private double _zoom = 1.0;

    private Guid? _draggingNodeId;
    private ServerItemViewModel? _draggingServer;
    private Point _dragNodeStartWorld;
    private Point _dragInitialCenter;
    private bool _isPanning;
    private Point _lastPointerScreen;
    private Point _pressScreen;

    static TopologyCanvas()
    {
        AffectsRender<TopologyCanvas>(
            SelectedServerProperty,
            SelectedTunnelProperty,
            IngressServerIdsProperty,
            ExitServerIdsProperty,
            HighlightedRouteProperty);
    }

    public TopologyCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == ServersProperty)
        {
            DetachServers();
            AttachServers(change.NewValue as IEnumerable<ServerItemViewModel>);
            EnsureNodePositions();
            InvalidateVisual();
        }
        else if (change.Property == TunnelsProperty)
        {
            DetachTunnels();
            AttachTunnels(change.NewValue as IEnumerable<TunnelItemViewModel>);
            InvalidateVisual();
        }
        else if (change.Property == BoundsProperty && _nodePositions.Count == 0 && Bounds.Width > 0 && Bounds.Height > 0)
        {
            EnsureNodePositions();
            InvalidateVisual();
        }
    }

    public void ResetAutoLayout()
    {
        _nodePositions.Clear();
        _panOffset = new Point(0, 0);
        _zoom = 1.0;
        EnsureNodePositions(forceReset: true);
        LayoutResetRequested?.Invoke();
        InvalidateVisual();
    }

    public void RefreshGraph()
    {
        EnsureNodePositions();
        InvalidateVisual();
    }

    private void AttachServers(IEnumerable<ServerItemViewModel>? servers)
    {
        if (servers is null) return;
        if (servers is INotifyCollectionChanged ncc)
        {
            _serversNotify = ncc;
            ncc.CollectionChanged += OnServersCollectionChanged;
        }
        foreach (var s in servers)
        {
            s.PropertyChanged += OnItemPropertyChanged;
            _subscribedServers.Add(s);
        }
    }

    private void DetachServers()
    {
        if (_serversNotify is not null)
        {
            _serversNotify.CollectionChanged -= OnServersCollectionChanged;
            _serversNotify = null;
        }
        foreach (var s in _subscribedServers)
            s.PropertyChanged -= OnItemPropertyChanged;
        _subscribedServers.Clear();
    }

    private void AttachTunnels(IEnumerable<TunnelItemViewModel>? tunnels)
    {
        if (tunnels is null) return;
        if (tunnels is INotifyCollectionChanged ncc)
        {
            _tunnelsNotify = ncc;
            ncc.CollectionChanged += OnTunnelsCollectionChanged;
        }
        foreach (var t in tunnels)
        {
            t.PropertyChanged += OnItemPropertyChanged;
            _subscribedTunnels.Add(t);
        }
    }

    private void DetachTunnels()
    {
        if (_tunnelsNotify is not null)
        {
            _tunnelsNotify.CollectionChanged -= OnTunnelsCollectionChanged;
            _tunnelsNotify = null;
        }
        foreach (var t in _subscribedTunnels)
            t.PropertyChanged -= OnItemPropertyChanged;
        _subscribedTunnels.Clear();
    }

    private void OnServersCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        DetachServers();
        AttachServers(Servers);
        EnsureNodePositions();
        InvalidateVisual();
    }

    private void OnTunnelsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        DetachTunnels();
        AttachTunnels(Tunnels);
        InvalidateVisual();
    }

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        InvalidateVisual();

    private void EnsureNodePositions(bool forceReset = false)
    {
        var serverList = Servers?.ToList() ?? [];

        // Do NOT prune _nodePositions when Servers is temporarily empty (e.g. during ApplyFilter's Servers.Clear()).
        if (serverList.Count == 0)
            return;

        if (forceReset)
        {
            var layout = TopologyLayoutHelper.ComputeAutoLayout(
                serverList.Select(s => s.Id).ToList(),
                Bounds.Width > 50 ? Bounds.Width : 900,
                Bounds.Height > 50 ? Bounds.Height : 580);
            foreach (var (id, pt) in layout)
                _nodePositions[id] = new Point(pt.X, pt.Y);
            return;
        }

        // First restore any persisted coordinates from Server.TopologyX / TopologyY for nodes not yet placed in memory.
        var missing = new List<ServerItemViewModel>();
        foreach (var s in serverList)
        {
            if (_nodePositions.ContainsKey(s.Id))
                continue;

            if (s.Model.TopologyX.HasValue && s.Model.TopologyY.HasValue &&
                double.IsFinite(s.Model.TopologyX.Value) && double.IsFinite(s.Model.TopologyY.Value))
            {
                _nodePositions[s.Id] = new Point(s.Model.TopologyX.Value, s.Model.TopologyY.Value);
            }
            else
            {
                missing.Add(s);
            }
        }

        // Place only servers without saved positions on fresh auto-layout slots without disturbing placed nodes.
        if (missing.Count == 0)
            return;

        var full = TopologyLayoutHelper.ComputeAutoLayout(
            serverList.Select(s => s.Id).ToList(),
            Bounds.Width > 50 ? Bounds.Width : 900,
            Bounds.Height > 50 ? Bounds.Height : 580);
        foreach (var s in missing)
            _nodePositions[s.Id] = new Point(full[s.Id].X, full[s.Id].Y);
    }

    private Point ScreenToWorld(Point screen) =>
        new((screen.X - _panOffset.X) / _zoom, (screen.Y - _panOffset.Y) / _zoom);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        var screen = e.GetPosition(this);
        var world = ScreenToWorld(screen);
        _pressScreen = screen;
        _lastPointerScreen = screen;

        // Hit-test nodes (reverse order so top-most drawn node wins)
        var serverList = Servers?.ToList() ?? [];
        for (var i = serverList.Count - 1; i >= 0; i--)
        {
            var s = serverList[i];
            if (!_nodePositions.TryGetValue(s.Id, out var center)) continue;
            var rect = new Rect(center.X - HalfW, center.Y - HalfH, NodeWidth, NodeHeight);
            if (rect.Contains(world))
            {
                _draggingNodeId = s.Id;
                _draggingServer = s;
                _dragInitialCenter = center;
                _dragNodeStartWorld = world - center;
                SelectedServer = s;
                ServerClicked?.Invoke(s);
                e.Pointer.Capture(this);
                e.Handled = true;
                InvalidateVisual();
                return;
            }
        }

        // Hit-test rendered edges / label pills
        var hitEdge = FindEdgeAt(world);
        if (hitEdge is not null)
        {
            SelectedTunnel = hitEdge.Tunnel;
            TunnelClicked?.Invoke(hitEdge.Tunnel);
            e.Handled = true;
            InvalidateVisual();
            return;
        }

        // Otherwise pan canvas
        _isPanning = true;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var screen = e.GetPosition(this);

        if (_draggingNodeId.HasValue)
        {
            var world = ScreenToWorld(screen);
            _nodePositions[_draggingNodeId.Value] = new Point(
                world.X - _dragNodeStartWorld.X,
                world.Y - _dragNodeStartWorld.Y);
            e.Handled = true;
            InvalidateVisual();
        }
        else if (_isPanning)
        {
            var delta = screen - _lastPointerScreen;
            _panOffset = new Point(_panOffset.X + delta.X, _panOffset.Y + delta.Y);
            _lastPointerScreen = screen;
            e.Handled = true;
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_draggingNodeId.HasValue || _isPanning)
        {
            if (_draggingNodeId.HasValue && _draggingServer is not null &&
                _nodePositions.TryGetValue(_draggingNodeId.Value, out var finalCenter))
            {
                if (Math.Abs(finalCenter.X - _dragInitialCenter.X) > 0.5 ||
                    Math.Abs(finalCenter.Y - _dragInitialCenter.Y) > 0.5)
                {
                    NodePositionChanged?.Invoke(_draggingServer, Math.Round(finalCenter.X, 1), Math.Round(finalCenter.Y, 1));
                }
            }

            _draggingNodeId = null;
            _draggingServer = null;
            _isPanning = false;
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var screen = e.GetPosition(this);
        var worldBefore = ScreenToWorld(screen);

        var factor = e.Delta.Y > 0 ? 1.12 : 1.0 / 1.12;
        var nextZoom = Math.Clamp(_zoom * factor, MinZoom, MaxZoom);
        _zoom = nextZoom;

        _panOffset = new Point(
            screen.X - worldBefore.X * _zoom,
            screen.Y - worldBefore.Y * _zoom);

        e.Handled = true;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        var isLight = ActualThemeVariant == ThemeVariant.Light;
        var palette = Palette.For(isLight);

        // Background
        context.FillRectangle(palette.Background, new Rect(Bounds.Size));
        DrawGridDots(context, palette.GridDot);

        EnsureNodePositions();
        var serverList = Servers?.ToList() ?? [];
        var tunnelList = Tunnels?.ToList() ?? [];

        if (serverList.Count == 0)
        {
            var emptyText = CreateText(
                "Нет серверов для отображения. Добавьте серверы кнопкой «+ Сервер».",
                13,
                palette.TextMuted,
                FontWeight.Normal);
            context.DrawText(emptyText, new Point(
                Math.Max(16, (Bounds.Width - emptyText.Width) / 2),
                Math.Max(16, (Bounds.Height - emptyText.Height) / 2)));
            return;
        }

        using var panTransform = context.PushTransform(Matrix.CreateTranslation(_panOffset.X, _panOffset.Y));
        using var zoomTransform = context.PushTransform(Matrix.CreateScale(_zoom, _zoom));

        _renderedEdges.Clear();
        DrawEdges(context, tunnelList, palette);
        DrawNodes(context, serverList, palette);
    }

    private void DrawGridDots(DrawingContext context, IBrush dotBrush)
    {
        var step = 32.0 * _zoom;
        if (step < 14) return;

        var startX = _panOffset.X % step;
        var startY = _panOffset.Y % step;
        for (var x = startX; x < Bounds.Width; x += step)
        {
            for (var y = startY; y < Bounds.Height; y += step)
                context.FillRectangle(dotBrush, new Rect(x - 0.75, y - 0.75, 1.5, 1.5));
        }
    }

    private void DrawEdges(DrawingContext context, List<TunnelItemViewModel> tunnels, Palette palette)
    {
        var highlightedRoute = HighlightedRoute;
        var highlightedHopByTunnel = highlightedRoute?.Hops
            .GroupBy(h => h.TunnelId)
            .ToDictionary(g => g.Key, g => g.First());

        // Group by unordered server pair so parallel/opposing tunnels curve symmetrically without overlapping.
        var groups = tunnels
            .Where(t => _nodePositions.ContainsKey(t.Model.ServerAId) && _nodePositions.ContainsKey(t.Model.ServerBId))
            .GroupBy(t =>
            {
                var a = t.Model.ServerAId;
                var b = t.Model.ServerBId;
                return a.CompareTo(b) <= 0 ? (First: a, Second: b) : (First: b, Second: a);
            });

        foreach (var group in groups)
        {
            var items = group.OrderBy(t => t.Model.SubnetIndex).ToList();
            var offsets = TopologyLayoutHelper.ComputeParallelEdgeOffsets(items.Count, spacing: 56.0);

            var posFirst = _nodePositions[group.Key.First];
            var posSecond = _nodePositions[group.Key.Second];
            var canonicalDir = posSecond - posFirst;
            var len = Math.Sqrt(canonicalDir.X * canonicalDir.X + canonicalDir.Y * canonicalDir.Y);
            var normal = len > 0.001
                ? new Vector(-canonicalDir.Y / len, canonicalDir.X / len)
                : new Vector(0, -1);

            for (var i = 0; i < items.Count; i++)
            {
                var tunnel = items[i];
                var centerA = _nodePositions[tunnel.Model.ServerAId];
                var centerB = _nodePositions[tunnel.Model.ServerBId];
                var mid = new Point((centerA.X + centerB.X) / 2.0, (centerA.Y + centerB.Y) / 2.0);
                var control = new Point(mid.X + normal.X * offsets[i], mid.Y + normal.Y * offsets[i]);

                var start = TrimToNodeBoundary(centerA, control);
                var end = TrimToNodeBoundary(centerB, control);

                var isSelected = SelectedTunnel?.Id == tunnel.Id;
                RouteHighlightHop? highlightHop = null;
                var isRouteHighlighted = highlightedHopByTunnel?.TryGetValue(tunnel.Id, out highlightHop) == true;
                var isDimmed = highlightedRoute is not null && !isRouteHighlighted && !isSelected;

                var strokeColor = isRouteHighlighted
                    ? palette.RouteHighlight
                    : GetTunnelColor(tunnel.State, palette);
                if (isDimmed)
                    strokeColor = Color.FromArgb(65, strokeColor.R, strokeColor.G, strokeColor.B);

                var thickness = isRouteHighlighted ? 4.2 : isSelected ? 3.5 : isDimmed ? 1.5 : 2.2;
                var pen = new Pen(new SolidColorBrush(strokeColor), thickness);

                var geometry = new StreamGeometry();
                using (var gc = geometry.Open())
                {
                    gc.BeginFigure(start, isFilled: false);
                    gc.QuadraticBezierTo(control, end);
                    gc.EndFigure(isClosed: false);
                }
                context.DrawGeometry(null, pen, geometry);

                // Direction arrowheads
                var arrowBrush = new SolidColorBrush(strokeColor);
                var arrowSize = isRouteHighlighted ? 12.5 : isSelected ? 11.0 : 9.0;
                if (isRouteHighlighted && highlightHop is not null)
                {
                    var fromA = highlightHop.FromServerId == tunnel.Model.ServerAId;
                    DrawArrowHead(context, control, fromA ? end : start, arrowBrush, arrowSize);
                }
                else
                {
                    if (tunnel.Model.Direction is TunnelDirection.AToB or TunnelDirection.Bidirectional)
                        DrawArrowHead(context, control, end, arrowBrush, arrowSize);
                    if (tunnel.Model.Direction is TunnelDirection.BToA or TunnelDirection.Bidirectional)
                        DrawArrowHead(context, control, start, arrowBrush, arrowSize);
                }

                // Midpoint pill label (t = 0.5 on quadratic Bezier)
                var labelCenter = EvalQuadratic(start, control, end, 0.5);
                var labelText = BuildEdgeLabel(tunnel);
                var textBrush = isDimmed
                    ? new SolidColorBrush(Color.FromArgb(110, palette.Muted.R, palette.Muted.G, palette.Muted.B))
                    : palette.TextPrimary;
                var formatted = CreateText(
                    labelText,
                    10.5,
                    textBrush,
                    isRouteHighlighted || isSelected ? FontWeight.SemiBold : FontWeight.Medium);
                var pillRect = new Rect(
                    labelCenter.X - formatted.Width / 2.0 - 7,
                    labelCenter.Y - formatted.Height / 2.0 - 3,
                    formatted.Width + 14,
                    formatted.Height + 6);

                var pillBorder = isRouteHighlighted || isSelected
                    ? new Pen(new SolidColorBrush(strokeColor), 1.8)
                    : new Pen(palette.NodeBorder, 1.0);
                context.DrawRectangle(palette.LabelBg, pillBorder, pillRect, 9, 9);
                context.DrawText(formatted, new Point(
                    labelCenter.X - formatted.Width / 2.0,
                    labelCenter.Y - formatted.Height / 2.0));

                _renderedEdges.Add(new RenderedEdge(tunnel, start, control, end, pillRect));
            }
        }
    }

    private void DrawNodes(DrawingContext context, List<ServerItemViewModel> servers, Palette palette)
    {
        var ingressIds = IngressServerIds;
        var exitIds = ExitServerIds;
        var highlightedRoute = HighlightedRoute;

        foreach (var server in servers)
        {
            if (!_nodePositions.TryGetValue(server.Id, out var center)) continue;
            var rect = new Rect(center.X - HalfW, center.Y - HalfH, NodeWidth, NodeHeight);
            var isSelected = SelectedServer?.Id == server.Id;
            var isRouteEntry = highlightedRoute?.EntryServerId == server.Id;
            var isRouteExit = highlightedRoute?.ExitServerId == server.Id;
            var statusColor = GetServerColor(server.Status, palette);

            var borderPen = isSelected
                ? new Pen(palette.SelectionBorder, 2.5)
                : (isRouteEntry || isRouteExit)
                    ? new Pen(new SolidColorBrush(palette.RouteHighlight), 2.5)
                    : new Pen(palette.NodeBorder, 1.2);

            context.DrawRectangle(palette.NodeBg, borderPen, rect, 8, 8);

            // Left status bar accent inside card
            var accentRect = new Rect(rect.X + 1, rect.Y + 6, 4, rect.Height - 12);
            context.DrawRectangle(new SolidColorBrush(statusColor), null, accentRect, 2, 2);

            // Slug + Status badge
            var slugText = CreateText(server.Slug, 13.5, palette.TextPrimary, FontWeight.Bold);
            context.DrawText(slugText, new Point(rect.X + 12, rect.Y + 8));

            var statusText = CreateText(server.StatusText, 9.5, new SolidColorBrush(statusColor), FontWeight.SemiBold);
            context.DrawText(statusText, new Point(rect.Right - statusText.Width - 10, rect.Y + 10));

            // Name
            var name = server.Name.Length > 20 ? server.Name[..19] + "…" : server.Name;
            var nameText = CreateText(name, 11, palette.TextMuted, FontWeight.Normal);
            context.DrawText(nameText, new Point(rect.X + 12, rect.Y + 27));

            // Primary address line (reserve space on right if role badges are drawn)
            var hasIn = ingressIds?.Contains(server.Id) == true || isRouteEntry;
            var hasExit = exitIds?.Contains(server.Id) == true || isRouteExit;
            var addr = server.Model.Ipv4Address ?? server.Model.Domain ?? server.Model.Ipv6Address ?? "—";
            var maxAddrChars = (hasIn && hasExit) ? 12 : (hasIn || hasExit) ? 16 : 23;
            if (addr.Length > maxAddrChars) addr = addr[..Math.Max(1, maxAddrChars - 1)] + "…";
            var addrText = CreateText(addr, 10, palette.TextSubtle, FontWeight.Normal);
            context.DrawText(addrText, new Point(rect.X + 12, rect.Y + 44));

            // Role badges (IN / EXIT)
            var badgeRight = rect.Right - 8;
            if (hasExit)
                badgeRight = DrawRoleBadge(context, badgeRight, rect.Y + 43, "EXIT", palette.RouteExitBadge) - 4;
            if (hasIn)
                DrawRoleBadge(context, badgeRight, rect.Y + 43, "IN", palette.RouteHighlight);
        }
    }

    private static double DrawRoleBadge(DrawingContext context, double rightX, double topY, string text, Color color)
    {
        var label = CreateText(text, 8.5, Brushes.White, FontWeight.Bold);
        var w = label.Width + 8;
        var h = label.Height + 3;
        var x = rightX - w;
        var badgeRect = new Rect(x, topY, w, h);
        context.DrawRectangle(new SolidColorBrush(color), null, badgeRect, 4, 4);
        context.DrawText(label, new Point(x + 4, topY + 1.5));
        return x;
    }

    private static string BuildEdgeLabel(TunnelItemViewModel tunnel)
    {
        var parts = new List<string>(3) { tunnel.ProtocolTransportDisplay };
        if (tunnel.RttDisplay != "—")
            parts.Add(tunnel.RttDisplay);
        if (tunnel.LastBenchmarkDisplay != "—")
        {
            var shortBench = tunnel.LastBenchmarkDisplay;
            var paren = shortBench.IndexOf('(');
            if (paren > 0) shortBench = shortBench[..paren].Trim();
            parts.Add(shortBench);
        }
        return string.Join(" · ", parts);
    }

    private static Point EvalQuadratic(Point p0, Point p1, Point p2, double t)
    {
        var u = 1.0 - t;
        return new Point(
            u * u * p0.X + 2 * u * t * p1.X + t * t * p2.X,
            u * u * p0.Y + 2 * u * t * p1.Y + t * t * p2.Y);
    }

    private static Point TrimToNodeBoundary(Point center, Point towards)
    {
        var dx = towards.X - center.X;
        var dy = towards.Y - center.Y;
        if (Math.Abs(dx) < 0.001 && Math.Abs(dy) < 0.001)
            return center;

        var scaleX = Math.Abs(dx) > 0.001 ? HalfW / Math.Abs(dx) : double.PositiveInfinity;
        var scaleY = Math.Abs(dy) > 0.001 ? HalfH / Math.Abs(dy) : double.PositiveInfinity;
        var scale = Math.Min(scaleX, scaleY);
        return new Point(center.X + dx * scale, center.Y + dy * scale);
    }

    private static void DrawArrowHead(DrawingContext context, Point from, Point tip, IBrush brush, double size)
    {
        var dx = tip.X - from.X;
        var dy = tip.Y - from.Y;
        var len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 0.001) return;

        var ux = dx / len;
        var uy = dy / len;
        var px = -uy;
        var py = ux;

        var wing1 = new Point(tip.X - ux * size + px * (size * 0.52), tip.Y - uy * size + py * (size * 0.52));
        var wing2 = new Point(tip.X - ux * size - px * (size * 0.52), tip.Y - uy * size - py * (size * 0.52));

        var geom = new StreamGeometry();
        using (var gc = geom.Open())
        {
            gc.BeginFigure(tip, isFilled: true);
            gc.LineTo(wing1);
            gc.LineTo(wing2);
            gc.EndFigure(isClosed: true);
        }
        context.DrawGeometry(brush, null, geom);
    }

    private RenderedEdge? FindEdgeAt(Point world)
    {
        for (var i = _renderedEdges.Count - 1; i >= 0; i--)
        {
            var edge = _renderedEdges[i];
            if (edge.LabelRect.Contains(world))
                return edge;

            var prev = edge.Start;
            for (var step = 1; step <= 18; step++)
            {
                var curr = EvalQuadratic(edge.Start, edge.Control, edge.End, step / 18.0);
                if (DistanceToSegment(world, prev, curr) <= EdgeHitDistance)
                    return edge;
                prev = curr;
            }
        }
        return null;
    }

    private static double DistanceToSegment(Point p, Point a, Point b)
    {
        var abx = b.X - a.X;
        var aby = b.Y - a.Y;
        var lenSq = abx * abx + aby * aby;
        if (lenSq < 0.0001)
            return Math.Sqrt((p.X - a.X) * (p.X - a.X) + (p.Y - a.Y) * (p.Y - a.Y));

        var t = Math.Clamp(((p.X - a.X) * abx + (p.Y - a.Y) * aby) / lenSq, 0.0, 1.0);
        var cx = a.X + t * abx;
        var cy = a.Y + t * aby;
        return Math.Sqrt((p.X - cx) * (p.X - cx) + (p.Y - cy) * (p.Y - cy));
    }

    private static Color GetServerColor(ServerStatus status, Palette palette) => status switch
    {
        ServerStatus.Online => palette.Ok,
        ServerStatus.Checking => palette.Warn,
        ServerStatus.Error => palette.Error,
        _ => palette.Muted
    };

    private static Color GetTunnelColor(TunnelLiveState state, Palette palette) => state switch
    {
        TunnelLiveState.Up => palette.Ok,
        TunnelLiveState.Stale => palette.Warn,
        TunnelLiveState.Checking => palette.Info,
        TunnelLiveState.Down or TunnelLiveState.Error => palette.Error,
        _ => palette.Muted
    };

    private static FormattedText CreateText(string text, double size, IBrush brush, FontWeight weight) =>
        new(
            text,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            new Typeface("Inter,Segoe UI,Arial", FontStyle.Normal, weight),
            size,
            brush);

    private sealed record RenderedEdge(
        TunnelItemViewModel Tunnel,
        Point Start,
        Point Control,
        Point End,
        Rect LabelRect);

    private sealed record Palette(
        IBrush Background,
        IBrush GridDot,
        IBrush NodeBg,
        IBrush NodeBorder,
        IBrush SelectionBorder,
        IBrush LabelBg,
        IBrush TextPrimary,
        IBrush TextMuted,
        IBrush TextSubtle,
        Color Ok,
        Color Warn,
        Color Error,
        Color Info,
        Color Muted,
        Color RouteHighlight,
        Color RouteExitBadge)
    {
        public static Palette For(bool isLight) => isLight
            ? new Palette(
                new SolidColorBrush(Color.Parse("#F8FAFC")),
                new SolidColorBrush(Color.Parse("#CBD5E1")),
                new SolidColorBrush(Color.Parse("#FFFFFF")),
                new SolidColorBrush(Color.Parse("#CBD5E1")),
                new SolidColorBrush(Color.Parse("#2563EB")),
                new SolidColorBrush(Color.Parse("#F1F5F9")),
                new SolidColorBrush(Color.Parse("#0F172A")),
                new SolidColorBrush(Color.Parse("#475569")),
                new SolidColorBrush(Color.Parse("#64748B")),
                Color.Parse("#15803D"),
                Color.Parse("#B45309"),
                Color.Parse("#DC2626"),
                Color.Parse("#2563EB"),
                Color.Parse("#64748B"),
                Color.Parse("#0284C7"),
                Color.Parse("#7C3AED"))
            : new Palette(
                new SolidColorBrush(Color.Parse("#0D1117")),
                new SolidColorBrush(Color.Parse("#21262D")),
                new SolidColorBrush(Color.Parse("#161B22")),
                new SolidColorBrush(Color.Parse("#30363D")),
                new SolidColorBrush(Color.Parse("#58A6FF")),
                new SolidColorBrush(Color.Parse("#1F242C")),
                new SolidColorBrush(Color.Parse("#E6EDF3")),
                new SolidColorBrush(Color.Parse("#8B949E")),
                new SolidColorBrush(Color.Parse("#6E7681")),
                Color.Parse("#4ADE80"),
                Color.Parse("#FACC15"),
                Color.Parse("#F87171"),
                Color.Parse("#60A5FA"),
                Color.Parse("#6E7681"),
                Color.Parse("#38BDF8"),
                Color.Parse("#8B5CF6"));
    }
}
