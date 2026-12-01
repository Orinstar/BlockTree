// Copyright (c) 2026 Orinstar. SPDX-License-Identifier: MIT
using Rhino.Geometry;

namespace BlockTree;

internal static class Geometry
{
    /// <summary>
    /// Copies geometry, optionally moving the copies, on all processor cores. Only the copies are
    /// changed and the document is not touched, so this is safe off Rhino's main thread.
    /// </summary>
    public static GeometryBase[] DuplicateAll(IReadOnlyList<GeometryBase> source, Transform? xform)
    {
        var result = new GeometryBase[source.Count];
        Parallel.For(0, source.Count, i =>
        {
            var g = source[i].Duplicate();
            result[i] = xform is { } t ? Move(g, t) : g;
        });
        return result;
    }

    /// <summary>
    /// Moves a copy of some geometry into or out of a placed block, giving what Rhino itself draws
    /// for the block. Returns the object to use, which may not be the one passed in.
    ///
    /// A block can be placed with unequal scales or sheared. Rhino's transform then leaves arcs,
    /// spheres and the like the wrong shape unless they are first converted. A mirrored placement
    /// turns solids and meshes inside out, so they are turned back.
    /// </summary>
    public static GeometryBase Move(GeometryBase g, Transform t)
    {
        if (t.SimilarityType == TransformSimilarityType.NotSimilarity && g is not Extrusion && !g.IsDeformable)
            g = g switch
            {
                ArcCurve arc => arc.ToNurbsCurve(),
                Surface surface and not NurbsSurface => surface.ToNurbsSurface(),
                _ => Deformable(g),
            };
        if (!g.Transform(t))
        {
            g = g switch
            {
                Extrusion extrusion => extrusion.ToBrep(),
                Curve curve => curve.ToNurbsCurve(),
                _ => Deformable(g),
            };
            if (!g.Transform(t))
                throw new BlockTreeException($"Rhino could not move a {g.ObjectType} into or out of the block's placement.");
        }
        if (t.Determinant < 0)
            switch (g)
            {
                case Brep brep: brep.Flip(); break;
                case Mesh mesh: mesh.Flip(true, true, true); break;
                case SubD subd: subd.Flip(); break;
            }
        return g;
    }

    private static GeometryBase Deformable(GeometryBase g)
    {
        g.MakeDeformable();
        return g;
    }
}
