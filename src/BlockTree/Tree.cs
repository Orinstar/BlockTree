// Copyright (c) 2026 Orinstar. SPDX-License-Identifier: MIT
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace BlockTree;

/// <summary>
/// Reads the nested structure of a document without changing it or copying geometry.
///
/// Each definition's contents are read from Rhino once per Tree, however many instances use it.
/// A Tree is a snapshot: make a new one after definitions change.
/// </summary>
public sealed class Tree
{
    private readonly Dictionary<int, RhinoObject[]> _contents = new();

    public Tree(RhinoDoc doc) => Document = doc ?? throw new ArgumentNullException(nameof(doc));

    public RhinoDoc Document { get; }

    /// <summary>How many definitions have been read so far. For tests and timing.</summary>
    public int DefinitionsRead => _contents.Count;

    /// <summary>The objects inside a definition, in stored order.</summary>
    public IReadOnlyList<RhinoObject> Contents(InstanceDefinition definition)
    {
        if (!_contents.TryGetValue(definition.Index, out var objects))
            _contents[definition.Index] = objects = definition.GetObjects() ?? [];
        return objects;
    }

    /// <summary>The node for a top-level document object.</summary>
    public BlockNode Top(Guid objectId)
    {
        var obj = Document.Objects.FindId(objectId)
                  ?? throw new BlockTreeException($"No object {objectId} in the document.");
        if (obj.Attributes.Mode == ObjectMode.InstanceDefinitionObject)
            throw new BlockTreeException("A path must start at a top-level object, not one inside a definition.");
        return new BlockNode(new BlockPath(objectId), obj, Transform.Identity, null);
    }

    /// <summary>Follows a path to its object. Throws when a step does not exist.</summary>
    public BlockNode Resolve(BlockPath path)
    {
        var node = Top(path.Root);
        foreach (var step in path.Steps)
        {
            if (node.Definition is not { } definition)
                throw new BlockTreeException($"{node.Path} is not a block, so {path} cannot go inside it.");
            var contents = Contents(definition);
            if (step >= contents.Count)
                throw new BlockTreeException(
                    $"Block '{definition.Name}' has {contents.Count} objects; {path} asks for position {step}.");
            node = new BlockNode(node.Path.Child(step), contents[step], node.ContentsToWorld, node);
        }
        return node;
    }

    /// <summary>The objects directly inside a block. Nothing for an object that is not a block.</summary>
    public IEnumerable<BlockNode> Children(BlockNode node)
    {
        if (node.Definition is not { } definition) yield break;
        var contents = Contents(definition);
        var toWorld = node.ContentsToWorld;
        for (int i = 0; i < contents.Count; i++)
            yield return new BlockNode(node.Path.Child(i), contents[i], toWorld, node);
    }

    /// <summary>
    /// Every object from a starting node down, depth first, the start included. Lazy: stop reading
    /// early and nothing further is visited.
    /// </summary>
    public IEnumerable<BlockNode> Walk(BlockNode start, int maxDepth = int.MaxValue)
    {
        var stack = new Stack<BlockNode>();
        stack.Push(start);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            yield return node;
            if (node.Depth - start.Depth >= maxDepth || !node.IsBlock) continue;
            var children = Children(node).ToList();
            for (int i = children.Count - 1; i >= 0; i--)
                stack.Push(children[i]);
        }
    }
}
