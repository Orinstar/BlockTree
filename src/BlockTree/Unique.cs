// Copyright (c) 2026 Orinstar. SPDX-License-Identifier: MIT
using Rhino;
using Rhino.DocObjects;

namespace BlockTree;

/// <summary>
/// Make unique: lets one occurrence of a nested block change without changing the others.
///
/// Editing a definition changes every instance of it; that is the point of blocks. To change just
/// one occurrence, each definition along its path that is used anywhere else is copied, and the
/// path is pointed at the copies. Definitions used only once are left alone.
/// </summary>
public static class Unique
{
    /// <summary>
    /// Gives these placed blocks, which must share one definition, a block of their own called
    /// <paramref name="name"/>. Returns the new block, or null when no other placement uses the
    /// definition; then it is only renamed, if the name differs.
    /// </summary>
    public static InstanceDefinition? MakeUnique(RhinoDoc doc, IReadOnlyList<Guid> instances, string name)
    {
        var placed = instances.Select(id => doc.Objects.FindId(id) as InstanceObject
                                            ?? throw new BlockTreeException("Only blocks can be made unique.")).ToList();
        if (placed.Count == 0) return null;
        var definition = placed[0].InstanceDefinition;
        if (placed.Any(p => p.InstanceDefinition.Id != definition.Id))
            throw new BlockTreeException("Make one kind of block unique at a time.");
        Definitions.RequireEditable(definition);
        if (name != definition.Name) Definitions.RequireValidName(name);
        bool shared = definition.GetReferences(1).Any(r => !instances.Contains(r.Id));

        using var undo = UndoScope.Begin(doc, "Make unique");
        if (!shared)
        {
            if (name != definition.Name) Definitions.Rename(doc, definition, name);
            return null;
        }
        var copy = Definitions.Copy(doc, definition, name);
        foreach (var p in placed)
            if (!doc.Objects.ReplaceInstanceObject(p.Id, copy.Index))
                throw new BlockTreeException($"Rhino could not point the block at '{copy.Name}'.");
        return copy;
    }

    /// <summary>
    /// Makes the block at <paramref name="path"/>, and every block above it, used only by this
    /// occurrence. Returns the copies made, outermost first; none when it was already unique.
    /// The path stays valid.
    /// </summary>
    public static IReadOnlyList<InstanceDefinition> MakeUnique(RhinoDoc doc, BlockPath path)
    {
        // Check the whole path before changing anything.
        var tree = new Tree(doc);
        var target = tree.Resolve(path);
        if (!target.IsBlock) throw new BlockTreeException($"{path} is not a block, so it cannot be made unique.");
        for (var node = target; node is not null; node = node.Parent)
            Definitions.RequireEditable(node.Definition!);

        var created = new List<InstanceDefinition>();
        using var undo = UndoScope.Begin(doc, "Make unique");

        var root = (InstanceObject)doc.Objects.FindId(path.Root);
        var definition = root.InstanceDefinition;
        if (Definitions.IsShared(definition))
        {
            var copy = Definitions.Copy(doc, definition);
            if (!doc.Objects.ReplaceInstanceObject(root.Id, copy.Index))
                throw new BlockTreeException($"Rhino could not point the block at '{copy.Name}'.");
            created.Add(copy);
            definition = copy;
        }

        foreach (int step in path.Steps)
        {
            definition = doc.InstanceDefinitions[definition.Index];
            var child = (InstanceObject)definition.GetObjects()[step];
            var childDefinition = child.InstanceDefinition;
            if (!Definitions.IsShared(childDefinition))
            {
                definition = childDefinition;
                continue;
            }

            var copy = Definitions.Copy(doc, childDefinition);
            var items = Definitions.Read(doc, definition).ToList();
            items[step] = items[step] with
            {
                Geometry = new Rhino.Geometry.InstanceReferenceGeometry(copy.Id, child.InstanceXform),
            };
            Definitions.Write(doc, definition, items);
            created.Add(copy);
            definition = copy;
        }

        return created;
    }
}
