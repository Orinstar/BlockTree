using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;
using static BlockTree.Tests.Scene;

namespace BlockTree.Tests;

public static class UniqueTests
{
    /// <summary>Two building instances; each building holds two placements of Room; Room holds Chair.</summary>
    private static (Guid A, Guid B, InstanceDefinition Chair, InstanceDefinition Room, InstanceDefinition Building) Campus(RhinoDoc doc)
    {
        var chair = Define(doc, "Chair", Item(Box(0), "seat"));
        var room = Define(doc, "Room", Place(chair, Transform.Identity, "chair"), Item(Box(0, 0, 3), "lamp"));
        var building = Define(doc, "Building", Place(room, Transform.Identity, "room1"),
            Place(room, Transform.Translation(10, 0, 0), "room2"));
        return (Insert(doc, building, Transform.Identity, "A"), Insert(doc, building, Transform.Translation(0, 50, 0), "B"),
            chair, room, building);
    }

    private static double SeatTop(RhinoDoc doc, BlockPath seat)
    {
        var node = new Tree(doc).Resolve(seat);
        return node.Object.Geometry.GetBoundingBox(node.ToWorld).Max.Z;
    }

    [Test]
    public static void OnlyTheChosenOccurrenceChanges(RhinoDoc doc, Action<string> note)
    {
        var (a, b, _, _, _) = Campus(doc);
        var chairInA = new BlockPath(a, 0, 0);          // building A, room1, chair
        var created = Unique.MakeUnique(doc, chairInA);
        note("copies: " + string.Join(", ", created.Select(d => d.Name)));
        Check.Equal("Building_2 Room_2 Chair_2", string.Join(" ", created.Select(d => d.Name)), "copies made");

        // Raise the seat in the unique chair.
        var chair = new Tree(doc).Resolve(chairInA).Definition!;
        var items = Definitions.Read(doc, chair).ToList();
        var raised = items[0].Geometry.Duplicate();
        raised.Translate(0, 0, 1);
        items[0] = items[0] with { Geometry = raised };
        Definitions.Write(doc, chair, items);

        Check.Near(2, SeatTop(doc, chairInA.Child(0)), "chosen seat raised");
        Check.Near(1, SeatTop(doc, new BlockPath(a, 1, 0, 0)), "other room in the same building unchanged");
        Check.Near(1, SeatTop(doc, new BlockPath(b, 0, 0, 0)), "same room in the other building unchanged");
    }

    [Test]
    public static void AlreadyUniqueMakesNoCopies(RhinoDoc doc, Action<string> note)
    {
        var chair = Define(doc, "Chair", Item(Box(0), "seat"));
        var room = Define(doc, "Room", Place(chair, Transform.Identity, "chair"));
        var root = Insert(doc, room, Transform.Identity, "only");
        int before = doc.InstanceDefinitions.ActiveCount;
        Check.Equal(0, Unique.MakeUnique(doc, new BlockPath(root, 0)).Count, "copies");
        Check.Equal(before, doc.InstanceDefinitions.ActiveCount, "definition count");
    }

    [Test]
    public static void SecondCallFindsItUnique(RhinoDoc doc, Action<string> note)
    {
        var (a, _, _, _, _) = Campus(doc);
        Unique.MakeUnique(doc, new BlockPath(a, 0, 0));
        Check.Equal(0, Unique.MakeUnique(doc, new BlockPath(a, 0, 0)).Count, "copies on the second call");
    }

    [Test]
    public static void RefusesALeafAndChangesNothing(RhinoDoc doc, Action<string> note)
    {
        var (a, _, _, _, _) = Campus(doc);
        int before = doc.InstanceDefinitions.ActiveCount;
        Check.Throws<BlockTreeException>(() => Unique.MakeUnique(doc, new BlockPath(a, 0, 1)), "lamp is not a block");
        Check.Equal(before, doc.InstanceDefinitions.ActiveCount, "definition count");
    }
}
