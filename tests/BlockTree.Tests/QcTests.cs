using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;
using static BlockTree.Tests.Scene;

namespace BlockTree.Tests;

/// <summary>
/// Reproducers for the findings of the 2026-12-04 QC review (numbers refer to its report). Each test states what
/// should be true; a failure means the finding is real.
/// </summary>
public static class QcTests
{
    private static List<RhinoObject> All(RhinoDoc doc)
        => doc.Objects.GetObjectList(new ObjectEnumeratorSettings { NormalObjects = true, LockedObjects = true, HiddenObjects = true }).ToList();

    private static int Count(RhinoDoc doc, string name) => All(doc).Count(o => o.Attributes.Name == name);

    private static RhinoObject One(RhinoDoc doc, string name)
        => All(doc).Where(o => o.IsNormal && o.Attributes.Name == name).ToList() is [var single]
            ? single : throw new TestFailure($"expected one editable '{name}'");

    private static (InstanceDefinition Room, InstanceDefinition House, Guid A, Guid B) House(RhinoDoc doc)
    {
        var room = Define(doc, "Room", Item(Box(0), "table"), Item(Box(3), "chair"));
        var house = Define(doc, "House", Place(room, Transform.Identity, "room1"),
            Place(room, Transform.Translation(10, 0, 0), "room2"), Item(Box(-5), "wall"));
        var a = Insert(doc, house, Transform.Identity, "A");
        var b = Insert(doc, house, Transform.Translation(0, 50, 0), "B");
        return (room, house, a, b);
    }

    private static string Of(RhinoDoc doc, Guid instance) => ((InstanceObject)doc.Objects.FindId(instance)).InstanceDefinition.Name;

    // 1A
    [Test]
    public static void Qc01A_DrawnInABlockLevelIsGoneAfterCancel(RhinoDoc doc, Action<string> note)
    {
        foreach (var mode in new[] { OpenMode.Copy, OpenMode.Lazy })
        {
            var d = Define(doc, "Chair" + mode, Item(Box(0), "seat"));
            var a = Insert(doc, d, Transform.Identity, "A");
            Sessions.OpenObject(doc, a, mode: mode);
            doc.Objects.AddBrep(Box(20), Named("drawn" + mode));
            Sessions.Cancel(doc);
            Check.Equal(0, Count(doc, "drawn" + mode), $"{mode}: drawn object left in the model after Cancel");
        }
    }

    // 1B
    [Test]
    public static void Qc01B_DrawnInACancelledChildDoesNotLandInTheParent(RhinoDoc doc, Action<string> note)
    {
        var s = House(doc);
        Sessions.OpenObject(doc, s.A, mode: OpenMode.Copy);
        var room2 = One(doc, "room2").Id;
        Sessions.OpenObject(doc, room2, mode: OpenMode.Copy);
        doc.Objects.AddBrep(Box(30), Named("drawn"));
        Sessions.Cancel(doc);
        Sessions.Save(doc);
        Check.That(!Scene.Names(doc.InstanceDefinitions.Find("House")).Contains("drawn"), "the cancelled box went into House");
    }

    // 1C
    [Test]
    public static void Qc01C_DrawnInACancelledGroupIsGone(RhinoDoc doc, Action<string> note)
    {
        int g = doc.Groups.Add("Pair");
        doc.Objects.AddBrep(Box(0), Named("a", g));
        doc.Objects.AddBrep(Box(2), Named("b", g));
        Sessions.OpenGroup(doc, g);
        doc.Objects.AddBrep(Box(40), Named("drawn"));
        Sessions.Cancel(doc);
        Check.Equal(0, Count(doc, "drawn"), "drawn object left after cancelling a group");
    }

    // 2
    [Test]
    public static void Qc02_ReleasedIntoACancelledOuterLevelIsNotLeftLoose(RhinoDoc doc, Action<string> note)
    {
        var s = House(doc);
        Sessions.OpenObject(doc, s.A, mode: OpenMode.Copy);
        var room2 = One(doc, "room2").Id;
        Sessions.OpenObject(doc, room2, mode: OpenMode.Copy);
        Sessions.Release(doc, [One(doc, "table").Id]);
        Sessions.Save(doc);
        Sessions.Cancel(doc);
        Check.Equal(0, Count(doc, "table"), "a released table is loose in the model");
    }

    // 3
    [Test]
    public static void Qc03_CancelledInnerMakeUniqueDoesNotCopyTheOuter(RhinoDoc doc, Action<string> note)
    {
        var s = House(doc);
        Sessions.OpenObject(doc, s.A, mode: OpenMode.Copy);
        var room2 = One(doc, "room2").Id;
        Sessions.OpenObject(doc, room2, mode: OpenMode.Copy);
        Sessions.MakeCurrentUnique(doc, "Study");
        Sessions.Cancel(doc);
        var result = Sessions.Save(doc);
        Check.Equal("House", Of(doc, s.A), "A still uses House");
        Check.That(doc.InstanceDefinitions.Find("House_2") is null, "an unwanted House_2 was made");
        Check.That(!result.Saved, "nothing changed, so nothing saved");
    }

    // 4: attribute-only change in a group level, then cancel
    [Test]
    public static void Qc04_AttributeEditInAGroupIsRevertedByCancel(RhinoDoc doc, Action<string> note)
    {
        int g = doc.Groups.Add("Pair");
        var a = doc.Objects.AddBrep(Box(0), Named("a", g));
        doc.Objects.AddBrep(Box(2), Named("b", g));
        Sessions.OpenGroup(doc, g);
        var obj = doc.Objects.FindId(a);
        var attrs = obj.Attributes.Duplicate();
        attrs.ObjectColor = System.Drawing.Color.Red;
        attrs.ColorSource = ObjectColorSource.ColorFromObject;
        doc.Objects.ModifyAttributes(obj, attrs, true);
        Sessions.Cancel(doc);
        Check.That(doc.Objects.FindId(a).Attributes.ColorSource == ObjectColorSource.ColorFromLayer, "colour edit survived Cancel");
    }

    // 4 (save side): the save of a group with only a colour change is reported as changed
    [Test]
    public static void Qc04b_AttributeEditInAGroupCountsAsAChange(RhinoDoc doc, Action<string> note)
    {
        int g = doc.Groups.Add("Pair");
        var a = doc.Objects.AddBrep(Box(0), Named("a", g));
        doc.Objects.AddBrep(Box(2), Named("b", g));
        Sessions.OpenGroup(doc, g);
        var obj = doc.Objects.FindId(a);
        var attrs = obj.Attributes.Duplicate();
        attrs.ObjectColor = System.Drawing.Color.Red;
        attrs.ColorSource = ObjectColorSource.ColorFromObject;
        doc.Objects.ModifyAttributes(obj, attrs, true);
        Check.That(Sessions.Save(doc).Saved, "Save did not count the colour edit as a change");
    }

    // 5
    [Test]
    public static void Qc05_UnlockInAChildAndHoldDoesNotMarkTheParentChanged(RhinoDoc doc, Action<string> note)
    {
        var s = House(doc);
        Sessions.OpenObject(doc, s.A, mode: OpenMode.Copy);
        var room2 = One(doc, "room2").Id;
        Sessions.OpenObject(doc, room2, mode: OpenMode.Copy);
        foreach (var id in All(doc).Where(o => o.Attributes.Mode == ObjectMode.Locked).Select(o => o.Id).ToList())
            doc.Objects.Unlock(id, true);
        Sessions.HoldOutside(doc);
        Sessions.Cancel(doc);
        Check.That(!Sessions.Save(doc).Saved, "the parent was rewritten after a mere unlock");
    }

    // 9
    [Test]
    public static void Qc09_AStaleSessionRecordIsRecoveredNotRefused(RhinoDoc doc, Action<string> note)
    {
        var d = Define(doc, "Chair", Item(Box(0), "seat"));
        var a = Insert(doc, d, Transform.Identity, "A");
        Sessions.OpenObject(doc, a, mode: OpenMode.Copy);
        var record = doc.Strings.GetValue(Sessions.RecordKey);
        Sessions.Cancel(doc);
        doc.Strings.SetString(Sessions.RecordKey, record);
        try { Sessions.OpenObject(doc, a, mode: OpenMode.Copy); }
        catch (BlockTreeException e) { throw new TestFailure("refused: " + e.Message); }
        Sessions.Cancel(doc);
    }

    // 11
    [Test]
    public static void Qc11_ReleasedMovedGroupMemberIsRestoredOnCancel(RhinoDoc doc, Action<string> note)
    {
        int g = doc.Groups.Add("Pair");
        var a = doc.Objects.AddBrep(Box(0), Named("a", g));
        doc.Objects.AddBrep(Box(2), Named("b", g));
        Sessions.OpenGroup(doc, g);
        Check.That(doc.Objects.Transform(a, Transform.Translation(0, 0, 5), true) != Guid.Empty, "move");
        Sessions.Release(doc, [One(doc, "a").Id]);
        Sessions.Cancel(doc);
        var z = One(doc, "a").Geometry.GetBoundingBox(true).Min.Z;
        Check.Equal(0.0, Math.Round(z, 6), "a was put back but stayed moved");
    }

    // 16/17
    [Test]
    public static void Qc17_AddingTheBlockItselfToAGroupLevelInsideItIsRefusedAtOnce(RhinoDoc doc, Action<string> note)
    {
        int g = doc.Groups.Add("Pair");
        var room = Define(doc, "Room", Item(Box(0), "a", g), Item(Box(2), "b", g));
        var other = Insert(doc, room, Transform.Translation(0, 20, 0), "other");
        var r = Insert(doc, room, Transform.Identity, "R");
        Sessions.OpenObject(doc, r, mode: OpenMode.Copy);
        var inner = One(doc, "a").Attributes.GetGroupList() is { Length: > 0 } list ? list[0] : -1;
        if (inner < 0) { note("group not kept in this Rhino; skipped"); Sessions.Cancel(doc); return; }
        Sessions.OpenGroup(doc, inner);
        bool refused = false;
        try { Sessions.Add(doc, [other]); } catch (BlockTreeException) { refused = true; }
        Sessions.CloseAll(doc, false);
        Check.That(refused, "Add accepted a placement of the block being edited into its own group");
    }

    // 19
    [Test]
    public static void Qc19_DrawnInAnInnerGroupDoesNotMakeTheOuterGroupChanged(RhinoDoc doc, Action<string> note)
    {
        int outer = doc.Groups.Add("Outer");
        int inner = doc.Groups.Add("Inner");
        doc.Objects.AddBrep(Box(0), Named("a", outer, inner));
        doc.Objects.AddBrep(Box(2), Named("b", outer, inner));
        doc.Objects.AddBrep(Box(4), Named("c", outer));
        Sessions.OpenGroup(doc, outer);
        Sessions.OpenGroup(doc, inner);
        doc.Objects.AddBrep(Box(50), Named("drawn"));
        Sessions.Save(doc);
        Check.That(!Sessions.Save(doc).Saved, "outer group reported changed with only the inner edit in it");
    }

    private static Transform MappingOf(InstanceDefinition d)
    {
        d.GetObjects()[0].GetTextureMapping(1, out Transform xf);
        return xf;
    }

    private static InstanceDefinition Mapped(RhinoDoc doc)
    {
        var block = Define(doc, "Mapped", Item(Box(0), "crate"));
        var member = block.GetObjects()[0];
        member.SetTextureMapping(1, Rhino.Render.TextureMapping.CreateBoxMapping(Plane.WorldXY,
            new Interval(0, 10), new Interval(0, 10), new Interval(0, 10), true));
        member.CommitChanges();
        return block;
    }

    // 6 and the origin choice: moving the origin moves the texture with its object
    [Test]
    public static void Qc06_MovingTheOriginKeepsTheTextureOnItsObject(RhinoDoc doc, Action<string> note)
    {
        var block = Mapped(doc);
        var placed = Insert(doc, block, Transform.Translation(0, 20, 0), "I");
        var worldBefore = doc.Objects.FindId(placed).Geometry.GetBoundingBox(true);
        Definitions.ChangeOrigin(doc, block, new Point3d(3, 0, 0));
        var after = doc.InstanceDefinitions.Find("Mapped");
        Check.Near(-3, MappingOf(after).M03, "mapping follows the contents");
        Check.Near(-3, after.GetObjects()[0].Geometry.GetBoundingBox(true).Min.X, "contents moved in the block");
        var worldAfter = doc.Objects.FindId(placed).Geometry.GetBoundingBox(true);
        Check.Near(worldBefore.Min.X, worldAfter.Min.X, "the object stays put in the model: x");
        Check.Near(worldBefore.Min.Y, worldAfter.Min.Y, "the object stays put in the model: y");
    }

    [Test]
    public static void Qc06b_MovingTheObjectsLeavesThePlacementsAndMovesTheTexture(RhinoDoc doc, Action<string> note)
    {
        var block = Mapped(doc);
        var placed = Insert(doc, block, Transform.Translation(0, 20, 0), "I");
        var xformBefore = ((InstanceObject)doc.Objects.FindId(placed)).InstanceXform;
        Definitions.ChangeOrigin(doc, block, new Point3d(3, 0, 0), OriginChange.MoveObjects);
        var after = doc.InstanceDefinitions.Find("Mapped");
        Check.Near(-3, MappingOf(after).M03, "mapping follows the contents");
        var xformAfter = ((InstanceObject)doc.Objects.FindId(placed)).InstanceXform;
        Check.Near(xformBefore.M03, xformAfter.M03, "placement unchanged: x");
        Check.Near(xformBefore.M13, xformAfter.M13, "placement unchanged: y");
        var box = doc.Objects.FindId(placed).Geometry.GetBoundingBox(true);
        Check.Near(-3, box.Min.X, "the object moved with the contents");
    }

    [Test]
    public static void Qc06c_OriginChoiceThroughASessionAndUndoOfIt(RhinoDoc doc, Action<string> note)
    {
        var block = Mapped(doc);
        var placed = Insert(doc, block, Transform.Identity, "I");
        Sessions.OpenObject(doc, placed, mode: OpenMode.Copy);
        Sessions.SetCurrentOrigin(doc, new Point3d(4, 0, 0), OriginChange.MoveObjects);
        Check.That(Sessions.Save(doc).Saved, "saved");
        var after = doc.InstanceDefinitions.Find("Mapped");
        Check.Near(-4, after.GetObjects()[0].Geometry.GetBoundingBox(true).Min.X, "contents moved");
        Check.Near(0, ((InstanceObject)doc.Objects.FindId(placed)).InstanceXform.M03, "placement stayed");
    }

    // 12A
    [Test]
    public static void Qc12_CancellingTheOuterLevelRemovesTheBlockAnInnerUniqueSaveMade(RhinoDoc doc, Action<string> note)
    {
        var s = House(doc);
        Sessions.OpenObject(doc, s.A, mode: OpenMode.Copy);
        Sessions.OpenObject(doc, One(doc, "room2").Id, mode: OpenMode.Copy);
        Sessions.MakeCurrentUnique(doc, "Study");
        Check.That(Sessions.Save(doc).Saved, "inner saved");
        Check.That(doc.InstanceDefinitions.Find("Study") is not null, "Study made by the save");
        Sessions.Cancel(doc);
        Check.That(doc.InstanceDefinitions.Find("Study") is null, "Study left behind by the cancelled edit");
        Check.Equal("House", Of(doc, s.A), "A unchanged");
        Check.Equal(2, doc.InstanceDefinitions.Find("Room").GetReferences(1).Length, "both rooms still use Room");
    }

    // 12, the other half: saving the outer level keeps what the inner one made
    [Test]
    public static void Qc12b_SavingTheOuterLevelKeepsTheBlockAndUsesIt(RhinoDoc doc, Action<string> note)
    {
        var s = House(doc);
        Sessions.OpenObject(doc, s.A, mode: OpenMode.Copy);
        Sessions.OpenObject(doc, One(doc, "room2").Id, mode: OpenMode.Copy);
        Sessions.MakeCurrentUnique(doc, "Study");
        Sessions.Save(doc);
        Sessions.Save(doc);
        Check.That(doc.InstanceDefinitions.Find("Study") is { } study && study.GetContainers().Any(c => !c.IsDeleted), "Study is used by a house");
        Check.Equal("House", Of(doc, s.B), "B still has the original house");
    }
}
