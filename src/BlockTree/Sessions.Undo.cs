// Copyright (c) 2026 Orinstar. SPDX-License-Identifier: MIT
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace BlockTree;

public static partial class Sessions
{
    /// <summary>A change a finished session made, which can reverse itself and say how to reverse that.</summary>
    private interface IUndoOp
    {
        IUndoOp Apply(RhinoDoc doc);
    }

    /// <summary>Swaps a block's contents.</summary>
    private sealed record ContentsOp(Guid Definition, List<DefinitionItem> Items) : IUndoOp
    {
        public IUndoOp Apply(RhinoDoc doc)
        {
            if (doc.InstanceDefinitions.FindId(Definition) is not { } definition) return this;
            var current = Definitions.Snapshot(doc, definition);
            Definitions.Store(doc, definition, Items);
            return new ContentsOp(Definition, current);
        }
    }

    /// <summary>Moves a block's origin; every placement stays where it is.</summary>
    private sealed record OriginOp(Guid Definition, Point3d Origin, OriginChange Change = OriginChange.MoveOrigin) : IUndoOp
    {
        public IUndoOp Apply(RhinoDoc doc)
        {
            if (doc.InstanceDefinitions.FindId(Definition) is { } definition)
            {
                // Undo runs inside Rhino's own undo: a refusal is said, never thrown into it.
                try { Definitions.ChangeOrigin(doc, definition, Origin, Change); }
                catch (BlockTreeException ex) { RhinoApp.WriteLine("BlockTree: " + ex.Message); }
            }
            return new OriginOp(Definition, Point3d.Origin - (Origin - Point3d.Origin), Change);
        }
    }

    private sealed record NameOp(Guid Definition, string Name) : IUndoOp
    {
        public IUndoOp Apply(RhinoDoc doc)
        {
            if (doc.InstanceDefinitions.FindId(Definition) is not { } definition) return this;
            var current = definition.Name;
            doc.InstanceDefinitions.Modify(definition.Index, Name, definition.Description, true);
            return new NameOp(Definition, current);
        }
    }

    /// <summary>Points a placed block at another definition.</summary>
    private sealed record PointOp(Guid Instance, Guid Definition) : IUndoOp
    {
        public IUndoOp Apply(RhinoDoc doc)
        {
            if (doc.Objects.FindId(Instance) is not InstanceObject instance
                || doc.InstanceDefinitions.FindId(Definition) is not { } definition) return this;
            var current = instance.InstanceDefinition.Id;
            doc.Objects.ReplaceInstanceObject(Instance, definition.Index);
            return new PointOp(Instance, current);
        }
    }

    /// <summary>Puts a set of objects into given states; a null state means the object is absent.</summary>
    private sealed record ObjectsOp(List<(Guid Id, ObjectState? State)> Objects) : IUndoOp
    {
        public IUndoOp Apply(RhinoDoc doc)
        {
            var reverse = new List<(Guid, ObjectState?)>(Objects.Count);
            foreach (var (id, state) in Objects)
            {
                var now = doc.Objects.FindId(id) is { IsDeleted: false } o ? ObjectState.Of(o) : null;
                reverse.Add((ObjectState.Apply(doc, id, state), now));
            }
            reverse.Reverse();
            return new ObjectsOp(reverse);
        }
    }

    /// <summary>What one saved level did, kept until the session ends and then made into one undo step.</summary>
    private sealed record UndoStep(object Key, string Label, List<IUndoOp> Ops);

    /// <summary>Adds an operation to the undo step for one block or group, in the order it happened.</summary>
    private static void Remember(State state, object key, string label, IUndoOp op)
    {
        var step = state.Steps.FirstOrDefault(s => s.Key.Equals(key));
        if (step is null) state.Steps.Add(step = new UndoStep(key, label, new List<IUndoOp>()));
        step.Ops.Add(op);
    }

    private static bool Remembered<T>(State state, object key) => state.Steps.Any(s => s.Key.Equals(key) && s.Ops.OfType<T>().Any());

    /// <summary>
    /// Removes the closed level's own undo steps, so a later undo cannot bring back temporary
    /// objects. When the session has ended, gives each saved block or group one undo step. Runs at
    /// once, or as soon as the running command finishes.
    /// </summary>
    private static void ClearUndo(RhinoDoc doc, State state)
    {
        // During Undo or Redo (a session left by undoing past its start) recording is off for the
        // moment; the cleanup still has to happen, once the undo is over.
        bool undoing = doc.UndoActive || doc.RedoActive;
        if (!doc.UndoRecordingEnabled && !undoing) return;
        if (doc.UndoRecordingIsActive || undoing)
        {
            if (!PendingUndo.Any(p => p.State == state)) PendingUndo.Add((doc, state));
            Shared.PendingUndo[Shared.Key(doc, state.Id)] = true;
            RhinoApp.Idle -= OnIdle;
            RhinoApp.Idle += OnIdle;
            return;
        }
        RunUndo(doc, state);
    }

    /// <summary>
    /// True between a session closing and its undo steps being made, which happens at Rhino's next
    /// idle time. Do not delete block definitions while this is true: an undo step may need them.
    /// Covers sessions of every copy of BlockTree in this Rhino.
    /// </summary>
    public static bool UndoPending(RhinoDoc doc) => Shared.Any(Shared.PendingUndo, doc);

    private static void OnIdle(object? sender, EventArgs e)
    {
        RhinoApp.Idle -= OnIdle;
        var pending = PendingUndo.ToList();
        PendingUndo.Clear();
        foreach (var (doc, state) in pending)
        {
            Shared.PendingUndo.TryRemove(Shared.Key(doc, state.Id), out _);
            if (RhinoDoc.FromRuntimeSerialNumber(doc.RuntimeSerialNumber) is null) continue;
            if (doc.UndoRecordingIsActive || doc.UndoActive || doc.RedoActive) ClearUndo(doc, state); // not yet; try at the next idle
            else RunUndo(doc, state);
        }
    }

    private static void RunUndo(RhinoDoc doc, State state)
    {
        using var timing = Diagnostics.Time("undo: clear session steps and add save steps");
        if (state.ClearFrom != uint.MaxValue)
        {
            doc.ClearUndoRecords(state.ClearFrom, true);
            // Redo steps from inside a closed level act on temporary objects that are gone; redoing
            // one would bring a copy back into the model. ClearUndoRecords leaves the redo list alone.
            doc.ClearRedoRecords();
            state.ClearFrom = uint.MaxValue;
        }
        if (state.Levels.Count > 0 || States.ContainsValue(state)) return;

        // Session over: one undo step per saved block or group, holding what puts it back. Nothing
        // is rewritten now: the cost is paid only if the user actually undoes.
        foreach (var step in state.Steps)
        {
            uint record = doc.BeginUndoRecord(step.Label);
            try { doc.AddCustomUndoEvent(step.Label, Reverse, step.Ops); }
            finally { doc.EndUndoRecord(record); }
        }
        state.Steps.Clear();
    }

    /// <summary>
    /// An undo step at the start of a session. Undoing back past it (all edits made inside are
    /// undone by then) leaves the session, discarding what is still open. A session that ends
    /// normally removes the step, so it never becomes an undo step that does nothing.
    /// </summary>
    private static void AddBarrier(RhinoDoc doc, State state, string name)
    {
        if (!doc.UndoRecordingEnabled) return;
        string label = "Edit " + name;
        if (doc.UndoRecordingIsActive)
        {
            state.Barrier = doc.CurrentUndoRecordSerialNumber;
            doc.AddCustomUndoEvent(label, LeaveOnUndo, state.Id);
        }
        else
        {
            uint record = doc.BeginUndoRecord(label);
            try { doc.AddCustomUndoEvent(label, LeaveOnUndo, state.Id); }
            finally { doc.EndUndoRecord(record); }
            state.Barrier = record;
        }
    }

    private static void LeaveOnUndo(object? sender, Rhino.Commands.CustomUndoEventArgs e)
    {
        if (e.CreatedByRedo || e.Tag is not Guid id) return;
        var doc = e.Document;
        if (!States.TryGetValue(doc.RuntimeSerialNumber, out var state) || state.Id != id) return;
        RhinoApp.WriteLine("BlockTree: undone back to before the edit began; leaving it.");
        CloseAll(doc, save: false);
    }

    /// <summary>Runs one step's operations backwards and records what would redo them.</summary>
    private static void Reverse(object? sender, Rhino.Commands.CustomUndoEventArgs e)
    {
        var doc = e.Document;
        if (e.Tag is not List<IUndoOp> ops) return;
        var redo = new List<IUndoOp>(ops.Count);
        // Rhino would record these changes too, and then redo them itself on top of what the step
        // returned here does, leaving two of anything brought back.
        using (NoUndo(doc))
            for (int i = ops.Count - 1; i >= 0; i--) redo.Add(ops[i].Apply(doc));
        doc.AddCustomUndoEvent(e.ActionDescription, Reverse, redo);
        doc.Views.Redraw();
    }

    private static IDisposable NoUndo(RhinoDoc doc) => new UndoOff(doc);

    private sealed class UndoOff : IDisposable
    {
        private readonly RhinoDoc _doc;
        private readonly bool _was;

        public UndoOff(RhinoDoc doc)
        {
            _doc = doc;
            _was = doc.UndoRecordingEnabled;
            doc.UndoRecordingEnabled = false;
        }

        public void Dispose() => _doc.UndoRecordingEnabled = _was;
    }
}
