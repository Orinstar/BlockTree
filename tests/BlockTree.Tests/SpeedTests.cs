using System.Diagnostics;
using Rhino;
using Rhino.Geometry;
using static BlockTree.Tests.Scene;

namespace BlockTree.Tests;

/// <summary>
/// Timings, reported as notes. No limits yet: DESIGN.md says limits are set from a real heavy
/// file. Headless documents have no display, so display cost is not included.
/// </summary>
public static class SpeedTests
{
    private static double Time(Action action)
    {
        var watch = Stopwatch.StartNew();
        action();
        return watch.Elapsed.TotalMilliseconds;
    }

    private static DefinitionItem[] Boxes(int count, string name)
        => Enumerable.Range(0, count).Select(i => Item(Box(i % 100 * 2, i / 100 * 2), name)).ToArray();

    [Test]
    public static void SpeedOfWritingALargeDefinition(RhinoDoc doc, Action<string> note)
    {
        var skin = Define(doc, "Skin", Boxes(10_000, "panel"));
        var items = Definitions.Read(doc, skin).ToList();
        var moved = items[0].Geometry.Duplicate();
        moved.Translate(0, 0, 1);
        items[0] = items[0] with { Geometry = moved };
        note($"write 10,000 objects, one changed: {Time(() => Definitions.Write(doc, skin, items)):0} ms");
        var obj = doc.InstanceDefinitions.Find("Skin").GetObjects()[5];
        var a = obj.Attributes.Duplicate();
        a.Name = "renamed";
        note($"rename one object in place: {Time(() => Definitions.SetAttributes(doc, obj, a)):0.0} ms");
    }

    [Test]
    public static void SpeedOfMakeUniqueDownAHeavyPath(RhinoDoc doc, Action<string> note)
    {
        var skin = Define(doc, "Skin", Boxes(10_000, "panel"));
        var structure = Define(doc, "Structure", Boxes(2_000, "beam"));
        var building = Define(doc, "Building", Place(skin, Transform.Identity, "skin"),
            Place(structure, Transform.Identity, "structure"));
        var a = Insert(doc, building, Transform.Identity, "A");
        Insert(doc, building, Transform.Translation(0, 500, 0), "B");
        double ms = Time(() => Unique.MakeUnique(doc, new BlockPath(a, 0)));
        note($"make unique building + 10,000-object skin: {ms:0} ms");
    }

    [Test]
    public static void SpeedOfWalkingACampus(RhinoDoc doc, Action<string> note)
    {
        var chair = Define(doc, "Chair", Boxes(20, "part"));
        var furniture = Define(doc, "Furniture", Enumerable.Range(0, 1000)
            .Select(i => Place(chair, Transform.Translation(i, 0, 0), "chair")).ToArray());
        var skin = Define(doc, "Skin", Boxes(2_000, "panel"));
        var building = Define(doc, "Building", Place(skin, Transform.Identity, "skin"),
            Place(furniture, Transform.Identity, "furniture"));
        var roots = Enumerable.Range(0, 3).Select(i => Insert(doc, building, Transform.Translation(i * 300, 0, 0), "B" + i)).ToList();
        var tree = new Tree(doc);
        int count = 0;
        double ms = Time(() => { foreach (var r in roots) count += tree.Walk(tree.Top(r)).Count(); });
        note($"walk 3 buildings, {count:N0} objects, {tree.DefinitionsRead} definitions read: {ms:0} ms");
        Check.Equal(4, tree.DefinitionsRead, "definitions read");
    }
}
