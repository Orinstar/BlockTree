using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;
using static BlockTree.Tests.Scene;

namespace BlockTree.Tests;

public static class StructureTests
{
    /// <summary>Leaf in Mid (moved 3 in x) in Top (rotated 90 degrees, moved 10 in y), instance moved 100 in x.</summary>
    private static (Guid Root, InstanceDefinition Leaf, InstanceDefinition Mid, InstanceDefinition Top) Nested(RhinoDoc doc)
    {
        var leaf = Define(doc, "Leaf", Item(Box(0), "leaf_box"));
        var mid = Define(doc, "Mid", Place(leaf, Transform.Translation(3, 0, 0), "mid_leaf"), Item(Box(0, 0, 5), "mid_post"));
        var top = Define(doc, "Top", Item(Box(-5), "top_box"),
            Place(mid, Transform.Translation(0, 10, 0) * Transform.Rotation(Math.PI / 2, Point3d.Origin), "top_mid"));
        var root = Insert(doc, top, Transform.Translation(100, 0, 0), "root");
        return (root, leaf, mid, top);
    }

    [Test]
    public static void WalkFindsEveryLevelInOrder(RhinoDoc doc, Action<string> note)
    {
        var (root, _, _, _) = Nested(doc);
        var tree = new Tree(doc);
        var names = tree.Walk(tree.Top(root)).Select(n => $"{n.Depth}:{n.Object.Attributes.Name}").ToArray();
        Check.Equal("0:root 1:top_box 1:top_mid 2:mid_leaf 3:leaf_box 2:mid_post", string.Join(" ", names), "walk order");
    }

    [Test]
    public static void WorldPositionsComeOutRightThroughNesting(RhinoDoc doc, Action<string> note)
    {
        var (root, _, _, _) = Nested(doc);
        var tree = new Tree(doc);
        var leafBox = tree.Resolve(new BlockPath(root, 1, 0, 0));
        Check.Equal("leaf_box", leafBox.Object.Attributes.Name, "resolved object");
        // Leaf box 0..1 -> +3 x in Mid -> rotate 90 about origin -> +10 y in Top -> +100 x.
        var box = leafBox.Object.Geometry.GetBoundingBox(leafBox.ToWorld);
        Check.Near(99, box.Min.X, "min x");
        Check.Near(13, box.Min.Y, "min y");
        Check.Near(100, box.Max.X, "max x");
        Check.Near(14, box.Max.Y, "max y");
    }

    [Test]
    public static void WalkReadsEachDefinitionOnce(RhinoDoc doc, Action<string> note)
    {
        var leaf = Define(doc, "Chair", Item(Box(0), "seat"));
        var room = Define(doc, "Room", Enumerable.Range(0, 200)
            .Select(i => Place(leaf, Transform.Translation(i * 2, 0, 0), "chair")).ToArray());
        var building = Define(doc, "Building", Enumerable.Range(0, 5)
            .Select(i => Place(room, Transform.Translation(0, i * 5, 0), "room")).ToArray());
        var root = Insert(doc, building, Transform.Identity, "b");
        var tree = new Tree(doc);
        int count = tree.Walk(tree.Top(root)).Count();
        Check.Equal(1 + 5 + 1000 + 1000, count, "objects visited");
        Check.Equal(3, tree.DefinitionsRead, "definitions read");
    }

    [Test]
    public static void ResolveRejectsBadPaths(RhinoDoc doc, Action<string> note)
    {
        var (root, _, _, _) = Nested(doc);
        var tree = new Tree(doc);
        Check.Throws<BlockTreeException>(() => tree.Resolve(new BlockPath(root, 9)), "position past the end");
        Check.Throws<BlockTreeException>(() => tree.Resolve(new BlockPath(root, 0, 0)), "going inside a box");
    }

    [Test]
    public static void WriteKeepsIdNameInstancesAndUserText(RhinoDoc doc, Action<string> note)
    {
        var (root, leaf, _, _) = Nested(doc);
        var id = leaf.Id;
        var items = Definitions.Read(doc, leaf).ToList();
        items[0].Attributes.SetUserString("Plugin.Key", "kept");
        items.Add(Item(Box(5), "added"));
        Definitions.Write(doc, leaf, items);
        var after = doc.InstanceDefinitions.Find("Leaf");
        Check.Equal(id, after.Id, "definition id");
        Check.Equal("leaf_box added", string.Join(" ", Names(after)), "contents");
        Check.Equal("kept", after.GetObjects()[0].Attributes.GetUserString("Plugin.Key"), "user text");
        Check.That(doc.Objects.FindId(root) is InstanceObject, "instance still there");
    }

    [Test]
    public static void WriteRefusesRecursionAndChangesNothing(RhinoDoc doc, Action<string> note)
    {
        var (_, leaf, mid, top) = Nested(doc);
        foreach (var (target, placed) in new[] { (leaf, leaf), (leaf, top), (mid, top) })
        {
            var items = Definitions.Read(doc, target).ToList();
            items.Add(Place(placed, Transform.Identity, "loop"));
            Check.Throws<BlockTreeException>(() => Definitions.Write(doc, target, items), $"{placed.Name} in {target.Name}");
            Check.That(!Names(doc.InstanceDefinitions[target.Index]).Contains("loop"), $"{target.Name} unchanged");
        }
    }

    [Test]
    public static void GroupsInsideBlocksSurviveWriteAndReopen(RhinoDoc doc, Action<string> note)
    {
        int inner = doc.Groups.Add("Inner"), outer = doc.Groups.Add("Outer");
        var def = Define(doc, "Grouped",
            Item(Box(0), "a", inner, outer), Item(Box(2), "b", inner, outer), Item(Box(4), "c", outer), Item(Box(6), "d"));
        Insert(doc, def, Transform.Identity, "g");
        int groupsBefore = doc.Groups.Count;

        string Members(RhinoDoc d) => string.Join(" ", d.InstanceDefinitions.Find("Grouped").GetObjects()
            .Select(o => o.Attributes.Name + "[" + string.Join(",", (o.Attributes.GetGroupList() ?? [])
                .Select(g => d.Groups.GroupName(g)).Order()) + "]"));
        const string expected = "a[Inner,Outer] b[Inner,Outer] c[Outer] d[]";

        Check.Equal(expected, Members(doc), "after Add");
        Definitions.Write(doc, def, Definitions.Read(doc, def));
        Check.Equal(expected, Members(doc), "after Write");
        Check.Equal(groupsBefore, doc.Groups.Count, "no extra groups made");

        using var reopened = Reopen(doc);
        note($"live membership after reopen: {Members(reopened)}");
        var read = Definitions.Read(reopened, reopened.InstanceDefinitions.Find("Grouped"));
        Check.Equal("Inner,Outer", string.Join(",", (read[0].Attributes.GetGroupList() ?? [])
            .Select(g => reopened.Groups.GroupName(g)).Order()), "Read reports recorded groups");
        int rebuilt = Definitions.RebuildGroups(reopened, reopened.InstanceDefinitions.Find("Grouped"));
        note($"objects rebuilt: {rebuilt} (expected 3 in Rhino 8, 0 in Rhino 9)");
        Check.Equal(expected, Members(reopened), "after RebuildGroups");
        Check.Equal(0, Definitions.RebuildGroups(reopened, reopened.InstanceDefinitions.Find("Grouped")), "second rebuild");
    }

    [Test]
    public static void SetAttributesChangesOneObjectWithoutRewrite(RhinoDoc doc, Action<string> note)
    {
        var (_, leaf, _, _) = Nested(doc);
        var obj = leaf.GetObjects()[0];
        var a = obj.Attributes.Duplicate();
        a.Name = "renamed";
        Definitions.SetAttributes(doc, obj, a);
        var after = doc.InstanceDefinitions.Find("Leaf").GetObjects()[0];
        Check.Equal("renamed", after.Attributes.Name, "name");
        Check.Equal(obj.Id, after.Id, "object id unchanged, so no rewrite");
    }

    [Test]
    public static void UnusedNameCounts(RhinoDoc doc, Action<string> note)
    {
        Define(doc, "Chair", Item(Box(0), "x"));
        Check.Equal("Chair_2", Definitions.UnusedName(doc, "Chair"), "first copy");
        Define(doc, "Chair_2", Item(Box(0), "x"));
        Check.Equal("Chair_3", Definitions.UnusedName(doc, "Chair_2"), "copy of a copy");
    }
}
