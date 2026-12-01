using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;
using static BlockTree.Tests.Scene;

namespace BlockTree.Tests;

/// <summary>Group levels, make unique, rename, origin, moving objects in and out, lock or hide.</summary>
public static class EditorTests
{
    // ------------------------------------------------------------ helpers

    private static List<RhinoObject> All(RhinoDoc doc)
        => doc.Objects.GetObjectList(new ObjectEnumeratorSettings { NormalObjects = true, LockedObjects = true, HiddenObjects = true }).ToList();

    private static RhinoObject One(RhinoDoc doc, string name)
        => All(doc).Where(o => o.IsNormal && o.Attributes.Name == name).ToList() is [var single]
            ? single
            : throw new TestFailure($"expected one editable '{name}', found {All(doc).Count(o => o.IsNormal && o.Attributes.Name == name)}");

    private static string Mode(RhinoDoc doc, Guid id) => doc.Objects.FindId(id)?.Attributes.Mode.ToString() ?? "gone";

    private static double Z(RhinoObject o) => Math.Round(o.Geometry.GetBoundingBox(true).Min.Z, 6);

    private static double X(RhinoObject o) => Math.Round(o.Geometry.GetBoundingBox(true).Min.X, 6);

    private static void Lift(RhinoDoc doc, string name, double by = 1)
        => Check.That(doc.Objects.Transform(One(doc, name).Id, Transform.Translation(0, 0, by), true) != Guid.Empty, "move " + name);

    private static string Members(RhinoDoc doc, int group)
        => string.Join(" ", All(doc).Where(o => (o.Attributes.GetGroupList() ?? []).Contains(group))
            .Select(o => o.Attributes.Name).Order());

    private static Guid Box_(RhinoDoc doc, double x, string name, params int[] groups)
        => doc.Objects.AddBrep(Box(x), Named(name, groups));

    private static void Clean(RhinoDoc doc)
    {
        Check.That(!Sessions.IsOpen(doc), "session closed");
        Check.That(string.IsNullOrEmpty(doc.Strings.GetValue(Sessions.RecordKey)), "record removed");
        Check.Equal(0, All(doc).Count(Tagged), "temporary objects");
        Check.Equal(0, All(doc).Count(o => o.IsHidden || o.IsLocked), "left hidden or locked");
    }

    // ------------------------------------------------------------ groups

    private static (int Group, Guid A, Guid B, Guid Free) Grouped(RhinoDoc doc)
    {
        int g = doc.Groups.Add("Pair");
        return (g, Box_(doc, 0, "a", g), Box_(doc, 2, "b", g), Box_(doc, 10, "free"));
    }

    [Test]
    public static void OpeningAGroupFreesItsMembersAndHoldsTheRest(RhinoDoc doc, Action<string> note)
    {
        var s = Grouped(doc);
        var level = Sessions.OpenGroup(doc, s.Group);
        Check.That(level.IsGroup && Sessions.CurrentObjects(doc).Count == 2, "group level with two members");
        Check.Equal(0, doc.Objects.FindId(s.A).Attributes.GroupCount, "a is out of the group");
        Check.Equal("Locked", Mode(doc, s.Free), "outside");
        Check.That(!Sessions.Save(doc).Saved, "nothing changed");
        Check.Equal("a b", Members(doc, s.Group), "regrouped");
        Check.Equal("Normal", Mode(doc, s.Free), "outside restored");
        Clean(doc);
    }

    [Test]
    public static void SavingAGroupKeepsEditsIdsAndTakesInNewObjects(RhinoDoc doc, Action<string> note)
    {
        var s = Grouped(doc);
        Sessions.OpenGroup(doc, s.Group);
        Lift(doc, "a");
        Box_(doc, 4, "new");
        var result = Sessions.Save(doc);
        Check.That(result.Saved, "saved");
        Check.Equal("a b new", Members(doc, s.Group), "members");
        Check.Equal(1.0, Z(doc.Objects.FindId(s.A)), "a kept its id and its move");
        Clean(doc);
    }

    [Test]
    public static void CancellingAGroupPutsMembersBack(RhinoDoc doc, Action<string> note)
    {
        var s = Grouped(doc);
        Sessions.OpenGroup(doc, s.Group);
        Lift(doc, "a");
        doc.Objects.Delete(s.B, true);
        Sessions.Cancel(doc);
        Check.Equal("a b", Members(doc, s.Group), "members");
        Check.Equal(0.0, Z(One(doc, "a")), "a back");
        Check.Equal(s.A, One(doc, "a").Id, "a has its id");
        note($"deleted member came back with its id: {One(doc, "b").Id == s.B}");
        Check.Equal(3, All(doc).Count, "object count");
        Clean(doc);
    }

    [Test]
    public static void NestedGroupsOpenOneAtATime(RhinoDoc doc, Action<string> note)
    {
        int inner = doc.Groups.Add("Inner"), outer = doc.Groups.Add("Outer");
        Box_(doc, 0, "a", inner, outer);
        Box_(doc, 2, "b", inner, outer);
        var c = Box_(doc, 4, "c", outer);
        Sessions.OpenGroup(doc, outer);
        Sessions.OpenGroup(doc, inner);
        Check.Equal("Locked", Mode(doc, c), "outer member outside the inner group");
        Lift(doc, "a");
        Sessions.Save(doc);
        Check.Equal("a b", Members(doc, inner), "inner regrouped");
        Check.Equal("Normal", Mode(doc, c), "c editable again");
        Sessions.Cancel(doc); // the saved inner edit stays
        Check.Equal(1.0, Z(One(doc, "a")), "inner edit kept");
        Check.Equal("a b c", Members(doc, outer), "outer");
        Check.Equal("a b", Members(doc, inner), "inner");
        Clean(doc);
    }

    [Test]
    public static void AGroupInsideABlockIsSavedIntoTheBlock(RhinoDoc doc, Action<string> note)
    {
        int g = doc.Groups.Add("Pair");
        var d = Define(doc, "Set", Item(Box(0), "a", g), Item(Box(2), "b", g), Item(Box(10), "c"));
        var id = Insert(doc, d, Transform.Identity, "s");
        Sessions.OpenObject(doc, id, mode: OpenMode.Copy);
        var group = One(doc, "a").Attributes.GetGroupList()[0];
        Sessions.OpenGroup(doc, group);
        Lift(doc, "a");
        Box_(doc, 4, "new");
        Sessions.Save(doc);
        Check.That(Sessions.Save(doc).Saved, "block saved");
        var stored = doc.InstanceDefinitions.Find("Set").GetObjects();
        Check.Equal("a:1:1 b:0:1 c:0:0 new:0:1", string.Join(" ", stored.OrderBy(o => o.Attributes.Name)
            .Select(o => $"{o.Attributes.Name}:{(o.Attributes.Name == "new" ? 0 : Z(o))}:{o.Attributes.GroupCount}")), "stored");
        Clean(doc);
    }

    [Test]
    public static void CancellingAGroupInsideABlockLeavesTheBlockAlone(RhinoDoc doc, Action<string> note)
    {
        int g = doc.Groups.Add("Pair");
        var d = Define(doc, "Set", Item(Box(0), "a", g), Item(Box(2), "b", g));
        var id = Insert(doc, d, Transform.Identity, "s");
        Sessions.OpenObject(doc, id, mode: OpenMode.Copy);
        Sessions.OpenGroup(doc, One(doc, "a").Attributes.GetGroupList()[0]);
        Lift(doc, "a");
        Sessions.Cancel(doc);
        Check.That(!Sessions.Save(doc).Saved, "nothing to save");
        Clean(doc);
    }

    [Test]
    public static void AGroupInALazyBlockOpensWhole(RhinoDoc doc, Action<string> note)
    {
        int g = doc.Groups.Add("Pair");
        var d = Define(doc, "Set", Item(Box(0), "a", g), Item(Box(2), "b", g), Item(Box(10), "c"));
        var id = Insert(doc, d, Transform.Identity, "s");
        Sessions.OpenObject(doc, id, mode: OpenMode.Lazy);
        var picked = Sessions.Extract(doc, [0])[0];
        Sessions.OpenGroup(doc, doc.Objects.FindId(picked).Attributes.GetGroupList()[0]);
        Check.Equal(2, Sessions.CurrentObjects(doc).Count, "both members copied out");
        Lift(doc, "b");
        Sessions.Save(doc);
        Check.That(Sessions.Save(doc).Saved, "block saved");
        var stored = doc.InstanceDefinitions.Find("Set").GetObjects();
        Check.Equal(3, stored.Length, "count");
        Check.Equal(1.0, Z(stored.Single(o => o.Attributes.Name == "b")), "b moved");
        Check.Equal(2, stored.Count(o => o.Attributes.GroupCount == 1), "still grouped");
        Clean(doc);
    }

    [Test]
    public static void ABlockInsideAGroupCanBeOpened(RhinoDoc doc, Action<string> note)
    {
        var d = Define(doc, "Chair", Item(Box(0), "seat"));
        int g = doc.Groups.Add("Set");
        var chair = doc.Objects.AddInstanceObject(d.Index, Transform.Translation(5, 0, 0), Named("chair", g));
        Box_(doc, 0, "a", g);
        Sessions.OpenGroup(doc, g);
        Sessions.OpenObject(doc, chair, mode: OpenMode.Copy);
        Lift(doc, "seat");
        Check.That(Sessions.Save(doc).Saved, "block saved");
        Sessions.Cancel(doc); // the saved block edit stays
        Check.Equal(1.0, Z(doc.InstanceDefinitions.Find("Chair").GetObjects()[0]), "chair kept its edit");
        Check.Equal("a chair", Members(doc, g), "group");
        Clean(doc);
    }

    [Test]
    public static void AGroupSessionSavedWithTheFileIsRepaired(RhinoDoc doc, Action<string> note)
    {
        var s = Grouped(doc);
        Sessions.SaveBlocksWithFile = false;
        try
        {
            Sessions.OpenGroup(doc, s.Group);
            using var reopened = Reopen(doc);
            Sessions.Cancel(doc);
            Check.That(Sessions.Recover(reopened) >= 0, "recover");
            var group = reopened.Groups.Find("Pair");
            Check.Equal("a b", Members(reopened, group), "regrouped");
            Check.Equal(0, All(reopened).Count(o => o.IsHidden || o.IsLocked), "nothing left held");
        }
        finally { Sessions.SaveBlocksWithFile = true; }
    }

    // ------------------------------------------------------------ make unique, rename, origin

    private static (InstanceDefinition Room, InstanceDefinition House, Guid A, Guid B) House(RhinoDoc doc)
    {
        var room = Define(doc, "Room", Item(Box(0), "table"));
        var house = Define(doc, "House", Place(room, Transform.Identity, "room1"),
            Place(room, Transform.Translation(10, 0, 0), "room2"), Item(Box(-5), "wall"));
        var a = Insert(doc, house, Transform.Identity, "A");
        var b = Insert(doc, house, Transform.Translation(0, 50, 0), "B");
        return (room, house, a, b);
    }

    private static string Of(RhinoDoc doc, Guid instance) => ((InstanceObject)doc.Objects.FindId(instance)).InstanceDefinition.Name;

    [Test]
    public static void MakeUniqueWhileEditingChangesOnlyThisPlacement(RhinoDoc doc, Action<string> note)
    {
        var d = Define(doc, "Chair", Item(Box(0), "seat"));
        var a = Insert(doc, d, Transform.Identity, "A");
        var b = Insert(doc, d, Transform.Translation(5, 0, 0), "B");
        Sessions.OpenObject(doc, a, mode: OpenMode.Copy);
        Check.Equal(1, Sessions.CurrentOtherUses(doc), "other uses");
        Check.Equal("Chair_2", Sessions.SuggestUniqueName(doc), "suggested");
        Sessions.MakeCurrentUnique(doc, "Tall chair");
        Lift(doc, "seat");
        var result = Sessions.Save(doc);
        Check.Equal("Tall chair", result.Block, "result");
        Check.Equal("Tall chair", Of(doc, a), "A");
        Check.Equal("Chair", Of(doc, b), "B");
        Check.Equal(0.0, Z(doc.InstanceDefinitions.Find("Chair").GetObjects()[0]), "original untouched");
        Check.Equal(1.0, Z(doc.InstanceDefinitions.Find("Tall chair").GetObjects()[0]), "copy edited");
        Clean(doc);
    }

    [Test]
    public static void MakeUniqueWithoutEditsStillMakesTheBlock(RhinoDoc doc, Action<string> note)
    {
        var d = Define(doc, "Chair", Item(Box(0), "seat"));
        var a = Insert(doc, d, Transform.Identity, "A");
        Insert(doc, d, Transform.Translation(5, 0, 0), "B");
        Sessions.OpenObject(doc, a, mode: OpenMode.Lazy);
        Sessions.MakeCurrentUnique(doc, "Own");
        Check.That(Sessions.Save(doc).Saved, "saved");
        Check.Equal("Own", Of(doc, a), "A");
        Check.Equal(1, doc.InstanceDefinitions.Find("Own").ObjectCount, "contents");
        Clean(doc);
    }

    [Test]
    public static void CancelForgetsMakeUnique(RhinoDoc doc, Action<string> note)
    {
        var d = Define(doc, "Chair", Item(Box(0), "seat"));
        var a = Insert(doc, d, Transform.Identity, "A");
        Insert(doc, d, Transform.Translation(5, 0, 0), "B");
        Sessions.OpenObject(doc, a, mode: OpenMode.Copy);
        Sessions.MakeCurrentUnique(doc, "Own");
        Sessions.Cancel(doc);
        Check.Equal("Chair", Of(doc, a), "A");
        Check.That(doc.InstanceDefinitions.Find("Own") is null, "no new block");
        Clean(doc);
    }

    [Test]
    public static void MakeUniqueTwoLevelsDownLeavesTheOtherBuildingAlone(RhinoDoc doc, Action<string> note)
    {
        var s = House(doc);
        Sessions.OpenObject(doc, s.A, mode: OpenMode.Copy);
        var room2 = All(doc).Single(o => o.IsNormal && o.Attributes.Name == "room2").Id;
        Sessions.OpenObject(doc, room2, mode: OpenMode.Copy);
        var others = Sessions.MakeCurrentUnique(doc, "Study");
        Check.Equal("House_2", string.Join(",", others), "the building above is copied too");
        Lift(doc, "table");
        Sessions.Save(doc);
        Sessions.Save(doc);
        Check.Equal("House_2", Of(doc, s.A), "A");
        Check.Equal("House", Of(doc, s.B), "B");
        string Rooms(string house) => string.Join(" ", doc.InstanceDefinitions.Find(house).GetObjects()
            .OfType<InstanceObject>().Select(o => o.InstanceDefinition.Name));
        Check.Equal("Room Study", Rooms("House_2"), "edited building");
        Check.Equal("Room Room", Rooms("House"), "other building");
        Check.Equal(0.0, Z(doc.InstanceDefinitions.Find("Room").GetObjects()[0]), "original room");
        Check.Equal(1.0, Z(doc.InstanceDefinitions.Find("Study").GetObjects()[0]), "study");
        Clean(doc);
    }

    [Test]
    public static void ABlockTwiceInsideOneBlockCountsAsTwoPlaces(RhinoDoc doc, Action<string> note)
    {
        var room = Define(doc, "Room", Item(Box(0), "table"));
        var house = Define(doc, "House", Place(room, Transform.Identity, "room1"),
            Place(room, Transform.Translation(10, 0, 0), "room2"));
        var a = Insert(doc, house, Transform.Identity, "A");
        Check.Equal(2, Definitions.Occurrences(doc.InstanceDefinitions[room.Index]), "places");
        Check.That(Definitions.IsShared(doc.InstanceDefinitions[room.Index]), "shared");
        Check.That(!Definitions.IsShared(doc.InstanceDefinitions[house.Index]), "the house is not");
        Insert(doc, house, Transform.Translation(0, 50, 0), "B");
        Check.Equal(4, Definitions.Occurrences(doc.InstanceDefinitions[room.Index]), "two houses");
        doc.Objects.Delete(doc.Objects.GetObjectList(ObjectType.InstanceReference).First(o => o.Attributes.Name == "B").Id, true);

        Sessions.OpenObject(doc, a, mode: OpenMode.Copy);
        Check.Equal(0, Sessions.CurrentOtherUses(doc), "the house is used here only");
        Sessions.OpenObject(doc, One(doc, "room1").Id, mode: OpenMode.Copy);
        Check.Equal(1, Sessions.CurrentOtherUses(doc), "the other room");
        Sessions.MakeCurrentUnique(doc, "Study");
        Lift(doc, "table");
        Sessions.Save(doc);
        Sessions.Save(doc);
        Check.Equal("Study Room", string.Join(" ", doc.InstanceDefinitions.Find("House").GetObjects()
            .OfType<InstanceObject>().Select(o => o.InstanceDefinition.Name)), "only the first room changed");
        Check.Equal(0.0, Z(doc.InstanceDefinitions.Find("Room").GetObjects()[0]), "room untouched");
        Clean(doc);
    }

    [Test]
    public static void ABlockUsedOnceIsOnlyRenamedByMakeUnique(RhinoDoc doc, Action<string> note)
    {
        var d = Define(doc, "Chair", Item(Box(0), "seat"));
        var a = Insert(doc, d, Transform.Identity, "A");
        Sessions.OpenObject(doc, a, mode: OpenMode.Copy);
        Check.Equal(0, Sessions.CurrentOtherUses(doc), "unique already");
        Sessions.MakeCurrentUnique(doc, "Stool");
        Check.That(Sessions.Save(doc).Saved, "saved");
        Check.Equal("Stool", Of(doc, a), "renamed");
        Check.That(doc.InstanceDefinitions.Find("Chair") is null, "one block only");
        Clean(doc);
    }

    [Test]
    public static void RenameIsAppliedOnSaveAndRefusesTakenNames(RhinoDoc doc, Action<string> note)
    {
        var d = Define(doc, "Chair", Item(Box(0), "seat"));
        Define(doc, "Taken", Item(Box(0), "x"));
        var a = Insert(doc, d, Transform.Identity, "A");
        Sessions.OpenObject(doc, a, mode: OpenMode.Copy);
        Check.Throws<BlockTreeException>(() => Sessions.RenameCurrent(doc, "Taken"), "taken name");
        Sessions.RenameCurrent(doc, "Seat");
        Check.Equal("Chair", doc.InstanceDefinitions.FindId(d.Id).Name, "not yet");
        Sessions.Save(doc);
        Check.Equal("Seat", Of(doc, a), "renamed");
        Clean(doc);
    }

    [Test]
    public static void MovingTheOriginLeavesEverythingWhereItIs(RhinoDoc doc, Action<string> note)
    {
        var room = Define(doc, "Room", Item(Box(0), "table"));
        var house = Define(doc, "House", Place(room, Transform.Translation(10, 0, 0), "room"), Item(Box(-5), "wall"));
        var h = Insert(doc, house, Transform.Translation(100, 0, 0), "H");
        var loose = Insert(doc, room, Transform.Translation(0, 40, 0) * Transform.Rotation(Math.PI / 2, Point3d.Origin), "loose");
        var held = Insert(doc, room, Transform.Translation(0, 80, 0), "held");
        doc.Objects.Lock(held, true);

        List<string> World()
        {
            var tree = new Tree(doc);
            return new[] { h, loose, held }.SelectMany(id => tree.Walk(tree.Top(id)).Where(n => !n.IsBlock)
                .Select(n => n.Object.Geometry.GetBoundingBox(n.ToWorld))
                .Select(b => $"{b.Min.X:0.###},{b.Min.Y:0.###},{b.Min.Z:0.###}")).ToList();
        }

        var before = World();
        Sessions.OpenObject(doc, h, mode: OpenMode.Copy);
        Sessions.OpenObject(doc, All(doc).Single(o => o.IsNormal && o.Attributes.Name == "room").Id, mode: OpenMode.Copy);
        Sessions.SetCurrentOrigin(doc, new Point3d(111, 1, 0)); // the table's corner (110,0,0) plus one
        Sessions.Save(doc);
        Sessions.Save(doc);

        Check.Equal(string.Join(" | ", before), string.Join(" | ", World()), "world positions");
        var corner = doc.InstanceDefinitions.Find("Room").GetObjects()[0].Geometry.GetBoundingBox(true).Min;
        Check.Near(-1, corner.X, "contents shifted x", 1e-6);
        Check.Near(-1, corner.Y, "contents shifted y", 1e-6);
        var origin = new Point3d(0, 0, 0);
        origin.Transform(((InstanceObject)doc.Objects.FindId(held)).InstanceXform);
        Check.Near(81, origin.Y, "the locked placement's origin moved", 1e-6);
        Check.Equal("Locked", Mode(doc, held), "still locked");
        doc.Objects.Unlock(held, true);
        Clean(doc);
    }

    // ------------------------------------------------------------ in, out, lock or hide

    [Test]
    public static void ObjectsCanBeMovedIntoABlockAndCancelBringsThemBack(RhinoDoc doc, Action<string> note)
    {
        var d = Define(doc, "Set", Item(Box(0), "a"));
        var id = Insert(doc, d, Transform.Translation(100, 0, 0), "s");
        var outside = Box_(doc, 105, "chair");

        Sessions.OpenObject(doc, id, mode: OpenMode.Copy);
        using (Sessions.RevealOutside(doc)) Check.Equal("Normal", Mode(doc, outside), "pickable while revealed");
        Check.Equal("Locked", Mode(doc, outside), "held again");
        Sessions.Add(doc, [outside]);
        Check.Equal("Hidden", Mode(doc, outside), "original hidden");
        Sessions.Cancel(doc);
        Check.Equal("Normal", Mode(doc, outside), "back");
        Check.Equal(1, doc.InstanceDefinitions.Find("Set").ObjectCount, "block unchanged");
        Check.Equal(2, All(doc).Count, "no leftovers");

        Sessions.OpenObject(doc, id, mode: OpenMode.Copy);
        Sessions.Add(doc, [outside]);
        Sessions.Save(doc);
        Check.That(doc.Objects.FindId(outside) is null or { IsDeleted: true }, "original gone");
        var stored = doc.InstanceDefinitions.Find("Set").GetObjects();
        Check.Equal(5.0, X(stored.Single(o => o.Attributes.Name == "chair")), "stored in block coordinates");
        Clean(doc);
    }

    [Test]
    public static void ABlockCannotBeAddedToItself(RhinoDoc doc, Action<string> note)
    {
        var d = Define(doc, "Set", Item(Box(0), "a"));
        var a = Insert(doc, d, Transform.Identity, "A");
        var b = Insert(doc, d, Transform.Translation(5, 0, 0), "B");
        Sessions.OpenObject(doc, a, mode: OpenMode.Copy);
        Check.Throws<BlockTreeException>(() => Sessions.Add(doc, [b]), "recursion");
        Check.Equal("Locked", Mode(doc, b), "untouched");
        Sessions.Cancel(doc);
        Clean(doc);
    }

    [Test]
    public static void ObjectsCanBeMovedOutOfABlock(RhinoDoc doc, Action<string> note)
    {
        var d = Define(doc, "Set", Item(Box(0), "a"), Item(Box(2), "b"));
        var id = Insert(doc, d, Transform.Translation(100, 0, 0), "s");
        foreach (var mode in new[] { OpenMode.Copy, OpenMode.Lazy })
        {
            Sessions.OpenObject(doc, id, mode: mode);
            if (mode == OpenMode.Lazy) Sessions.Extract(doc, [1]);
            Sessions.Release(doc, [One(doc, "b").Id]);
            Sessions.Cancel(doc);
            Check.Equal(1, All(doc).Count, $"{mode}: cancel leaves nothing outside");
            Check.Equal(2, doc.InstanceDefinitions.Find("Set").ObjectCount, $"{mode}: block whole");
        }
        Sessions.OpenObject(doc, id, mode: OpenMode.Copy);
        Sessions.Release(doc, [One(doc, "b").Id]);
        Sessions.Save(doc);
        Check.Equal(102.0, X(One(doc, "b")), "outside, in place");
        Check.Equal("a", string.Join(" ", Names(doc.InstanceDefinitions.Find("Set"))), "left in block");
        Clean(doc);
    }

    [Test]
    public static void MovingOutOfAnInnerBlockPutsItInTheOuterOne(RhinoDoc doc, Action<string> note)
    {
        var inner = Define(doc, "Inner", Item(Box(0), "a"), Item(Box(2), "b"));
        var outer = Define(doc, "Outer", Place(inner, Transform.Translation(10, 0, 0), "in"));
        var id = Insert(doc, outer, Transform.Identity, "o");
        Sessions.OpenObject(doc, id, mode: OpenMode.Copy);
        Sessions.OpenObject(doc, One(doc, "in").Id, mode: OpenMode.Copy);
        Sessions.Release(doc, [One(doc, "b").Id]);
        Sessions.Save(doc);
        Sessions.Save(doc);
        Check.Equal("a", string.Join(" ", Names(doc.InstanceDefinitions.Find("Inner"))), "inner");
        var stored = doc.InstanceDefinitions.Find("Outer").GetObjects();
        Check.Equal(12.0, X(stored.Single(o => o.Attributes.Name == "b")), "outer holds it in place");
        Clean(doc);
    }

    [Test]
    public static void ObjectsCanMoveInAndOutOfAGroup(RhinoDoc doc, Action<string> note)
    {
        var s = Grouped(doc);
        Sessions.OpenGroup(doc, s.Group);
        Sessions.Add(doc, [s.Free]);
        Sessions.Release(doc, [s.B]);
        Sessions.Cancel(doc);
        Check.Equal("a b", Members(doc, s.Group), "cancelled");
        Check.Equal(3, All(doc).Count, "no leftovers");
        Clean(doc);
        Sessions.OpenGroup(doc, s.Group);
        Sessions.Add(doc, [s.Free]);
        Sessions.Release(doc, [s.B]);
        Sessions.Save(doc);
        Check.Equal("a free", Members(doc, s.Group), "saved");
        Clean(doc);
    }

    [Test]
    public static void LockAndHideCanBeSwitchedWhileOpen(RhinoDoc doc, Action<string> note)
    {
        var d = Define(doc, "Set", Item(Box(0), "a"));
        var id = Insert(doc, d, Transform.Identity, "s");
        var free = Box_(doc, 5, "free");
        Sessions.OpenObject(doc, id, mode: OpenMode.Copy);
        Check.Equal("Locked", Mode(doc, free), "locked");
        Sessions.SetOutside(doc, Outside.Hide);
        Check.Equal("Hidden", Mode(doc, free), "hidden");
        Sessions.SetOutside(doc, Outside.Lock);
        Check.Equal("Locked", Mode(doc, free), "locked again");
        Check.That(!Sessions.Save(doc).Saved, "no edit");
        Clean(doc);
    }

    [Test]
    public static void ObjectsDrawnBeforeAPickInALazyLevelStillGoIn(RhinoDoc doc, Action<string> note)
    {
        var d = Define(doc, "Set", Item(Box(0), "a"), Item(Box(2), "b"));
        var id = Insert(doc, d, Transform.Identity, "s");
        Sessions.OpenObject(doc, id, mode: OpenMode.Lazy);
        Box_(doc, 6, "drawn");
        Sessions.Extract(doc, [0]);
        Sessions.Save(doc);
        Check.Equal("a b drawn", string.Join(" ", Names(doc.InstanceDefinitions.Find("Set")).Order()), "contents");
        Clean(doc);
    }
}
