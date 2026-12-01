// Copyright (c) 2026 Orinstar. SPDX-License-Identifier: MIT
using Rhino;
using Rhino.Commands;
using Rhino.DocObjects;

namespace BlockTree;

/// <summary>
/// Keeping what is outside the open level out of reach: Rhino's Show, Unlock and the like act on
/// everything in the model, including what a session has locked or hidden.
/// </summary>
public static partial class Sessions
{
    /// <summary>
    /// True (default): when a Rhino command has shown or unlocked something outside the open level,
    /// it is hidden or locked again as soon as the command ends (<see cref="HoldOutside"/>).
    /// </summary>
    public static bool KeepOutsideHeld { get; set; } = true;

    /// <summary>
    /// Hides or locks again everything outside the current level that has become visible and
    /// unlocked: what the session holds, and what was already hidden or locked when it opened. The
    /// objects being edited are left as they are. Does nothing inside
    /// <see cref="RevealOutside"/>. Runs by itself after every Rhino command; code that shows or
    /// unlocks objects outside a command can call it. Returns how many objects were put back.
    /// <para>Only the objects Rhino has reported as made, replaced, brought back, shown or unlocked
    /// since the last check are looked at, so a command that changes none costs next to nothing,
    /// however large the model or the block. A headless document reports nothing, so there every
    /// held object is looked at.</para>
    /// </summary>
    public static int HoldOutside(RhinoDoc doc)
    {
        if (!States.TryGetValue(doc.RuntimeSerialNumber, out var state) || state.Busy || state.Revealed > 0) return 0;
        if (state.Loose.Count == 0 && !doc.IsHeadless) return 0;
        var top = state.Levels[^1];

        // What each object outside should be. A level inside another has the last word.
        var held = new Dictionary<Guid, ObjectMode>();
        foreach (var level in state.Levels)
        {
            foreach (var t in level.Temps) held.Remove(t.Id); // being edited here
            foreach (var (id, mode) in level.WasHeld) held[id] = mode;
            var outside = level.Outside == Outside.Lock ? ObjectMode.Locked : ObjectMode.Hidden;
            foreach (var id in level.Changed) held[id] = outside;
            // A lazy block stays on screen, locked, until a level opens inside it.
            if (level.Opened != Guid.Empty && !(level.Lazy && level != top))
                held[level.Opened] = level.Lazy ? ObjectMode.Locked : ObjectMode.Hidden;
            foreach (var a in level.Adopted) held[a.Original] = ObjectMode.Hidden;
        }
        foreach (var t in top.Temps) held.Remove(t.Id);
        foreach (var a in top.Adopted) held.Remove(a.Copy);
        foreach (var id in top.ReleasedCopies) held.Remove(id); // just moved out: the user's to place
        var back = new List<Guid>();
        var unreachable = new List<Guid>();
        foreach (var id in doc.IsHeadless ? (IEnumerable<Guid>)held.Keys : state.Loose)
        {
            if (!held.ContainsKey(id) || doc.Objects.FindId(id) is not { IsDeleted: false } o) continue;
            if (o.IsNormal) back.Add(id);
            // Shown or unlocked, but its layer still keeps it out of reach: look again next time.
            else if (o.Attributes.Mode == ObjectMode.Normal) unreachable.Add(id);
        }
        state.Loose.Clear();
        state.Loose.UnionWith(unreachable);
        if (back.Count == 0) return 0;

        using (Quiet(state))
        {
            // Serial numbers are about to change; changes already made above are noted first.
            MarkChangedAbove(doc, state, top);
            foreach (var id in back)
                if (held[id] == ObjectMode.Locked) doc.Objects.Lock(id, true);
                else doc.Objects.Hide(id, true);
            NoteAbove(doc, state, top);
        }
        return back.Count;
    }

    /// <summary>Remembers an object a command may have left within reach. Our own changes do not count.</summary>
    private static void NoteLoose(RhinoDoc? doc, Guid id)
    {
        if (doc is not null && States.TryGetValue(doc.RuntimeSerialNumber, out var state) && !state.Busy)
            state.Loose.Add(id);
    }

    private static void NoteHeld(Level level, IEnumerable<RhinoObject> everything)
    {
        foreach (var o in everything)
            if (o.Id != level.Opened && o.Attributes.Mode is ObjectMode.Hidden or ObjectMode.Locked)
                level.WasHeld[o.Id] = o.Attributes.Mode;
    }

    private static void OnEndCommand(object? sender, CommandEventArgs e)
    {
        if (!KeepOutsideHeld || e.Document is not { } doc) return;
        int count = HoldOutside(doc);
        if (count == 0) return;
        RhinoApp.WriteLine($"BlockTree: {count} object(s) outside the open edit stay locked or hidden until it is closed.");
        doc.Views.Redraw();
    }
}
