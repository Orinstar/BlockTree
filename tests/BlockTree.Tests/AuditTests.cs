using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;
using static BlockTree.Tests.Scene;

namespace BlockTree.Tests;

/// <summary>
/// Faults found by the code review of 2026-11-30, each as the user would meet it. Redo and importing
/// do nothing in headless documents, so those are checked by hand in an open document.
/// </summary>
public static class AuditTests
{
    private static RhinoObject[] All(RhinoDoc doc)
        => doc.Objects.GetObjectList(new ObjectEnumeratorSettings { NormalObjects = true, LockedObjects = true, HiddenObjects = true }).ToArray();

    private static RhinoObject Part(RhinoDoc doc, string name)
        => All(doc).SingleOrDefault(o => o.Attributes.Name == name && o.IsNormal && Sessions.IsTemporary(o))
           ?? throw new TestFailure($"no editable '{name}'");

    private static string Block(RhinoDoc doc, string name)
        => string.Join(" ", doc.InstanceDefinitions.Find(name).GetObjects()
            .Select(o => $"{o.Attributes.Name}@{Math.Round(o.Geometry.GetBoundingBox(true).Min.Z, 3)}"));

    private static string Model(RhinoDoc doc) => string.Join(" ", All(doc).Select(o => o.Attributes.Name ?? "?").Order());

    private static (Guid Root, InstanceDefinition Inner, InstanceDefinition Outer) Nested(RhinoDoc doc)
    {
        var inner = Define(doc, "Inner", Item(Box(0), "seat"), Item(Box(0, 0, 3), "lamp"));
        var outer = Define(doc, "Outer", Place(inner, Transform.Identity, "room"), Item(Box(-5), "wall"));
        return (Insert(doc, outer, Transform.Identity, "A"), inner, outer);
    }

    private static void StartUndo(RhinoDoc doc)
    {
        doc.UndoRecordingEnabled = true;
        doc.ClearUndoRecords(true);
    }

    // ------------------------------------------------------------ undo

    [Test]
    public static void SavingAnInnerBlockCanBeUndone(RhinoDoc doc, Action<string> note)
    {
        var (root, _, _) = Nested(doc);
        StartUndo(doc);
        Sessions.OpenObject(doc, root, mode: OpenMode.Copy);
        Sessions.OpenObject(doc, Part(doc, "room").Id, mode: OpenMode.Copy);
        doc.Objects.Transform(Part(doc, "lamp").Id, Transform.Translation(0, 0, 1), true);
        Sessions.Save(doc);
        Check.That(!Sessions.Save(doc).Saved, "nothing changed in the outer block");
        Check.Equal("seat@0 lamp@4", Block(doc, "Inner"), "saved");
        Check.That(doc.Undo(), "undo");
        Check.Equal("seat@0 lamp@3", Block(doc, "Inner"), "after undo");
    }

    [Test]
    public static void UndoingASaveBringsBackWhatWasMovedIn(RhinoDoc doc, Action<string> note)
    {
        var (root, _, _) = Nested(doc);
        var free = doc.Objects.AddBrep(Box(100), Named("free"));
        StartUndo(doc);
        Sessions.OpenObject(doc, root, mode: OpenMode.Copy);
        Sessions.Add(doc, [free]);
        Sessions.Save(doc);
        Check.Equal("A", Model(doc), "moved into the block");
        Check.That(doc.Undo(), "undo");
        Check.Equal("A free", Model(doc), "back in the model");
        Check.Equal("room@0 wall@0", Block(doc, "Outer"), "and out of the block");
        Check.Equal("Normal", doc.Objects.FindId(free)?.Attributes.Mode.ToString(), "with its id, editable");
    }

    [Test]
    public static void UndoingASaveTakesBackWhatWasMovedOut(RhinoDoc doc, Action<string> note)
    {
        var (root, _, _) = Nested(doc);
        StartUndo(doc);
        Sessions.OpenObject(doc, root, mode: OpenMode.Copy);
        Sessions.Release(doc, [Part(doc, "wall").Id]);
        Sessions.Save(doc);
        Check.Equal("A wall", Model(doc), "moved out");
        Check.That(doc.Undo(), "undo");
        Check.Equal("A", Model(doc), "no longer outside");
        Check.Equal("room@0 wall@0", Block(doc, "Outer"), "back in the block");
    }

    [Test]
    public static void UndoingAGroupSaveBringsBackWhatWasMovedIn(RhinoDoc doc, Action<string> note)
    {
        int group = doc.Groups.Add("Pair");
        var a = doc.Objects.AddBrep(Box(0), Named("a", group));
        doc.Objects.AddBrep(Box(2), Named("b", group));
        var free = doc.Objects.AddBrep(Box(100), Named("free"));
        StartUndo(doc);
        Sessions.OpenGroup(doc, group);
        Sessions.Add(doc, [free]);
        Sessions.Save(doc);
        Check.Equal("a b free", Model(doc), "one copy of each");
        Check.That(doc.Undo(), "undo");
        Check.Equal("a b free", Model(doc), "still one of each");
        Check.Equal(0, doc.Objects.FindId(free)?.Attributes.GroupCount, "the original, outside the group");
        Check.Equal(1, doc.Objects.FindId(a).Attributes.GroupCount, "a still grouped");
    }

    // ------------------------------------------------------------ nothing dropped

    [Test]
    public static void AFaultyMeshStaysInItsBlock(RhinoDoc doc, Action<string> note)
    {
        var bad = new Mesh();
        bad.Vertices.Add(0, 0, 0);
        bad.Vertices.Add(1, 0, 0);
        bad.Vertices.Add(0, 1, 0);
        bad.Faces.AddFace(0, 1, 5);
        int index = doc.InstanceDefinitions.Add("Imported", "", Point3d.Origin,
            new GeometryBase[] { bad, Box(2) }, new[] { Named("mesh"), Named("box") });
        var root = Insert(doc, doc.InstanceDefinitions[index], Transform.Identity, "A");
        foreach (var mode in new[] { OpenMode.Copy, OpenMode.Lazy })
        {
            Sessions.OpenObject(doc, root, mode: mode);
            if (mode == OpenMode.Lazy) Sessions.ExtractAll(doc);
            doc.Objects.Transform(Part(doc, "box").Id, Transform.Translation(0, 0, 1), true);
            Check.That(Sessions.Save(doc).Saved, "saved");
            Check.Equal(2, doc.InstanceDefinitions.Find("Imported").ObjectCount, $"{mode}: both objects kept");
        }
        Check.Equal("mesh@0 box@2", Block(doc, "Imported"), "only the box moved");
    }

    [Test]
    public static void ParentObjectsChangedFromInsideAChildAreSaved(RhinoDoc doc, Action<string> note)
    {
        foreach (var mode in new[] { OpenMode.Copy, OpenMode.Lazy })
        {
            using var d = RhinoDoc.CreateHeadless(null);
            var (root, _, _) = Nested(d);
            Sessions.OpenObject(d, root, mode: mode);
            if (mode == OpenMode.Lazy) Sessions.ExtractAll(d);
            var wall = Part(d, "wall").Id;
            Sessions.OpenObject(d, Part(d, "room").Id, mode: OpenMode.Copy);
            d.Objects.Unlock(wall, true);
            d.Objects.Transform(wall, Transform.Translation(0, 0, 7), true);
            Sessions.SetOutside(d, Outside.Hide);
            Sessions.Save(d);
            Check.That(Sessions.Save(d).Saved, $"{mode}: outer saved");
            Check.Equal("room@0 wall@7", Block(d, "Outer"), $"{mode}: the move is kept");
        }
    }

    [Test]
    public static void SwitchingOutsideInAChildDoesNotChangeTheParent(RhinoDoc doc, Action<string> note)
    {
        var (root, _, _) = Nested(doc);
        Sessions.OpenObject(doc, root, mode: OpenMode.Copy);
        Sessions.OpenObject(doc, Part(doc, "room").Id, mode: OpenMode.Copy);
        Sessions.SetOutside(doc, Outside.Hide);
        using (Sessions.RevealOutside(doc)) { }
        Sessions.SetOutside(doc, Outside.Lock);
        Sessions.Save(doc);
        Check.That(!Sessions.Save(doc).Saved, "nothing of the user's changed");
    }

    // ------------------------------------------------------------ squashed and mirrored placements

    private static string Shape(GeometryBase g)
    {
        var b = g.GetBoundingBox(true);
        string R(Point3d p) => $"{Math.Round(p.X, 2)},{Math.Round(p.Y, 2)},{Math.Round(p.Z, 2)}";
        var solid = g switch
        {
            Brep brep => brep.SolidOrientation.ToString(),
            Mesh mesh => mesh.SolidOrientation().ToString(),
            _ => "",
        };
        return $"{R(b.Min)}..{R(b.Max)} {solid}";
    }

    [Test]
    public static void SquashedAndMirroredPlacementsShowAndStoreTrueShapes(RhinoDoc doc, Action<string> note)
    {
        var parts = new (string Name, GeometryBase Geometry)[]
        {
            ("circle", new ArcCurve(new Circle(Plane.WorldXY, 1))),
            ("sphere", Brep.CreateFromSphere(new Sphere(new Point3d(5, 0, 0), 1))),
            ("box", Box(10)),
            ("mesh", Mesh.CreateFromBox(new Box(Plane.WorldXY, new Interval(15, 16), new Interval(0, 1), new Interval(0, 1)), 1, 1, 1)),
            ("rod", Extrusion.Create(new Circle(new Point3d(20, 0, 0), 1).ToNurbsCurve(), 3, true)),
        };
        var block = Define(doc, "Shapes", parts.Select(p => new DefinitionItem(p.Geometry, Named(p.Name))).ToArray());
        var placements = new (string Title, Transform Xform)[]
        {
            ("squashed", Transform.Scale(Plane.WorldXY, 2, 1, 1)),
            ("mirrored", Transform.Mirror(Plane.WorldYZ)),
        };
        var stored = block.GetObjects().Select(o => Shape(o.Geometry)).ToArray();
        foreach (var (title, xform) in placements)
        {
            var root = Insert(doc, doc.InstanceDefinitions.Find("Shapes"), xform, title);
            Sessions.OpenObject(doc, root, mode: OpenMode.Copy);
            foreach (var (name, _) in parts)
            {
                var copy = Part(doc, name);
                var member = doc.InstanceDefinitions.Find("Shapes").GetObjects().Single(o => o.Attributes.Name == name);
                // Where the placement puts this member: its stored box, moved.
                var expected = member.Geometry.GetBoundingBox(true);
                expected.Transform(xform);
                var actual = copy.Geometry.GetBoundingBox(true);
                Check.That(expected.Min.DistanceTo(actual.Min) < 0.01 && expected.Max.DistanceTo(actual.Max) < 0.01,
                    $"{title} {name}: shown at {actual.Min}..{actual.Max}, expected {expected.Min}..{expected.Max}");
                if (copy.Geometry is Brep brep) Check.Equal(BrepSolidOrientation.Outward, brep.SolidOrientation, $"{title} {name}");
                if (copy.Geometry is Mesh mesh) Check.Equal(1, mesh.SolidOrientation(), $"{title} {name}");
                // Moved there and back, so that every part is rewritten from its copy.
                doc.Objects.Transform(copy.Id, Transform.Translation(0, 0, 1), true);
                var moved = Part(doc, name);
                doc.Objects.Transform(moved.Id, Transform.Translation(0, 0, -1), true);
            }
            Check.That(Sessions.Save(doc).Saved, "saved");
            var now = doc.InstanceDefinitions.Find("Shapes").GetObjects().Select(o => Shape(o.Geometry)).ToArray();
            for (int i = 0; i < parts.Length; i++) Check.Equal(stored[i], now[i], $"{title} {parts[i].Name} stored");
        }
    }

    // ------------------------------------------------------------ refusals and rescue

    [Test]
    public static void NamesRhinoWouldIgnoreAreRefused(RhinoDoc doc, Action<string> note)
    {
        var (root, inner, _) = Nested(doc);
        Insert(doc, inner, Transform.Identity, "B");
        Check.Throws<BlockTreeException>(() => Definitions.Rename(doc, inner, "(old)"), "rename");
        Check.Throws<BlockTreeException>(() => Unique.MakeUnique(doc, [root], "[new]"), "make unique");
        Sessions.OpenObject(doc, root, mode: OpenMode.Copy);
        Check.Throws<BlockTreeException>(() => Sessions.RenameCurrent(doc, "(old)"), "rename while open");
        Check.Throws<BlockTreeException>(() => Sessions.MakeCurrentUnique(doc, "[new]"), "make unique while open");
        Sessions.Cancel(doc);
    }

    [Test]
    public static void ADeletedBlockCanStillBeCancelled(RhinoDoc doc, Action<string> note)
    {
        var (root, _, outer) = Nested(doc);
        var free = doc.Objects.AddBrep(Box(100), Named("free"));
        Sessions.OpenObject(doc, root, mode: OpenMode.Copy);
        Check.That(doc.InstanceDefinitions.Delete(outer.Index, true, true), "delete the block from outside");
        Check.Throws<BlockTreeException>(() => Sessions.Save(doc), "save");
        Sessions.Cancel(doc);
        Check.That(!Sessions.IsOpen(doc), "left");
        Check.Equal(0, All(doc).Count(Tagged), "temporary objects");
        Check.Equal("Normal", doc.Objects.FindId(free).Attributes.Mode.ToString(), "outside released");
    }

}
