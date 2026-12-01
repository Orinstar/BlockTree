// Copyright (c) 2026 Orinstar. SPDX-License-Identifier: MIT
using Rhino.DocObjects;
using Rhino.Geometry;

namespace BlockTree;

/// <summary>
/// One object found while walking a nested block. Holds references only: no geometry is copied.
/// </summary>
public sealed class BlockNode
{
    internal BlockNode(BlockPath path, RhinoObject obj, Transform toWorld, BlockNode? parent)
    {
        Path = path;
        Object = obj;
        ToWorld = toWorld;
        Parent = parent;
    }

    public BlockPath Path { get; }

    /// <summary>The document object at the top level; an object inside a definition below that.</summary>
    public RhinoObject Object { get; }

    /// <summary>The block containing this object, or null at the top level.</summary>
    public BlockNode? Parent { get; }

    /// <summary>Takes this object's own geometry to world coordinates.</summary>
    public Transform ToWorld { get; }

    public int Depth => Path.Depth;

    public InstanceObject? Instance => Object as InstanceObject;

    public bool IsBlock => Object is InstanceObject;

    /// <summary>The definition this object places, or null when it is not a block.</summary>
    public InstanceDefinition? Definition => Instance?.InstanceDefinition;

    /// <summary>Takes the geometry inside this block's definition to world coordinates.</summary>
    public Transform ContentsToWorld => Instance is { } i ? ToWorld * i.InstanceXform : ToWorld;

    public override string ToString() => $"{Path} {Object.ObjectType} '{Object.Attributes.Name}'";
}
