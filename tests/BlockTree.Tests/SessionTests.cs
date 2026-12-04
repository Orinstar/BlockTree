using System.Diagnostics;
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;
using static BlockTree.Tests.Scene;

namespace BlockTree.Tests;

public static class SessionTests
{
    /// <summary>Building (two placements of Room) inserted twice, plus outside objects in each state.</summary>
    private sealed record Site(Guid A, Guid B, Guid Free, Guid Locked, Guid Hidden,
        InstanceDefinition Room, InstanceDefinition Building);

    private static Site Build(RhinoDoc doc)
    {
        var chair = Define(doc, "Chair", Item(Box(0), "seat"));
        var room = Define(doc, "Room", Place(chair, Transform.Identity, "chair"), Item(Box(0, 0, 3), "lamp"));
        var building = Define(doc, "Building", Place(room, Transform.Identity, "room1"),
            Place(room, Transform.Translation(10, 0, 0), "room2"), Item(Box(-5), "wall"));
        var a = Insert(doc, building, Transform.Identity, "A");
        var b = Insert(doc, building, Transform.Translation(0, 50, 0), "B");
        var free = doc.Objects.AddBrep(Box(100), Named("free"));
        var locked = doc.Objects.AddBrep(Box(103), Named("locked"));
        var hidden = doc.Objects.AddBrep(Box(106), Named("hidden"));
        doc.Objects.Lock(locked, true);
        doc.Objects.Hide(hidden, true);
        return new Site(a, b, free, locked, hidden, room, building);
    }

    private static RhinoObject Temp(RhinoDoc doc, string name)
        => doc.Objects.GetObjectList(new ObjectEnumeratorSettings { NormalObjects = true, LockedObjects = false, HiddenObjects = false })
               .SingleOrDefault(o => o.Attributes.Name == name && Sessions.IsTemporary(o))
           ?? throw new TestFailure($"no editable temporary object '{name}'");

    private static string Mode(RhinoDoc doc, Guid id) => doc.Objects.FindId(id).Attributes.Mode.ToString();

    private static int Temporaries(RhinoDoc doc)
        => doc.Objects.GetObjectList(new ObjectEnumeratorSettings { NormalObjects = true, LockedObjects = true, HiddenObjects = true })
            .Count(Tagged);

    private static void CheckRestored(RhinoDoc doc, Site s)
    {
        Check.That(!Sessions.IsOpen(doc), "session closed");
        Check.Equal(0, Temporaries(doc), "temporary objects left");
        Check.Equal("Normal", Mode(doc, s.A), "A");
        Check.Equal("Normal", Mode(doc, s.B), "B");
        Check.Equal("Normal", Mode(doc, s.Free), "free object");
        Check.Equal("Locked", Mode(doc, s.Locked), "object locked before");
        Check.Equal("Hidden", Mode(doc, s.Hidden), "object hidden before");
        Check.That(string.IsNullOrEmpty(doc.Strings.GetValue(Sessions.RecordKey)), "session record removed");
    }

    [Test]
    public static void SavingAnUnchangedLevelWritesNothing(RhinoDoc doc, Action<string> note)
    {
        var s = Build(doc);
        var ids = s.Building.GetObjects().Select(o => o.Id).ToArray();
        var level = Sessions.OpenObject(doc, s.A);
        Check.Equal("Building", level.Definition.Name, "opened block");
        Check.Equal("Hidden", Mode(doc, s.A), "opened instance hidden");
        Check.Equal("Locked", Mode(doc, s.Free), "outside locked");
        Check.Equal(3, Temporaries(doc), "temporary objects: two rooms and a wall");
        var result = Sessions.Save(doc);
        Check.That(!result.Saved, "nothing written");
        Check.That(ids.SequenceEqual(doc.InstanceDefinitions.Find("Building").GetObjects().Select(o => o.Id)),
            "definition objects untouched");
        CheckRestored(doc, s);
    }

    private static ObjectAttributes Stored(RhinoDoc doc, string block, string name)
        => doc.InstanceDefinitions.Find(block).GetObjects().Single(o => o.Attributes.Name == name).Attributes;

    [Test]
    public static void AttributeOverridesChangedInAnEditAreSaved(RhinoDoc doc, Action<string> note)
    {
        var s = Build(doc);
        int other = doc.Layers.Add(new Layer { Name = "Other" });
        Sessions.OpenObject(doc, s.A);
        var wall = Temp(doc, "wall");
        var a = wall.Attributes.Duplicate();
        a.PlotWeightSource = ObjectPlotWeightSource.PlotWeightFromObject;
        a.PlotWeight = 0.5;
        a.ColorSource = ObjectColorSource.ColorFromObject;
        a.ObjectColor = System.Drawing.Color.Red;
        a.LayerIndex = other;
        a.SetUserString("note", "edited");
        doc.Objects.ModifyAttributes(wall, a, true);
        var result = Sessions.Save(doc);
        Check.That(result.Saved, "an attribute change alone is written");
        var stored = Stored(doc, "Building", "wall");
        Check.Equal("PlotWeightFromObject", stored.PlotWeightSource.ToString(), "print width source");
        Check.Near(0.5, stored.PlotWeight, "print width");
        Check.Equal("ColorFromObject", stored.ColorSource.ToString(), "colour source");
        Check.Equal(other, stored.LayerIndex, "layer");
        Check.Equal("edited", stored.GetUserString("note"), "user text");
        Check.Equal("room1 room2 wall", string.Join(" ", Names(doc.InstanceDefinitions.Find("Building"))), "contents and order kept");
        CheckRestored(doc, s);
    }

    [Test]
    public static void ReturningAnOverrideToByLayerIsSaved(RhinoDoc doc, Action<string> note)
    {
        var s = Build(doc);
        Sessions.OpenObject(doc, s.A);
        var wall = Temp(doc, "wall");
        var a = wall.Attributes.Duplicate();
        a.PlotWeightSource = ObjectPlotWeightSource.PlotWeightFromObject;
        a.PlotWeight = 0.5;
        doc.Objects.ModifyAttributes(wall, a, true);
        Sessions.Save(doc);
        Check.Equal("PlotWeightFromObject", Stored(doc, "Building", "wall").PlotWeightSource.ToString(), "override saved");

        Sessions.OpenObject(doc, s.A);
        wall = Temp(doc, "wall");
        Check.Near(0.5, wall.Attributes.PlotWeight, "the copy carries the override");
        a = wall.Attributes.Duplicate();
        a.PlotWeightSource = ObjectPlotWeightSource.PlotWeightFromLayer;
        doc.Objects.ModifyAttributes(wall, a, true);
        var result = Sessions.Save(doc);
        Check.That(result.Saved, "returning to by layer is written");
        Check.Equal("PlotWeightFromLayer", Stored(doc, "Building", "wall").PlotWeightSource.ToString(), "back to by layer");
        CheckRestored(doc, s);
    }

    [Test]
    public static void TextureMappingFollowsTheBlocksPlacement(RhinoDoc doc, Action<string> note)
    {
        var block = Define(doc, "Mapped", Item(Box(0), "crate"));
        var member = block.GetObjects()[0];
        member.SetTextureMapping(1, Rhino.Render.TextureMapping.CreateBoxMapping(Plane.WorldXY,
            new Interval(0, 10), new Interval(0, 10), new Interval(0, 10), true));
        member.CommitChanges();
        // Placed turned a quarter and moved, so the block's own x is the model's y.
        var placement = Transform.Translation(20, 0, 0) * Transform.Rotation(Math.PI / 2, Vector3d.ZAxis, Point3d.Origin);
        var instance = Insert(doc, block, placement, "I");

        Sessions.OpenObject(doc, instance);
        var crate = Temp(doc, "crate");
        crate.GetTextureMapping(1, out Transform whileEditing);
        Check.Near(20, whileEditing.M03, "while editing the mapping sits where the copy is: x");
        Check.Near(1, whileEditing.M10, "while editing the mapping is turned like the copy");

        // Move the copy 5 along the model's x: that is 5 along the block's -y.
        doc.Objects.Transform(crate.Id, Transform.Translation(5, 0, 0), true);
        Check.That(Sessions.Save(doc).Saved, "saved");
        var stored = doc.InstanceDefinitions.Find("Mapped").GetObjects()[0];
        stored.GetTextureMapping(1, out Transform saved);
        Check.Near(0, saved.M03, "saved mapping x in block coordinates");
        Check.Near(-5, saved.M13, "saved mapping y in block coordinates");
        Check.Near(1, saved.M00, "saved mapping not turned");
    }

    [Test]
    public static void NestedEditGoesIntoTheRightBlockForEveryInstance(RhinoDoc doc, Action<string> note)
    {
        var s = Build(doc);
        Sessions.OpenObject(doc, s.A);
        Sessions.OpenObject(doc, Temp(doc, "room2").Id);                // room2 sits 10 to the right
        Check.Equal("Locked", Mode(doc, Temp2(doc, "wall")), "parent level locked");
        doc.Objects.AddBrep(Box(12, 0, 7), Named("added"));            // world x 12 = room x 2; added first on purpose
        doc.Objects.Transform(Temp(doc, "lamp").Id, Transform.Translation(0, 0, 1), true);
        var inner = Sessions.Save(doc);
        var outer = Sessions.Save(doc);
        Check.That(inner.Saved && !outer.Saved, $"saved inner only (inner {inner.Saved}, outer {outer.Saved})");
        CheckRestored(doc, s);

        var room = doc.InstanceDefinitions.Find("Room");
        Check.Equal("chair lamp added", string.Join(" ", Names(room)), "room contents");
        var box = room.GetObjects()[2].Geometry.GetBoundingBox(true);
        Check.Near(2, box.Min.X, "added box stored in room coordinates");
        Check.Near(4, room.GetObjects()[1].Geometry.GetBoundingBox(true).Min.Z, "lamp moved up");
        Check.Equal(0, doc.Objects.GetObjectList(ObjectType.Brep).Count(o => o.Attributes.Name == "added"), "added box absorbed");
    }

    [Test]
    public static void HideModeHidesAndRestores(RhinoDoc doc, Action<string> note)
    {
        var s = Build(doc);
        Sessions.OpenObject(doc, s.A, Outside.Hide);
        Check.Equal("Hidden", Mode(doc, s.Free), "outside hidden");
        Check.Equal("Hidden", Mode(doc, s.B), "other instance hidden");
        Check.Equal("Locked", Mode(doc, s.Locked), "already-locked object left alone");
        Sessions.OpenObject(doc, Temp(doc, "room1").Id);
        Check.Equal("Hidden", Mode(doc, Temp2(doc, "wall")), "parent level hidden too");
        Sessions.CloseAll(doc, save: true);
        CheckRestored(doc, s);
    }

    private static Guid Temp2(RhinoDoc doc, string name)
        => doc.Objects.GetObjectList(new ObjectEnumeratorSettings { NormalObjects = true, LockedObjects = true, HiddenObjects = true })
            .Single(o => o.Attributes.Name == name && Sessions.IsTemporary(o)).Id;

    [Test]
    public static void CancelDiscardsButInnerSaveStays(RhinoDoc doc, Action<string> note)
    {
        var s = Build(doc);
        Sessions.Open(doc, new BlockPath(s.A, 0));                       // building, then room1
        Check.Equal(2, Sessions.Levels(doc).Count, "two levels open");
        doc.Objects.Delete(Temp(doc, "lamp").Id, true);
        Sessions.Save(doc);                                               // room loses its lamp
        doc.Objects.Delete(Temp(doc, "wall").Id, true);
        Check.That(!Sessions.Cancel(doc).Saved, "outer cancelled");
        CheckRestored(doc, s);
        Check.Equal("chair", string.Join(" ", Names(doc.InstanceDefinitions.Find("Room"))), "inner save kept");
        Check.Equal("room1 room2 wall", string.Join(" ", Names(doc.InstanceDefinitions.Find("Building"))), "outer change discarded");
    }

    [Test]
    public static void OuterEditMadeBeforeGoingInIsKept(RhinoDoc doc, Action<string> note)
    {
        var s = Build(doc);
        Sessions.OpenObject(doc, s.A);
        doc.Objects.Transform(Temp(doc, "wall").Id, Transform.Translation(0, 0, 2), true);
        Sessions.OpenObject(doc, Temp(doc, "room1").Id);
        Sessions.Save(doc);
        Check.That(Sessions.Save(doc).Saved, "outer level saw the earlier wall move");
        Check.Near(2, doc.InstanceDefinitions.Find("Building").GetObjects()[2].Geometry.GetBoundingBox(true).Min.Z, "wall moved");
    }

    [Test]
    public static void ScaledInstanceStoresCorrectlyWithoutDrift(RhinoDoc doc, Action<string> note)
    {
        var def = Define(doc, "Scaled", Item(Box(0), "kept"), Item(Box(3), "moved"));
        var keptBefore = def.GetObjects()[0].Geometry.GetBoundingBox(true);
        var xform = Transform.Translation(50, 0, 0) * Transform.Scale(Plane.WorldXY, 2, 1, 0.5);
        var id = Insert(doc, def, xform, "s");
        for (int round = 0; round < 5; round++)
        {
            Sessions.OpenObject(doc, id);
            doc.Objects.Transform(Temp(doc, "moved").Id, Transform.Translation(2, 0, 0), true); // world +2 = local +1
            Sessions.Save(doc);
        }
        var stored = doc.InstanceDefinitions.Find("Scaled").GetObjects();
        Check.Near(8, stored[1].Geometry.GetBoundingBox(true).Min.X, "moved 5 x 1 local unit");
        var keptAfter = stored[0].Geometry.GetBoundingBox(true);
        Check.That(keptBefore.Min.EpsilonEquals(keptAfter.Min, 0) && keptBefore.Max.EpsilonEquals(keptAfter.Max, 0),
            "untouched object is bit-for-bit the same");
    }

    [Test]
    public static void RecursiveInsertIsRefusedAndLevelStaysOpen(RhinoDoc doc, Action<string> note)
    {
        var s = Build(doc);
        Sessions.Open(doc, new BlockPath(s.A, 0));
        // Added first, with nothing else changed: the first object made after a level opens.
        doc.Objects.AddInstanceObject(s.Building.Index, Transform.Translation(0, 20, 0), Named("loop"));
        Check.Throws<BlockTreeException>(() => Sessions.Save(doc), "building inside its own room");
        Check.Equal(2, Sessions.Levels(doc).Count, "still open");
        Sessions.CloseAll(doc, save: false);
        Check.That(!doc.Objects.GetObjectList(ObjectType.InstanceReference).Any(o => o.Attributes.Name == "loop"), "the refused block is gone with the cancel");
        CheckRestored(doc, s);
    }

    [Test]
    public static void FileSavedMidEditIsRepairedOnOpen(RhinoDoc doc, Action<string> note)
    {
        var s = Build(doc);
        Sessions.Open(doc, new BlockPath(s.A, 1), Outside.Hide);
        using var reopened = Reopen(doc);
        Sessions.CloseAll(doc, save: false);
        int temps = Temporaries(reopened);
        note($"temporary objects in the saved file: {temps}");
        Check.That(temps > 0, "file was saved mid-edit");
        Check.Equal(2, Sessions.Recover(reopened), "levels recovered");
        CheckRestored(reopened, s);
        Check.Equal(0, Sessions.Recover(reopened), "second recovery does nothing");
    }

    [Test]
    public static void ClaimedBlockIsHandedToItsOwner(RhinoDoc doc, Action<string> note)
    {
        var s = Build(doc);
        Claims.Set(s.Building, new Claim("Owner plugin", "OwnerOpen"));
        try
        {
            Sessions.OpenObject(doc, s.A);
            throw new TestFailure("claimed block opened");
        }
        catch (BlockClaimedException e)
        {
            Check.Equal("OwnerOpen", e.Claim.OpenCommand, "command");
        }
        Check.That(!Sessions.IsOpen(doc), "nothing opened");
        Sessions.OpenObject(doc, s.A, ignoreClaims: true);
        Sessions.Cancel(doc);
    }

    [Test]
    public static void GroupsInsideABlockSurviveASession(RhinoDoc doc, Action<string> note)
    {
        int g = doc.Groups.Add("Pair");
        var def = Define(doc, "Grouped", Item(Box(0), "a", g), Item(Box(2), "b", g), Item(Box(4), "c"));
        var id = Insert(doc, def, Transform.Identity, "x");
        Sessions.OpenObject(doc, id);
        Check.Equal(2, doc.Groups.GroupMembers(g).Count(o => Sessions.IsTemporary(o)), "temporaries grouped");
        doc.Objects.Transform(Temp(doc, "c").Id, Transform.Translation(0, 0, 1), true);
        Check.That(Sessions.Save(doc).Saved, "saved");
        var groups = doc.InstanceDefinitions.Find("Grouped").GetObjects()
            .Select(o => o.Attributes.Name + (o.Attributes.GetGroupList()?.Contains(g) == true ? "*" : "")).ToArray();
        Check.Equal("a* b* c", string.Join(" ", groups), "membership after save");
    }

    [Test]
    public static void SpeedOfASessionOnALargeBlock(RhinoDoc doc, Action<string> note)
    {
        var skin = Define(doc, "Skin", Enumerable.Range(0, 10_000).Select(i => Item(Box(i % 100 * 2, i / 100 * 2), "panel")).ToArray());
        var building = Define(doc, "Building", Place(skin, Transform.Identity, "skin"), Item(Box(-5), "wall"));
        var root = Insert(doc, building, Transform.Translation(0, 0, 10), "b");
        double T(Action a) { var w = Stopwatch.StartNew(); a(); return w.Elapsed.TotalMilliseconds; }

        note($"open building: {T(() => Sessions.OpenObject(doc, root)):0} ms");
        note($"open 10,000-object skin (copy): {T(() => Sessions.OpenObject(doc, Temp(doc, "skin").Id, mode: OpenMode.Copy)):0} ms");
        note($"save skin unchanged: {T(() => Sessions.Save(doc)):0} ms");
        Sessions.OpenObject(doc, Temp(doc, "skin").Id, mode: OpenMode.Copy);
        var first = doc.Objects.GetObjectList(ObjectType.Brep).First(o => o.IsNormal && o.Attributes.Name == "panel");
        doc.Objects.Transform(first.Id, Transform.Translation(0, 0, 1), true);
        note($"save skin, one object moved: {T(() => Sessions.Save(doc)):0} ms");
        note($"close building unchanged: {T(() => Sessions.Save(doc)):0} ms");
    }
}
