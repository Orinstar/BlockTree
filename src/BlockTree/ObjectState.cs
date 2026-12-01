// Copyright (c) 2026 Orinstar. SPDX-License-Identifier: MIT
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace BlockTree;

/// <summary>
/// One top-level object as it was at some moment, so it can be put back: its geometry (or the block
/// it places) and its attributes, groups included. Used by group levels, which edit objects in place.
/// </summary>
internal sealed record ObjectState(GeometryBase? Geometry, ObjectAttributes Attributes, Guid Block, Transform Xform)
{
    public static ObjectState Of(RhinoObject obj)
    {
        var attributes = obj.Attributes.Duplicate();
        return obj is InstanceObject instance
            ? new ObjectState(null, attributes, instance.InstanceDefinition.Id, instance.InstanceXform)
            : new ObjectState(obj.Geometry.Duplicate(), attributes, Guid.Empty, Transform.Identity);
    }

    /// <summary>This state with one more group membership.</summary>
    public ObjectState InGroup(int group)
    {
        var attributes = Attributes.Duplicate();
        if (!(attributes.GetGroupList() ?? []).Contains(group)) attributes.AddToGroup(group);
        return this with { Attributes = attributes };
    }

    /// <summary>
    /// Makes the object with <paramref name="id"/> match a state; null removes it. Keeps the id
    /// where Rhino allows it, and returns the id the object has afterwards.
    /// </summary>
    public static Guid Apply(RhinoDoc doc, Guid id, ObjectState? state)
    {
        var current = doc.Objects.FindId(id);
        if (current is { IsDeleted: true }) current = null;
        if (state is null)
        {
            if (current is not null) Remove(doc, current);
            return id;
        }

        var attributes = state.Attributes.Duplicate();
        var groups = attributes.GetGroupList() ?? [];
        attributes.RemoveFromAllGroups();
        var block = state.Block == Guid.Empty ? null : doc.InstanceDefinitions.FindId(state.Block);
        if (state.Block != Guid.Empty && block is null)
            throw new BlockTreeException("A block needed to put an object back no longer exists.");

        // An object that is still there is changed in place; one that cannot be is replaced.
        if (current is not null && (current is InstanceObject) != (block is not null))
        {
            Remove(doc, current);
            current = null;
        }
        if (current is InstanceObject instance && block is not null)
        {
            if (instance.InstanceDefinition.Id != block.Id) doc.Objects.ReplaceInstanceObject(id, block.Index);
            instance = (InstanceObject)doc.Objects.FindId(id);
            if (instance.InstanceXform != state.Xform && instance.InstanceXform.TryGetInverse(out var back))
                doc.Objects.Transform(id, state.Xform * back, true);
        }
        else if (current is not null)
        {
            if (!doc.Objects.Replace(id, state.Geometry!.Duplicate(), true))
            {
                Remove(doc, current);
                current = null;
            }
        }
        if (current is null)
        {
            var fresh = attributes.Duplicate();
            fresh.ObjectId = id;
            id = block is not null
                ? doc.Objects.AddInstanceObject(block.Index, state.Xform, fresh)
                : doc.Objects.Add(state.Geometry!.Duplicate(), fresh);
            if (id == Guid.Empty) throw new BlockTreeException("Rhino could not put an object back.");
        }

        attributes.ObjectId = id;
        doc.Objects.ModifyAttributes(id, attributes, true);
        var made = doc.Objects.FindId(id);
        foreach (var g in made.Attributes.GetGroupList() ?? [])
            if (!groups.Contains(g)) RemoveFromGroup(doc, made, g);
        foreach (int g in groups) doc.Groups.AddToGroup(g, id);
        return id;
    }

    private static void Remove(RhinoDoc doc, RhinoObject obj) => doc.Objects.Delete(obj, true, true);

    public static void RemoveFromGroup(RhinoDoc doc, RhinoObject obj, int group)
    {
        var attributes = obj.Attributes.Duplicate();
        attributes.RemoveFromGroup(group);
        doc.Objects.ModifyAttributes(obj.Id, attributes, true);
    }
}
