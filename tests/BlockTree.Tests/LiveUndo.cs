using System.Text;
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;
using static BlockTree.Tests.Scene;

namespace BlockTree.Tests;

/// <summary>
/// Undo checks that need Rhino's real undo stack, so they run in the open (unsaved test) document,
/// one step per script call with Rhino's Undo and Redo commands in between.
/// See tests/run-live-undo.md for the order.
/// </summary>
public static class LiveUndo
{
    private static RhinoObject? Editable(RhinoDoc doc, string name)
        => doc.Objects.GetObjectList(new ObjectEnumeratorSettings { NormalObjects = true, LockedObjects = false, HiddenObjects = false })
            .FirstOrDefault(o => o.Attributes.Name == name && Sessions.IsTemporary(o));

    public static string Setup(RhinoDoc doc)
    {
        if (!string.IsNullOrEmpty(doc.Path)) throw new InvalidOperationException("Use an unsaved test document.");
        foreach (var o in doc.Objects.GetObjectList(new ObjectEnumeratorSettings { NormalObjects = true, LockedObjects = true, HiddenObjects = true }).ToList())
        {
            doc.Objects.Unlock(o.Id, true);
            doc.Objects.Delete(o.Id, true);
        }
        foreach (var name in new[] { "UBuilding", "URoom" })
            if (doc.InstanceDefinitions.Find(name) is { } d) doc.InstanceDefinitions.Delete(d.Index, true, true);
        var room = Define(doc, "URoom", Item(Box(0), "seat"), Item(Box(0, 0, 3), "lamp"));
        var building = Define(doc, "UBuilding", Place(room, Transform.Identity, "room1"), Item(Box(-5), "wall"));
        var a = Insert(doc, building, Transform.Identity, "A");
        doc.ClearUndoRecords(true);
        Sessions.Open(doc, new BlockPath(a, 0));
        doc.Objects.Transform(Editable(doc, "lamp")!.Id, Transform.Translation(0, 0, 1), true);
        return Report(doc, "after open and lamp +1");
    }

    public static string EditAndClose(RhinoDoc doc)
    {
        doc.Objects.Transform(Editable(doc, "lamp")!.Id, Transform.Translation(0, 0, 2), true);
        Sessions.Save(doc);
        doc.Objects.Delete(Editable(doc, "wall")!.Id, true);
        Sessions.Save(doc);
        return Report(doc, "after saving both levels (undo rewrite waits for idle)");
    }

    public static string Report(RhinoDoc doc, string title = "state")
    {
        var s = new StringBuilder($"== {title}\n");
        s.AppendLine($"   levels open: {Sessions.Levels(doc).Count}");
        var lamp = Editable(doc, "lamp");
        if (lamp is not null) s.AppendLine($"   editable lamp bottom z: {lamp.Geometry.GetBoundingBox(true).Min.Z:0.##}");
        if (doc.InstanceDefinitions.Find("URoom") is { } room)
            s.AppendLine("   URoom: " + string.Join(" ", room.GetObjects().Select(o => $"{o.Attributes.Name}(z{o.Geometry.GetBoundingBox(true).Min.Z:0.##})")));
        if (doc.InstanceDefinitions.Find("UBuilding") is { } b)
            s.AppendLine("   UBuilding: " + string.Join(" ", Names(b)));
        var all = doc.Objects.GetObjectList(new ObjectEnumeratorSettings { NormalObjects = true, LockedObjects = true, HiddenObjects = true }).ToList();
        s.AppendLine($"   document objects: {all.Count} ({string.Join(", ", all.Select(o => o.Attributes.Name + ":" + o.Attributes.Mode))})");
        s.AppendLine($"   temporaries: {all.Count(Tagged)}, record: {!string.IsNullOrEmpty(doc.Strings.GetValue(Sessions.RecordKey))}");
        return s.ToString();
    }
}
