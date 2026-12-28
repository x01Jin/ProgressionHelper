using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using ReLogic.Content;
using Terraria;
using Terraria.Audio;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.ModLoader;
using ProgressionHelper.Core;

namespace ProgressionHelper.UI;

public sealed partial class PlannerUIState
{
    private bool _graphModalOpen = false;
    public bool IsGraphModalOpen => _graphModalOpen;

    private int _graphRootItemType = 0;
    private readonly Stack<int> _graphHistory = new();
    private AcquisitionGraph _activeGraph;
    private bool _graphDirty = true;
    private bool _graphHideOwned = false;
    private bool _graphShowAllMobs = false;
    private bool _graphShowAltRoutes = true;
    private int _graphMaxDepth = 5;

    // Interactive camera (world-space -> screen-space: screen = canvasOrigin + world * zoom + pan)
    private Vector2 _graphPan = Vector2.Zero;
    private float _graphZoom = 1.0f;
    private bool _graphAutoFitPending = true;
    private bool _graphIsPanning = false;
    private Vector2 _graphPanStartMouse = Vector2.Zero;
    private Vector2 _graphPanStartOffset = Vector2.Zero;
    private int _graphLastNodeClickId = -1;
    private int _graphLastNodeClickTick = -100;
    private int _graphLastCanvasClickTick = -100;

    public void OpenGraphModal(int itemType, bool pushHistory = false)
    {
        if (itemType <= 0) return;
        if (pushHistory && _graphModalOpen && _graphRootItemType > 0 && _graphRootItemType != itemType)
            _graphHistory.Push(_graphRootItemType);
        else if (!pushHistory)
            _graphHistory.Clear();

        CloseDropdown();
        _searchFocused = false;
        _graphRootItemType = itemType;
        _graphModalOpen = true;
        _graphDirty = true;
        _graphAutoFitPending = true;
        _graphIsPanning = false;
        _graphLastNodeClickId = -1;
        SoundEngine.PlaySound(SoundID.MenuOpen);
    }

    public void CloseGraphModal()
    {
        if (!_graphModalOpen) return;
        _graphModalOpen = false;
        _graphIsPanning = false;
        _activeGraph = null;
        _graphHistory.Clear();
        SoundEngine.PlaySound(SoundID.MenuClose);
    }

    public void CloseGraphModalSilent()
    {
        _graphModalOpen = false;
        _graphIsPanning = false;
        _activeGraph = null;
        _graphHistory.Clear();
    }

    private void RebuildActiveGraph(PlannerPlayer mp)
    {
        _graphDirty = false;
        if (_graphRootItemType <= 0)
        {
            _activeGraph = null;
            return;
        }
        _activeGraph = GrindPlanner.BuildAcquisitionGraph(
            _graphRootItemType,
            mp,
            mp.ProgressionMode,
            maxDepth: _graphMaxDepth,
            hideOwnedBranches: _graphHideOwned,
            showAllMobs: _graphShowAllMobs,
            showAltRoutes: _graphShowAltRoutes);
    }

    private readonly HashSet<int> _graphHighlightNodes = new();

    private void FitGraphToCanvas(Rectangle canvas)
    {
        if (_activeGraph == null || _activeGraph.Nodes.Count == 0)
        {
            _graphZoom = 1f;
            _graphPan = new Vector2(40f, 40f);
            return;
        }

        float gw = Math.Max(220f, _activeGraph.BoundsMaxX - _activeGraph.BoundsMinX);
        float gh = Math.Max(80f, _activeGraph.BoundsMaxY - _activeGraph.BoundsMinY);
        float padX = 56f;
        float padY = 48f;
        float fitX = (canvas.Width - padX * 2f) / gw;
        float fitY = (canvas.Height - padY * 2f) / gh;
        _graphZoom = Math.Clamp(Math.Min(fitX, fitY), 0.35f, 1.15f);

        float cx = (_activeGraph.BoundsMinX + _activeGraph.BoundsMaxX) * 0.5f;
        float cy = (_activeGraph.BoundsMinY + _activeGraph.BoundsMaxY) * 0.5f;
        _graphPan = new Vector2(
            canvas.Width * 0.5f - cx * _graphZoom,
            canvas.Height * 0.5f - cy * _graphZoom);
    }

    private void CenterGraphAt100(Rectangle canvas)
    {
        if (_activeGraph == null || _activeGraph.Nodes.Count == 0) return;
        _graphZoom = 1.0f;
        AcqGraphNode root = _activeGraph.Nodes[0];
        _graphPan = new Vector2(
            52f - root.X,
            canvas.Height * 0.5f - (root.Y + root.Height * 0.5f));
    }

    private void DrawGraphModalOverlay(
        SpriteBatch sb,
        Player player,
        PlannerPlayer mp,
        PlannerThemePalette pal,
        Point mouse,
        bool leftDown,
        bool leftClick,
        bool rightClick,
        int scrollDelta)
    {
        if (!_graphModalOpen) return;

        if (_graphDirty || _activeGraph == null)
            RebuildActiveGraph(mp);

        // Dim the UI behind the modal
        DrawSolidRect(sb, new Rectangle(0, 0, Main.screenWidth, Main.screenHeight), new Color(3, 5, 11, 200));

        int modalW = Math.Clamp(Main.screenWidth - 64, 860, 1520);
        int modalH = Math.Clamp(Main.screenHeight - 64, 540, 940);
        Rectangle modal = new((Main.screenWidth - modalW) / 2, (Main.screenHeight - modalH) / 2, modalW, modalH);

        // Soft drop shadow + outer frame
        DrawSolidRect(sb, new Rectangle(modal.X + 5, modal.Y + 5, modal.Width, modal.Height), new Color(0, 0, 0, 150));
        DrawFramedBox(sb, modal, pal.BgDark, pal.Accent, useSlotFrame: false);

        // Top toolbar
        Rectangle toolbar = new(modal.X + 8, modal.Y + 8, modal.Width - 16, 48);
        DrawFramedBox(sb, toolbar, pal.PanelBg, pal.Border, useSlotFrame: false);

        int tx = toolbar.X + 8;
        if (_graphHistory.Count > 0)
        {
            Rectangle backBtn = new(tx, toolbar.Y + 10, 68, 28);
            if (DrawIconButton(sb, backBtn, PlannerIconId.Back, "Back", pal, pal.Secondary, mouse, leftClick))
            {
                _graphRootItemType = _graphHistory.Pop();
                _graphDirty = true;
                _graphAutoFitPending = true;
                return;
            }
            tx = backBtn.Right + 8;
        }

        // Root item icon + title + ownership pill
        Rectangle rootIconBox = new(tx, toolbar.Y + 6, 36, 36);
        OwnershipInfo rootOwn = OwnershipScanner.Get(_graphRootItemType, mp);
        DrawFramedBox(sb, rootIconBox, pal.CardBg, rootOwn.TotalOwnedNow > 0 ? pal.Owned : pal.Accent, useSlotFrame: true);
        DrawItemIcon(sb, _graphRootItemType, new Rectangle(rootIconBox.X + 3, rootIconBox.Y + 3, 30, 30));
        if (rootIconBox.Contains(mouse))
            SetVanillaItemTooltip(_graphRootItemType);

        // Right toolbar controls (right-to-left), computed first so title width avoids overlap.
        bool compactBar = toolbar.Width < 1020;
        Rectangle closeBtn = new(toolbar.Right - 36, toolbar.Y + 9, 30, 30);
        Rectangle zoomInBtn = new(closeBtn.X - 34, toolbar.Y + 9, 28, 30);
        Rectangle zoomLblRect = new(zoomInBtn.X - 46, toolbar.Y + 9, 44, 30);
        Rectangle zoomOutBtn = new(zoomLblRect.X - 30, toolbar.Y + 9, 28, 30);
        Rectangle resetBtn = new(zoomOutBtn.X - (compactBar ? 46 : 54), toolbar.Y + 9, compactBar ? 42 : 48, 30);
        Rectangle fitBtn = new(resetBtn.X - (compactBar ? 40 : 50), toolbar.Y + 9, compactBar ? 36 : 44, 30);
        Rectangle pinMissBtn = new(fitBtn.X - (compactBar ? 86 : 96), toolbar.Y + 9, compactBar ? 82 : 90, 30);
        Rectangle depthBtn = new(pinMissBtn.X - (compactBar ? 68 : 78), toolbar.Y + 9, compactBar ? 64 : 72, 30);
        Rectangle altRoutesBtn = new(depthBtn.X - (compactBar ? 78 : 90), toolbar.Y + 9, compactBar ? 74 : 84, 30);
        Rectangle allMobsBtn = new(altRoutesBtn.X - (compactBar ? 70 : 80), toolbar.Y + 9, compactBar ? 66 : 74, 30);
        Rectangle hideOwnedBtn = new(allMobsBtn.X - (compactBar ? 82 : 94), toolbar.Y + 9, compactBar ? 78 : 88, 30);

        ProgressionGraph.ItemsById.TryGetValue(_graphRootItemType, out ItemNode rootItemNode);
        string rootName = rootItemNode?.DisplayName ?? Lang.GetItemNameValue(_graphRootItemType);
        string modTag = rootItemNode?.ModName ?? "Terraria";
        int titleAvailPx = Math.Max(0, hideOwnedBtn.X - (rootIconBox.Right + 14));
        if (titleAvailPx >= 48)
        {
            DrawCleanText(sb, Truncate($"GRAPH: {rootName}", Math.Max(6, titleAvailPx / 8)), new Vector2(rootIconBox.Right + 10, toolbar.Y + 6), pal.Accent, 0.88f);

            string statSummary = _activeGraph != null
                ? $"{modTag} | {_activeGraph.Nodes.Count} nodes | {_activeGraph.MobSourceCount} mobs | {(rootOwn.TotalOwnedNow > 0 ? $"Owned ({rootOwn.FormatLocations()})" : "Missing")}"
                : modTag;
            DrawCleanText(sb, Truncate(statSummary, Math.Max(8, titleAvailPx / 6)), new Vector2(rootIconBox.Right + 10, toolbar.Y + 26),
                rootOwn.TotalOwnedNow > 0 ? pal.Owned : pal.Muted, 0.72f);
        }

        if (DrawButton(sb, closeBtn, "X", pal, pal.Missing, mouse, leftClick))
        {
            CloseGraphModal();
            return;
        }

        // Canvas and footer legend geometry
        Rectangle footer = new(modal.X + 8, modal.Bottom - 34, modal.Width - 16, 26);
        Rectangle canvas = new(modal.X + 8, toolbar.Bottom + 6, modal.Width - 16, footer.Y - toolbar.Bottom - 12);

        if (_graphAutoFitPending && _activeGraph != null)
        {
            FitGraphToCanvas(canvas);
            _graphAutoFitPending = false;
        }

        if (DrawButton(sb, fitBtn, "Fit", pal, pal.Secondary, mouse, leftClick))
            FitGraphToCanvas(canvas);

        if (DrawButton(sb, resetBtn, "100%", pal, Color.White, mouse, leftClick))
            CenterGraphAt100(canvas);

        if (DrawButton(sb, zoomOutBtn, "-", pal, Color.White, mouse, leftClick))
            ZoomGraphAround(canvas, new Vector2(canvas.Width * 0.5f, canvas.Height * 0.5f), _graphZoom - 0.15f);

        DrawCleanTextCentered(sb, $"{(int)Math.Round(_graphZoom * 100f)}%", zoomLblRect, pal.Muted, 0.74f);

        if (DrawButton(sb, zoomInBtn, "+", pal, Color.White, mouse, leftClick))
            ZoomGraphAround(canvas, new Vector2(canvas.Width * 0.5f, canvas.Height * 0.5f), _graphZoom + 0.15f);

        if (DrawMiniToggle(sb, hideOwnedBtn, "Hide Owned", _graphHideOwned, pal, mouse, leftClick))
        {
            _graphHideOwned = !_graphHideOwned;
            _graphDirty = true;
            _graphAutoFitPending = true;
        }

        if (DrawMiniToggle(sb, allMobsBtn, "All Mobs", _graphShowAllMobs, pal, mouse, leftClick))
        {
            _graphShowAllMobs = !_graphShowAllMobs;
            _graphDirty = true;
            _graphAutoFitPending = true;
        }

        if (DrawMiniToggle(sb, altRoutesBtn, "All Routes", _graphShowAltRoutes, pal, mouse, leftClick))
        {
            _graphShowAltRoutes = !_graphShowAltRoutes;
            _graphDirty = true;
            _graphAutoFitPending = true;
        }

        if (DrawButton(sb, depthBtn, $"Depth: {_graphMaxDepth}", pal, pal.Secondary, mouse, leftClick))
        {
            _graphMaxDepth = _graphMaxDepth switch { 3 => 5, 5 => 8, _ => 3 };
            _graphDirty = true;
            _graphAutoFitPending = true;
        }

        if (DrawButton(sb, pinMissBtn, "Pin Missing", pal, pal.Accent, mouse, leftClick))
        {
            int added = 0;
            if (_activeGraph != null)
            {
                foreach (AcqGraphNode gn in _activeGraph.Nodes)
                {
                    if (gn.Kind == AcqGraphNodeKind.Item && !gn.IsOwned && gn.ItemType > 0)
                    {
                        string fid = ProgressionGraph.GetFullId(gn.ItemType);
                        if (!string.IsNullOrEmpty(fid) && !mp.IsPinned(fid))
                        {
                            mp.Pin(fid);
                            added++;
                        }
                    }
                }
            }
            OwnershipScanner.ScanIfStale(player, 0, force: true);
            InvalidateGrindCache();
            ShowToast(added > 0 ? $"Pinned {added} missing {(added == 1 ? "item" : "items")} from graph" : "All missing graph items are already pinned");
        }

        // Canvas pan and cursor-anchored zoom
        bool mouseInCanvas = canvas.Contains(mouse);
        if (mouseInCanvas && scrollDelta != 0)
        {
            float factor = scrollDelta > 0 ? 1.12f : (1f / 1.12f);
            Vector2 localMouse = new(mouse.X - canvas.X, mouse.Y - canvas.Y);
            ZoomGraphAround(canvas, localMouse, _graphZoom * factor);
        }

        // Resolve hovered node before handling drag start so dragging works on empty canvas.
        int hoveredNodeId = -1;
        AcqGraphNode hoveredNode = null;
        if (mouseInCanvas && _activeGraph != null)
        {
            for (int i = _activeGraph.Nodes.Count - 1; i >= 0; i--)
            {
                AcqGraphNode n = _activeGraph.Nodes[i];
                Rectangle sr = GraphNodeScreenRect(canvas, n);
                if (sr.Contains(mouse))
                {
                    hoveredNodeId = n.Id;
                    hoveredNode = n;
                    break;
                }
            }
        }

        // Left-drag or middle-drag pans the canvas.
        MouseState ms = Mouse.GetState();
        bool midDown = ms.MiddleButton == ButtonState.Pressed;
        if (_graphIsPanning)
        {
            if (leftDown || midDown)
                _graphPan = _graphPanStartOffset + (new Vector2(mouse.X, mouse.Y) - _graphPanStartMouse);
            else
                _graphIsPanning = false;
        }
        else if (mouseInCanvas && ((leftClick && hoveredNode == null) || (midDown && !leftDown)))
        {
            int tick = (int)Main.GameUpdateCount;
            if (leftClick && hoveredNode == null && tick - _graphLastCanvasClickTick <= 20)
            {
                FitGraphToCanvas(canvas);
            }
            else
            {
                _graphIsPanning = true;
                _graphPanStartMouse = new Vector2(mouse.X, mouse.Y);
                _graphPanStartOffset = _graphPan;
            }
            if (leftClick) _graphLastCanvasClickTick = tick;
        }

        // Clicking outside the modal closes it.
        if (leftClick && !modal.Contains(mouse))
        {
            CloseGraphModal();
            return;
        }

        // Clipped graph canvas
        DrawFramedBox(sb, canvas, Blend(pal.BgDark, Color.Black, 0.25f), pal.Border, useSlotFrame: false);

        int pendingFocusItem = 0;

        WithClip(sb, canvas, () =>
        {
            // Background grid
            DrawGraphGrid(sb, canvas, pal);

            if (_activeGraph == null || _activeGraph.Nodes.Count == 0)
            {
                DrawCleanTextCentered(sb, "No acquisition routes found for this item.", canvas, pal.Muted, 0.88f);
                return;
            }

            var nodeById = _activeGraph.NodesById;

            // Compute full ancestor + descendant chain highlight when hovering a node (zero allocations via reused HashSet)
            _graphHighlightNodes.Clear();
            if (hoveredNodeId > 0)
            {
                _graphHighlightNodes.Add(hoveredNodeId);
                int curAnc = hoveredNodeId;
                while (_activeGraph.ParentById.TryGetValue(curAnc, out int pid) && _graphHighlightNodes.Add(pid))
                    curAnc = pid;
                CollectGraphDescendants(hoveredNodeId, nodeById, _graphHighlightNodes);
            }

            // Orthogonal edges, flow arrows, and quantity/rate pills
            foreach (AcqGraphEdge e in _activeGraph.Edges)
            {
                if (!nodeById.TryGetValue(e.FromId, out AcqGraphNode parent)) continue;
                if (!nodeById.TryGetValue(e.ToId, out AcqGraphNode child)) continue;

                bool highlighted = hoveredNodeId > 0 && _graphHighlightNodes.Contains(e.FromId) && _graphHighlightNodes.Contains(e.ToId);
                bool dimmed = hoveredNodeId > 0 && !highlighted;
                DrawGraphEdge(sb, canvas, parent, child, e, pal, highlighted, dimmed);
            }

            // Graph node cards
            foreach (AcqGraphNode n in _activeGraph.Nodes)
            {
                Rectangle rect = GraphNodeScreenRect(canvas, n);
                if (rect.Right < canvas.X - 20 || rect.X > canvas.Right + 20 ||
                    rect.Bottom < canvas.Y - 20 || rect.Y > canvas.Bottom + 20)
                    continue;

                bool isHover = n.Id == hoveredNodeId;
                bool isOnChain = hoveredNodeId > 0 && _graphHighlightNodes.Contains(n.Id);
                DrawGraphNodeCard(sb, rect, n, mp, pal, isHover, isOnChain);
            }
        });

        // Node interactions (Left-click: select / double-click to focus; Right-click: pin/unpin)
        if (hoveredNode != null && !_graphIsPanning)
        {
            if (hoveredNode.Kind == AcqGraphNodeKind.Item && hoveredNode.ItemType > 0)
            {
                SetVanillaItemTooltip(hoveredNode.ItemType);

                if (rightClick)
                {
                    string fid = ProgressionGraph.GetFullId(hoveredNode.ItemType);
                    if (!string.IsNullOrEmpty(fid))
                    {
                        bool pinned = mp.TogglePin(fid);
                        OwnershipScanner.ScanIfStale(player, 0, force: true);
                        InvalidateGrindCache();
                        SoundEngine.PlaySound(SoundID.MenuTick);
                        ShowToast(pinned ? $"Pinned {hoveredNode.Title}" : $"Unpinned {hoveredNode.Title}");
                    }
                }
                else if (leftClick)
                {
                    int tick = (int)Main.GameUpdateCount;
                    if (_graphLastNodeClickId == hoveredNode.Id && tick - _graphLastNodeClickTick <= 24)
                    {
                        pendingFocusItem = hoveredNode.ItemType;
                    }
                    else
                    {
                        SelectItem(hoveredNode.ItemType, pushHistory: false);
                        SoundEngine.PlaySound(SoundID.MenuTick);
                        // Allow dragging the canvas when holding left button on a node.
                        _graphIsPanning = true;
                        _graphPanStartMouse = new Vector2(mouse.X, mouse.Y);
                        _graphPanStartOffset = _graphPan;
                    }
                    _graphLastNodeClickId = hoveredNode.Id;
                    _graphLastNodeClickTick = tick;
                }
            }
            else
            {
                if (!string.IsNullOrEmpty(hoveredNode.TooltipText))
                    Main.hoverItemName = hoveredNode.TooltipText;

                if (leftClick)
                {
                    _graphIsPanning = true;
                    _graphPanStartMouse = new Vector2(mouse.X, mouse.Y);
                    _graphPanStartOffset = _graphPan;
                }
            }
        }

        if (pendingFocusItem > 0 && pendingFocusItem != _graphRootItemType)
            OpenGraphModal(pendingFocusItem, pushHistory: true);

        // Bottom color legend and controls hint
        DrawFramedBox(sb, footer, pal.PanelBg, pal.Border, useSlotFrame: false);
        int lx = footer.X + 10;
        int ly = footer.Y + 5;
        DrawLegendChip(sb, ref lx, ly, "OWNED", pal.Owned);
        DrawLegendChip(sb, ref lx, ly, "CRAFT", pal.Secondary);
        DrawLegendChip(sb, ref lx, ly, "MOB/BOSS", pal.Missing);
        DrawLegendChip(sb, ref lx, ly, "SHOP", pal.Accent);
        DrawLegendChip(sb, ref lx, ly, "SHIMMER", new Color(196, 148, 255));
        DrawLegendChip(sb, ref lx, ly, "BAG/WORLD", pal.Acquired);

        const string hint = "Drag: Pan  |  Wheel: Zoom  |  Double-Click Item: Focus  |  Right-Click Item: Pin  |  Esc: Close";
        Vector2 hsz = FontAssets.MouseText.Value.MeasureString(hint) * 0.68f;
        if (footer.Right - (int)hsz.X - 10 > lx + 12)
            DrawCleanText(sb, hint, new Vector2(footer.Right - hsz.X - 10, ly + 1), pal.Muted, 0.68f);
    }

    private void ZoomGraphAround(Rectangle canvas, Vector2 localAnchor, float targetZoom)
    {
        float newZoom = Math.Clamp(targetZoom, 0.35f, 1.65f);
        if (Math.Abs(newZoom - _graphZoom) < 0.0001f) return;
        Vector2 worldAtAnchor = (localAnchor - _graphPan) / _graphZoom;
        _graphZoom = newZoom;
        _graphPan = localAnchor - worldAtAnchor * _graphZoom;
    }

    private static void CollectGraphDescendants(int nodeId, Dictionary<int, AcqGraphNode> byId, HashSet<int> set)
    {
        if (!byId.TryGetValue(nodeId, out AcqGraphNode n)) return;
        for (int i = 0; i < n.ChildIds.Count; i++)
        {
            int cid = n.ChildIds[i];
            if (set.Add(cid))
                CollectGraphDescendants(cid, byId, set);
        }
    }

    private Rectangle GraphNodeScreenRect(Rectangle canvas, AcqGraphNode n)
    {
        int x = canvas.X + (int)MathF.Round(n.X * _graphZoom + _graphPan.X);
        int y = canvas.Y + (int)MathF.Round(n.Y * _graphZoom + _graphPan.Y);
        int w = Math.Max(40, (int)MathF.Round(n.Width * _graphZoom));
        int h = Math.Max(20, (int)MathF.Round(n.Height * _graphZoom));
        return new Rectangle(x, y, w, h);
    }

    private void DrawGraphGrid(SpriteBatch sb, Rectangle canvas, PlannerThemePalette pal)
    {
        float step = 44f * _graphZoom;
        if (step < 14f) step *= 2f;
        Color lineCol = pal.Border * 0.14f;
        Texture2D px = TextureAssets.MagicPixel.Value;

        float startX = ((_graphPan.X % step) + step) % step;
        for (float x = canvas.X + startX; x < canvas.Right; x += step)
            sb.Draw(px, new Rectangle((int)x, canvas.Y, 1, canvas.Height), lineCol);

        float startY = ((_graphPan.Y % step) + step) % step;
        for (float y = canvas.Y + startY; y < canvas.Bottom; y += step)
            sb.Draw(px, new Rectangle(canvas.X, (int)y, canvas.Width, 1), lineCol);
    }

    private void DrawGraphEdge(
        SpriteBatch sb,
        Rectangle canvas,
        AcqGraphNode parent,
        AcqGraphNode child,
        AcqGraphEdge edge,
        PlannerThemePalette pal,
        bool highlighted,
        bool dimmed)
    {
        Rectangle pr = GraphNodeScreenRect(canvas, parent);
        Rectangle cr = GraphNodeScreenRect(canvas, child);

        int x1 = pr.Right;
        int y1 = pr.Y + pr.Height / 2;
        int x2 = cr.X;
        int y2 = cr.Y + cr.Height / 2;

        // Quick clip check
        int minY = Math.Min(y1, y2) - 20;
        int maxY = Math.Max(y1, y2) + 20;
        if (x2 < canvas.X - 30 || x1 > canvas.Right + 30 || maxY < canvas.Y || minY > canvas.Bottom)
            return;

        Color baseCol = edge.IsSatisfied ? pal.Owned : GetActionColor(edge.Kind, pal);
        Color lineCol = highlighted ? pal.Accent : (dimmed ? baseCol * 0.25f : baseCol * 0.72f);
        int thick = highlighted ? 3 : Math.Max(1, (int)MathF.Round(2f * _graphZoom));

        // Orthogonal bus X sits 32% of the way from parent right port to child left port
        int midX = x1 + Math.Max(14, (int)((x2 - x1) * 0.34f));
        Texture2D px = TextureAssets.MagicPixel.Value;

        // Horizontal stub out of parent
        if (midX > x1)
            sb.Draw(px, new Rectangle(x1, y1 - thick / 2, midX - x1 + thick / 2, thick), lineCol);

        // Vertical bus segment
        int topY = Math.Min(y1, y2);
        int spanY = Math.Abs(y2 - y1);
        if (spanY > 0)
            sb.Draw(px, new Rectangle(midX - thick / 2, topY, thick, spanY + thick / 2), lineCol);

        // Horizontal stub into child
        if (x2 > midX)
            sb.Draw(px, new Rectangle(midX, y2 - thick / 2, x2 - midX, thick), lineCol);

        // Crisp left-pointing flow arrowhead entering parent's right port (Materials -> Target)
        int aw = Math.Max(3, (int)MathF.Round(5f * _graphZoom));
        for (int s = 0; s < aw; s++)
            sb.Draw(px, new Rectangle(x1 + s, y1 - s, 1, s * 2 + 1), lineCol);

        // Floating edge pill label (quantity / drop rate / method) centered on child's horizontal stub
        if (!string.IsNullOrEmpty(edge.Label) && _graphZoom >= 0.58f && (x2 - midX) >= 28)
        {
            float scale = Math.Clamp(0.66f * _graphZoom, 0.52f, 0.80f);
            Vector2 sz = FontAssets.MouseText.Value.MeasureString(edge.Label) * scale;
            int pw = (int)sz.X + 8;
            int ph = Math.Max(14, (int)sz.Y + 2);
            int pillX = midX + (x2 - midX - pw) / 2;
            int pillY = y2 - ph / 2;
            Rectangle pill = new(pillX, pillY, pw, ph);

            Color pillBg = Blend(pal.BgDark, baseCol, highlighted ? 0.30f : 0.14f);
            DrawSolidRect(sb, pill, dimmed ? pillBg * 0.5f : pillBg);
            DrawBorder(sb, pill, lineCol);
            DrawCleanTextCentered(sb, edge.Label, pill, dimmed ? Color.White * 0.45f : Color.White, scale);
        }
    }

    private void DrawGraphNodeCard(
        SpriteBatch sb,
        Rectangle rect,
        AcqGraphNode n,
        PlannerPlayer mp,
        PlannerThemePalette pal,
        bool hover,
        bool onChain)
    {
        Color accentCol = n.Kind switch
        {
            AcqGraphNodeKind.Item => n.IsOwned ? pal.Owned : GetActionColor(n.RouteKind, pal),
            AcqGraphNodeKind.MobDrop => n.IsBoss ? pal.Accent : n.IsEvent ? pal.Acquired : n.IsGlobalDrop ? pal.Secondary : pal.Missing,
            AcqGraphNodeKind.ShopNpc => pal.Accent,
            _ => n.RouteKind == GrindActionKind.Mine ? pal.Owned : pal.Acquired
        };

        Color bg = n.IsOwned
            ? Blend(pal.CardBg, pal.Owned, hover ? 0.28f : (onChain ? 0.20f : 0.14f))
            : Blend(pal.CardBg, accentCol, hover ? 0.26f : (onChain ? 0.16f : 0.08f));
        Color bdr = hover ? Color.White : (onChain ? pal.Accent : accentCol);

        // Subtle card shadow + body
        DrawSolidRect(sb, new Rectangle(rect.X + 2, rect.Y + 3, rect.Width, rect.Height), new Color(0, 0, 0, 110));
        DrawFramedBox(sb, rect, bg, bdr, useSlotFrame: false);

        // Left color stripe indicating role immediately at any zoom level
        int stripeW = Math.Max(3, (int)MathF.Round(4f * _graphZoom));
        DrawSolidRect(sb, new Rectangle(rect.X + 1, rect.Y + 1, stripeW, rect.Height - 2), accentCol);

        int pad = Math.Max(4, (int)MathF.Round(7f * _graphZoom));
        int iconSize = Math.Clamp(rect.Height - pad * 2, 16, 48);
        Rectangle iconSlot = new(rect.X + stripeW + pad, rect.Y + (rect.Height - iconSize) / 2, iconSize, iconSize);
        DrawFramedBox(sb, iconSlot, pal.BgDark, accentCol * 0.75f, useSlotFrame: true);

        if (n.Kind == AcqGraphNodeKind.Item)
        {
            DrawItemIcon(sb, n.ItemType, new Rectangle(iconSlot.X + 3, iconSlot.Y + 3, iconSlot.Width - 6, iconSlot.Height - 6));
            if (n.IsOwned && iconSize >= 24)
                PlannerAssets.DrawIcon(sb, PlannerIconId.Check, new Rectangle(iconSlot.X + 2, iconSlot.Y + 2, 12, 12), pal.Owned);
            else if (mp.IsPinned(ProgressionGraph.GetFullId(n.ItemType)) && iconSize >= 24)
                PlannerAssets.DrawIcon(sb, PlannerIconId.Star, new Rectangle(iconSlot.Right - 14, iconSlot.Y + 2, 12, 12), pal.Accent);
        }
        else if (n.Kind == AcqGraphNodeKind.MobDrop)
        {
            DrawGraphNpcPortrait(sb, n, new Rectangle(iconSlot.X + 3, iconSlot.Y + 3, iconSlot.Width - 6, iconSlot.Height - 6), accentCol);
        }
        else if (n.Kind == AcqGraphNodeKind.ShopNpc)
        {
            DrawGraphTownNpcPortrait(sb, n.NpcType, new Rectangle(iconSlot.X + 3, iconSlot.Y + 3, iconSlot.Width - 6, iconSlot.Height - 6), accentCol);
        }
        else
        {
            PlannerIconId wIcon = n.RouteKind == GrindActionKind.Mine ? PlannerIconId.Crystal : PlannerIconId.Chest;
            int wSz = Math.Max(12, iconSlot.Width - 10);
            PlannerAssets.DrawIcon(sb, wIcon, new Rectangle(iconSlot.X + (iconSlot.Width - wSz) / 2, iconSlot.Y + (iconSlot.Height - wSz) / 2, wSz, wSz), accentCol);
        }

        int textX = iconSlot.Right + pad;
        int textRight = rect.Right - pad;
        int textW = Math.Max(20, textRight - textX);

        float titleScale = Math.Clamp(0.78f * _graphZoom, 0.56f, 0.96f);
        float subScale = Math.Clamp(0.66f * _graphZoom, 0.50f, 0.80f);

        // Top-right status pill (owned/req on Item, drop rate on Mob, price on Shop)
        string rightTag = "";
        Color rightTagCol = accentCol;
        if (n.Kind == AcqGraphNodeKind.Item)
        {
            rightTag = $"{n.OwnedCount}/{n.RequiredCount}";
            rightTagCol = n.IsOwned ? pal.Owned : (n.OwnedCount > 0 ? pal.Accent : pal.Missing);
        }
        else if (n.Kind == AcqGraphNodeKind.MobDrop)
        {
            rightTag = n.DropRate > 0f ? $"{n.DropRate * 100f:0.#}%" : "Pool";
            rightTagCol = n.DropRate >= 0.25f ? pal.Owned : pal.Accent;
        }
        else if (n.Kind == AcqGraphNodeKind.ShopNpc)
        {
            rightTag = GrindPlanner.FormatCoins(n.PriceCopper);
            rightTagCol = n.InStock ? pal.Owned : pal.Missing;
        }

        int rightTagW = 0;
        if (!string.IsNullOrEmpty(rightTag) && _graphZoom >= 0.55f)
        {
            Vector2 rsz = FontAssets.MouseText.Value.MeasureString(rightTag) * subScale;
            rightTagW = (int)rsz.X + 6;
            DrawCleanText(sb, rightTag, new Vector2(textRight - rsz.X, rect.Y + pad), rightTagCol, subScale);
        }

        // Title
        int titleChars = Math.Max(8, (int)((textW - rightTagW) / (7.5f * titleScale / 0.78f)));
        Color titleCol = n.IsOwned ? Blend(Color.White, pal.Owned, 0.28f) : Color.White;
        DrawCleanText(sb, Truncate(n.Title, titleChars), new Vector2(textX, rect.Y + pad - 1), titleCol, titleScale);

        // Subtitle and role badge (hidden below 0.62 zoom to avoid unreadable clutter).
        if (_graphZoom >= 0.62f)
        {
            int line2Y = rect.Y + (int)(rect.Height * 0.48f);
            string badge = n.Kind switch
            {
                AcqGraphNodeKind.Item => n.IsOwned ? "[HAVE]" : $"[{GetActionTag(n.RouteKind)}]",
                AcqGraphNodeKind.MobDrop => n.IsBoss ? "[BOSS]" : n.IsEvent ? "[EVNT]" : n.IsGlobalDrop ? "[GLOB]" : "[MOB]",
                AcqGraphNodeKind.ShopNpc => "[SHOP]",
                _ => n.RouteKind == GrindActionKind.Mine ? "[MINE]" : "[WORLD]"
            };

            string subTxt = n.Kind == AcqGraphNodeKind.MobDrop && n.KilledInWorld
                ? $"{badge} {n.Subtitle} (Seen)"
                : $"{badge} {n.Subtitle}";

            int subChars = Math.Max(10, (int)(textW / (6.6f * subScale / 0.66f)));
            Color subCol = n.Kind == AcqGraphNodeKind.Item && n.IsOwned ? pal.Owned : (n.Kind == AcqGraphNodeKind.MobDrop ? Color.White * 0.80f : pal.Muted);
            DrawCleanText(sb, Truncate(subTxt, subChars), new Vector2(textX, line2Y), subCol, subScale);

            // Optional 3rd micro-line for owned craftable items showing their crafting station too
            if (n.Kind == AcqGraphNodeKind.Item && n.IsOwned && !string.IsNullOrEmpty(n.StationLabel) && _graphZoom >= 0.85f)
            {
                int line3Y = rect.Y + (int)(rect.Height * 0.72f);
                DrawCleanText(sb, Truncate($"Craft @ {n.StationLabel}", subChars), new Vector2(textX, line3Y), pal.Secondary * 0.85f, subScale * 0.92f);
            }
        }
    }

    private static void DrawGraphNpcPortrait(SpriteBatch sb, AcqGraphNode n, Rectangle dest, Color fallbackTint)
    {
        if (n.IsGlobalDrop || n.NpcType == 0)
        {
            PlannerAssets.DrawIcon(sb, PlannerIconId.Crystal, dest, fallbackTint);
            return;
        }

        int spriteType = n.NpcType < 0 ? NPCID.FromNetId(n.NpcType) : n.NpcType;

        // Frame 0 of the live NPC texture (async-safe, non-blocking)
        if (spriteType > 0 && spriteType < TextureAssets.Npc.Length)
        {
            try
            {
                Asset<Texture2D> asset = TextureAssets.Npc[spriteType];
                if (asset != null)
                {
                    if (!asset.IsLoaded)
                        Main.instance.LoadNPC(spriteType);
                    if (asset.IsLoaded && asset.Value != null && asset.Value.Width > 0 && asset.Value.Height > 0)
                    {
                        Texture2D tex = asset.Value;
                        int frames = spriteType < Main.npcFrameCount.Length ? Math.Max(1, Main.npcFrameCount[spriteType]) : 1;
                        int frameH = Math.Max(1, tex.Height / frames);
                        DrawAspectFit(sb, tex, new Rectangle(0, 0, tex.Width, frameH), dest, Color.White);
                        return;
                    }
                }
            }
            catch { }
        }

        // Boss head fallback while main NPC sheet is still loading
        if (n.IsBoss && spriteType > 0)
        {
            try
            {
                int bossHead = ContentSamples.NpcsByNetId != null &&
                               ContentSamples.NpcsByNetId.TryGetValue(n.NpcType, out NPC sample)
                    ? sample.GetBossHeadTextureIndex()
                    : -1;
                if (bossHead >= 0 && bossHead < TextureAssets.NpcHeadBoss.Length)
                {
                    Texture2D headTex = TextureAssets.NpcHeadBoss[bossHead]?.Value;
                    if (headTex != null && headTex.Width > 0 && headTex.Height > 0)
                    {
                        DrawAspectFit(sb, headTex, new Rectangle(0, 0, headTex.Width, headTex.Height), dest, Color.White);
                        return;
                    }
                }
            }
            catch { }
        }

        PlannerAssets.DrawIcon(sb, PlannerIconId.Star, dest, fallbackTint);
    }

    private static void DrawGraphTownNpcPortrait(SpriteBatch sb, int npcType, Rectangle dest, Color fallbackTint)
    {
        if (npcType > 0)
        {
            try
            {
                int headIdx = NPC.TypeToDefaultHeadIndex(npcType);
                if (headIdx > 0 && headIdx < TextureAssets.NpcHead.Length)
                {
                    Texture2D headTex = TextureAssets.NpcHead[headIdx]?.Value;
                    if (headTex != null && headTex.Width > 0 && headTex.Height > 0)
                    {
                        DrawAspectFit(sb, headTex, new Rectangle(0, 0, headTex.Width, headTex.Height), dest, Color.White);
                        return;
                    }
                }
            }
            catch { }
        }
        PlannerAssets.DrawIcon(sb, PlannerIconId.Chest, dest, fallbackTint);
    }

    private static void DrawAspectFit(SpriteBatch sb, Texture2D tex, Rectangle src, Rectangle dest, Color tint)
    {
        if (tex == null || src.Width <= 0 || src.Height <= 0 || dest.Width <= 0 || dest.Height <= 0)
            return;
        float scale = Math.Min((float)dest.Width / src.Width, (float)dest.Height / src.Height);
        int dw = Math.Max(1, (int)MathF.Round(src.Width * scale));
        int dh = Math.Max(1, (int)MathF.Round(src.Height * scale));
        Rectangle fit = new(dest.X + (dest.Width - dw) / 2, dest.Y + (dest.Height - dh) / 2, dw, dh);
        sb.Draw(tex, fit, src, tint);
    }

    private static void DrawLegendChip(SpriteBatch sb, ref int x, int y, string label, Color col)
    {
        DrawSolidRect(sb, new Rectangle(x, y + 3, 10, 10), col);
        DrawCleanText(sb, label, new Vector2(x + 14, y), col, 0.68f);
        Vector2 sz = FontAssets.MouseText.Value.MeasureString(label) * 0.68f;
        x += 14 + (int)sz.X + 14;
    }
}
