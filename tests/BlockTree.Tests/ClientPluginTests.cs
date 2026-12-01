using System.Diagnostics;
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;
using static BlockTree.Tests.Scene;

namespace BlockTree.Tests;

/// <summary>
/// What a plugin that owns its blocks relies on. The model: a flat definition of parts on
/// its own layers with user text, data on the instance, change in place, copy on write, and a claim.
/// </summary>
public static class ClientPluginTests
{
    private const string PartKey = "Client.PartId";
    private const string SpecKey = "Client.Spec";
    private static readonly Claim Mine = new("Client", "ClientOpen");

    private static List<DefinitionItem> Parts(RhinoDoc doc, int count = 5, double width = 1)
    {
        int parent = doc.Layers.FindByFullPath("Client", -1);
        if (parent < 0) parent = doc.Layers.Add(new Layer { Name = "Client" });
        int layer = doc.Layers.FindByFullPath("Client::Case", -1);
        if (layer < 0) layer = doc.Layers.Add(new Layer { Name = "Case", ParentLayerId = doc.Layers[parent].Id });
        return Enumerable.Range(0, count).Select(i =>
        {
            var a = new ObjectAttributes { Name = "part " + i, LayerIndex = layer };
            a.SetUserString(PartKey, "case/" + i);
            a.SetUserString("Client.ThicknessMm", "18");
            return new DefinitionItem(Box(i * 2, 0, 0, width), a);
        }).ToList();
    }

    private static Guid Place(RhinoDoc doc, InstanceDefinition definition, double x, string spec)
    {
        var a = new ObjectAttributes { Name = "cabinet " + spec };
        a.SetUserString(SpecKey, spec);
        var id = doc.Objects.AddInstanceObject(definition.Index, Transform.Translation(x, 0, 0), a);
        Check.That(id != Guid.Empty, "could not place");
        return id;
    }

    private static string Describe(RhinoObject o)
    {
        var text = o.Attributes.GetUserStrings();
        var pairs = text.AllKeys.OrderBy(k => k).Select(k => $"{k}={text[k]}");
        return $"{o.Attributes.Name}|layer {o.Attributes.LayerIndex}|groups {o.Attributes.GroupCount}|{string.Join(";", pairs)}";
    }

    private static void SameContents(InstanceDefinition a, InstanceDefinition b)
    {
        var left = a.GetObjects();
        var right = b.GetObjects();
        Check.Equal(left.Length, right.Length, "object count");
        for (int i = 0; i < left.Length; i++)
        {
            Check.Equal(Describe(left[i]), Describe(right[i]), "attributes " + i);
            Check.That(GeometryBase.GeometryEquals(left[i].Geometry, right[i].Geometry), "geometry " + i);
        }
    }

    [Test]
    public static void AddStoresWhatRhinoCommonStores(RhinoDoc doc, Action<string> note)
    {
        var parts = Parts(doc);
        int raw = doc.InstanceDefinitions.Add("Client_raw", "made by a client", Point3d.Origin,
            parts.Select(p => p.Geometry), parts.Select(p => p.Attributes));
        var ours = Definitions.Add(doc, "Client_ours", "made by a client", parts);
        var theirs = doc.InstanceDefinitions[raw];
        Check.Equal(theirs.Description, ours.Description, "description");
        SameContents(theirs, ours);
        Check.Throws<BlockTreeException>(() => Definitions.Add(doc, "Client_ours", "", parts), "taken name");
    }

    [Test]
    public static void WriteChangesInPlaceAndKeepsOwnerData(RhinoDoc doc, Action<string> note)
    {
        var d = Definitions.Add(doc, "Client_a", "made by a client", Parts(doc));
        Claims.Set(d, Mine);
        var id = Place(doc, d, 0, "S1");
        var (definitionId, index) = (d.Id, d.Index);

        Definitions.Write(doc, doc.InstanceDefinitions[index], Parts(doc, 7, 1.5));

        var instance = (InstanceObject)doc.Objects.FindId(id);
        var after = instance.InstanceDefinition;
        Check.Equal(definitionId, after.Id, "definition id");
        Check.Equal(index, after.Index, "definition index");
        Check.Equal("Client_a", after.Name, "name");
        Check.Equal("made by a client", after.Description, "description");
        Check.Equal(7, after.ObjectCount, "objects");
        Check.Equal("S1", instance.Attributes.GetUserString(SpecKey), "data on the instance");
        Check.Equal(Mine, Claims.Find(instance), "claim");
    }

    [Test]
    public static void ReadGeometryCanBeReusedOrChanged(RhinoDoc doc, Action<string> note)
    {
        var d = Definitions.Add(doc, "Client_a", "", Parts(doc));
        var untouched = Definitions.Add(doc, "Client_same", "", Parts(doc));
        var items = Definitions.Read(doc, d).ToList();
        var changed = items[2].Geometry.Duplicate();
        changed.Transform(Transform.Translation(0, 0, 4));
        items[2] = items[2] with { Geometry = changed };

        Definitions.Write(doc, d, items);

        var stored = doc.InstanceDefinitions[d.Index].GetObjects();
        var other = doc.InstanceDefinitions.Find("Client_same").GetObjects();
        for (int i = 0; i < stored.Length; i++)
        {
            Check.Equal(i == 2, !GeometryBase.GeometryEquals(stored[i].Geometry, other[i].Geometry), "changed " + i);
            Check.Equal("case/" + i, stored[i].Attributes.GetUserString(PartKey), "part id " + i);
        }
        Check.Near(4, stored[2].Geometry.GetBoundingBox(true).Min.Z, "moved part");
        Check.That(untouched.ObjectCount == 5, "other definition");
    }

    [Test]
    public static void CopyOnWriteLeavesTheOtherCopyAlone(RhinoDoc doc, Action<string> note)
    {
        var d = Definitions.Add(doc, "Client_a", "", Parts(doc));
        Claims.Set(d, Mine);
        var first = Place(doc, d, 0, "S1");
        Check.That(!Definitions.IsShared(doc.InstanceDefinitions[d.Index]), "one placement is not shared");
        var second = Place(doc, doc.InstanceDefinitions[d.Index], 20, "S1");
        Check.That(Definitions.IsShared(doc.InstanceDefinitions[d.Index]), "two placements are shared");

        var own = Definitions.Add(doc, "Client_a_2", "", Parts(doc, 8));
        Claims.Set(own, Mine);
        Check.That(doc.Objects.ReplaceInstanceObject(second, own.Index), "replace");

        var a = (InstanceObject)doc.Objects.FindId(first);
        var b = (InstanceObject)doc.Objects.FindId(second);
        Check.Equal(5, a.InstanceDefinition.ObjectCount, "first keeps its parts");
        Check.Equal(8, b.InstanceDefinition.ObjectCount, "second has the new parts");
        Check.Equal("S1", b.Attributes.GetUserString(SpecKey), "data survives the replace");
        Check.Near(20, b.InstanceXform.M03, "placement");
        Check.That(!Definitions.IsShared(a.InstanceDefinition) && !Definitions.IsShared(b.InstanceDefinition),
            "both unique afterwards");
    }

    [Test]
    public static void ClaimSurvivesWriteCopySaveAndImport(RhinoDoc doc, Action<string> note)
    {
        var d = Definitions.Add(doc, "Client_a", "", Parts(doc));
        Claims.Set(d, Mine);
        Place(doc, d, 0, "S1");

        // A plugin that still writes with RhinoCommon directly keeps the claim too.
        var parts = Parts(doc, 6);
        Check.That(doc.InstanceDefinitions.ModifyGeometry(d.Index, parts.Select(p => p.Geometry),
            parts.Select(p => p.Attributes)), "raw write");
        Check.Equal(Mine.Owner, doc.InstanceDefinitions[d.Index].GetUserString(Claims.OwnerKey), "after a raw write");

        var copy = Definitions.Copy(doc, doc.InstanceDefinitions[d.Index]);
        Check.Equal(Mine.Owner, copy.GetUserString(Claims.OwnerKey), "on a copy");

        using (var reopened = Reopen(doc))
            Check.Equal(Mine, Claims.Find(OnlyInstance(reopened)), "after save and reopen");

        var path = Path.Combine(Path.GetTempPath(), $"blocktree-test-{Guid.NewGuid():N}.3dm");
        Check.That(doc.WriteFile(path, new Rhino.FileIO.FileWriteOptions { SuppressDialogBoxes = true }), "write");
        try
        {
            using var other = RhinoDoc.CreateHeadless(null);
            Check.That(other.Import(path), "import");
            Check.Equal(Mine, Claims.Find(OnlyInstance(other)), "after import into another file");
            Check.Equal("S1", OnlyInstance(other).Attributes.GetUserString(SpecKey), "instance data after import");
        }
        finally { File.Delete(path); }
    }

    private static InstanceObject OnlyInstance(RhinoDoc doc)
        => doc.Objects.GetObjectList(ObjectType.InstanceReference).Cast<InstanceObject>().Single();

    /// <summary>A building block holding one claimed cabinet and a wall.</summary>
    private static (Guid Building, InstanceDefinition Cabinet) Building(RhinoDoc doc)
    {
        var cabinet = Definitions.Add(doc, "Client_a", "", Parts(doc));
        Claims.Set(cabinet, Mine);
        var a = new ObjectAttributes { Name = "inside" };
        a.SetUserString(SpecKey, "S2");
        var building = Define(doc, "Building",
            new DefinitionItem(new InstanceReferenceGeometry(cabinet.Id, Transform.Translation(3, 0, 0)), a),
            Item(Box(-5), "wall"));
        return (Insert(doc, building, Transform.Identity, "B"), doc.InstanceDefinitions[cabinet.Index]);
    }

    private static RhinoObject Temporary(RhinoDoc doc, string name)
        => doc.Objects.GetObjectList(new ObjectEnumeratorSettings { NormalObjects = true, LockedObjects = false, HiddenObjects = false })
               .Single(o => o.Attributes.Name == name && Sessions.IsTemporary(o));

    [Test]
    public static void ClaimedBlockInsideAnotherIsRefused(RhinoDoc doc, Action<string> note)
    {
        var (building, _) = Building(doc);
        Check.Throws<BlockClaimedException>(() => Sessions.Open(doc, new BlockPath(building, 0)), "open by path");
        Check.That(!Sessions.IsOpen(doc), "nothing opened");

        Sessions.OpenObject(doc, building);
        Check.Throws<BlockClaimedException>(() => Sessions.OpenObject(doc, Temporary(doc, "inside").Id), "open by pick");
        Check.Equal(1, Sessions.Levels(doc).Count, "the building stays open");
        Sessions.Cancel(doc);
    }

    [Test]
    public static void EditingAroundACabinetKeepsItsData(RhinoDoc doc, Action<string> note)
    {
        var (building, cabinet) = Building(doc);
        var parts = cabinet.GetObjects().Select(o => o.Id).ToArray();
        Sessions.OpenObject(doc, building);
        doc.Objects.Transform(Temporary(doc, "inside").Id, Transform.Translation(0, 2, 0), true);
        Check.That(Sessions.Save(doc).Saved, "saved");

        var tree = new Tree(doc);
        var inside = tree.Resolve(new BlockPath(building, 0)).Instance!;
        Check.Equal("S2", inside.Attributes.GetUserString(SpecKey), "data on the nested instance");
        Check.Equal(cabinet.Id, inside.InstanceDefinition.Id, "same cabinet definition");
        Check.Equal(Mine, Claims.Find(inside), "claim");
        Check.Near(2, inside.InstanceXform.M13, "moved");
        Check.That(parts.SequenceEqual(inside.InstanceDefinition.GetObjects().Select(o => o.Id)), "parts not rewritten");
    }

    /// <summary>
    /// Known behaviour a client has to allow for: while a block is open, a block inside it is placed twice
    /// (in the hidden original and as a temporary copy), so it reads as shared.
    /// </summary>
    [Test]
    public static void ABlockInsideAnOpenLevelReadsAsShared(RhinoDoc doc, Action<string> note)
    {
        var (building, cabinet) = Building(doc);
        Check.That(!Definitions.IsShared(cabinet), "placed once before opening");
        Sessions.OpenObject(doc, building);
        Check.That(Definitions.IsShared(doc.InstanceDefinitions[cabinet.Index]), "reads as shared while open");
        Sessions.Cancel(doc);
        Check.That(!Definitions.IsShared(doc.InstanceDefinitions[cabinet.Index]), "unique again after closing");
    }

    [Test]
    public static void SpeedOfRebuildingASmallBlock(RhinoDoc doc, Action<string> note)
    {
        const int parts = 40, writes = 200;
        var sets = new[] { Parts(doc, parts, 1), Parts(doc, parts, 1.2) };
        var raw = Definitions.Add(doc, "Client_raw", "", sets[0]).Index;
        var ours = Definitions.Add(doc, "Client_ours", "", sets[0]).Index;

        var watch = Stopwatch.StartNew();
        for (int i = 0; i < writes; i++)
            doc.InstanceDefinitions.ModifyGeometry(raw, sets[i % 2].Select(p => p.Geometry), sets[i % 2].Select(p => p.Attributes));
        double direct = watch.Elapsed.TotalMilliseconds / writes;

        watch.Restart();
        for (int i = 0; i < writes; i++)
            Definitions.Write(doc, doc.InstanceDefinitions[ours], sets[i % 2]);
        double library = watch.Elapsed.TotalMilliseconds / writes;

        note($"rewrite {parts} parts: RhinoCommon {direct:0.00} ms, BlockTree {library:0.00} ms");
    }
}
