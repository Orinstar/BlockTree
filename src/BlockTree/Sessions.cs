// Copyright (c) 2026 Orinstar. SPDX-License-Identifier: MIT
using System.Text.Json;
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace BlockTree;

/// <summary>What happens to everything outside the level being edited.</summary>
public enum Outside { Lock, Hide }

/// <summary>What moving a block's origin does. See <see cref="Definitions.ChangeOrigin"/>.</summary>
public enum OriginChange
{
    /// <summary>The origin goes to the new point and everything stays where it is on screen.</summary>
    MoveOrigin,
    /// <summary>The placements stay and the objects move: the new point lands where the old origin was.</summary>
    MoveObjects,
}

/// <summary>How a level's contents are made editable.</summary>
public enum OpenMode
{
    /// <summary><see cref="Lazy"/> for blocks with at least <see cref="Sessions.LazyThreshold"/> objects, otherwise <see cref="Copy"/>.</summary>
    Auto,
    /// <summary>Every object is copied out at once. All of Rhino's selection tools work.</summary>
    Copy,
    /// <summary>
    /// The block stays on screen as it is; an object is copied out only when it is picked or asked
    /// for (<see cref="Sessions.Extract"/>, <see cref="Picking"/>). Fast for large blocks. Selection
    /// commands that do not click (SelAll, SelLayer ...) see only objects already picked.
    /// While open, other instances of the same block do not show the picked objects.
    /// </summary>
    Lazy,
}

/// <summary>
/// One open level of an edit session, as callers see it. A block level has a path and a definition;
/// a group level has neither, and its group index.
/// </summary>
public sealed record EditLevel(BlockPath? Path, InstanceDefinition? Definition, int Depth, Outside Outside,
    Transform ContentsToWorld, bool Lazy)
{
    /// <summary>The group being edited, or -1 for a block.</summary>
    public int Group { get; init; } = -1;
    public bool IsGroup => Group >= 0;
    /// <summary>What to call this level: the block's name, or the group's.</summary>
    public string Name { get; init; } = "";
    /// <summary>The placed block that was opened. Empty for a group.</summary>
    public Guid Opened { get; init; }
    /// <summary>Set when saving will put the contents into a new block of this name.</summary>
    public string? UniqueName { get; init; }
    /// <summary>Set when saving will rename the block.</summary>
    public string? NewName { get; init; }
    /// <summary>Set when saving will move the block's origin to this world point.</summary>
    public Point3d? NewOrigin { get; init; }
    /// <summary>What the pending <see cref="NewOrigin"/> does when saved.</summary>
    public OriginChange NewOriginChange { get; init; }
}

/// <summary>What closing a level did.</summary>
public sealed record CloseResult(string Block, bool Saved, int Objects);

/// <summary>
/// Edit sessions: open a block in place at any depth, edit it with ordinary Rhino tools, then save
/// or cancel one level at a time. See DESIGN.md section 6.
///
/// A level opens in one of two ways (<see cref="OpenMode"/>). Copy: temporary copies of what is
/// directly inside the block are put where the block shows them, and the block is hidden. Lazy:
/// the block stays on screen; an object is copied out when picked, and the same object inside the
/// block moves to a hidden layer so it is not drawn twice. Either way, everything else is locked or
/// hidden, and nested blocks stay blocks.
///
/// Saving writes the definition only when something changed, reusing the geometry of objects that
/// were not touched. Every change to the document is written down in it first, so a session cut
/// short (a crash, or a file saved mid-edit) is undone by <see cref="Recover"/>.
///
/// Undo: opening and closing make no undo steps; edits are undoable while their level is open;
/// when the session ends, each block saved gets one undo step.
/// </summary>
public static partial class Sessions
{
    public const string TempKey = "BlockTree.Temp";
    public const string RecordKey = "BlockTree.Session";
    public const string HiddenLayerName = "BlockTree hidden (temporary)";

    /// <summary>Blocks with at least this many objects open lazily in <see cref="OpenMode.Auto"/>.</summary>
    public static int LazyThreshold { get; set; } = 2000;

    internal sealed class Temp
    {
        public Guid Id;
        public uint Serial;
        public bool Modified;
        /// <summary>
        /// The groups the copy was made in. Rhino keeps an object's serial number when only its
        /// groups change, so a change of grouping is found by comparing with these.
        /// </summary>
        public int[] Groups = [];
        /// <summary>
        /// Headless documents only: the copy's attributes as they were made, to compare with. A live
        /// document reports attribute changes as events instead (see AttributesChanged); a headless one
        /// reports nothing.
        /// </summary>
        public string? Sig;
        /// <summary>Lazy levels: the member's own layer while it sits on the hidden layer; -1 if not picked.</summary>
        public int Layer = -1;
        /// <summary>Rhino would not make an editable copy. The member stays in the block as it is.</summary>
        public bool Unavailable;
        /// <summary>Group levels: the member as it was when the group opened, for Cancel and Undo.</summary>
        public ObjectState? Before;
    }

    internal sealed class Level
    {
        public required BlockPath? Path;
        public required Guid DefinitionId;
        /// <summary>The group index for a group level; -1 for a block level.</summary>
        public int Group = -1;
        public Guid GroupId;
        public string? GroupName;
        public bool IsGroup => Group >= 0;
        public string? UniqueName;
        /// <summary>Levels above that this level's make unique marked for a copy, so that cancelling it can clear the marks.</summary>
        public List<Level> MarkedAbove = new();
        public string? NewName;
        public Point3d? NewOrigin;
        public OriginChange NewOriginChange;
        /// <summary>Objects moved in from outside: the hidden original and its editable copy.</summary>
        public List<(Guid Original, Guid Copy, bool WasOutside)> Adopted = new();
        /// <summary>Block levels: copies put outside for objects moved out of the level.</summary>
        public List<Guid> ReleasedCopies = new();
        /// <summary>Group levels: members moved out of the group.</summary>
        public List<Temp> ReleasedMembers = new();
        public required Transform ToWorld;
        public required Transform FromWorld;
        public required Outside Outside;
        public required Guid Opened;
        public required bool Lazy;
        public List<Guid> Changed = new();
        public List<Temp> Temps = new();
        public uint Baseline;
        public uint UndoStart;
        public int Depth;
        public BoundingBox[]? Boxes;
        /// <summary>Lazy levels: temporary object id to position, for change events.</summary>
        public Dictionary<Guid, int> Positions = new();
        /// <summary>Lazy levels: picked copies changed since the last idle, whose originals still show.</summary>
        public HashSet<int> ToHide = new();
        /// <summary>Every object in the document when the level opened. Only objects made later can go into the block.</summary>
        public HashSet<Guid> Existing = new();
        /// <summary>What was already hidden or locked when the level opened, and which of the two.</summary>
        public Dictionary<Guid, ObjectMode> WasHeld = new();
        /// <summary>Serial numbers of the copies in the levels above, to notice changes made to them from here.</summary>
        public Dictionary<Guid, uint> Above = new();
    }

    private sealed class State
    {
        public Guid Id = Guid.NewGuid();
        public List<Level> Levels = new();
        /// <summary>What puts back each block or group saved this session; see Sessions.Undo.cs.</summary>
        public List<UndoStep> Steps = new();
        public uint ClearFrom = uint.MaxValue;
        /// <summary>True while BlockTree itself changes the document, so its own changes are not taken as edits.</summary>
        public bool Busy;
        /// <summary>Above zero while the outside is revealed on purpose (<see cref="RevealOutside"/>).</summary>
        public int Revealed;
        /// <summary>
        /// Objects made, replaced, brought back, shown or unlocked since the outside was last
        /// checked; the only ones <see cref="HoldOutside"/> has to look at.
        /// </summary>
        public HashSet<Guid> Loose = new();
        /// <summary>The undo record that opened the session; undoing it leaves the session.</summary>
        public uint Barrier = uint.MaxValue;
        /// <summary>Blocks made this session by saving a level as unique; see <see cref="SweepCreated"/>.</summary>
        public List<Guid> Created = new();
    }

    /// <summary>
    /// After a cancel: deletes the blocks this session made for a unique save that nothing uses any more
    /// (the placement that pointed at one was a temporary copy that is gone). Blocks something still
    /// uses, in the model or inside another block, stay.
    /// </summary>
    private static void SweepCreated(RhinoDoc doc, State state)
    {
        foreach (var id in state.Created.ToList())
        {
            if (doc.InstanceDefinitions.FindId(id) is not { IsDeleted: false } d) { state.Created.Remove(id); continue; }
            bool used = d.GetReferences(0).Any(r => !r.IsDeleted)
                        || (d.GetContainers() ?? []).Any(c => !c.IsDeleted && c.Id != id);
            if (used) continue;
            if (doc.InstanceDefinitions.Delete(d.Index, false, true)) state.Created.Remove(id);
        }
    }

    private sealed record LevelRecord(Guid Opened, List<Guid> Changed, List<Guid> Temps, Outside Outside,
        Guid Definition = default, bool Lazy = false, Dictionary<int, int>? Layers = null,
        Guid Group = default, List<Guid>? Remove = null, List<Guid>? Reveal = null, string? GroupName = null);
    private sealed record SessionRecord(Guid Id, List<LevelRecord> Levels);

    private static readonly Dictionary<uint, State> States = new();
    private static readonly List<(RhinoDoc Doc, State State)> PendingUndo = new();
    private static bool _attached;

    // ------------------------------------------------------------------ queries

    public static bool IsOpen(RhinoDoc doc) => States.ContainsKey(doc.RuntimeSerialNumber);

    /// <summary>True when any document has a session open. Cheap: for handlers that must do nothing otherwise.</summary>
    public static bool AnyOpen => States.Count > 0;

    /// <summary>True when another tool (another copy of BlockTree) has a session open in this document.</summary>
    public static bool IsOpenElsewhere(RhinoDoc doc)
    {
        if (IsOpen(doc)) return false;
        var text = doc.Strings.GetValue(RecordKey);
        if (string.IsNullOrEmpty(text)) return false;
        // A record no copy of BlockTree is keeping alive was left by a session that was cut short.
        try { return JsonSerializer.Deserialize<SessionRecord>(text) is { } r && Shared.LiveSessions.ContainsKey(Shared.Key(doc, r.Id)); }
        catch (JsonException) { return false; }
    }

    public static IReadOnlyList<EditLevel> Levels(RhinoDoc doc)
        => States.TryGetValue(doc.RuntimeSerialNumber, out var s)
            ? s.Levels.Select(l => Describe(doc, l)).ToList()
            : [];

    public static EditLevel? Current(RhinoDoc doc) => Levels(doc).LastOrDefault();

    /// <summary>
    /// True for a temporary copy made by a session open now. A copied or pasted object can carry the
    /// mark after its session ended; it is then an ordinary object.
    /// </summary>
    public static bool IsTemporary(RhinoObject obj)
        => obj.Attributes.GetUserString(TempKey) is { Length: > 0 } tag
           && obj.Document is { } doc
           && States.TryGetValue(doc.RuntimeSerialNumber, out var state)
           && tag.StartsWith(state.Id.ToString("N") + "|", StringComparison.Ordinal);

    /// <summary>The block left on screen by the current lazy level, or <see cref="Guid.Empty"/>.</summary>
    public static Guid LazyBlock(RhinoDoc doc)
        => States.TryGetValue(doc.RuntimeSerialNumber, out var s) && s.Levels[^1].Lazy ? s.Levels[^1].Opened : Guid.Empty;

    private static EditLevel Describe(RhinoDoc doc, Level l)
    {
        var definition = l.IsGroup ? null : doc.InstanceDefinitions.FindId(l.DefinitionId);
        return new(l.Path, definition, l.Depth, l.Outside, l.ToWorld, l.Lazy)
        {
            Group = l.Group,
            Name = l.IsGroup ? GroupName(doc, l.Group) : definition?.Name ?? "",
            Opened = l.Opened,
            UniqueName = l.UniqueName,
            NewName = l.NewName,
            NewOrigin = l.NewOrigin,
            NewOriginChange = l.NewOriginChange,
        };
    }

    /// <summary>
    /// The editable objects of the current level (in a lazy level, those picked so far), not
    /// counting objects drawn since it opened. Empty with nothing open.
    /// </summary>
    public static IReadOnlyList<Guid> CurrentObjects(RhinoDoc doc)
        => States.TryGetValue(doc.RuntimeSerialNumber, out var s)
            ? s.Levels[^1].Temps.Select(t => t.Id).Concat(s.Levels[^1].Adopted.Select(a => a.Copy))
                .Where(id => id != Guid.Empty).ToList()
            : [];

    // ------------------------------------------------------------------ open

    /// <summary>
    /// Opens the block at <paramref name="path"/>, opening each level above it that is not open yet.
    /// With a session open, the path must lead on from the current level.
    /// </summary>
    public static EditLevel Open(RhinoDoc doc, BlockPath path, Outside outside = Outside.Lock,
        bool ignoreClaims = false, OpenMode mode = OpenMode.Auto)
    {
        var state = States.GetValueOrDefault(doc.RuntimeSerialNumber);
        int done = 0;
        if (state is not null)
        {
            if (state.Levels[^1].IsGroup || state.Levels[^1].Path is not { } current)
                throw new BlockTreeException("A group is open. Close it before opening a block by its path.");
            if (path.Root != current.Root || path.Depth <= current.Depth
                || !path.Steps.Take(current.Depth).SequenceEqual(current.Steps))
                throw new BlockTreeException("That block is not inside the one being edited. Close this one first.");
            done = current.Depth + 1;
        }

        // Check the whole path before changing anything.
        var tree = new Tree(doc);
        for (var node = tree.Resolve(path); node is not null; node = node.Parent)
        {
            if (node.Instance is not { } instance)
                throw new BlockTreeException($"{node.Path} is not a block.");
            Definitions.RequireEditable(instance.InstanceDefinition);
            if (!ignoreClaims && Claims.Find(instance) is { } claim) throw new BlockClaimedException(claim);
        }

        EditLevel? opened = null;
        for (int depth = done; depth <= path.Depth; depth++)
        {
            Guid objectId = depth == 0 ? path.Root : TempAt(doc, States[doc.RuntimeSerialNumber], path.Steps[depth - 1]);
            opened = OpenObject(doc, objectId, outside, ignoreClaims: true, mode);
        }
        return opened!;
    }

    /// <summary>
    /// Opens a block the user picked: a top-level instance when no session is open, otherwise a
    /// block among the objects of the current level.
    /// </summary>
    public static EditLevel OpenObject(RhinoDoc doc, Guid objectId, Outside? outside = null,
        bool ignoreClaims = false, OpenMode mode = OpenMode.Auto)
    {
        // A session left in the file by a crash, found when the plugin loaded after the file opened.
        if (!IsOpen(doc)) Recover(doc);
        if (IsOpenElsewhere(doc))
            throw new BlockTreeException("Another tool is editing a block in this document. Close it there first.");
        var state = States.GetValueOrDefault(doc.RuntimeSerialNumber);
        var parent = state?.Levels[^1];

        if (doc.Objects.FindId(objectId) is not InstanceObject instance)
            throw new BlockTreeException("Only a block can be opened.");
        // The path runs through the blocks open above; group levels do not add a step.
        var above = state?.Levels.LastOrDefault(l => !l.IsGroup);
        if (parent is null)
        {
            if (instance.Attributes.Mode == ObjectMode.InstanceDefinitionObject || IsTemporary(instance))
                throw new BlockTreeException("Pick a block in the model.");
        }
        else if (!parent.Temps.Any(t => t.Id == objectId))
            throw new BlockTreeException("Pick a block inside the one being edited. Save this one first to add new blocks.");
        BlockPath path;
        if (above is null) path = new BlockPath(objectId);
        else
        {
            int position = above.Temps.FindIndex(t => t.Id == objectId);
            if (position < 0) throw new BlockTreeException("That block is not part of the block being edited.");
            path = above.Path!.Child(position);
        }

        var definition = instance.InstanceDefinition;
        Definitions.RequireEditable(definition);
        if (!ignoreClaims && Claims.Find(instance) is { } claim) throw new BlockClaimedException(claim);
        var toWorld = instance.InstanceXform;
        if (!toWorld.TryGetInverse(out var fromWorld))
            throw new BlockTreeException("This block is flattened to zero thickness, so it cannot be edited in place.");

        // Groups Rhino lost are made again before anything is read, so the level shows them. This
        // repairs the block rather than editing it: it makes no undo step and Cancel keeps it.
        using (NoUndo(doc))
        using (Diagnostics.Time("open: rebuild lost groups"))
            if (Definitions.RebuildLostGroups(doc, definition) > 0)
                definition = doc.InstanceDefinitions.FindId(definition.Id);

        int count = definition.ObjectCount;
        bool lazy = mode == OpenMode.Lazy || (mode == OpenMode.Auto && count >= LazyThreshold);
        // A lazy level reads nothing now; objects are read one by one as they are picked.
        IReadOnlyList<DefinitionItem>? items;
        using (Diagnostics.Time("open: read block contents")) items = lazy ? null : Definitions.Read(doc, definition);

        bool first = state is null;
        state ??= new State();
        if (first) using (Diagnostics.Time("open: undo barrier")) AddBarrier(doc, state, definition.Name);
        var level = new Level
        {
            Path = path,
            DefinitionId = definition.Id,
            ToWorld = toWorld,
            FromWorld = fromWorld,
            Outside = outside ?? parent?.Outside ?? Outside.Lock,
            Opened = objectId,
            Lazy = lazy,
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
            OpeningInside(doc, state, parent, [objectId]);

            List<Guid> visible;
            using (Diagnostics.Time("open: scan model"))
            {
                var everything = Everything(doc);
                level.Existing = everything.Select(o => o.Id).ToHashSet();
                NoteHeld(level, everything);
                visible = everything.Where(o => o.IsNormal && o.Id != objectId).Select(o => o.Id).ToList();
            }
            state.Levels.Add(level);
            level.Changed = visible;
            using (Diagnostics.Time("open: record")) Save(doc, state); // written down before anything changes

            using (Diagnostics.Time("open: lock or hide outside"))
                ApplyOutside(doc, level);

            for (int i = 0; i < count; i++) level.Temps.Add(new Temp());
            // Lazy: nothing is copied; the block stays on screen and objects are copied out when picked.
            if (!lazy) AddTemps(doc, state, level, items!, Enumerable.Range(0, count).ToList());
            level.Baseline = RhinoObject.NextRuntimeSerialNumber;
            using (Diagnostics.Time("open: note levels above")) NoteAbove(doc, state, level);
            using (Diagnostics.Time("open: record")) Save(doc, state);
        }
        catch (Exception e) when (state.Levels.Contains(level))
        {
            // A level left half open would save as if its missing objects had been deleted.
            Close(doc, save: false);
            throw new BlockTreeException($"Block '{definition.Name}' could not be opened: {e.Message}");
        }
        using (Diagnostics.Time("open: redraw")) doc.Views.Redraw();
        return Describe(doc, level);
    }

    private static List<RhinoObject> Everything(RhinoDoc doc)
        => doc.Objects.GetObjectList(new ObjectEnumeratorSettings
        {
            NormalObjects = true, LockedObjects = true, HiddenObjects = true, IncludeLights = true,
        }).ToList();

    /// <summary>Notes the parent's unsaved changes before locking changes their serial numbers.</summary>
    private static void RememberParentEdits(RhinoDoc doc, Level? parent)
    {
        if (parent is null) return;
        foreach (var t in parent.Temps)
            if (t.Id != Guid.Empty && doc.Objects.FindId(t.Id) is { } o && o.RuntimeSerialNumber != t.Serial)
                t.Modified = true;
    }

    /// <summary>
    /// Locks or hides everything outside a level, and the opened block itself: hidden when its
    /// objects were copied out; locked in a lazy level, where it stays on screen, so that Rhino
    /// never offers it for selection beside a copy lying on top of it.
    /// </summary>
    private static void ApplyOutside(RhinoDoc doc, Level level)
    {
        foreach (var id in level.Changed)
            if (level.Outside == Outside.Lock) doc.Objects.Lock(id, true);
            else doc.Objects.Hide(id, true);
        if (level.Opened == Guid.Empty) return;
        if (level.Lazy) doc.Objects.Lock(level.Opened, true);
        else doc.Objects.Hide(level.Opened, true);
    }

    /// <summary>
    /// Readies a lazy level for a level opening inside it: its block stops showing the originals of
    /// the objects about to be edited, and is released, to be locked or hidden like everything else
    /// outside the new level.
    /// </summary>
    private static void OpeningInside(RhinoDoc doc, State state, Level? parent, IEnumerable<Guid> editing)
    {
        if (parent is not { Lazy: true }) return;
        var positions = new List<int>();
        foreach (var id in editing)
            if (parent.Positions.TryGetValue(id, out int p) && parent.Temps[p].Layer < 0) positions.Add(p);
        HideOriginals(doc, state, parent, positions);
        doc.Objects.Unlock(parent.Opened, true);
    }

    /// <summary>
    /// Objects added (or copied) since the level opened. Only visible, unlocked ones go in. Objects
    /// that existed before the level opened never do, even if the user unlocked and changed them
    /// (Unlock, Show), which also gives them new serial numbers.
    /// </summary>
    private static List<RhinoObject> NewObjects(RhinoDoc doc, Level level)
    {
        var temps = new HashSet<Guid>(level.Temps.Select(t => t.Id));
        var found = new List<RhinoObject>();
        var seen = new HashSet<Guid>();
        // AllObjectsSince(n) returns serial numbers above n, and Baseline is the first new one.
        foreach (var obj in doc.Objects.AllObjectsSince(level.Baseline - 1))
        {
            if (temps.Contains(obj.Id) || obj.IsDeleted || !obj.IsNormal) continue;
            if (obj.Attributes.Mode == ObjectMode.InstanceDefinitionObject) continue;
            // What is drawn on a layout, or belongs to a reference file, is not part of the block.
            if (obj.IsReference || obj.Attributes.Space == ActiveSpace.PageSpace) continue;
            if (level.Existing.Contains(obj.Id) || !seen.Add(obj.Id)) continue;
            found.Add(obj);
        }
        return found;
    }

    /// <summary>
    /// Copies the given positions out as temporary objects, on all cores, then adds them.
    /// <paramref name="items"/> needs entries only at those positions.
    /// </summary>
    private static void AddTemps(RhinoDoc doc, State state, Level level, IReadOnlyList<DefinitionItem?> items, IReadOnlyList<int> positions)
    {
        var plain = positions.Where(p => items[p]!.Geometry is not InstanceReferenceGeometry).ToList();
        GeometryBase[] copies;
        using (Diagnostics.Time("open: copy and place geometry"))
            copies = Geometry.DuplicateAll(plain.Select(p => items[p]!.Geometry).ToList(), level.ToWorld);
        var copyOf = plain.Select((p, i) => (p, i)).ToDictionary(x => x.p, x => copies[x.i]);

        using var adding = Diagnostics.Time("open: add temporary objects");
        int unavailable = 0;
        foreach (int p in positions)
        {
            var a = items[p]!.Attributes.Duplicate();
            a.Mode = ObjectMode.Normal;
            if (level.Temps[p].Layer >= 0) a.LayerIndex = level.Temps[p].Layer;
            a.SetUserString(TempKey, $"{state.Id:N}|{level.Depth}|{p}");
            Guid id;
            if (items[p]!.Geometry is InstanceReferenceGeometry reference)
            {
                var placed = doc.InstanceDefinitions.FindId(reference.ParentIdefId);
                id = placed is null ? Guid.Empty
                    : doc.Objects.AddInstanceObject(placed.Index, level.ToWorld * reference.Xform, a);
            }
            else id = doc.Objects.Add(copyOf[p], a);
            level.Temps[p].Id = id;
            // Every level keeps this: a lazy one needs it to hide originals, and any level needs it to
            // know which copy an attribute change was made on (see AttributesChanged).
            if (id != Guid.Empty) level.Positions[id] = p;
            var made = id == Guid.Empty ? null : doc.Objects.FindId(id);
            // The geometry has just been moved into the model's coordinates; so must its texture mappings,
            // or the textures slide off their objects. Done before the serial number is read.
            // (Nothing to do when the block sits at the origin: its space is the model's.)
            if (made is not null && !level.ToWorld.IsIdentity && items[p]!.Mappings is { } mappings)
            {
                foreach (var m in mappings) made.SetTextureMapping(m.Channel, m.Mapping, level.ToWorld * m.ObjectTransform);
                made.CommitChanges();
            }
            level.Temps[p].Serial = made?.RuntimeSerialNumber ?? 0;
            if (made is not null && doc.IsHeadless) level.Temps[p].Sig = AttributeSignature(made.Attributes);
            level.Temps[p].Groups = made is null ? [] : GroupsOf(made);
            if (made is not null) continue;
            level.Temps[p].Unavailable = true;
            unavailable++;
        }
        if (unavailable > 0)
            RhinoApp.WriteLine($"BlockTree: {unavailable} object(s) in the block could not be made editable " +
                               "(Rhino rejects them, for example a faulty mesh). They stay in the block as they are.");
    }

    private static int[] GroupsOf(RhinoObject obj) => (obj.Attributes.GetGroupList() ?? []).Order().ToArray();

    /// <summary>
    /// Lazy levels: copies the objects at these positions out of the block so they can be edited,
    /// and stops the block drawing them. Positions already out are skipped. Returns the editable
    /// objects for all the positions given, in order.
    /// </summary>
    public static IReadOnlyList<Guid> Extract(RhinoDoc doc, IEnumerable<int> positions)
    {
        if (!States.TryGetValue(doc.RuntimeSerialNumber, out var state))
            throw new BlockTreeException("No block is being edited.");
        var level = state.Levels[^1];
        if (level.IsGroup) throw new BlockTreeException("A group is open.");
        var wanted = positions.Distinct().ToList();
        if (wanted.Any(p => p < 0 || p >= level.Temps.Count))
            throw new BlockTreeException("A position is outside the block being edited.");
        if (!level.Lazy) return wanted.Select(p => level.Temps[p].Id).ToList();
        var fresh = wanted.Where(p => !IsPicked(level, p)).ToList();
        if (fresh.Count > 0)
        {
            var definition = doc.InstanceDefinitions.FindId(level.DefinitionId);
            var members = definition.GetObjects();
            // Read only the objects being picked, not the whole block.
            var table = new GroupRecord.Table(doc);
            var items = new DefinitionItem?[members.Length];
            foreach (int p in fresh) items[p] = Definitions.ReadItem(members[p], table);
            // The copies sit exactly on their originals, so the originals stay in the block, untouched,
            // until a copy is changed (see HideChanged). Picking therefore changes nothing Rhino must redraw.
            using (NoUndo(doc))
            using (Quiet(state))
            {
                // The baseline stays where it is, so objects drawn before this pick still go in.
                AddTemps(doc, state, level, items, fresh);
                Save(doc, state);
            }
            // No redraw here: a click redraws anyway, and code that extracts can redraw once at the end.
        }
        return wanted.Select(p => level.Temps[p].Id).ToList();
    }

    /// <summary>Lazy levels: copies everything out, after which the level behaves like a copied one.</summary>
    public static IReadOnlyList<Guid> ExtractAll(RhinoDoc doc)
    {
        var level = States.TryGetValue(doc.RuntimeSerialNumber, out var s) ? s.Levels[^1]
            : throw new BlockTreeException("No block is being edited.");
        return Extract(doc, Enumerable.Range(0, level.Temps.Count));
    }

    /// <summary>World bounding boxes of the current level's objects, by position; for picking.</summary>
    internal static (BoundingBox[] Boxes, Level Level)? CurrentBoxes(RhinoDoc doc)
    {
        if (!States.TryGetValue(doc.RuntimeSerialNumber, out var s) || s.Levels[^1].IsGroup) return null;
        var level = s.Levels[^1];
        if (doc.InstanceDefinitions.FindId(level.DefinitionId) is not { IsDeleted: false } block
            || block.ObjectCount != level.Temps.Count) return null; // changed or deleted from outside
        if (level.Boxes is null)
        {
            var members = doc.InstanceDefinitions.FindId(level.DefinitionId).GetObjects();
            var boxes = new BoundingBox[members.Length];
            Parallel.For(0, members.Length, i => boxes[i] = members[i].Geometry.GetBoundingBox(level.ToWorld));
            level.Boxes = boxes;
        }
        return (level.Boxes, level);
    }

    /// <summary>True when there is nothing left to copy out at this position.</summary>
    internal static bool IsPicked(Level level, int position)
        => level.Temps[position] is var t && (t.Layer >= 0 || t.Id != Guid.Empty || t.Unavailable);

    /// <summary>
    /// Lazy levels: a picked copy was changed, moved or deleted, so its original in the block must
    /// stop showing. Collected and done together at idle time, so a drag costs one display rebuild.
    /// </summary>
    private static void TempChanged(RhinoDoc? doc, Guid id)
    {
        if (doc is null || !States.TryGetValue(doc.RuntimeSerialNumber, out var state) || state.Busy) return;
        // A group can be open inside a lazy block, so look beyond the top level.
        foreach (var level in state.Levels)
        {
            if (!level.Lazy || !level.Positions.TryGetValue(id, out int p) || level.Temps[p].Layer >= 0) continue;
            if (level.ToHide.Add(p))
            {
                RhinoApp.Idle -= HideChanged;
                RhinoApp.Idle += HideChanged;
            }
        }
    }

    private static void HideChanged(object? sender, EventArgs e)
    {
        RhinoApp.Idle -= HideChanged;
        foreach (var serial in States.Keys.ToList())
            if (RhinoDoc.FromRuntimeSerialNumber(serial) is { } doc && Refresh(doc) > 0)
                doc.Views.Redraw();
    }

    /// <summary>
    /// Lazy levels: stops the block drawing the originals of picked copies that have been changed,
    /// moved or deleted. Runs by itself at idle time; call it to have it done now. Returns how many
    /// originals were hidden.
    /// </summary>
    public static int Refresh(RhinoDoc doc)
    {
        if (!States.TryGetValue(doc.RuntimeSerialNumber, out var state)) return 0;
        int total = 0;
        foreach (var level in state.Levels.ToList())
        {
            if (!level.Lazy) continue;
            // Below an open level, serial numbers change through locking alone, so only the
            // objects reported as changed count there.
            bool top = level == state.Levels[^1];
            var reported = level.ToHide.ToHashSet();
            level.ToHide.Clear();
            var changed = new List<int>();
            for (int p = 0; p < level.Temps.Count; p++)
            {
                var t = level.Temps[p];
                if (t.Id == Guid.Empty || t.Layer >= 0) continue;
                var obj = doc.Objects.FindId(t.Id);
                if (obj is null || obj.IsDeleted || t.Modified
                    || (top ? obj.RuntimeSerialNumber != t.Serial : reported.Contains(p)))
                    changed.Add(p);
            }
            HideOriginals(doc, state, level, changed);
            total += changed.Count;
        }
        return total;
    }

    /// <summary>Moves originals to the hidden layer so the block stops drawing them.</summary>
    private static void HideOriginals(RhinoDoc doc, State state, Level level, IReadOnlyList<int> positions)
    {
        if (positions.Count == 0) return;
        var members = doc.InstanceDefinitions.FindId(level.DefinitionId).GetObjects();
        using (NoUndo(doc))
        using (Quiet(state))
        using (Diagnostics.Time("lazy: hide originals in block"))
        {
            int hidden = HiddenLayer(doc);
            foreach (int p in positions) level.Temps[p].Layer = members[p].Attributes.LayerIndex;
            Save(doc, state); // written down before the block changes
            foreach (int p in positions)
            {
                var a = members[p].Attributes.Duplicate();
                a.LayerIndex = hidden;
                Definitions.WriteMember(doc, members[p], a);
            }
        }
    }

    private static IDisposable Quiet(State state) => new Busy(state);

    private sealed class Busy : IDisposable
    {
        private readonly State _state;
        private readonly bool _was;

        public Busy(State state)
        {
            _state = state;
            _was = state.Busy;
            state.Busy = true;
        }

        public void Dispose() => _state.Busy = _was;
    }

    private static int HiddenLayer(RhinoDoc doc)
    {
        int index = doc.Layers.FindByFullPath(HiddenLayerName, -1);
        if (index >= 0)
        {
            if (doc.Layers[index].IsVisible) doc.Layers[index].IsVisible = false;
            return index;
        }
        index = doc.Layers.Add(new Layer { Name = HiddenLayerName, IsVisible = false });
        if (index < 0) throw new BlockTreeException("Rhino could not make the temporary hidden layer.");
        return index;
    }

    private static void RemoveHiddenLayer(RhinoDoc doc)
    {
        int index = doc.Layers.FindByFullPath(HiddenLayerName, -1);
        if (index >= 0) doc.Layers.Delete(index, true);
    }

    private static Guid TempAt(RhinoDoc doc, State state, int position)
    {
        var level = state.Levels.Last(l => !l.IsGroup);
        if (position >= level.Temps.Count)
            throw new BlockTreeException("That block is no longer in the level being edited.");
        if (level.Lazy && level.Temps[position].Id == Guid.Empty) Extract(doc, [position]);
        if (level.Temps[position].Id == Guid.Empty)
            throw new BlockTreeException("That block is no longer in the level being edited.");
        return level.Temps[position].Id;
    }

    // ------------------------------------------------------------------ close

    /// <summary>Saves the current level into its block (only if something changed) and closes it.</summary>
    public static CloseResult Save(RhinoDoc doc) => Close(doc, save: true);

    /// <summary>Discards the current level's changes and closes it. Inner levels already saved stay saved.</summary>
    public static CloseResult Cancel(RhinoDoc doc) => Close(doc, save: false);

    /// <summary>Closes every open level, innermost first.</summary>
    public static IReadOnlyList<CloseResult> CloseAll(RhinoDoc doc, bool save)
    {
        var results = new List<CloseResult>();
        while (IsOpen(doc)) results.Add(Close(doc, save));
        return results;
    }

    private static CloseResult Close(RhinoDoc doc, bool save) => Close(doc, save, out _);

    /// <param name="moved">When the block was rewritten: each old position that was kept, and its new position.</param>
    private static CloseResult Close(RhinoDoc doc, bool save, out Dictionary<int, int>? moved)
    {
        moved = null;
        if (!States.TryGetValue(doc.RuntimeSerialNumber, out var state))
            throw new BlockTreeException("Nothing is being edited.");
        var level = state.Levels[^1];
        // Cancelled, the level takes back the copies it asked of the blocks above.
        if (!save) foreach (var above in level.MarkedAbove) above.UniqueName = null;
        if (level.IsGroup) return CloseGroup(doc, state, level, save);
        if (doc.InstanceDefinitions.FindId(level.DefinitionId) is not { IsDeleted: false } definition)
        {
            if (save)
                throw new BlockTreeException("The block being edited no longer exists. Cancel to leave the edit.");
            return Abandon(doc, state, level);
        }
        var parent = state.Levels.Count > 1 ? state.Levels[^2] : null;
        // Undo steps are only needed when no block above will make its own from its contents.
        bool outermost = state.Levels.Take(state.Levels.Count - 1).All(l => l.IsGroup);

        var absorb = new List<Guid>();
        List<DefinitionItem>? items = null;
        List<int>? kept = null;
        bool changed = false;
        var unique = save ? level.UniqueName : null;
        var name = definition.Name;
        int count = level.Temps.Count;
        if (save)
        {
            using (Diagnostics.Time("save: collect changes"))
                (items, changed, kept) = Collect(doc, state, level, definition, absorb);
            count = items.Count;
            // Refused contents throw here, before anything changes.
            if ((changed || unique is not null) && items.Count == 0)
                throw new BlockTreeException($"Block '{definition.Name}' would be empty. Put something back, or cancel and delete the block itself.");
            if (changed) Definitions.RequireNoRecursion(doc, definition, items);
            // A block that cannot have its origin moved is found out now, with nothing changed yet.
            if (level.NewOrigin is not null && unique is null) Definitions.RequireOriginChangeable(definition);
            foreach (var wanted in new[] { unique, level.NewName })
                if (wanted is not null && doc.InstanceDefinitions.Find(wanted) is { } taken && taken.Id != definition.Id)
                    throw new BlockTreeException($"There is already a block named '{wanted}'.");
        }

        using (NoUndo(doc))
        using (Quiet(state))
        {
            MarkChangedAbove(doc, state, level);
            // Lazy levels: put picked objects back on their own layers inside the block first.
            level.ToHide.Clear();
            if (level.Lazy) RestoreLayers(doc, definition, level);
            var target = definition;
            if (unique is not null)
            {
                // The block itself is left as it was; the edited contents become a block of their own.
                using var timing = Diagnostics.Time("save: make unique");
                var made = Definitions.Add(doc, unique, definition.Description, items!);
                Definitions.CopyUserStrings(definition, made);
                target = doc.InstanceDefinitions[made.Index];
                state.Created.Add(target.Id);
                moved = kept!.Select((old, now) => (old, now)).ToDictionary(x => x.old, x => x.now);
            }
            else if (changed)
            {
                // Kept for an inner block too: the contents of the block above only refer to it.
                if (!Remembered<ContentsOp>(state, definition.Id))
                    using (Diagnostics.Time("save: keep contents for undo"))
                        Remember(state, definition.Id, "Save block " + definition.Name,
                            new ContentsOp(definition.Id, Definitions.Snapshot(doc, definition)));
                using (Diagnostics.Time("save: write block"))
                    Definitions.Write(doc, definition, items!);
                moved = kept!.Select((old, now) => (old, now)).ToDictionary(x => x.old, x => x.now);
            }

            // What undoing the save has to do outside the block: bring back what was moved in, and
            // take away the copies of what was moved out (inside another block, its contents do that).
            var outside = new List<(Guid, ObjectState?)>();
            using (Diagnostics.Time("close: delete temporary objects"))
            {
                foreach (var t in level.Temps) Erase(doc, t.Id);
                foreach (var id in absorb) Erase(doc, id);
                if (!save)
                {
                    // What was drawn or pasted in the level goes with it, as the temporary copies do.
                    foreach (var drawn in NewObjects(doc, level)) Erase(doc, drawn.Id);
                    RemoveAdopted(doc, level);
                }
                else
                {
                    if (outermost)
                        foreach (var id in level.ReleasedCopies)
                            if (doc.Objects.FindId(id) is { IsDeleted: false }) outside.Add((id, null));
                    DropAdoptedOriginals(doc, level, outside);
                }
            }
            if (outside.Count > 0)
                Remember(state, definition.Id, "Save block " + definition.Name, new ObjectsOp(outside));
            using (Diagnostics.Time("close: restore outside"))
                Restore(doc, level);
            if (!save) SweepCreated(doc, state);

            if (unique is not null)
            {
                // From here on the block is written, so nothing throws: the level must finish closing.
                bool pointed = doc.Objects.ReplaceInstanceObject(level.Opened, target.Index);
                if (!pointed)
                    RhinoApp.WriteLine($"BlockTree: the edits are in the new block '{unique}', but Rhino could not " +
                                       "point this placement at it.");
                MarkInParent(parent, level.Opened);
                // Below another block, that block's own contents record the new reference.
                if (outermost && pointed)
                    Remember(state, target.Id, "Make unique " + unique, new PointOp(level.Opened, definition.Id));
                name = unique;
                changed = true;
            }
            if (save && level.NewName is { } renamed)
            {
                var old = target.Name;
                if (doc.InstanceDefinitions.Modify(target.Index, renamed, target.Description, true))
                {
                    Remember(state, target.Id, "Rename block " + old, new NameOp(target.Id, old));
                    name = renamed;
                    changed = true;
                }
                else RhinoApp.WriteLine($"BlockTree: saved, but Rhino could not rename block '{old}'.");
                target = doc.InstanceDefinitions.FindId(target.Id);
            }
            if (save && level.NewOrigin is { } world)
            {
                var origin = world;
                origin.Transform(level.FromWorld);
                if (origin.DistanceTo(Point3d.Origin) > doc.ModelAbsoluteTolerance * 1e-3)
                {
                    // Placements shift to match, including temporary ones in the levels above.
                    var serials = state.Levels.Where(l => l != level).SelectMany(l => l.Temps)
                        .Select(t => (Temp: t, Before: t.Id == Guid.Empty ? 0u : doc.Objects.FindId(t.Id)?.RuntimeSerialNumber ?? 0))
                        .ToList();
                    // Refusals were met before anything changed, so what can still go wrong here has
                    // changed the block, and undoing it is right.
                    var how = level.NewOriginChange;
                    Remember(state, target.Id, "Move origin of " + target.Name,
                        new OriginOp(target.Id, Point3d.Origin - (origin - Point3d.Origin), how));
                    try { Definitions.ChangeOrigin(doc, target, origin, how); }
                    catch (BlockTreeException ex) { RhinoApp.WriteLine("BlockTree: saved, but " + ex.Message); }
                    if (how == OriginChange.MoveOrigin)
                        foreach (var (t, before) in serials)
                            if (t.Id != Guid.Empty && doc.Objects.FindId(t.Id) is { } o && o.RuntimeSerialNumber != before)
                                t.Modified = true;
                    changed = true;
                }
            }

            state.Levels.RemoveAt(state.Levels.Count - 1);
            state.ClearFrom = Math.Min(state.ClearFrom, level.UndoStart);
            FinishClose(doc, state);
        }

        ClearUndo(doc, state);
        using (Diagnostics.Time("close: redraw")) doc.Views.Redraw();
        return new CloseResult(name, changed, count);
    }

    /// <summary>Leaves a level whose block was deleted from outside: puts the document back, saving nothing.</summary>
    private static CloseResult Abandon(RhinoDoc doc, State state, Level level)
    {
        using (NoUndo(doc))
        using (Quiet(state))
        {
            foreach (var t in level.Temps) Erase(doc, t.Id);
            RemoveAdopted(doc, level);
            Restore(doc, level);
            state.Levels.Remove(level);
            state.ClearFrom = Math.Min(state.ClearFrom, level.UndoStart);
            FinishClose(doc, state);
        }
        ClearUndo(doc, state);
        doc.Views.Redraw();
        return new CloseResult("the deleted block", false, 0);
    }

    /// <summary>
    /// Deletes the originals of objects moved into a level that is being saved. Those that came from
    /// outside the edit are added to <paramref name="restore"/>, so that Undo brings them back.
    /// </summary>
    private static void DropAdoptedOriginals(RhinoDoc doc, Level level, List<(Guid, ObjectState?)> restore)
    {
        foreach (var a in level.Adopted)
        {
            if (doc.Objects.FindId(a.Original) is not { IsDeleted: false } original) continue;
            if (!IsTemporary(original))
            {
                var kept = ObjectState.Of(original);
                kept.Attributes.Mode = ObjectMode.Normal;
                kept.Attributes.Visible = true;
                restore.Add((original.Id, kept));
            }
            Erase(doc, original.Id);
        }
    }

    private static void NoteAbove(RhinoDoc doc, State state, Level level)
    {
        level.Above.Clear();
        foreach (var above in state.Levels.TakeWhile(l => l != level))
            foreach (var t in above.Temps)
                if (t.Id != Guid.Empty && doc.Objects.FindId(t.Id) is { } o) level.Above[t.Id] = o.RuntimeSerialNumber;
    }

    /// <summary>
    /// Marks the copies in the levels above that changed since this level opened, other than by
    /// this level taking them in: the user unlocked or showed one and edited it. Their serial
    /// numbers are about to be reset, so without this the change would be lost on save.
    /// </summary>
    private static void MarkChangedAbove(RhinoDoc doc, State state, Level level)
    {
        var own = level.Temps.Select(t => t.Id).Concat(level.Adopted.Select(a => a.Original)).ToHashSet();
        foreach (var above in state.Levels.TakeWhile(l => l != level))
            foreach (var t in above.Temps)
                if (level.Above.TryGetValue(t.Id, out uint serial) && !own.Contains(t.Id)
                    && doc.Objects.FindId(t.Id) is { } o && o.RuntimeSerialNumber != serial)
                    t.Modified = true;
    }

    /// <summary>After a level is taken off: carries on in the level above, or ends the session.</summary>
    private static void FinishClose(RhinoDoc doc, State state)
    {
        if (state.Levels.Count > 0)
        {
            // Restoring changed the parent's serial numbers; edits made there are kept as Modified.
            var parent = state.Levels[^1];
            if (parent.Lazy) doc.Objects.Lock(parent.Opened, true);
            foreach (var t in parent.Temps)
                if (t.Id != Guid.Empty && doc.Objects.FindId(t.Id) is { } o) t.Serial = o.RuntimeSerialNumber;
            Save(doc, state);
        }
        else
        {
            States.Remove(doc.RuntimeSerialNumber);
            Shared.LiveSessions.TryRemove(Shared.Key(doc, state.Id), out _);
            doc.Strings.Delete(RecordKey);
            RemoveHiddenLayer(doc);
            // The session's own opening step goes too (see AddBarrier).
            state.ClearFrom = Math.Min(state.ClearFrom, state.Barrier);
        }
    }

    private static void RestoreLayers(RhinoDoc doc, InstanceDefinition definition, Level level)
    {
        var members = definition.GetObjects();
        using var step = Diagnostics.Time("close: restore layers in block");
        for (int p = 0; p < level.Temps.Count && p < members.Length; p++)
        {
            if (level.Temps[p].Layer < 0) continue;
            var a = members[p].Attributes.Duplicate();
            a.LayerIndex = level.Temps[p].Layer;
            Definitions.WriteMember(doc, members[p], a);
            level.Temps[p].Layer = -1;
        }
    }

    /// <summary>
    /// The level's contents as they should be stored, whether anything changed, and which old
    /// positions were kept, in their new order (added objects follow them).
    /// </summary>
    private static (List<DefinitionItem> Items, bool Changed, List<int> Kept) Collect(RhinoDoc doc, State state, Level level,
        InstanceDefinition definition, List<Guid> absorb)
    {
        var original = Definitions.Read(doc, definition);
        if (original.Count != level.Temps.Count)
            throw new BlockTreeException($"Block '{definition.Name}' was changed outside this edit while it was open " +
                                         "(by Undo or another tool). Cancel this level to keep that change.");
        var items = new List<DefinitionItem>(original.Count);
        var kept = new List<int>(original.Count);
        bool changed = false;
        var temps = new HashSet<Guid>(level.Temps.Where(t => t.Id != Guid.Empty).Select(t => t.Id));

        for (int i = 0; i < original.Count; i++)
        {
            var t = level.Temps[i];
            var item = original[i];
            if (t.Layer >= 0)
            {
                // Picked in a lazy level: the stored copy sits on the hidden layer for now.
                var a = item.Attributes.Duplicate();
                a.LayerIndex = t.Layer;
                item = item with { Attributes = a };
            }
            if (t.Unavailable || (level.Lazy && t.Id == Guid.Empty && t.Layer < 0))
            {
                items.Add(item); // never made editable, or never picked
                kept.Add(i);
                continue;
            }
            var obj = t.Id == Guid.Empty ? null : doc.Objects.FindId(t.Id);
            if (obj is null || obj.IsDeleted) { changed = true; continue; }
            kept.Add(i);
            if (!t.Modified && obj.RuntimeSerialNumber == t.Serial && GroupsOf(obj).SequenceEqual(t.Groups)
                && (t.Sig is null || t.Sig == AttributeSignature(obj.Attributes)))
            {
                items.Add(item);
                continue;
            }
            changed = true;
            items.Add(Stored(obj, level));
        }

        foreach (var obj in NewObjects(doc, level))
        {
            changed = true;
            items.Add(Stored(obj, level));
            absorb.Add(obj.Id);
        }
        return (items, changed, kept);
    }

    // ------------------------------------------------------------------ saving the file mid-edit

    /// <summary>
    /// What happens when the file is saved while blocks are open. True (default): the open levels
    /// are saved into their blocks first, so the file is clean, and are opened again as soon as
    /// the save is done. False: the file is saved with the session in it (temporary copies,
    /// locked and hidden objects); it is put right when opened with BlockTree, but looks wrong
    /// without it. Autosave and Export never close anything; <see cref="Recover"/> covers them.
    /// </summary>
    public static bool SaveBlocksWithFile { get; set; } = true;

    /// <summary>A level to open again after a file save: a group, or a block by its place.</summary>
    private sealed record Reopen(int Group, Guid Opened, int Position, Outside Outside, OpenMode Mode);
    private static readonly Dictionary<uint, List<Reopen>> PendingReopen = new();

    private static bool IsAutosave(string? file)
    {
        if (string.IsNullOrEmpty(file)) return false;
        if (Path.GetFileName(file).Contains("RhinoAutosave", StringComparison.OrdinalIgnoreCase)) return true;
        var folder = Path.GetDirectoryName(Rhino.ApplicationSettings.FileSettings.AutoSaveFile);
        return !string.IsNullOrEmpty(folder)
               && string.Equals(Path.GetFullPath(Path.GetDirectoryName(file) ?? ""), Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase);
    }

    private static void BeforeFileSave(DocumentSaveEventArgs e)
    {
        var doc = e.Document;
        if (doc is null || !SaveBlocksWithFile || e.ExportSelected || IsAutosave(e.FileName)) return;
        if (!States.TryGetValue(doc.RuntimeSerialNumber, out var state)) return;

        // A block below another is found again by its position in that block.
        var levels = new List<Reopen>();
        bool belowBlock = false;
        foreach (var l in state.Levels)
        {
            levels.Add(new Reopen(l.Group, l.Opened, !l.IsGroup && belowBlock ? l.Path!.Steps[^1] : -1,
                l.Outside, l.Lazy ? OpenMode.Lazy : OpenMode.Copy));
            belowBlock |= !l.IsGroup;
        }
        var moved = new Dictionary<int, Dictionary<int, int>?>();
        int closedFrom = levels.Count;
        try
        {
            for (int depth = levels.Count - 1; depth >= 0; depth--)
            {
                Close(doc, save: true, out var m);
                moved[depth] = m;
                closedFrom = depth;
            }
        }
        catch (BlockTreeException ex)
        {
            RhinoApp.WriteLine($"BlockTree: {ex.Message} The file was saved with that edit still open; " +
                               "it is put right when the file is opened with BlockTree.");
        }

        // The levels just closed, each position following any change in the block above it.
        var reopen = new List<Reopen>();
        for (int depth = closedFrom; depth < levels.Count; depth++)
        {
            var level = levels[depth];
            if (level.Position >= 0)
            {
                int above = depth - 1;
                while (above >= 0 && levels[above].Group >= 0) above--;
                if (above >= closedFrom && moved.GetValueOrDefault(above) is { } m && m.TryGetValue(level.Position, out int now))
                    level = level with { Position = now };
            }
            reopen.Add(level);
        }
        if (reopen.Count > 0) PendingReopen[doc.RuntimeSerialNumber] = reopen;
    }

    private static void AfterFileSave(object? sender, EventArgs e)
    {
        RhinoApp.Idle -= AfterFileSave;
        foreach (var (serial, reopen) in PendingReopen.ToList())
        {
            PendingReopen.Remove(serial);
            if (RhinoDoc.FromRuntimeSerialNumber(serial) is not { } doc) continue; // closed after saving
            bool wasModified = doc.Modified;
            try
            {
                foreach (var r in reopen)
                    if (r.Group >= 0) OpenGroup(doc, r.Group, r.Outside);
                    else
                    {
                        var id = r.Position >= 0 ? TempAt(doc, States[serial], r.Position) : r.Opened;
                        OpenObject(doc, id, r.Outside, ignoreClaims: true, r.Mode);
                    }
            }
            catch (BlockTreeException ex)
            {
                RhinoApp.WriteLine($"BlockTree: the edit was saved, but could not be opened again: {ex.Message}");
            }
            doc.Modified = wasModified; // reopening changes nothing the user made
        }
    }

    /// <summary>
    /// What matters about an object's attributes when comparing a copy with itself a moment ago: all the
    /// overrides and settings a user can change, and the user text, but not the temporary tag or the mode
    /// (hidden, locked), which are not stored with the block.
    /// </summary>
    internal static string AttributeSignature(ObjectAttributes a)
    {
        var s = new System.Text.StringBuilder(256);
        s.Append(a.LayerIndex).Append('|').Append(a.Name).Append('|')
            .Append((int)a.ColorSource).Append(':').Append(a.ObjectColor.ToArgb()).Append('|')
            .Append((int)a.PlotColorSource).Append(':').Append(a.PlotColor.ToArgb()).Append('|')
            .Append((int)a.LinetypeSource).Append(':').Append(a.LinetypeIndex).Append('|')
            .Append((int)a.PlotWeightSource).Append(':').Append(a.PlotWeight.ToString("R")).Append('|')
            .Append((int)a.MaterialSource).Append(':').Append(a.MaterialIndex).Append('|')
            .Append((int)a.ObjectDecoration).Append('|').Append(a.DisplayOrder).Append('|')
            .Append(a.CastsShadows).Append(a.ReceivesShadows).Append('|')
            .Append(a.WireDensity).Append('|');
        var strings = a.GetUserStrings();
        foreach (var key in strings.AllKeys.Where(k => k is not null && k != TempKey).Order()!)
            s.Append(key).Append('=').Append(strings[key]).Append(';');
        return s.ToString();
    }

    private static DefinitionItem Stored(RhinoObject obj, Level level)
    {
        var a = obj.Attributes.Duplicate();
        a.DeleteUserString(TempKey);
        a.Mode = ObjectMode.Normal;
        // Texture mappings go back into the block's own coordinates along with the geometry.
        var mappings = a.HasMapping && !level.FromWorld.IsIdentity ? Definitions.MappingsOf(obj) : null;
        mappings = mappings?.Select(m => m with { ObjectTransform = level.FromWorld * m.ObjectTransform }).ToList();
        if (obj is InstanceObject instance)
            return new DefinitionItem(new InstanceReferenceGeometry(instance.InstanceDefinition.Id,
                level.FromWorld * instance.InstanceXform), a) { Mappings = mappings, RemapMappings = mappings is not null };
        return new DefinitionItem(Geometry.Move(obj.Geometry.Duplicate(), level.FromWorld), a)
            { Mappings = mappings, RemapMappings = mappings is not null };
    }

    /// <summary>
    /// Deletes a temporary object whatever state it is in: hidden, locked, or on a layer that is off
    /// or locked. Rhino's delete by id passes over those, which would leave copies in the model.
    /// </summary>
    private static void Erase(RhinoDoc doc, Guid id)
    {
        if (id == Guid.Empty || doc.Objects.FindId(id) is not { IsDeleted: false } obj) return;
        if (!doc.Objects.Delete(obj, true, true))
            RhinoApp.WriteLine($"BlockTree: Rhino would not delete a temporary object ({obj.ObjectType}). " +
                               "It may be left in the model as a duplicate.");
    }

    private static void Restore(RhinoDoc doc, Level level, bool openedToo = true)
    {
        foreach (var id in level.Changed)
            if (level.Outside == Outside.Lock) doc.Objects.Unlock(id, true);
            else doc.Objects.Show(id, true);
        if (!openedToo || level.Opened == Guid.Empty) return;
        if (level.Lazy) doc.Objects.Unlock(level.Opened, true);
        else doc.Objects.Show(level.Opened, true);
    }

    // ------------------------------------------------------------------ record and recovery

    private static void Save(RhinoDoc doc, State state)
    {
        Shared.LiveSessions[Shared.Key(doc, state.Id)] = true;
        doc.Strings.SetString(RecordKey, JsonSerializer.Serialize(new SessionRecord(state.Id,
            state.Levels.Select(l => new LevelRecord(l.Opened, l.Changed,
                l.Temps.Concat(l.ReleasedMembers).Where(t => t.Id != Guid.Empty).Select(t => t.Id).ToList(),
                l.Outside, l.DefinitionId, l.Lazy,
                l.Lazy ? l.Temps.Select((t, p) => (t, p)).Where(x => x.t.Layer >= 0).ToDictionary(x => x.p, x => x.t.Layer) : null,
                l.GroupId,
                l.Adopted.Select(a => a.Copy).Concat(l.ReleasedCopies).ToList(),
                l.Adopted.Select(a => a.Original).ToList(), l.GroupName)).ToList())));
    }

    /// <summary>
    /// Puts a document back as it was before a session that was cut short: removes temporary
    /// copies, puts picked objects back on their layers inside lazy blocks, and restores hidden and
    /// locked objects. Unsaved edits in open levels are lost; levels already saved stay saved.
    /// Returns the number of levels undone; 0 when there was nothing to do.
    /// </summary>
    public static int Recover(RhinoDoc doc)
    {
        if (IsOpen(doc)) return 0;
        var text = doc.Strings.GetValue(RecordKey);
        if (string.IsNullOrEmpty(text)) return 0;
        SessionRecord? record;
        try { record = JsonSerializer.Deserialize<SessionRecord>(text); }
        catch (JsonException) { record = null; }
        // Another copy of BlockTree is editing this document now: nothing was cut short.
        if (record is not null && Shared.LiveSessions.ContainsKey(Shared.Key(doc, record.Id))) return 0;

        using (NoUndo(doc))
        {
            if (record is not null)
            {
                foreach (var level in Enumerable.Reverse(record.Levels))
                {
                    if (level.Group != Guid.Empty)
                    {
                        // The members are the user's own objects: put them back in their group.
                        var found = Enumerable.Range(0, doc.Groups.Count)
                            .Where(i => !doc.Groups.IsDeleted(i) && doc.Groups.FindIndex(i)?.Id == level.Group)
                            .Select(i => (int?)i).FirstOrDefault();
                        // The group had no members while it was open, and Rhino does not save an
                        // empty group, so it may have to be made again.
                        int g = found ?? (string.IsNullOrEmpty(level.GroupName) ? doc.Groups.Add() : doc.Groups.Add(level.GroupName));
                        foreach (var id in level.Temps) doc.Groups.AddToGroup(g, id);
                    }
                    else
                        foreach (var id in level.Temps) Erase(doc, id);
                    foreach (var id in level.Remove ?? []) Erase(doc, id);
                    foreach (var id in level.Reveal ?? []) doc.Objects.Show(id, true);
                    if (level.Layers is { Count: > 0 } layers && doc.InstanceDefinitions.FindId(level.Definition) is { } d)
                    {
                        var members = d.GetObjects();
                        foreach (var (p, layer) in layers)
                            if (p < members.Length)
                            {
                                var a = members[p].Attributes.Duplicate();
                                a.LayerIndex = layer;
                                Definitions.WriteMember(doc, members[p], a);
                            }
                    }
                    foreach (var id in level.Changed)
                        if (level.Outside == Outside.Lock) doc.Objects.Unlock(id, true);
                        else doc.Objects.Show(id, true);
                    if (level.Opened == Guid.Empty) continue;
                    if (level.Lazy) doc.Objects.Unlock(level.Opened, true);
                    doc.Objects.Show(level.Opened, true);
                }
                // Copies of temporary objects the record does not know about.
                var tag = record.Id.ToString("N") + "|";
                var strays = doc.Objects.GetObjectList(new ObjectEnumeratorSettings
                    { NormalObjects = true, LockedObjects = true, HiddenObjects = true })
                    .Where(o => (o.Attributes.GetUserString(TempKey) ?? "").StartsWith(tag)).Select(o => o.Id).ToList();
                foreach (var id in strays) Erase(doc, id);
            }
            doc.Strings.Delete(RecordKey);
            RemoveHiddenLayer(doc);
        }
        doc.Views.Redraw();
        return record?.Levels.Count ?? 0;
    }

    /// <summary>
    /// Watches documents: recovers a session left in a file when it opens, keeps the block of a
    /// lazy level from being selected as a whole, and forgets sessions of closed documents.
    /// Safe to call more than once.
    /// </summary>
    public static void Attach()
    {
        if (_attached) return;
        _attached = true;
        RhinoDoc.BeginOpenDocument += OnBeginOpen;
        RhinoDoc.EndOpenDocument += OnEndOpen;
        RhinoDoc.CloseDocument += OnClose;
        RhinoDoc.BeginSaveDocument += OnBeginSave;
        RhinoDoc.EndSaveDocument += OnEndSave;
        RhinoDoc.AddRhinoObject += OnAdded;
        RhinoDoc.UndeleteRhinoObject += OnAdded;
        RhinoDoc.ReplaceRhinoObject += OnReplaced;
        RhinoDoc.DeleteRhinoObject += OnDeleted;
        RhinoDoc.ModifyObjectAttributes += OnAttributes;
        RhinoDoc.SelectObjects += OnSelected;
        Rhino.Commands.Command.EndCommand += OnEndCommand;
    }

    /// <summary>
    /// Stops watching documents. A copy of BlockTree that is loaded only for a while must call this
    /// before it is unloaded, or it goes on listening beside the copy the plugins use.
    /// </summary>
    public static void Detach()
    {
        if (!_attached) return;
        _attached = false;
        RhinoDoc.BeginOpenDocument -= OnBeginOpen;
        RhinoDoc.EndOpenDocument -= OnEndOpen;
        RhinoDoc.CloseDocument -= OnClose;
        RhinoDoc.BeginSaveDocument -= OnBeginSave;
        RhinoDoc.EndSaveDocument -= OnEndSave;
        RhinoDoc.AddRhinoObject -= OnAdded;
        RhinoDoc.UndeleteRhinoObject -= OnAdded;
        RhinoDoc.ReplaceRhinoObject -= OnReplaced;
        RhinoDoc.DeleteRhinoObject -= OnDeleted;
        RhinoDoc.ModifyObjectAttributes -= OnAttributes;
        RhinoDoc.SelectObjects -= OnSelected;
        Rhino.Commands.Command.EndCommand -= OnEndCommand;
        RhinoApp.Idle -= AfterFileSave;
        RhinoApp.Idle -= HideChanged;
        RhinoApp.Idle -= OnIdle;
        // Nothing here will run again, so the other copies must not go on waiting for it.
        foreach (var (doc, state) in PendingUndo) Shared.PendingUndo.TryRemove(Shared.Key(doc, state.Id), out _);
        PendingUndo.Clear();
        foreach (var (serial, state) in States)
            if (RhinoDoc.FromRuntimeSerialNumber(serial) is { } doc)
                Shared.LiveSessions.TryRemove(Shared.Key(doc, state.Id), out _);
    }

    /// <summary>Documents being imported into while they already hold a session record.</summary>
    private static readonly HashSet<uint> ImportingBesideASession = new();

    private static void OnBeginOpen(object? sender, DocumentOpenEventArgs e)
    {
        // Import and Paste raise these too. A record already there belongs to a live edit, perhaps
        // another tool's, which must not be taken apart.
        if (e.Document is { } d && (e.Merge || e.Reference) && !string.IsNullOrEmpty(d.Strings.GetValue(RecordKey)))
            ImportingBesideASession.Add(d.RuntimeSerialNumber);
    }

    private static void OnEndOpen(object? sender, DocumentOpenEventArgs e)
    {
        if (e.Document is not { } d || ImportingBesideASession.Remove(d.RuntimeSerialNumber)) return;
        Recover(d);
    }

    private static void OnClose(object? sender, DocumentEventArgs e)
    {
        if (e.Document is not { } d) return;
        States.Remove(d.RuntimeSerialNumber);
        Shared.Forget(d);
    }

    private static void OnBeginSave(object? sender, DocumentSaveEventArgs e) => BeforeFileSave(e);

    private static void OnEndSave(object? sender, DocumentSaveEventArgs e)
    {
        if (e.Document is { } d && PendingReopen.ContainsKey(d.RuntimeSerialNumber))
        {
            RhinoApp.Idle -= AfterFileSave;
            RhinoApp.Idle += AfterFileSave;
        }
    }

    // These run for every object Rhino touches, so they do nothing at all while nothing is open.
    private static void OnAdded(object? sender, RhinoObjectEventArgs e)
    {
        if (States.Count > 0) NoteLoose(e.TheObject?.Document, e.ObjectId);
    }

    private static void OnReplaced(object? sender, RhinoReplaceObjectEventArgs e)
    {
        if (States.Count == 0) return;
        NoteLoose(e.Document, e.ObjectId);
        TempChanged(e.Document, e.ObjectId);
    }

    private static void OnDeleted(object? sender, RhinoObjectEventArgs e) => TempChanged(e.TheObject?.Document, e.ObjectId);

    private static void OnAttributes(object? sender, RhinoModifyObjectAttributesEventArgs e)
    {
        if (States.Count == 0) return;
        // Show, Unlock, Isolate and their undo all arrive here, with the object's new mode.
        if (e.NewAttributes.Mode == ObjectMode.Normal) NoteLoose(e.Document, e.RhinoObject.Id);
        TempChanged(e.Document, e.RhinoObject.Id);
        // A change of mode alone (hide, lock, show, unlock) is not an edit of the object.
        if (e.OldAttributes.Mode == e.NewAttributes.Mode) AttributesChanged(e.Document, e.RhinoObject.Id);
    }

    /// <summary>
    /// A copy's attributes were changed (layer, colour, linetype, print width, name, user text and so
    /// on). Rhino gives the object the same serial number when this happens, so serial numbers alone
    /// cannot show it; mark the copy as edited, so that it is stored when the level is saved.
    /// </summary>
    private static void AttributesChanged(RhinoDoc? doc, Guid id)
    {
        if (doc is null || !States.TryGetValue(doc.RuntimeSerialNumber, out var state) || state.Busy) return;
        foreach (var level in state.Levels)
            if (level.Positions.TryGetValue(id, out int p) && p < level.Temps.Count && level.Temps[p].Id == id)
                level.Temps[p].Modified = true;
    }

    private static void OnSelected(object? sender, RhinoObjectSelectionEventArgs e)
    {
        if (e.Document is not { } d) return;
        var lazy = LazyBlock(d);
        if (lazy == Guid.Empty) return;
        foreach (var o in e.RhinoObjects)
            if (o.Id == lazy) d.Objects.Select(o.Id, false);
    }
}
