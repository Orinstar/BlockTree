using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;
using static BlockTree.Tests.Scene;

namespace BlockTree.Tests;

/// <summary>
/// "Idiot proof" checks: what a user might do during a session that the session did not expect.
/// Cases that need Rhino's real save, undo or close are driven by hand (tests/mistakes-live.md).
/// </summary>
public static class MistakeTests
{
    private static (Guid Root, Guid Free, Guid Locked, Guid Hidden, InstanceDefinition Room) Build(RhinoDoc doc)
    {
        var chair = Define(doc, "Chair", Item(Box(0, 0, 0, 0.5), "leg"));
        var room = Define(doc, "Room", Item(Box(0), "seat"), Item(Box(0, 0, 3), "lamp"),
            Place(chair, Transform.Translation(4, 0, 0), "chair"));
        var root = Insert(doc, room, Transform.Translation(0, 0, 10), "R");
        var free = doc.Objects.AddBrep(Box(100), Named("free"));
        var locked = doc.Objects.AddBrep(Box(103), Named("locked"));
        var hidden = doc.Objects.AddBrep(Box(106), Named("hidden"));
        doc.Objects.Lock(locked, true);
        doc.Objects.Hide(hidden, true);
        return (root, free, locked, hidden, room);
    }

    private static RhinoObject Editable(RhinoDoc doc, string name)
        => doc.Objects.GetObjectList(new ObjectEnumeratorSettings { NormalObjects = true, LockedObjects = false, HiddenObjects = false })
               .SingleOrDefault(o => o.Attributes.Name == name && Sessions.IsTemporary(o))
           ?? throw new TestFailure($"no editable '{name}'");

    private static int Loose(RhinoDoc doc, string name)
        => doc.Objects.GetObjectList(new ObjectEnumeratorSettings { NormalObjects = true, LockedObjects = true, HiddenObjects = true })
            .Count(o => o.Attributes.Name == name);

    [Test]
    public static void UnlockingAndEditingOutsideObjectsKeepsThemOutside(RhinoDoc doc, Action<string> note)
    {
        foreach (var mode in new[] { OpenMode.Copy, OpenMode.Lazy })
        foreach (var outside in new[] { Outside.Lock, Outside.Hide })
        {
            using var d = RhinoDoc.CreateHeadless(null);
            var (root, free, locked, hidden, _) = Build(d);
            Sessions.OpenObject(d, root, outside, mode: mode);
            // The user unlocks and shows everything, then moves the outside objects.
            foreach (var id in new[] { free, locked, hidden })
            {
                d.Objects.Unlock(id, true);
                d.Objects.Show(id, true);
                d.Objects.Transform(id, Transform.Translation(0, 5, 0), true);
            }
            if (mode == OpenMode.Copy) d.Objects.Transform(Editable(d, "lamp").Id, Transform.Translation(0, 0, 1), true);
            Sessions.Save(d);
            string where = $"{mode}/{outside}";
            Check.Equal(1, Loose(d, "free"), where + ": free still in the model");
            Check.Equal(1, Loose(d, "locked"), where + ": locked still in the model");
            Check.Equal(1, Loose(d, "hidden"), where + ": hidden still in the model");
            Check.Equal("seat lamp chair", string.Join(" ", Names(d.InstanceDefinitions.Find("Room"))), where + ": block contents");
        }
    }

    [Test]
    public static void EmptyingABlockIsRefusedAndCancelStillWorks(RhinoDoc doc, Action<string> note)
    {
        var (root, _, _, _, _) = Build(doc);
        Sessions.OpenObject(doc, root, mode: OpenMode.Copy);
        foreach (var name in new[] { "seat", "lamp", "chair" }) doc.Objects.Delete(Editable(doc, name).Id, true);
        try { Sessions.Save(doc); throw new TestFailure("an empty block was saved"); }
        catch (BlockTreeException e) { note("message: " + e.Message); }
        Check.That(Sessions.IsOpen(doc), "level still open");
        Sessions.Cancel(doc);
        Check.Equal("seat lamp chair", string.Join(" ", Names(doc.InstanceDefinitions.Find("Room"))), "block untouched");
    }

    [Test]
    public static void ExplodingANestedBlockInsideALevelStoresItsPieces(RhinoDoc doc, Action<string> note)
    {
        var (root, _, _, _, _) = Build(doc);
        Sessions.OpenObject(doc, root, mode: OpenMode.Copy);
        var chair = (InstanceObject)Editable(doc, "chair");
        doc.Objects.AddExplodedInstancePieces(chair, true, true);
        Sessions.Save(doc);
        Check.Equal("seat lamp leg", string.Join(" ", Names(doc.InstanceDefinitions.Find("Room"))), "chair replaced by its leg");
        Check.Near(4, doc.InstanceDefinitions.Find("Room").GetObjects()[2].Geometry.GetBoundingBox(true).Min.X, "leg in room coordinates");
    }

    [Test]
    public static void CopiesOfTemporaryObjectsAreOrdinaryAfterwards(RhinoDoc doc, Action<string> note)
    {
        var (root, _, _, _, _) = Build(doc);
        Sessions.OpenObject(doc, root, mode: OpenMode.Copy);
        // A copy made inside the level goes into the block (copy keeps the mark).
        var copy = doc.Objects.Transform(Editable(doc, "lamp").Id, Transform.Translation(1, 0, 0), false);
        Check.That(Sessions.IsTemporary(doc.Objects.FindId(copy)), "copy is marked while the session runs");
        Sessions.Save(doc);
        Check.Equal("seat lamp chair lamp", string.Join(" ", Names(doc.InstanceDefinitions.Find("Room"))), "copy went into the block");

        // A marked object left in the model (as if pasted from a copy made mid-session) is ordinary now.
        var stray = doc.Objects.AddBrep(Box(50), Named("pasted"));
        var a = doc.Objects.FindId(stray).Attributes.Duplicate();
        a.SetUserString(Sessions.TempKey, Guid.NewGuid().ToString("N") + "|0|1");
        doc.Objects.ModifyAttributes(stray, a, true);
        Check.That(!Sessions.IsTemporary(doc.Objects.FindId(stray)), "not temporary without its session");
        Check.Equal(0, Sessions.Recover(doc), "recovery does nothing without a record");
        Check.Equal(1, Loose(doc, "pasted"), "pasted object kept");
        // It can be opened and edited like any block would be (here it is not a block, so it is refused for that reason only).
        Check.Throws<BlockTreeException>(() => Sessions.OpenObject(doc, stray), "not a block");
    }

    [Test]
    public static void ChangingTheBlockFromOutsideTheSessionIsCaught(RhinoDoc doc, Action<string> note)
    {
        var (root, _, _, _, room) = Build(doc);
        Sessions.OpenObject(doc, root, mode: OpenMode.Copy);
        // Another tool rewrites the definition while it is open.
        Definitions.Write(doc, room, Definitions.Read(doc, room).Take(2).ToList());
        try { Sessions.Save(doc); throw new TestFailure("saved over a block changed by another tool"); }
        catch (BlockTreeException e) { note("message: " + e.Message); }
        Sessions.Cancel(doc);
        Check.That(!Sessions.IsOpen(doc), "cancel closed it");
        Check.Equal("seat lamp", string.Join(" ", Names(doc.InstanceDefinitions.Find("Room"))), "other tool's change kept");
    }

    [Test]
    public static void DeletingEverythingInALazyLevelIsRefusedToo(RhinoDoc doc, Action<string> note)
    {
        var (root, _, _, _, _) = Build(doc);
        Sessions.OpenObject(doc, root, mode: OpenMode.Lazy);
        foreach (var id in Sessions.ExtractAll(doc)) doc.Objects.Delete(id, true);
        Check.Throws<BlockTreeException>(() => Sessions.Save(doc), "empty");
        Sessions.Cancel(doc);
        Check.Equal("Default Default Default", string.Join(" ", doc.InstanceDefinitions.Find("Room").GetObjects()
            .Select(o => doc.Layers[o.Attributes.LayerIndex].Name)), "layers restored");
    }
}
