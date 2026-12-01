using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;
using static BlockTree.Tests.Scene;

namespace BlockTree.Tests;

/// <summary>A block held by a block that is placed nowhere is shared with it.</summary>
public static class SharedUseTests
{
    /// <summary>Chair is placed once; Spare, which is not placed, also holds it.</summary>
    private static (Guid Root, InstanceDefinition Chair, InstanceDefinition Spare) Build(RhinoDoc doc)
    {
        var chair = Define(doc, "Chair", Item(Box(0), "seat"));
        var spare = Define(doc, "Spare", Place(chair, Transform.Identity, "kept chair"));
        return (Insert(doc, chair, Transform.Identity, "A"), chair, spare);
    }

    private static Guid Seat(RhinoDoc doc)
        => doc.Objects.GetObjectList(new ObjectEnumeratorSettings { NormalObjects = true, LockedObjects = false, HiddenObjects = false })
            .Single(o => o.Attributes.Name == "seat" && Sessions.IsTemporary(o)).Id;

    private static double Height(RhinoDoc doc, string block)
        => Math.Round(doc.InstanceDefinitions.Find(block).GetObjects()[0].Geometry.GetBoundingBox(true).Min.Z, 3);

    private static string Held(RhinoDoc doc)
        => ((InstanceReferenceGeometry)doc.InstanceDefinitions.Find("Spare").GetObjects()[0].Geometry).ParentIdefId
           == doc.InstanceDefinitions.Find("Chair").Id ? "Chair" : "other";

    [Test]
    public static void AnUnusedBlockHoldingItMakesABlockShared(RhinoDoc doc, Action<string> note)
    {
        var (_, chair, _) = Build(doc);
        Check.Equal(1, Definitions.Occurrences(chair), "shows once");
        Check.That(Definitions.IsInUnusedBlock(chair), "held by the spare");
        Check.That(Definitions.IsShared(chair), "so it is shared");
    }

    [Test]
    public static void MakingItUniqueLeavesTheUnusedBlockAlone(RhinoDoc doc, Action<string> note)
    {
        var (root, _, _) = Build(doc);
        Sessions.OpenObject(doc, root, mode: OpenMode.Copy);
        Check.Equal(0, Sessions.CurrentOtherUses(doc), "no other place shows it");
        Check.That(Sessions.CurrentIsShared(doc), "but it is shared");
        Sessions.MakeCurrentUnique(doc, "Chair_own");
        doc.Objects.Transform(Seat(doc), Transform.Translation(0, 0, 2), true);
        Sessions.Save(doc);
        Check.Equal("Chair_own", ((InstanceObject)doc.Objects.FindId(root)).InstanceDefinition.Name, "placement");
        Check.Equal(0.0, Height(doc, "Chair"), "the old block unchanged");
        Check.Equal(2.0, Height(doc, "Chair_own"), "the new one changed");
        Check.Equal("Chair", Held(doc), "the spare still holds the old one");
    }

    [Test]
    public static void MakingUniqueByPathCopiesToo(RhinoDoc doc, Action<string> note)
    {
        var (root, _, _) = Build(doc);
        Check.Equal(1, Unique.MakeUnique(doc, new BlockPath(root)).Count, "one copy");
        Check.Equal("Chair", Held(doc), "the spare still holds the old one");
        Check.Equal(0, Unique.MakeUnique(doc, new BlockPath(root)).Count, "unique afterwards");
    }

    [Test]
    public static void AnUnusedBlockFurtherUpCountsToo(RhinoDoc doc, Action<string> note)
    {
        var leg = Define(doc, "Leg", Item(Box(0), "leg"));
        var table = Define(doc, "Table", Place(leg, Transform.Identity, "leg"));
        Define(doc, "Spare", Place(table, Transform.Identity, "kept table"));
        Insert(doc, table, Transform.Identity, "T");
        Check.That(Definitions.IsInUnusedBlock(doc.InstanceDefinitions.Find("Leg")), "through the table");
    }

    [Test]
    public static void PlacedBlocksAndTemporaryCopiesAreNotUnused(RhinoDoc doc, Action<string> note)
    {
        var leg = Define(doc, "Leg", Item(Box(0), "leg"));
        var table = Define(doc, "Table", Place(leg, Transform.Identity, "leg"));
        var room = Define(doc, "Room", Place(table, Transform.Identity, "table"));
        var root = Insert(doc, room, Transform.Identity, "R");
        Insert(doc, table, Transform.Translation(10, 0, 0), "T");
        Check.That(!Definitions.IsInUnusedBlock(doc.InstanceDefinitions.Find("Leg")), "all holders are placed");

        // A block made inside a session shows only as a temporary copy until the level above is saved.
        Sessions.OpenObject(doc, root, mode: OpenMode.Copy);
        var inside = doc.Objects.GetObjectList(ObjectType.InstanceReference)
            .Single(o => o.IsNormal && o.Attributes.Name == "table").Id;
        Sessions.OpenObject(doc, inside, mode: OpenMode.Copy);
        Sessions.MakeCurrentUnique(doc, "Table_own");
        Sessions.Save(doc);
        Check.That(!Definitions.IsInUnusedBlock(doc.InstanceDefinitions.Find("Leg")), "the new table shows in the open room");
        Sessions.Save(doc);
    }
}
