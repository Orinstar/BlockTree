// Copyright (c) 2026 Orinstar. SPDX-License-Identifier: MIT
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace BlockTree;

/// <summary>
/// Editing a group in place. While a group level is open its members are out of the group, so they
/// can be picked one by one, and everything else is locked or hidden. The members are the real
/// objects: they keep their ids. Saving puts them (and anything drawn meanwhile) in the group;
/// cancelling puts changed members back as they were.
/// </summary>
public static partial class Sessions
{
    /// <summary>
    /// Opens a group: among the top-level objects when no session is open, otherwise among the
    /// objects of the current level. For nested groups, open the outer one first.
    /// </summary>
    public static EditLevel OpenGroup(RhinoDoc doc, int group, Outside? outside = null)
    {
        if (!IsOpen(doc)) Recover(doc);
        if (IsOpenElsewhere(doc))
            throw new BlockTreeException("Another tool is editing a block in this document. Close it there first.");
        if (group < 0 || group >= doc.Groups.Count || doc.Groups.IsDeleted(group))
            throw new BlockTreeException("That group no longer exists.");
        var state = States.GetValueOrDefault(doc.RuntimeSerialNumber);
        var parent = state?.Levels[^1];
        if (parent is not null && parent.Group == group)
            throw new BlockTreeException("That group is already open.");

        // In a lazy level, the whole group has to be copied out before it can be edited.
        if (parent is { Lazy: true })
        {
            var members = doc.InstanceDefinitions.FindId(parent.DefinitionId).GetObjects();
            var table = new GroupRecord.Table(doc);
            Extract(doc, Enumerable.Range(0, members.Length).Where(p =>
                (Definitions.ReadItem(members[p], table).Attributes.GetGroupList() ?? []).Contains(group)).ToList());
        }

        IEnumerable<RhinoObject> scope = parent is null
            ? doc.Objects.FindByGroup(group) ?? []
            : parent.Temps.Select(t => t.Id == Guid.Empty ? null : doc.Objects.FindId(t.Id)).OfType<RhinoObject>();
        var inside = scope.Where(o => !o.IsDeleted && o.IsNormal && o.Attributes.Mode != ObjectMode.InstanceDefinitionObject
                                      && (o.Attributes.GetGroupList() ?? []).Contains(group)).ToList();
        if (inside.Count == 0) throw new BlockTreeException("There is nothing to edit in that group here.");

        bool first = state is null;
        state ??= new State();
        var name = GroupName(doc, group);
        if (first) AddBarrier(doc, state, name);
        var level = new Level
        {
            Group = group,
            GroupId = doc.Groups.FindIndex(group).Id,
            GroupName = doc.Groups.GroupName(group),
            Path = null,
            DefinitionId = Guid.Empty,
            ToWorld = parent?.ToWorld ?? Transform.Identity,
            FromWorld = parent?.FromWorld ?? Transform.Identity,
            Outside = outside ?? parent?.Outside ?? Outside.Lock,
            Opened = Guid.Empty,
            Lazy = false,
            Depth = parent is null ? 0 : parent.Depth + 1,
            UndoStart = doc.NextUndoRecordSerialNumber,
        };

        try
        {
            using var noUndo = NoUndo(doc);
            using var quiet = Quiet(state);
            if (first)
            {
                States[doc.RuntimeSerialNumber] = state;
                Attach();
            }
            RememberParentEdits(doc, parent);
            OpeningInside(doc, state, parent, inside.Select(o => o.Id));

            var everything = Everything(doc);
            level.Existing = everything.Select(o => o.Id).ToHashSet();
            NoteHeld(level, everything);
            var ids = inside.Select(o => o.Id).ToHashSet();
            var visible = everything.Where(o => o.IsNormal && !ids.Contains(o.Id)).Select(o => o.Id).ToList();
            foreach (var o in inside) level.Temps.Add(new Temp { Id = o.Id });
            state.Levels.Add(level);
            level.Changed = visible;
            Save(doc, state); // written down before anything changes

            ApplyOutside(doc, level);
            for (int i = 0; i < level.Temps.Count; i++)
            {
                var t = level.Temps[i];
                ObjectState.RemoveFromGroup(doc, doc.Objects.FindId(t.Id), group);
                var o = doc.Objects.FindId(t.Id);
                // Found again by id when Rhino reports a change of attributes.
                level.Positions[t.Id] = i;
                if (doc.IsHeadless) t.Sig = AttributeSignature(o.Attributes);
                t.Serial = o.RuntimeSerialNumber;
                t.Groups = GroupsOf(o);
                t.Before = ObjectState.Of(o);
            }
            level.Baseline = RhinoObject.NextRuntimeSerialNumber;
            NoteAbove(doc, state, level);
            Save(doc, state);
        }
        catch (Exception e) when (state.Levels.Contains(level))
        {
            // A member not yet taken out of the group has no earlier state to go back to but this.
            foreach (var t in level.Temps.Where(t => t.Before is null))
                if (doc.Objects.FindId(t.Id) is { } o) t.Before = ObjectState.Of(o).InGroup(group);
            Close(doc, save: false);
            throw new BlockTreeException($"The group could not be opened: {e.Message}");
        }
        doc.Views.Redraw();
        return Describe(doc, level);
    }

    private static string GroupName(RhinoDoc doc, int group)
    {
        var name = doc.Groups.GroupName(group);
        return string.IsNullOrEmpty(name) ? "group" : "group " + name;
    }

    private static bool HasChanged(RhinoDoc doc, Temp t, out RhinoObject? obj)
    {
        obj = t.Id == Guid.Empty ? null : doc.Objects.FindId(t.Id);
        if (obj is { IsDeleted: true }) obj = null;
        return obj is null || t.Modified || obj.RuntimeSerialNumber != t.Serial || !GroupsOf(obj).SequenceEqual(t.Groups)
            || (t.Sig is not null && t.Sig != AttributeSignature(obj.Attributes));
    }

    private static CloseResult CloseGroup(RhinoDoc doc, State state, Level level, bool save)
    {
        var parent = state.Levels.Count > 1 ? state.Levels[^2] : null;
        // Undo steps are only needed when no block above will make its own from its contents.
        bool ownUndo = state.Levels.All(l => l.IsGroup);
        var name = GroupName(doc, level.Group);
        bool changed = false;
        int count = 0;

        using (NoUndo(doc))
        using (Quiet(state))
        {
            MarkChangedAbove(doc, state, level);
            var added = NewObjects(doc, level);
            var before = new List<(Guid, ObjectState?)>();
            var members = new List<Guid>();
            foreach (var t in level.Temps)
            {
                bool differs = HasChanged(doc, t, out var obj);
                if (differs && save)
                {
                    changed = true;
                    before.Add((t.Id, t.Before!.InGroup(level.Group)));
                    MarkInParent(parent, t.Id);
                }
                if (differs && !save)
                {
                    var old = t.Id;
                    t.Id = ObjectState.Apply(doc, old, t.Before);
                    // Rhino may have had to give it a new id; the block above follows.
                    if (t.Id != old) Renumber(state, old, t.Id);
                }
                if (save && obj is null) continue;
                members.Add(t.Id);
            }
            foreach (var released in level.ReleasedMembers)
            {
                if (doc.Objects.FindId(released.Id) is not { IsDeleted: false } o) continue;
                if (save)
                {
                    changed = true;
                    before.Add((released.Id, released.Before!.InGroup(level.Group)));
                }
                else
                {
                    var back = released.Id;
                    if (released.Before is not null && HasChanged(doc, released, out _))
                        back = ObjectState.Apply(doc, back, released.Before);
                    members.Add(back);
                }
            }
            if (save)
                foreach (var obj in added)
                {
                    changed = true;
                    before.Add((obj.Id, null));
                    members.Add(obj.Id);
                }
            foreach (var id in members) doc.Groups.AddToGroup(level.Group, id);
            count = members.Count;
            var outside = new List<(Guid, ObjectState?)>();
            if (!save)
            {
                foreach (var drawn in added) Erase(doc, drawn.Id);
                RemoveAdopted(doc, level);
            }
            else DropAdoptedOriginals(doc, level, outside);

            Restore(doc, level);
            if (!save) SweepCreated(doc, state);
            state.Levels.RemoveAt(state.Levels.Count - 1);
            state.ClearFrom = Math.Min(state.ClearFrom, level.UndoStart);

            // An outer group keeps what was saved here, even if it is cancelled later.
            if (save && parent is { IsGroup: true })
            {
                foreach (var t in parent.Temps.ToList())
                    if (level.Temps.Any(m => m.Id == t.Id) && before.Any(b => b.Item1 == t.Id))
                    {
                        if (doc.Objects.FindId(t.Id) is { IsDeleted: false } o)
                        {
                            t.Before = ObjectState.Of(o);
                            t.Modified = false;
                            t.Groups = GroupsOf(o);
                        }
                        else parent.Temps.Remove(t);
                    }
                foreach (var obj in added)
                    if (doc.Objects.FindId(obj.Id) is { IsDeleted: false } o)
                    {
                        parent.Temps.Add(new Temp { Id = o.Id, Serial = o.RuntimeSerialNumber, Before = ObjectState.Of(o), Groups = GroupsOf(o) });
                        parent.Existing.Add(o.Id);
                    }
            }
            var step = (level.GroupId, state.Steps.Count);
            if (changed && ownUndo) Remember(state, step, "Edit " + name, new ObjectsOp(before));
            // Objects from outside the edit come back on undo, whatever the level above records.
            if (outside.Count > 0) Remember(state, step, "Edit " + name, new ObjectsOp(outside));
            FinishClose(doc, state);
        }

        ClearUndo(doc, state);
        doc.Views.Redraw();
        return new CloseResult(name, changed, count);
    }

    private static void Renumber(State state, Guid old, Guid now)
    {
        foreach (var level in state.Levels)
            foreach (var t in level.Temps.Where(t => t.Id == old))
            {
                t.Id = now;
                if (level.Positions.Remove(old, out int p)) level.Positions[now] = p;
            }
    }

    private static void MarkInParent(Level? parent, Guid id)
    {
        if (parent?.Temps.FirstOrDefault(t => t.Id == id) is { } t) t.Modified = true;
    }
}
