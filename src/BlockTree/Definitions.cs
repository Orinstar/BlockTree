// Copyright (c) 2026 Orinstar. SPDX-License-Identifier: MIT
using System.Text.RegularExpressions;
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Render;

namespace BlockTree;

/// <summary>
/// One texture mapping on an object: the channel, the mapping, and the object transform Rhino keeps
/// with it (the move the object has made since the mapping was applied, which keeps the texture on it).
/// </summary>
public sealed record MappingRef(int Channel, TextureMapping Mapping, Transform ObjectTransform);

/// <summary>One object to store in a definition, in definition coordinates.</summary>
/// <remarks>
/// <see cref="Mappings"/> are the object's texture mappings as <see cref="Definitions.Read(RhinoDoc, InstanceDefinition)"/>
/// found them. The attributes already carry them, so writing the item back unchanged keeps them. Only an
/// item made with <see cref="RemapMappings"/> set has them written again after it is stored, with the
/// transforms given here: that is how an object moved out of a placed block into the block's own
/// coordinates keeps its textures where they were.
/// </remarks>
public sealed record DefinitionItem(GeometryBase Geometry, ObjectAttributes Attributes)
{
    public IReadOnlyList<MappingRef>? Mappings { get; init; }
    public bool RemapMappings { get; init; }
}

/// <summary>
/// Reads and writes block definitions. Every write goes through here, so the rules in
/// DESIGN.md section 3 hold: no recursion, definition ids kept, groups kept, and nothing
/// changed when a request is refused.
/// </summary>
public static partial class Definitions
{
    /// <summary>
    /// A definition's contents in stored order. Geometry is the definition's own, not a copy:
    /// pass it back unchanged to reuse it, and duplicate it before changing it.
    /// Attributes are copies and include group membership recorded by BlockTree. Their record holds
    /// only groups that are no longer in the document; keep it, and pass these attributes back.
    /// </summary>
    public static IReadOnlyList<DefinitionItem> Read(RhinoDoc doc, InstanceDefinition definition)
        => Read(doc, definition, new GroupRecord.Table(doc), createMissingGroups: false);

    private static List<DefinitionItem> Read(RhinoDoc doc, InstanceDefinition definition,
        GroupRecord.Table groups, bool createMissingGroups)
    {
        var items = new List<DefinitionItem>();
        foreach (var obj in definition.GetObjects() ?? [])
            items.Add(ReadItem(obj, groups, createMissingGroups));
        return items;
    }

    /// <summary>One object inside a definition, as <see cref="Read(RhinoDoc, InstanceDefinition)"/> returns it.</summary>
    internal static DefinitionItem ReadItem(RhinoObject obj, GroupRecord.Table groups, bool createMissingGroups = false)
    {
        var attributes = obj.Attributes.Duplicate();
        var live = attributes.GetGroupList() ?? [];
        foreach (int g in groups.Read(attributes.GetUserString(GroupRecord.Key), createMissingGroups))
            if (!live.Contains(g)) attributes.AddToGroup(g);
        groups.KeepOnlyMissing(attributes);
        return new DefinitionItem(obj.Geometry, attributes) { Mappings = attributes.HasMapping ? MappingsOf(obj) : null };
    }

    /// <summary>The texture mappings on an object, or null when it has none.</summary>
    internal static List<MappingRef>? MappingsOf(RhinoObject obj)
    {
        var channels = obj.GetTextureChannels();
        if (channels is not { Length: > 0 }) return null;
        var found = new List<MappingRef>(channels.Length);
        foreach (int channel in channels)
            if (obj.GetTextureMapping(channel, out Transform xf) is { } mapping)
                found.Add(new MappingRef(channel, mapping, xf));
        return found.Count > 0 ? found : null;
    }

    /// <summary>Sets the mappings of the items that ask for it on the objects now stored for them.</summary>
    private static void ApplyMappings(InstanceDefinition definition, IReadOnlyList<DefinitionItem> items)
    {
        if (!items.Any(i => i.RemapMappings && i.Mappings is not null)) return;
        var stored = definition.GetObjects();
        if (stored.Length != items.Count)
            throw new BlockTreeException($"Block '{definition.Name}' was stored with a different number of objects.");
        for (int i = 0; i < stored.Length; i++)
        {
            if (!items[i].RemapMappings || items[i].Mappings is not { } maps) continue;
            foreach (var m in maps) stored[i].SetTextureMapping(m.Channel, m.Mapping, m.ObjectTransform);
            stored[i].CommitChanges();
        }
    }

    /// <summary>Replaces a definition's contents. Its id, name and every instance are kept.</summary>
    public static void Write(RhinoDoc doc, InstanceDefinition definition, IReadOnlyList<DefinitionItem> items)
    {
        using var undo = UndoScope.Begin(doc, "Change block " + definition.Name);
        Store(doc, definition, items);
    }

    /// <summary>Write without opening an undo step of its own; for use inside undo handlers.</summary>
    internal static void Store(RhinoDoc doc, InstanceDefinition definition, IReadOnlyList<DefinitionItem> items)
    {
        RequireEditable(definition);
        using (Diagnostics.Time("write: check for recursion")) RequireNoRecursion(doc, definition, items);
        Prepared prepared;
        using (Diagnostics.Time("write: prepare geometry and attributes")) prepared = Prepare(doc, items);
        using (Diagnostics.Time("write: Rhino ModifyGeometry"))
            if (!doc.InstanceDefinitions.ModifyGeometry(definition.Index, prepared.Geometry, prepared.Attributes))
                throw new BlockTreeException($"Rhino could not change block '{definition.Name}'.");
        using (Diagnostics.Time("write: restore groups")) RestoreGroups(doc, doc.InstanceDefinitions[definition.Index], prepared.Groups);
        using (Diagnostics.Time("write: apply mappings")) ApplyMappings(doc.InstanceDefinitions[definition.Index], items);
    }

    /// <summary>A definition's contents with geometry copied, so they outlive a rewrite. Copies run in parallel.</summary>
    internal static List<DefinitionItem> Snapshot(RhinoDoc doc, InstanceDefinition definition)
    {
        var items = Read(doc, definition);
        var copies = Geometry.DuplicateAll(items.Select(i => i.Geometry).ToList(), null);
        return items.Select((item, i) => item with { Geometry = copies[i] }).ToList();
    }

    /// <summary>Makes a new definition. Its name must be free.</summary>
    public static InstanceDefinition Add(RhinoDoc doc, string name, string description,
        IReadOnlyList<DefinitionItem> items)
    {
        if (doc.InstanceDefinitions.Find(name) is not null)
            throw new BlockTreeException($"There is already a block named '{name}'.");
        var prepared = Prepare(doc, items);

        using var undo = UndoScope.Begin(doc, "Add block " + name);
        int index = doc.InstanceDefinitions.Add(name, description, Point3d.Origin,
            prepared.Geometry, prepared.Attributes);
        if (index < 0) throw new BlockTreeException($"Rhino could not create block '{name}'.");
        var created = doc.InstanceDefinitions[index];
        RestoreGroups(doc, created, prepared.Groups);
        ApplyMappings(created, items);
        return created;
    }

    /// <summary>
    /// Copies a definition under a new name (<c>name_2</c>, <c>name_3</c> ...). Nested blocks inside
    /// still point to the same definitions as before.
    /// </summary>
    public static InstanceDefinition Copy(RhinoDoc doc, InstanceDefinition definition)
    {
        RequireEditable(definition);
        return Copy(doc, definition, UnusedName(doc, definition.Name));
    }

    /// <summary>Copies a definition under the given name, which must be free.</summary>
    public static InstanceDefinition Copy(RhinoDoc doc, InstanceDefinition definition, string name)
    {
        RequireEditable(definition);
        var copy = Add(doc, name, definition.Description, Read(doc, definition));
        CopyUserStrings(definition, copy);
        return doc.InstanceDefinitions[copy.Index];
    }

    /// <summary>Gives a block another name, which must be free.</summary>
    public static void Rename(RhinoDoc doc, InstanceDefinition definition, string name)
    {
        RequireEditable(definition);
        if (doc.InstanceDefinitions.Find(name) is { } taken && taken.Id != definition.Id)
            throw new BlockTreeException($"There is already a block named '{name}'.");
        if (name != definition.Name) RequireValidName(name);
        using var undo = UndoScope.Begin(doc, "Rename block " + definition.Name);
        if (!doc.InstanceDefinitions.Modify(definition.Index, name, definition.Description, true))
            throw new BlockTreeException($"Rhino could not rename block '{definition.Name}'.");
    }

    internal static void CopyUserStrings(InstanceDefinition from, InstanceDefinition to)
    {
        var text = from.GetUserStrings();
        foreach (string? key in text.AllKeys)
            if (key is not null) to.SetUserString(key, text[key]);
    }

    /// <summary>The blocks that refer to this one and would have to change when its origin moves.</summary>
    private static List<InstanceDefinition> ContainersOf(InstanceDefinition definition)
    {
        var id = definition.Id;
        return (definition.GetContainers() ?? [])
            .Where(c => !c.IsDeleted && c.Id != id
                        && c.GetObjects().Any(o => o.Geometry is InstanceReferenceGeometry r && r.ParentIdefId == id))
            .ToList();
    }

    /// <summary>
    /// Throws, changing nothing, when the origin of this block cannot be changed: the block or one that
    /// holds it is linked, or otherwise not editable.
    /// </summary>
    public static void RequireOriginChangeable(InstanceDefinition definition)
    {
        RequireEditable(definition);
        foreach (var container in ContainersOf(definition)) RequireEditable(container);
    }

    /// <summary>
    /// Changes where a definition's origin is, to <paramref name="origin"/> given in the definition's own
    /// coordinates. Its contents shift the opposite way in the block, so the block holds the same
    /// thing around a new point. With <see cref="OriginChange.MoveOrigin"/> every placement, in the
    /// model and inside other blocks, shifts to match, so nothing appears to move. With
    /// <see cref="OriginChange.MoveObjects"/> the placements stay and the objects move with the contents
    /// instead: the new point lands where the old origin was. Texture mappings follow their objects.
    /// </summary>
    public static void ChangeOrigin(RhinoDoc doc, InstanceDefinition definition, Point3d origin,
        OriginChange change = OriginChange.MoveOrigin)
    {
        // Check everything that has to change before changing any of it.
        RequireOriginChangeable(definition);
        var move = Transform.Translation(Point3d.Origin - origin);
        var back = Transform.Translation(origin - Point3d.Origin);
        var id = definition.Id;
        int index = definition.Index;
        var containers = change == OriginChange.MoveOrigin ? ContainersOf(definition) : [];

        using var undo = UndoScope.Begin(doc, "Change block origin");
        var items = Read(doc, definition).Select(item =>
        {
            if (item.Geometry is InstanceReferenceGeometry nested)
                return item with { Geometry = new InstanceReferenceGeometry(nested.ParentIdefId, move * nested.Xform) };
            var geometry = item.Geometry.Duplicate();
            geometry.Transform(move);
            // A texture mapping is placed relative to the object, so it moves with it.
            return item with
            {
                Geometry = geometry,
                Mappings = item.Mappings?.Select(m => m with { ObjectTransform = move * m.ObjectTransform }).ToList(),
                RemapMappings = item.Mappings is not null,
            };
        }).ToList();
        Store(doc, definition, items);
        if (change == OriginChange.MoveObjects) return;

        foreach (var container in containers)
        {
            var current = doc.InstanceDefinitions[container.Index];
            Store(doc, current, Read(doc, current).Select(item =>
                item.Geometry is InstanceReferenceGeometry r && r.ParentIdefId == id
                    ? item with { Geometry = new InstanceReferenceGeometry(id, r.Xform * back) }
                    : item).ToList());
        }

        int stuck = 0;
        foreach (var placed in doc.InstanceDefinitions[index].GetReferences(0))
        {
            if (placed.IsDeleted || placed.Attributes.Mode == ObjectMode.InstanceDefinitionObject) continue;
            if (!placed.InstanceXform.TryGetInverse(out var inverse)) continue;
            var world = placed.InstanceXform * back * inverse;
            bool locked = placed.IsLocked, hidden = placed.IsHidden;
            var objectId = placed.Id;
            if (hidden) doc.Objects.Show(objectId, true);
            if (locked) doc.Objects.Unlock(objectId, true);
            if (doc.Objects.Transform(objectId, world, true) == Guid.Empty) stuck++;
            if (locked) doc.Objects.Lock(objectId, true);
            if (hidden) doc.Objects.Hide(objectId, true);
        }
        // The others are moved first, so that as few as possible are out of place.
        if (stuck > 0)
            throw new BlockTreeException($"Rhino could not move {stuck} placement(s) of the block; they now sit differently.");
    }

    /// <summary>
    /// Changes the attributes of one object inside a definition (name, layer, user text, groups)
    /// without rewriting the definition. Much faster than <see cref="Write"/>.
    /// </summary>
    public static void SetAttributes(RhinoDoc doc, RhinoObject definitionObject, ObjectAttributes attributes)
    {
        if (definitionObject.Attributes.Mode != ObjectMode.InstanceDefinitionObject)
            throw new BlockTreeException("SetAttributes is for objects inside a block definition.");
        var copy = attributes.Duplicate();
        copy.Mode = ObjectMode.InstanceDefinitionObject;
        var groups = copy.GetGroupList() ?? [];
        copy.RemoveFromAllGroups();
        new GroupRecord.Table(doc).Record(copy, groups, definitionObject.Attributes.GetGroupList() ?? []);

        var id = definitionObject.Id;
        using var undo = UndoScope.Begin(doc, "Change block object");
        if (!doc.Objects.ModifyAttributes(definitionObject, copy, true))
            throw new BlockTreeException("Rhino could not change the object inside the block.");
        foreach (int g in groups) doc.Groups.AddToGroup(g, id);
    }

    /// <summary>
    /// Puts back group membership that Rhino 8 dropped when the file was opened, re-creating groups
    /// that no longer exist. A group made again also gets back the objects that recorded it in other
    /// blocks, so it comes back as one group. Returns how many objects were changed, in this block
    /// and others; 0 means nothing was written.
    /// </summary>
    public static int RebuildGroups(RhinoDoc doc, InstanceDefinition definition)
    {
        var table = new GroupRecord.Table(doc);
        return Rebuild(doc, definition, table, table.NeedsRebuild);
    }

    /// <summary>
    /// Like <see cref="RebuildGroups"/>, but only for objects recording a group that is no longer in
    /// the document. Membership of groups that still exist is added when objects are read.
    /// </summary>
    internal static int RebuildLostGroups(RhinoDoc doc, InstanceDefinition definition)
    {
        var table = new GroupRecord.Table(doc);
        return Rebuild(doc, definition, table, table.NamesLostGroup);
    }

    private static int Rebuild(RhinoDoc doc, InstanceDefinition definition, GroupRecord.Table table,
        Func<RhinoObject, bool> needed)
    {
        var objects = definition.GetObjects() ?? [];
        var missing = objects.Where(needed).ToList();
        if (missing.Count == 0) return 0;

        using var undo = UndoScope.Begin(doc, "Rebuild groups in " + definition.Name);
        foreach (var obj in missing) Regroup(doc, definition, obj, table);
        return missing.Count + (table.MadeGroups ? RegroupElsewhere(doc, definition, table) : 0);
    }

    /// <summary>
    /// A group just made again may have had members in other blocks too. Their records name it by an
    /// id that will not be found later, so they are brought into the new group now.
    /// </summary>
    private static int RegroupElsewhere(RhinoDoc doc, InstanceDefinition done, GroupRecord.Table table)
    {
        int changed = 0;
        foreach (var definition in doc.InstanceDefinitions.GetList(true))
        {
            if (definition is null || definition.IsDeleted || definition.Id == done.Id
                || definition.UpdateType != InstanceDefinitionUpdateType.Static) continue;
            foreach (var obj in (definition.GetObjects() ?? []).Where(table.NamesMadeGroup).ToList())
            {
                Regroup(doc, definition, obj, table);
                changed++;
            }
        }
        return changed;
    }

    /// <summary>Puts one object inside a block back into every group it records.</summary>
    private static void Regroup(RhinoDoc doc, InstanceDefinition definition, RhinoObject obj, GroupRecord.Table table)
    {
        var record = obj.Attributes.GetUserString(GroupRecord.Key);
        var attributes = obj.Attributes.Duplicate();
        var groups = (attributes.GetGroupList() ?? [])
            .Union(table.Read(record, createMissing: true)).ToArray();
        // Written without groups and added back, as in every definition write (see GroupRecord).
        attributes.RemoveFromAllGroups();
        attributes.SetUserString(GroupRecord.Key, table.Renamed(record));
        var id = obj.Id;
        if (!doc.Objects.ModifyAttributes(obj, attributes, true))
            throw new BlockTreeException($"Rhino could not rebuild the groups in '{definition.Name}'.");
        foreach (int g in groups) doc.Groups.AddToGroup(g, id);
    }

    /// <summary>
    /// True when changing this block for one place would change something else too: it shows in
    /// more than one place in the model, counting each time it appears inside other blocks, even
    /// twice inside one; or a block that is placed nowhere holds it.
    /// </summary>
    public static bool IsShared(InstanceDefinition definition)
        => Occurrences(definition) > 1 || IsInUnusedBlock(definition);

    /// <summary>
    /// True when a block that shows nowhere in the model holds this one, directly or further down.
    /// <see cref="Occurrences"/> does not count it, yet it changes whenever this block does.
    /// </summary>
    public static bool IsInUnusedBlock(InstanceDefinition definition)
    {
        var seen = new HashSet<Guid> { definition.Id };
        var next = new Queue<InstanceDefinition>();
        next.Enqueue(definition);
        while (next.Count > 0)
            foreach (var holder in next.Dequeue().GetContainers() ?? [])
            {
                if (holder.IsDeleted || !seen.Add(holder.Id)) continue;
                if (Occurrences(holder) == 0) return true;
                next.Enqueue(holder);
            }
        return false;
    }

    /// <summary>
    /// How many places in the model show this definition: each top-level placement, and each time it
    /// appears inside another block, once for every place that block shows. Placements inside blocks
    /// that are not placed do not count.
    /// </summary>
    /// <param name="counts">Which top-level placements to count; all of them by default.</param>
    public static int Occurrences(InstanceDefinition definition, Func<InstanceObject, bool>? counts = null)
    {
        var known = new Dictionary<Guid, int>();
        int Count(InstanceDefinition d)
        {
            if (known.TryGetValue(d.Id, out int cached)) return cached;
            // A damaged file can hold a block inside itself; counting it again would never end.
            known[d.Id] = 0;
            int total = (d.GetReferences(0) ?? [])
                .Count(r => !r.IsDeleted && r.Attributes.Mode != ObjectMode.InstanceDefinitionObject
                            && (counts is null || counts(r)));
            foreach (var container in d.GetContainers() ?? [])
            {
                if (container.IsDeleted || container.Id == d.Id) continue;
                int inside = container.GetObjects()
                    .Count(o => o.Geometry is InstanceReferenceGeometry r && r.ParentIdefId == d.Id);
                if (inside > 0) total += inside * Count(container);
            }
            return known[d.Id] = total;
        }
        return Count(definition);
    }

    /// <summary>The first free name of the form <c>name_2</c>, <c>name_3</c> ... A trailing _n is replaced.</summary>
    public static string UnusedName(RhinoDoc doc, string name)
    {
        var match = TrailingNumber().Match(name);
        string stem = match.Success ? match.Groups[1].Value : name;
        for (int n = 2; ; n++)
        {
            string candidate = $"{stem}_{n}";
            if (doc.InstanceDefinitions.Find(candidate) is null) return candidate;
        }
    }

    /// <summary>Refuses items that would put a definition inside itself, directly or further down.</summary>
    public static void RequireNoRecursion(RhinoDoc doc, InstanceDefinition target, IEnumerable<DefinitionItem> items)
    {
        foreach (var item in items)
        {
            if (item.Geometry is not InstanceReferenceGeometry reference) continue;
            var placed = doc.InstanceDefinitions.FindId(reference.ParentIdefId)
                         ?? throw new BlockTreeException("A nested block refers to a definition that does not exist.");
            if (placed.Index == target.Index || placed.UsesDefinition(target.Index) != 0)
                throw new BlockTreeException(
                    $"Block '{placed.Name}' cannot go inside '{target.Name}': it contains '{target.Name}' itself.");
        }
    }

    /// <summary>Refuses a name Rhino would silently not give a block.</summary>
    internal static void RequireValidName(string name)
    {
        if (!ModelComponent.IsValidComponentName(name))
            throw new BlockTreeException($"Rhino does not accept '{name}' as a block name. " +
                                         "Start it with a letter or a number.");
    }

    /// <summary>
    /// Writes one object inside a definition: without its groups, which are then added back, as in
    /// every definition write (see <see cref="GroupRecord"/>).
    /// </summary>
    internal static void WriteMember(RhinoDoc doc, RhinoObject member, ObjectAttributes attributes)
    {
        var groups = attributes.GetGroupList() ?? [];
        attributes.RemoveFromAllGroups();
        var id = member.Id;
        doc.Objects.ModifyAttributes(member, attributes, true);
        foreach (int g in groups) doc.Groups.AddToGroup(g, id);
    }

    internal static void RequireEditable(InstanceDefinition definition)
    {
        if (definition.IsDeleted) throw new BlockTreeException($"Block '{definition.Name}' has been deleted.");
        if (definition.UpdateType != InstanceDefinitionUpdateType.Static)
            throw new BlockTreeException($"Block '{definition.Name}' is linked to another file. Edit it there.");
    }

    private sealed record Prepared(GeometryBase[] Geometry, ObjectAttributes[] Attributes, int[][] Groups);

    /// <summary>Everything is built before the document is touched, so a refusal changes nothing.</summary>
    private static Prepared Prepare(RhinoDoc doc, IReadOnlyList<DefinitionItem> items)
    {
        var table = new GroupRecord.Table(doc);
        var geometry = new GeometryBase[items.Count];
        var attributes = new ObjectAttributes[items.Count];
        var groups = new int[items.Count][];
        for (int i = 0; i < items.Count; i++)
        {
            geometry[i] = items[i].Geometry ?? throw new BlockTreeException("An object to store has no geometry.");
            var a = items[i].Attributes.Duplicate();
            groups[i] = a.GetGroupList() ?? [];
            a.RemoveFromAllGroups();
            table.Record(a, groups[i]);
            attributes[i] = a;
        }
        return new Prepared(geometry, attributes, groups);
    }

    private static void RestoreGroups(RhinoDoc doc, InstanceDefinition definition, int[][] groups)
    {
        if (groups.All(g => g.Length == 0)) return;
        var stored = definition.GetObjects();
        if (stored.Length != groups.Length)
            throw new BlockTreeException($"Block '{definition.Name}' was stored with a different number of objects.");
        for (int i = 0; i < stored.Length; i++)
            foreach (int g in groups[i])
                doc.Groups.AddToGroup(g, stored[i].Id);
    }

    /// <summary>A name without a trailing <c>_n</c>.</summary>
    internal static string Stem(string name)
    {
        var match = TrailingNumber().Match(name);
        return match.Success ? match.Groups[1].Value : name;
    }

    [GeneratedRegex(@"^(.*)_(\d+)$")]
    private static partial Regex TrailingNumber();
}
