// Copyright (c) 2026 Orinstar. SPDX-License-Identifier: MIT
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace BlockTree;

/// <summary>
/// Changes to the open level beyond editing its objects: make it unique, rename it, move its origin
/// (all applied when the level is saved), move objects into or out of it, and switch how the rest
/// of the model is held.
/// </summary>
public static partial class Sessions
{
    private static (State State, Level Level) Top(RhinoDoc doc)
        => States.TryGetValue(doc.RuntimeSerialNumber, out var s)
            ? (s, s.Levels[^1])
            : throw new BlockTreeException("Nothing is being edited.");

    private static (State State, Level Level) TopBlock(RhinoDoc doc)
    {
        var top = Top(doc);
        if (top.Level.IsGroup) throw new BlockTreeException("This works on a block. A group is open.");
        return top;
    }

    // ------------------------------------------------------------------ make unique, rename, origin

    /// <summary>
    /// True when the block at <paramref name="level"/> is also used somewhere other than the place
    /// being edited, including by a block that is placed nowhere, so changes to it show there too.
    /// </summary>
    private static bool UsedElsewhere(RhinoDoc doc, State state, Level level)
        => OtherUses(doc, state, level) > 0
           || (doc.InstanceDefinitions.FindId(level.DefinitionId) is { IsDeleted: false } definition
               && Definitions.IsInUnusedBlock(definition));

    private static int OtherUses(RhinoDoc doc, State state, Level level)
    {
        if (doc.InstanceDefinitions.FindId(level.DefinitionId) is not { IsDeleted: false } definition) return 0;
        // Temporary copies are not places in the model; the block they were copied from still is.
        // One of the places counted is the one being edited.
        return Math.Max(0, Definitions.Occurrences(definition, r => !IsTemporary(r)) - 1);
    }

    /// <summary>How many other places show the block being edited. 0 when it is unique.</summary>
    public static int CurrentOtherUses(RhinoDoc doc)
    {
        var (state, level) = TopBlock(doc);
        return OtherUses(doc, state, level);
    }

    private static bool NameTaken(RhinoDoc doc, State state, string name, Level? except)
        => doc.InstanceDefinitions.Find(name) is not null
           || state.Levels.Any(l => l != except
                && (string.Equals(l.UniqueName, name, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(l.NewName, name, StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// True when saving changes to the block being edited would change something besides this place,
    /// so that making it unique makes a new block. <see cref="CurrentOtherUses"/> can be 0 while
    /// this is true: a block placed nowhere holds it.
    /// </summary>
    public static bool CurrentIsShared(RhinoDoc doc)
    {
        var (state, level) = TopBlock(doc);
        return UsedElsewhere(doc, state, level);
    }

    /// <summary>A free name for a copy of the block being edited, to offer the user.</summary>
    public static string SuggestUniqueName(RhinoDoc doc)
    {
        var (state, level) = TopBlock(doc);
        return level.UniqueName ?? FreeName(doc, state, doc.InstanceDefinitions.FindId(level.DefinitionId).Name, level);
    }

    private static string FreeName(RhinoDoc doc, State state, string from, Level except)
    {
        var stem = Definitions.Stem(from);
        for (int n = 2; ; n++)
        {
            var name = $"{stem}_{n}";
            if (!NameTaken(doc, state, name, except)) return name;
        }
    }

    /// <summary>
    /// When saved, the level goes into a new block called <paramref name="name"/>, used only here;
    /// every other placement keeps the block as it was. Blocks above that are also used elsewhere are
    /// copied too, under automatic names, so only this one occurrence changes.
    /// Returns the names of those further copies.
    /// </summary>
    public static IReadOnlyList<string> MakeCurrentUnique(RhinoDoc doc, string name)
    {
        var (state, level) = TopBlock(doc);
        name = name.Trim();
        if (name.Length == 0) throw new BlockTreeException("A block needs a name.");
        if (name != doc.InstanceDefinitions.FindId(level.DefinitionId).Name) Definitions.RequireValidName(name);
        if (!UsedElsewhere(doc, state, level) && level.UniqueName is null)
        {
            // Nothing else uses it: all that is left to do is the name.
            RenameCurrent(doc, name);
            return [];
        }
        if (NameTaken(doc, state, name, level))
            throw new BlockTreeException($"There is already a block named '{name}'.");
        level.UniqueName = name;
        level.NewName = null;
        var others = new List<string>();
        foreach (var above in state.Levels.TakeWhile(l => l != level).Where(l => !l.IsGroup && l.UniqueName is null))
            if (UsedElsewhere(doc, state, above))
            {
                above.UniqueName = FreeName(doc, state, doc.InstanceDefinitions.FindId(above.DefinitionId).Name, above);
                level.MarkedAbove.Add(above);
                others.Add(above.UniqueName);
            }
        return others;
    }

    /// <summary>When saved, the block being edited gets this name.</summary>
    public static void RenameCurrent(RhinoDoc doc, string name)
    {
        var (state, level) = TopBlock(doc);
        name = name.Trim();
        if (name.Length == 0) throw new BlockTreeException("A block needs a name.");
        var current = doc.InstanceDefinitions.FindId(level.DefinitionId).Name;
        if (name != current) Definitions.RequireValidName(name);
        bool same = string.Equals(name, current, StringComparison.OrdinalIgnoreCase) && level.UniqueName is null;
        if (!same && NameTaken(doc, state, name, level))
            throw new BlockTreeException($"There is already a block named '{name}'.");
        if (level.UniqueName is not null) level.UniqueName = name;
        else level.NewName = name == current ? null : name;
    }

    /// <summary>
    /// When saved, the block's origin moves to this world point. By default nothing appears to move:
    /// every placement of the block is shifted to match. With <see cref="OriginChange.MoveObjects"/>
    /// the placements stay and the objects move instead.
    /// </summary>
    public static void SetCurrentOrigin(RhinoDoc doc, Point3d world, OriginChange change = OriginChange.MoveOrigin)
    {
        var (_, level) = TopBlock(doc);
        level.NewOrigin = world;
        level.NewOriginChange = change;
    }

    // ------------------------------------------------------------------ in and out of the level

    /// <summary>
    /// Unlocks or shows everything outside the level until disposed, so objects there can be picked
    /// for <see cref="Add"/>.
    /// </summary>
    public static IDisposable RevealOutside(RhinoDoc doc)
    {
        var (state, level) = Top(doc);
        using (NoUndo(doc))
        using (Quiet(state))
        {
            MarkChangedAbove(doc, state, level);
            Restore(doc, level, openedToo: false);
        }
        state.Revealed++;
        bool done = false;
        return new Hidden(() =>
        {
            if (done) return;
            done = true;
            state.Revealed--;
            if (!States.TryGetValue(doc.RuntimeSerialNumber, out var s) || !s.Levels.Contains(level)) return;
            using (NoUndo(doc))
            using (Quiet(s))
            {
                ApplyOutside(doc, level);
                NoteAbove(doc, s, level);
            }
            doc.Views.Redraw();
        });
    }

    private sealed class Hidden(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }

    /// <summary>
    /// Moves objects from outside into the level. Call inside <see cref="RevealOutside"/> or with ids
    /// already known. The originals are hidden until the level is saved; cancelling brings them back.
    /// Returns the editable objects now in the level.
    /// </summary>
    public static IReadOnlyList<Guid> Add(RhinoDoc doc, IEnumerable<Guid> objects)
    {
        var (state, level) = Top(doc);
        var found = new List<RhinoObject>();
        var inLevel = level.Temps.Select(t => t.Id).ToHashSet();
        foreach (var id in objects.Distinct())
        {
            var obj = doc.Objects.FindId(id);
            if (obj is null || obj.IsDeleted || id == level.Opened || inLevel.Contains(id)
                || state.Levels.Any(l => l.Opened == id)) continue;
            found.Add(obj);
        }
        // A group is saved into the block it is in, so that block is the one that must not hold itself.
        var holder = level.IsGroup ? state.Levels.LastOrDefault(l => !l.IsGroup) : level;
        if (holder is not null)
        {
            // Check everything before moving anything.
            var definition = doc.InstanceDefinitions.FindId(holder.DefinitionId);
            Definitions.RequireNoRecursion(doc, definition, found.OfType<InstanceObject>().Select(i =>
                new DefinitionItem(new InstanceReferenceGeometry(i.InstanceDefinition.Id, i.InstanceXform), i.Attributes)));
        }

        var made = new List<Guid>();
        using (NoUndo(doc))
        using (Quiet(state))
            foreach (var obj in found)
            {
                var copy = ObjectState.Of(obj);
                var attributes = copy.Attributes;
                attributes.DeleteUserString(TempKey);
                attributes.Mode = ObjectMode.Normal;
                attributes.ObjectId = Guid.Empty;
                var id = obj is InstanceObject instance
                    ? doc.Objects.AddInstanceObject(instance.InstanceDefinition.Index, instance.InstanceXform, attributes)
                    : doc.Objects.Add(obj.Geometry.Duplicate(), attributes);
                if (id == Guid.Empty) throw new BlockTreeException("Rhino could not add an object to the edit.");
                bool wasOutside = level.Changed.Remove(obj.Id);
                doc.Objects.Unlock(obj.Id, true);
                doc.Objects.Show(obj.Id, true);
                doc.Objects.Hide(obj.Id, true);
                level.Adopted.Add((obj.Id, id, wasOutside));
                made.Add(id);
            }
        using (Quiet(state)) Save(doc, state);
        doc.Views.Redraw();
        return made;
    }

    /// <summary>
    /// Moves objects of the level out of it, into the level above (or the model). Cancelling brings
    /// them back. Returns the objects now outside.
    /// </summary>
    public static IReadOnlyList<Guid> Release(RhinoDoc doc, IEnumerable<Guid> objects)
    {
        var (state, level) = Top(doc);
        var wanted = objects.ToHashSet();
        var released = new List<Guid>();
        using (NoUndo(doc))
        using (Quiet(state))
        {
            if (level.IsGroup)
            {
                // The real object leaves the group; it is held outside like everything else.
                foreach (var t in level.Temps.Where(t => wanted.Contains(t.Id)).ToList())
                {
                    if (doc.Objects.FindId(t.Id) is not { IsDeleted: false }) continue;
                    level.Temps.Remove(t);
                    level.ReleasedMembers.Add(t);
                    level.Changed.Add(t.Id);
                    if (level.Outside == Outside.Lock) doc.Objects.Lock(t.Id, true);
                    else doc.Objects.Hide(t.Id, true);
                    released.Add(t.Id);
                }
            }
            else
            {
                var adopted = level.Adopted.ToDictionary(a => a.Copy);
                var ids = level.Temps.Select(t => t.Id).Where(wanted.Contains).ToList();
                ids.AddRange(NewObjects(doc, level).Select(o => o.Id).Where(wanted.Contains));
                foreach (var id in ids)
                {
                    if (doc.Objects.FindId(id) is not { IsDeleted: false } obj) continue;
                    var attributes = obj.Attributes.Duplicate();
                    attributes.DeleteUserString(TempKey);
                    attributes.ObjectId = Guid.Empty;
                    var copy = obj is InstanceObject instance
                        ? doc.Objects.AddInstanceObject(instance.InstanceDefinition.Index, instance.InstanceXform, attributes)
                        : doc.Objects.Add(obj.Geometry.Duplicate(), attributes);
                    if (copy == Guid.Empty) throw new BlockTreeException("Rhino could not move an object out.");
                    level.Existing.Add(copy);
                    level.ReleasedCopies.Add(copy);
                    doc.Objects.Delete(obj, true, true);
                    released.Add(copy);
                }
            }
        }
        if (level.Lazy) Refresh(doc);
        using (Quiet(state)) Save(doc, state);
        doc.Views.Redraw();
        return released;
    }

    /// <summary>Undoes <see cref="Add"/> and, for blocks, <see cref="Release"/> when a level is cancelled.</summary>
    private static void RemoveAdopted(RhinoDoc doc, Level level)
    {
        foreach (var (original, copy, wasOutside) in level.Adopted)
        {
            if (doc.Objects.FindId(copy) is { IsDeleted: false } made) doc.Objects.Delete(made, true, true);
            doc.Objects.Show(original, true);
        }
        foreach (var id in level.ReleasedCopies)
            if (doc.Objects.FindId(id) is { IsDeleted: false } made) doc.Objects.Delete(made, true, true);
    }

    // ------------------------------------------------------------------ lock or hide

    /// <summary>Locks or hides everything outside the current level.</summary>
    public static void SetOutside(RhinoDoc doc, Outside outside)
    {
        var (state, level) = Top(doc);
        if (level.Outside == outside) return;
        using (NoUndo(doc))
        using (Quiet(state))
        {
            MarkChangedAbove(doc, state, level);
            Restore(doc, level, openedToo: false);
            level.Outside = outside;
            Save(doc, state);
            ApplyOutside(doc, level);
            NoteAbove(doc, state, level);
        }
        doc.Views.Redraw();
    }
}
