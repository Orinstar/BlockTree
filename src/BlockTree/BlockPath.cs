// Copyright (c) 2026 Orinstar. SPDX-License-Identifier: MIT
namespace BlockTree;

/// <summary>
/// Where an object sits in a nested block: a top-level document object, then the position of one
/// object per level inside each definition below it.
///
/// Positions stay valid until the contents of a definition on the path are reordered, added to or
/// removed from. BlockTree's own writes keep the order, so a path stays valid through them.
/// </summary>
public sealed class BlockPath : IEquatable<BlockPath>
{
    private readonly int[] _steps;

    public BlockPath(Guid root, params int[] steps)
    {
        if (root == Guid.Empty) throw new ArgumentException("A path needs a top-level object.", nameof(root));
        if (steps.Any(s => s < 0)) throw new ArgumentException("Positions cannot be negative.", nameof(steps));
        Root = root;
        _steps = steps.ToArray();
    }

    /// <summary>The top-level object in the document.</summary>
    public Guid Root { get; }

    /// <summary>One position per level, outermost first.</summary>
    public IReadOnlyList<int> Steps => _steps;

    /// <summary>0 for the top-level object itself.</summary>
    public int Depth => _steps.Length;

    public BlockPath Child(int position) => new(Root, [.. _steps, position]);

    /// <summary>The path one level up, or null at the top.</summary>
    public BlockPath? Parent => _steps.Length == 0 ? null : new BlockPath(Root, _steps[..^1]);

    public bool Equals(BlockPath? other)
        => other is not null && other.Root == Root && other._steps.AsSpan().SequenceEqual(_steps);

    public override bool Equals(object? obj) => Equals(obj as BlockPath);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Root);
        foreach (var s in _steps) hash.Add(s);
        return hash.ToHashCode();
    }

    public override string ToString()
        => Root.ToString("D")[..8] + (_steps.Length == 0 ? "" : "/" + string.Join("/", _steps));
}
