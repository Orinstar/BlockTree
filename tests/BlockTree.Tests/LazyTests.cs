using System.Diagnostics;
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;
using static BlockTree.Tests.Scene;

namespace BlockTree.Tests;

public static class LazyTests
{
    private static (Guid A, Guid Free, InstanceDefinition Room, InstanceDefinition Building) Build(RhinoDoc doc)
    {
        var room = Define(doc, "Room", Item(Box(0), "seat"), Item(Box(0, 0, 3), "lamp"), Item(Box(5), "table"));
        var building = Define(doc, "Building", Place(room, Transform.Identity, "room1"),
            Place(room, Transform.Translation(10, 0, 0), "room2"), Item(Box(-5), "wall"));
        var a = Insert(doc, building, Transform.Translation(0, 0, 20), "A");
        var free = doc.Objects.AddBrep(Box(100), Named("free"));
        return (a, free, room, building);
    }

    private static int Temporaries(RhinoDoc doc)
        => doc.Objects.GetObjectList(new ObjectEnumeratorSettings { NormalObjects = true, LockedObjects = true, HiddenObjects = true })
            .Count(Tagged);

    private static string Layers(InstanceDefinition d, RhinoDoc doc)
        => string.Join(" ", d.GetObjects().Select(o => doc.Layers[o.Attributes.LayerIndex].Name));

    private static void CheckClean(RhinoDoc doc, Guid a, Guid free)
    {
        Check.That(!Sessions.IsOpen(doc), "session closed");
        Check.Equal(0, Temporaries(doc), "temporary objects left");
        Check.Equal("Normal", doc.Objects.FindId(a).Attributes.Mode.ToString(), "block");
        Check.Equal("Normal", doc.Objects.FindId(free).Attributes.Mode.ToString(), "outside object");
        Check.Equal(-1, doc.Layers.FindByFullPath(Sessions.HiddenLayerName, -1), "hidden layer removed");
        Check.That(string.IsNullOrEmpty(doc.Strings.GetValue(Sessions.RecordKey)), "record removed");
    }

    [Test]
    public static void LazyOpenCopiesNothingAndKeepsTheBlockOnScreen(RhinoDoc doc, Action<string> note)
    {
        var (a, free, _, building) = Build(doc);
        var ids = building.GetObjects().Select(o => o.Id).ToArray();
        var level = Sessions.OpenObject(doc, a, mode: OpenMode.Lazy);
        Check.That(level.Lazy, "lazy");
        Check.Equal(0, Temporaries(doc), "nothing copied");
        Check.Equal("Locked", Mode(doc, a), "block still shown, and not selectable");
        Check.Equal("Locked", doc.Objects.FindId(free).Attributes.Mode.ToString(), "outside locked");
        Check.That(!Sessions.Save(doc).Saved, "nothing written");
        Check.That(ids.SequenceEqual(doc.InstanceDefinitions.Find("Building").GetObjects().Select(o => o.Id)), "block untouched");
        CheckClean(doc, a, free);
    }

    private static string Mode(RhinoDoc doc, Guid id) => doc.Objects.FindId(id).Attributes.Mode.ToString();

    [Test]
    public static void ABlockOpenedInsideALazyLevelHasOnlyItsCopies(RhinoDoc doc, Action<string> note)
    {
        var (a, free, _, _) = Build(doc);
        Sessions.OpenObject(doc, a, mode: OpenMode.Lazy);
        var room2 = Sessions.Extract(doc, [1]).Single();
        Sessions.OpenObject(doc, room2, mode: OpenMode.Copy);
        var hidden = Sessions.HiddenLayerName;
        Check.Equal($"Default {hidden} Default", Layers(doc.InstanceDefinitions.Find("Building"), doc), "the open block's original hidden");
        Check.Equal("Locked", Mode(doc, a), "the block around it locked like everything else");
        Sessions.SetOutside(doc, Outside.Hide);
        Check.Equal("Hidden", Mode(doc, a), "hidden with everything else");
        Sessions.SetOutside(doc, Outside.Lock);
        Check.Equal("Locked", Mode(doc, a), "locked again");
        Sessions.Save(doc);
        Check.Equal("Locked", Mode(doc, a), "back in the lazy level");
        Check.Equal("Normal", Mode(doc, room2), "the copy is editable again");
        Check.That(!Sessions.Save(doc).Saved, "nothing changed");
        Check.Equal("Default Default Default", Layers(doc.InstanceDefinitions.Find("Building"), doc), "layers restored");
        CheckClean(doc, a, free);
    }

    [Test]
    public static void ABlockOpenedHiddenInsideALazyLevelComesBackLocked(RhinoDoc doc, Action<string> note)
    {
        var (a, free, _, _) = Build(doc);
        Sessions.OpenObject(doc, a, outside: Outside.Hide, mode: OpenMode.Lazy);
        Sessions.OpenObject(doc, Sessions.Extract(doc, [1]).Single(), mode: OpenMode.Copy);
        Check.Equal("Hidden", Mode(doc, a), "hidden below");
        Sessions.Cancel(doc);
        Check.Equal("Locked", Mode(doc, a), "locked again");
        Sessions.Cancel(doc);
        CheckClean(doc, a, free);
    }

    [Test]
    public static void SwitchingOutsideKeepsTheLazyBlockLocked(RhinoDoc doc, Action<string> note)
    {
        var (a, free, _, _) = Build(doc);
        Sessions.OpenObject(doc, a, mode: OpenMode.Lazy);
        Sessions.SetOutside(doc, Outside.Hide);
        Check.Equal("Locked", Mode(doc, a), "after hiding the rest");
        using (Sessions.RevealOutside(doc)) Check.Equal("Locked", Mode(doc, a), "while the rest is revealed");
        Check.Equal("Locked", Mode(doc, a), "afterwards");
        Sessions.Cancel(doc);
        CheckClean(doc, a, free);
    }

    [Test]
    public static void PickedObjectIsEditedAndSaved(RhinoDoc doc, Action<string> note)
    {
        var (a, free, _, _) = Build(doc);
        Sessions.OpenObject(doc, a);                                    // building, copy mode (small)
        var room1 = doc.Objects.GetObjectList(ObjectType.InstanceReference).Single(o => o.IsNormal && o.Attributes.Name == "room1");
        Sessions.OpenObject(doc, room1.Id, mode: OpenMode.Lazy);
        var lamp = Sessions.Extract(doc, [1]).Single();
        Check.Equal(1, Temporaries(doc) - 3, "one object copied out (plus the building's three)");
        Check.Equal("Default Default Default", Layers(doc.InstanceDefinitions.Find("Room"), doc), "picking alone leaves the block untouched");
        Check.Equal(23, doc.Objects.FindId(lamp).Geometry.GetBoundingBox(true).Min.Z, "copy placed in world");
        doc.Objects.Transform(lamp, Transform.Translation(0, 0, 1), true);
        Check.Equal(1, Sessions.Refresh(doc), "moved copy's original hidden");
        Check.Equal("Default " + Sessions.HiddenLayerName + " Default", Layers(doc.InstanceDefinitions.Find("Room"), doc), "lamp hidden in block");
        Check.Equal(0, Sessions.Refresh(doc), "nothing more to hide");
        Check.That(Sessions.Save(doc).Saved, "room saved");
        Sessions.Save(doc);
        var room = doc.InstanceDefinitions.Find("Room");
        Check.Equal("seat lamp table", string.Join(" ", Names(room)), "order kept");
        Check.Near(4, room.GetObjects()[1].Geometry.GetBoundingBox(true).Min.Z, "lamp moved");
        Check.Equal("Default Default Default", Layers(room, doc), "layers restored");
        CheckClean(doc, a, free);
    }

    [Test]
    public static void PickedButUnchangedOnlyRestoresLayers(RhinoDoc doc, Action<string> note)
    {
        var (a, free, room, _) = Build(doc);
        var root = Insert(doc, room, Transform.Identity, "loose room");
        var ids = room.GetObjects().Select(o => o.Id).ToArray();
        Sessions.OpenObject(doc, root, mode: OpenMode.Lazy);
        Sessions.Extract(doc, [0, 2]);
        Check.That(!Sessions.Save(doc).Saved, "nothing written");
        var after = doc.InstanceDefinitions.Find("Room");
        Check.Equal("Default Default Default", Layers(after, doc), "layers restored");
        Check.That(ids.SequenceEqual(after.GetObjects().Select(o => o.Id)), "no rewrite");
        CheckClean(doc, a, free);
    }

    [Test]
    public static void CancelPutsEverythingBack(RhinoDoc doc, Action<string> note)
    {
        var (a, free, room, _) = Build(doc);
        var root = Insert(doc, room, Transform.Identity, "loose room");
        Sessions.OpenObject(doc, root, mode: OpenMode.Lazy);
        var seat = Sessions.Extract(doc, [0]).Single();
        doc.Objects.Delete(seat, true);
        doc.Objects.AddBrep(Box(9), Named("added"));
        Check.That(!Sessions.Cancel(doc).Saved, "cancelled");
        var after = doc.InstanceDefinitions.Find("Room");
        Check.Equal("seat lamp table", string.Join(" ", Names(after)), "contents unchanged");
        Check.Equal("Default Default Default", Layers(after, doc), "layers restored");
        Check.That(!doc.Objects.GetObjectList(ObjectType.Brep).Any(o => o.Attributes.Name == "added"), "the object drawn in the level is gone with the cancel");
        CheckClean(doc, a, free);
    }

    [Test]
    public static void APathEndingAtAPlainObjectIsRefused(RhinoDoc doc, Action<string> note)
    {
        var (a, free, _, _) = Build(doc);
        Check.Throws<BlockTreeException>(() => Sessions.Open(doc, new BlockPath(a, 1, 2), mode: OpenMode.Lazy), "table is not a block");
        CheckClean(doc, a, free);
    }

    [Test]
    public static void OpeningANestedBlockThroughALazyLevel(RhinoDoc doc, Action<string> note)
    {
        var (a, free, _, _) = Build(doc);
        Sessions.Open(doc, new BlockPath(a, 1), mode: OpenMode.Lazy);     // building lazy, then room2 lazy
        var levels = Sessions.Levels(doc);
        Check.Equal(2, levels.Count, "two levels");
        Check.That(levels.All(l => l.Lazy), "both lazy");
        Check.Equal(1, Temporaries(doc), "only room2 copied out of the building");
        var table = Sessions.Extract(doc, [2]).Single();
        Check.Near(15, doc.Objects.FindId(table).Geometry.GetBoundingBox(true).Min.X, "table in world (room2 at x 10)");
        doc.Objects.Transform(table, Transform.Translation(0, 1, 0), true);
        Sessions.CloseAll(doc, save: true);
        Check.Near(1, doc.InstanceDefinitions.Find("Room").GetObjects()[2].Geometry.GetBoundingBox(true).Min.Y, "table moved");
        Check.Equal("room1 room2 wall", string.Join(" ", Names(doc.InstanceDefinitions.Find("Building"))), "building unchanged");
        CheckClean(doc, a, free);
    }

    [Test]
    public static void AddedObjectGoesIntoALazyLevel(RhinoDoc doc, Action<string> note)
    {
        var (a, free, room, _) = Build(doc);
        var root = Insert(doc, room, Transform.Translation(50, 0, 0), "loose room");
        Sessions.OpenObject(doc, root, mode: OpenMode.Lazy);
        doc.Objects.AddBrep(Box(58), Named("added"));
        Check.That(Sessions.Save(doc).Saved, "saved");
        var after = doc.InstanceDefinitions.Find("Room");
        Check.Equal("seat lamp table added", string.Join(" ", Names(after)), "contents");
        Check.Near(8, after.GetObjects()[3].Geometry.GetBoundingBox(true).Min.X, "stored in block coordinates");
        CheckClean(doc, a, free);
    }

    [Test]
    public static void FileSavedMidLazyEditIsRepaired(RhinoDoc doc, Action<string> note)
    {
        var (a, free, room, _) = Build(doc);
        var root = Insert(doc, room, Transform.Identity, "loose room");
        Sessions.OpenObject(doc, root, mode: OpenMode.Lazy);
        doc.Objects.Delete(Sessions.Extract(doc, [1]).Single(), true);
        Sessions.Refresh(doc);
        using var reopened = Reopen(doc);
        Sessions.Cancel(doc);
        Check.Equal(Sessions.HiddenLayerName, reopened.Layers[reopened.InstanceDefinitions.Find("Room").GetObjects()[1].Attributes.LayerIndex].Name,
            "saved file has the lamp on the hidden layer");
        Check.Equal("Locked", Mode(reopened, root), "saved file has the block locked");
        Check.Equal(1, Sessions.Recover(reopened), "level recovered");
        Check.Equal("Normal", Mode(reopened, root), "block released");
        Check.Equal("Default Default Default", Layers(reopened.InstanceDefinitions.Find("Room"), reopened), "layers restored");
        CheckClean(reopened, a, free);
    }

    [Test]
    public static void AutoChoosesByBlockSize(RhinoDoc doc, Action<string> note)
    {
        var (a, _, room, _) = Build(doc);
        int before = Sessions.LazyThreshold;
        try
        {
            Sessions.LazyThreshold = 3;
            Check.That(Sessions.OpenObject(doc, a).Lazy, "3 objects: lazy");
            Sessions.Cancel(doc);
            Sessions.LazyThreshold = 4;
            Check.That(!Sessions.OpenObject(doc, a).Lazy, "3 objects under 4: copy");
            Sessions.Cancel(doc);
        }
        finally { Sessions.LazyThreshold = before; }
    }

    [Test]
    public static void SpeedOfALazySessionOnALargeBlock(RhinoDoc doc, Action<string> note)
    {
        var skin = Define(doc, "Skin", Enumerable.Range(0, 10_000).Select(i => Item(Box(i % 100 * 2, i / 100 * 2), "panel")).ToArray());
        var building = Define(doc, "Building", Place(skin, Transform.Identity, "skin"), Item(Box(-5), "wall"));
        var root = Insert(doc, building, Transform.Translation(0, 0, 10), "b");
        double T(Action a) { var w = Stopwatch.StartNew(); a(); return w.Elapsed.TotalMilliseconds; }

        Sessions.OpenObject(doc, root);
        var skinTemp = doc.Objects.GetObjectList(ObjectType.InstanceReference).Single(o => o.IsNormal && o.Attributes.Name == "skin").Id;
        note($"open 10,000-object skin (lazy): {T(() => Sessions.OpenObject(doc, skinTemp)):0} ms");
        Guid panel = Guid.Empty;
        note($"pick one panel: {T(() => panel = Sessions.Extract(doc, [5_000]).Single()):0.0} ms");
        doc.Objects.Transform(panel, Transform.Translation(0, 0, 1), true);
        note($"save skin, one panel moved: {T(() => Sessions.Save(doc)):0} ms");
        note($"close building unchanged: {T(() => Sessions.Save(doc)):0} ms");
        Check.Near(1, doc.InstanceDefinitions.Find("Skin").GetObjects()[5_000].Geometry.GetBoundingBox(true).Min.Z, "panel moved up 1");

        Sessions.OpenObject(doc, root);
        skinTemp = doc.Objects.GetObjectList(ObjectType.InstanceReference).Single(o => o.IsNormal && o.Attributes.Name == "skin").Id;
        Sessions.OpenObject(doc, skinTemp);
        Sessions.Extract(doc, [1, 2, 3]);
        note($"save skin, three panels picked but unchanged: {T(() => Sessions.Save(doc)):0} ms");
        Sessions.Save(doc);
    }
}
