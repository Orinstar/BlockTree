// Copyright (c) 2026 Orinstar. SPDX-License-Identifier: MIT
using System.Drawing;
using Rhino;
using Rhino.Display;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Input.Custom;
using Rhino.UI;
using Point = System.Drawing.Point;

namespace BlockTree;

/// <summary>
/// Picking objects inside the block of a lazy level, which Rhino itself sees only as one block.
///
/// <see cref="Pick"/> and <see cref="PickWindow"/> find objects under a screen point or inside a
/// rectangle. <see cref="Enable"/> turns on a mouse hook that copies out whatever is under a click,
/// or inside a dragged window, just before Rhino handles that click, so Rhino then selects the
/// copies as usual. Editors call <see cref="Enable"/>; code that knows positions can call
/// <see cref="Sessions.Extract"/> directly.
///
/// The block itself is locked while its lazy level is the current one, so Rhino picks only the
/// copies; what has not been picked therefore looks locked.
/// </summary>
public static class Picking
{
    private static Hook? _hook;

    /// <summary>Turns the mouse hook on or off. Safe to call more than once.</summary>
    public static void Enable(bool on = true)
    {
        _hook ??= new Hook();
        _hook.Enabled = on;
        if (on) Sessions.Attach();
    }

    /// <summary>Positions of not-yet-picked objects under a point in a view, nearest first.</summary>
    public static IReadOnlyList<int> Pick(RhinoDoc doc, RhinoView view, Point point)
    {
        if (Sessions.CurrentBoxes(doc) is not { } current || !current.Level.Lazy) return [];
        var context = Context(view, view.ActiveViewport.GetPickTransform(point), PickStyle.PointPick);
        var members = doc.InstanceDefinitions.FindId(current.Level.DefinitionId).GetObjects();
        var hits = new List<(int Position, double Depth)>();
        for (int i = 0; i < current.Boxes.Length; i++)
        {
            if (Sessions.IsPicked(current.Level, i)) continue;
            if (!context.PickFrustumTest(current.Boxes[i], out _)) continue;
            if (Hit(context, members[i], current.Level.ToWorld, out double depth)) hits.Add((i, depth));
        }
        // Larger depth is nearer the camera.
        return hits.OrderByDescending(h => h.Depth).Select(h => h.Position).ToList();
    }

    /// <summary>
    /// Positions of not-yet-picked objects inside a rectangle (window), or touching it (crossing,
    /// judged by bounding box, so it can include objects that only come close).
    /// </summary>
    public static IReadOnlyList<int> PickWindow(RhinoDoc doc, RhinoView view, Rectangle rectangle, bool crossing)
    {
        if (Sessions.CurrentBoxes(doc) is not { } current || !current.Level.Lazy) return [];
        var context = Context(view, view.ActiveViewport.GetPickTransform(rectangle),
            crossing ? PickStyle.CrossingPick : PickStyle.WindowPick);
        var result = new List<int>();
        for (int i = 0; i < current.Boxes.Length; i++)
        {
            if (Sessions.IsPicked(current.Level, i)) continue;
            if (context.PickFrustumTest(current.Boxes[i], out bool inside) && (crossing || inside)) result.Add(i);
        }
        return result;
    }

    private static PickContext Context(RhinoView view, Transform pick, PickStyle style)
    {
        var context = new PickContext { View = view, PickStyle = style };
        context.SetPickTransform(pick);
        context.UpdateClippingPlanes();
        return context;
    }

    /// <summary>A closer test than the bounding box, using the render mesh or the curve itself.</summary>
    private static bool Hit(PickContext context, RhinoObject member, Transform toWorld, out double depth)
    {
        depth = double.MinValue;
        switch (member.Geometry)
        {
            case Curve curve:
                var nurbs = curve.ToNurbsCurve();
                nurbs.Transform(toWorld);
                return context.PickFrustumTest(nurbs, out _, out depth, out _);
            case Rhino.Geometry.Point point:
                var location = point.Location;
                location.Transform(toWorld);
                return context.PickFrustumTest(location, out depth, out _);
            default:
                var meshes = member.GetMeshes(MeshType.Render);
                if (meshes is null || meshes.Length == 0)
                {
                    // No mesh yet, so only the bounding box decides. That is a weaker hit than a curve or a mesh
                    // really under the point, and ranks behind them whatever their depth.
                    depth = double.MinValue / 2;
                    return true;
                }
                bool hit = false;
                foreach (var mesh in meshes)
                {
                    var m = mesh.DuplicateMesh();
                    m.Transform(toWorld);
                    if (context.PickFrustumTest(m, PickContext.MeshPickStyle.ShadedModePicking,
                            out _, out double d, out _, out _, out _) && d > depth)
                    {
                        depth = d;
                        hit = true;
                    }
                }
                return hit;
        }
    }

    private sealed class Hook : MouseCallback
    {
        private Point _down;
        /// <summary>The view a press started in. Rhino hands out a new view object each time.</summary>
        private uint? _view;

        protected override void OnMouseDown(MouseCallbackEventArgs e)
        {
            _view = null;
            if (e.MouseButton != MouseButton.Left || e.View?.Document is not { } doc) return;
            if (Sessions.LazyBlock(doc) == Guid.Empty) return;
            _view = e.View.RuntimeSerialNumber;
            _down = e.ViewportPoint;
            var under = Pick(doc, e.View, e.ViewportPoint);
            if (under.Count > 0) Sessions.Extract(doc, [under[0]]);
        }

        protected override void OnMouseUp(MouseCallbackEventArgs e)
        {
            if (_view is null || e.View?.RuntimeSerialNumber != _view || e.View.Document is not { } doc) return;
            var up = e.ViewportPoint;
            _view = null;
            if (Math.Abs(up.X - _down.X) < 4 && Math.Abs(up.Y - _down.Y) < 4) return;
            var rectangle = Rectangle.FromLTRB(Math.Min(up.X, _down.X), Math.Min(up.Y, _down.Y),
                Math.Max(up.X, _down.X), Math.Max(up.Y, _down.Y));
            // Rhino's rule: dragging right to left is a crossing window.
            var inside = PickWindow(doc, e.View, rectangle, crossing: up.X < _down.X);
            if (inside.Count > 0) Sessions.Extract(doc, inside);
        }
    }
}
