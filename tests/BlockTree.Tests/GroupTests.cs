using System.Text.Json;
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;
using static BlockTree.Tests.Scene;

namespace BlockTree.Tests;

/// <summary>
/// Group records naming a group that is no longer in the document. The record is all that is left of
/// the grouping, so no write may lose it, and rebuilding it must happen once.
/// </summary>
public static class GroupTests
{
    private const string Key = "BlockTree.Groups";
    private static readonly Guid Lost = new("6f1d3c52-2f0a-4f7e-9d55-1b7f0c9a4e11");

    /// <summary>Objects a and b recorded as members of a group the document does not have; c is plain.</summary>
    private static InstanceDefinition WithLostGroup(RhinoDoc doc)
    {
        var geometry = new GeometryBase[] { Box(0), Box(2), Box(4) };
        var attributes = new[] { "a", "b", "c" }.Select(name =>
        {
            var a = new ObjectAttributes { Name = name };
            if (name != "c") a.SetUserString(Key, JsonSerializer.Serialize(new[] { new { Id = Lost, Name = "Lost" } }));
            return a;
        }).ToArray();
        int index = doc.InstanceDefinitions.Add("Grouped", "test", Point3d.Origin, geometry, attributes);
        Check.That(index >= 0, "could not make the definition");
        return doc.InstanceDefinitions[index];
    }

    private static Guid[] Recorded(RhinoObject o)
    {
        var text = o.Attributes.GetUserString(Key);
        if (string.IsNullOrEmpty(text)) return [];
        using var json = JsonDocument.Parse(text);
        return json.RootElement.EnumerateArray().Select(e => e.GetProperty("Id").GetGuid()).ToArray();
    }

    private static void StillRecorded(InstanceDefinition definition, string after)
    {
        foreach (var o in definition.GetObjects().Where(o => o.Attributes.Name is "a" or "b"))
            Check.That(Recorded(o).SequenceEqual([Lost]), $"{o.Attributes.Name} record after {after}");
    }

    [Test]
    public static void RecordOfALostGroupSurvivesWriteAndCopy(RhinoDoc doc, Action<string> note)
    {
        var d = WithLostGroup(doc);
        Definitions.Write(doc, d, Definitions.Read(doc, d));
        StillRecorded(doc.InstanceDefinitions[d.Index], "Write");
        StillRecorded(Definitions.Copy(doc, doc.InstanceDefinitions[d.Index]), "Copy");
    }

    [Test]
    public static void RecordOfALostGroupSurvivesSetAttributes(RhinoDoc doc, Action<string> note)
    {
        var d = WithLostGroup(doc);
        var obj = d.GetObjects().Single(o => o.Attributes.Name == "a");
        var a = obj.Attributes.Duplicate();
        a.SetUserString("Plugin.Key", "changed");
        Definitions.SetAttributes(doc, obj, a);
        StillRecorded(doc.InstanceDefinitions[d.Index], "SetAttributes");
    }

    [Test]
    public static void RecordOfALostGroupSurvivesASession(RhinoDoc doc, Action<string> note)
    {
        var d = WithLostGroup(doc);
        var id = Insert(doc, d, Transform.Identity, "g");
        Sessions.OpenObject(doc, id, mode: OpenMode.Copy);
        var editable = doc.Objects.GetObjectList(new ObjectEnumeratorSettings { NormalObjects = true, LockedObjects = false, HiddenObjects = false })
            .Where(Sessions.IsTemporary).ToList();
        // Change a member as well as the plain object, so both ways of storing are covered.
        foreach (var o in editable.Where(o => o.Attributes.Name is "a" or "c").ToList())
            doc.Objects.Transform(o.Id, Transform.Translation(0, 0, 1), true);
        Check.That(Sessions.Save(doc).Saved, "saved");

        // Opening made the group again, so the changed and the unchanged member now both name it.
        var members = doc.InstanceDefinitions.Find("Grouped").GetObjects().Where(o => o.Attributes.Name is "a" or "b").ToArray();
        Check.Equal(2, members.Length, "members");
        foreach (var o in members)
        {
            Check.Equal(1, o.Attributes.GroupCount, $"{o.Attributes.Name} is in its group");
            Check.Equal(1, Recorded(o).Length, $"{o.Attributes.Name} has one entry");
            Check.That(Recorded(o)[0] != Lost, $"{o.Attributes.Name} names the new group");
        }
        Check.That(Recorded(members[0]).SequenceEqual(Recorded(members[1])), "the same group");
    }

    [Test]
    public static void ALostGroupIsRebuiltOnce(RhinoDoc doc, Action<string> note)
    {
        var d = WithLostGroup(doc);
        int before = doc.Groups.Count;
        Check.Equal(2, Definitions.RebuildGroups(doc, d), "objects rebuilt");
        Check.Equal(before + 1, doc.Groups.Count, "one group made for both objects");
        Check.Equal(0, Definitions.RebuildGroups(doc, doc.InstanceDefinitions[d.Index]), "second rebuild");
        Check.Equal(before + 1, doc.Groups.Count, "no more groups");

        d = doc.InstanceDefinitions[d.Index];
        Definitions.Write(doc, d, Definitions.Read(doc, d));
        d = doc.InstanceDefinitions[d.Index];
        foreach (var o in d.GetObjects().Where(o => o.Attributes.Name is "a" or "b"))
        {
            Check.Equal(1, Recorded(o).Length, "one entry after the next write");
            Check.That(Recorded(o)[0] != Lost, "the entry names the new group");
            Check.Equal(1, o.Attributes.GroupCount, "member of the new group");
        }
        Check.Equal(0, Definitions.RebuildGroups(doc, d), "rebuild after the write");
    }

    /// <summary>A second block with objects d and e recorded in the same lost group as a and b.</summary>
    private static InstanceDefinition AlsoInTheLostGroup(RhinoDoc doc)
    {
        var attributes = new[] { "d", "e" }.Select(name =>
        {
            var a = new ObjectAttributes { Name = name };
            a.SetUserString(Key, JsonSerializer.Serialize(new[] { new { Id = Lost, Name = "Lost" } }));
            return a;
        }).ToArray();
        int index = doc.InstanceDefinitions.Add("Other", "test", Point3d.Origin, new GeometryBase[] { Box(6), Box(8) }, attributes);
        return doc.InstanceDefinitions[index];
    }

    private static void OneGroupAcrossBoth(RhinoDoc doc)
    {
        var members = new[] { "Grouped", "Other" }.SelectMany(n => doc.InstanceDefinitions.Find(n).GetObjects())
            .Where(o => o.Attributes.Name != "c").ToArray();
        Check.Equal(4, members.Length, "members");
        var group = members[0].Attributes.GetGroupList();
        Check.Equal(1, group.Length, "in a group");
        foreach (var o in members)
        {
            Check.That(group.SequenceEqual(o.Attributes.GetGroupList() ?? []), $"{o.Attributes.Name} is in the same group");
            Check.That(Recorded(o).SequenceEqual([doc.Groups.FindIndex(group[0]).Id]), $"{o.Attributes.Name} names it");
        }
    }

    [Test]
    public static void ALostGroupAcrossTwoBlocksComesBackOnce(RhinoDoc doc, Action<string> note)
    {
        var first = WithLostGroup(doc);
        var second = AlsoInTheLostGroup(doc);
        int before = doc.Groups.Count;
        Check.Equal(4, Definitions.RebuildGroups(doc, first), "objects rebuilt in both");
        Check.Equal(0, Definitions.RebuildGroups(doc, doc.InstanceDefinitions[second.Index]), "nothing left in the other");
        Check.Equal(before + 1, doc.Groups.Count, "one group made");
        OneGroupAcrossBoth(doc);
    }

    [Test]
    public static void OpeningOneBlockRebuildsAGroupSharedWithAnother(RhinoDoc doc, Action<string> note)
    {
        var first = WithLostGroup(doc);
        var second = AlsoInTheLostGroup(doc);
        var id = Insert(doc, first, Transform.Identity, "g");
        int before = doc.Groups.Count;
        Sessions.OpenObject(doc, id, mode: OpenMode.Copy);
        Sessions.Cancel(doc);
        Sessions.OpenObject(doc, Insert(doc, doc.InstanceDefinitions[second.Index], Transform.Identity, "h"), mode: OpenMode.Copy);
        Sessions.Cancel(doc);
        Check.Equal(before + 1, doc.Groups.Count, "one group made");
        OneGroupAcrossBoth(doc);
    }

    [Test]
    public static void ARemovedGroupStaysRemoved(RhinoDoc doc, Action<string> note)
    {
        int group = doc.Groups.Add("Chosen");
        var d = Define(doc, "Grouped", Item(Box(0), "a", group), Item(Box(2), "b", group));
        var items = Definitions.Read(doc, d).ToList();
        foreach (var item in items) item.Attributes.RemoveFromAllGroups();
        doc.Groups.Delete(group);
        Definitions.Write(doc, d, items);
        d = doc.InstanceDefinitions[d.Index];
        Check.That(d.GetObjects().All(o => Recorded(o).Length == 0), "no record left");
        Check.Equal(0, Definitions.RebuildGroups(doc, d), "nothing to rebuild");
    }

    // ------------------------------------------------------------ grouping changed inside a level

    private static RhinoObject Editable(RhinoDoc doc, string name)
        => doc.Objects.GetObjectList(new ObjectEnumeratorSettings { NormalObjects = true, LockedObjects = false, HiddenObjects = false })
            .Single(o => o.Attributes.Name == name && Sessions.IsTemporary(o));

    private static (InstanceDefinition Definition, Guid Instance) Pair(RhinoDoc doc, params int[] groups)
    {
        var d = Define(doc, "Grouped", Item(Box(0), "a", groups), Item(Box(2), "b", groups));
        return (d, Insert(doc, d, Transform.Identity, "g"));
    }

    private static string Stored(RhinoDoc doc, string block = "Grouped")
        => string.Join(" ", doc.InstanceDefinitions.Find(block).GetObjects()
            .OrderBy(o => o.Attributes.Name)
            .Select(o => $"{o.Attributes.Name}[{o.Attributes.GroupCount}/{Recorded(o).Length}]"));

    [Test]
    public static void GroupingAloneInASessionIsSaved(RhinoDoc doc, Action<string> note)
    {
        var (_, id) = Pair(doc);
        Sessions.OpenObject(doc, id, mode: OpenMode.Copy);
        int group = doc.Groups.Add("Made");
        foreach (var name in new[] { "a", "b" }) doc.Groups.AddToGroup(group, Editable(doc, name).Id);
        Check.That(Sessions.Save(doc).Saved, "saved");
        Check.Equal("a[1/1] b[1/1]", Stored(doc), "members/records");
    }

    [Test]
    public static void UngroupingAloneInASessionIsSaved(RhinoDoc doc, Action<string> note)
    {
        var (_, id) = Pair(doc, doc.Groups.Add("Chosen"));
        Sessions.OpenObject(doc, id, mode: OpenMode.Copy);
        var a = Editable(doc, "a");
        var attributes = a.Attributes.Duplicate();
        attributes.RemoveFromAllGroups();
        Check.That(doc.Objects.ModifyAttributes(a.Id, attributes, true), "ungroup");
        Check.That(Sessions.Save(doc).Saved, "saved");
        Check.Equal("a[0/0] b[1/1]", Stored(doc), "members/records");
    }

    [Test]
    public static void UngroupingAloneInALazyLevelIsSaved(RhinoDoc doc, Action<string> note)
    {
        var (_, id) = Pair(doc, doc.Groups.Add("Chosen"));
        Sessions.OpenObject(doc, id, mode: OpenMode.Lazy);
        Sessions.Extract(doc, [0]);
        var a = Editable(doc, "a");
        var attributes = a.Attributes.Duplicate();
        attributes.RemoveFromAllGroups();
        Check.That(doc.Objects.ModifyAttributes(a.Id, attributes, true), "ungroup");
        Check.That(Sessions.Save(doc).Saved, "saved");
        Check.Equal("a[0/0] b[1/1]", Stored(doc), "members/records");
    }

    [Test]
    public static void GroupingPutBackAsItWasWritesNothing(RhinoDoc doc, Action<string> note)
    {
        int group = doc.Groups.Add("Chosen");
        var (d, id) = Pair(doc, group);
        var before = d.GetObjects().Select(o => o.Id).ToArray();
        Sessions.OpenObject(doc, id, mode: OpenMode.Copy);
        Check.That(!Sessions.Save(doc).Saved, "untouched grouped block");

        Sessions.OpenObject(doc, id, mode: OpenMode.Copy);
        var a = Editable(doc, "a");
        var attributes = a.Attributes.Duplicate();
        attributes.RemoveFromAllGroups();
        doc.Objects.ModifyAttributes(a.Id, attributes, true);
        doc.Groups.AddToGroup(group, a.Id);
        Check.That(!Sessions.Save(doc).Saved, "same groups again");
        Check.That(before.SequenceEqual(doc.InstanceDefinitions.Find("Grouped").GetObjects().Select(o => o.Id)), "not rewritten");
    }

    [Test]
    public static void GroupingInAnOuterLevelSurvivesGoingIn(RhinoDoc doc, Action<string> note)
    {
        var inner = Define(doc, "Inner", Item(Box(0), "seat"));
        var outer = Define(doc, "Grouped", Item(Box(5), "a"), Place(inner, Transform.Identity, "b"));
        var id = Insert(doc, outer, Transform.Identity, "g");
        Sessions.OpenObject(doc, id, mode: OpenMode.Copy);
        doc.Groups.AddToGroup(doc.Groups.Add("Made"), Editable(doc, "a").Id);
        Sessions.OpenObject(doc, Editable(doc, "b").Id, mode: OpenMode.Copy);
        Sessions.Save(doc);
        Check.That(Sessions.Save(doc).Saved, "outer level saved");
        Check.Equal("a[1/1] b[0/0]", Stored(doc), "members/records");
    }

    // ------------------------------------------------------------ opening rebuilds lost groups

    private static void OpeningRebuilds(RhinoDoc doc, OpenMode mode)
    {
        var d = WithLostGroup(doc);
        var id = Insert(doc, d, Transform.Identity, "g");
        int before = doc.Groups.Count;
        Sessions.OpenObject(doc, id, mode: mode);
        if (mode == OpenMode.Lazy) Sessions.Extract(doc, [0, 1, 2]);
        var a = Editable(doc, "a").Attributes.GetGroupList() ?? [];
        var b = Editable(doc, "b").Attributes.GetGroupList() ?? [];
        Check.That(a.Length == 1 && a.SequenceEqual(b), "a and b are in one group while open");
        Check.Equal(0, Editable(doc, "c").Attributes.GroupCount, "c");
        Check.Equal(before + 1, doc.Groups.Count, "one group made");
        Check.That(!Sessions.Save(doc).Saved, "nothing of the user's to save");
        Check.Equal("a[1/1] b[1/1] c[0/0]", Stored(doc), "members/records");

        Sessions.OpenObject(doc, id, mode: mode);
        Sessions.Cancel(doc);
        Check.Equal(before + 1, doc.Groups.Count, "no more groups on the next open");
    }

    [Test]
    public static void OpeningABlockRebuildsALostGroup(RhinoDoc doc, Action<string> note)
        => OpeningRebuilds(doc, OpenMode.Copy);

    [Test]
    public static void OpeningALazyLevelRebuildsALostGroup(RhinoDoc doc, Action<string> note)
        => OpeningRebuilds(doc, OpenMode.Lazy);

    [Test]
    public static void GroupsAreBackAfterTwoReopens(RhinoDoc doc, Action<string> note)
    {
        var (_, _) = Pair(doc, doc.Groups.Add("Chosen"));
        using var first = Reopen(doc);
        using var second = Reopen(first);
        var instance = second.Objects.GetObjectList(ObjectType.InstanceReference).Single();
        Sessions.OpenObject(second, instance.Id, mode: OpenMode.Copy);
        var a = Editable(second, "a").Attributes.GetGroupList() ?? [];
        Check.That(a.Length == 1 && a.SequenceEqual(Editable(second, "b").Attributes.GetGroupList() ?? []), "grouped again");
        Check.Equal("Chosen", second.Groups.GroupName(a[0]), "name");
        Sessions.Cancel(second);
    }

    [Test]
    public static void SpeedOfOpeningABlockWithLostGroups(RhinoDoc doc, Action<string> note)
    {
        const int count = 10000;
        var geometry = Enumerable.Range(0, count).Select(i => (GeometryBase)Box(i * 2)).ToArray();
        var attributes = Enumerable.Range(0, count).Select(i =>
        {
            var a = new ObjectAttributes { Name = "p" + i };
            a.SetUserString(Key, JsonSerializer.Serialize(new[] { new { Id = Lost, Name = "Lost" } }));
            return a;
        }).ToArray();
        int index = doc.InstanceDefinitions.Add("Grouped", "test", Point3d.Origin, geometry, attributes);
        var id = Insert(doc, doc.InstanceDefinitions[index], Transform.Identity, "g");
        foreach (var title in new[] { "rebuilding 10,000 records", "again, nothing to rebuild" })
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Sessions.OpenObject(doc, id, mode: OpenMode.Lazy);
            note($"lazy open, {title}: {watch.Elapsed.TotalMilliseconds:0} ms");
            Sessions.Cancel(doc);
        }
    }

    // ------------------------------------------------------------ attribute changes

    /// <summary>An object recorded as a member of a group that exists, but is not in it, as Rhino 8 leaves it.</summary>
    private static InstanceDefinition WithDroppedMembership(RhinoDoc doc)
    {
        int group = doc.Groups.Add("Chosen");
        var a = new ObjectAttributes { Name = "a" };
        a.SetUserString(Key, JsonSerializer.Serialize(new[] { new { Id = doc.Groups.FindIndex(group).Id, Name = "Chosen" } }));
        int index = doc.InstanceDefinitions.Add("Grouped", "test", Point3d.Origin, new GeometryBase[] { Box(0) }, new[] { a });
        return doc.InstanceDefinitions[index];
    }

    [Test]
    public static void SetAttributesKeepsARecordWhoseMembershipRhinoDropped(RhinoDoc doc, Action<string> note)
    {
        var obj = WithDroppedMembership(doc).GetObjects()[0];
        var a = obj.Attributes.Duplicate();
        a.Name = "renamed";
        Definitions.SetAttributes(doc, obj, a);
        Check.Equal("renamed[0/1]", Stored(doc), "members/records");
        Check.Equal(1, Definitions.RebuildGroups(doc, doc.InstanceDefinitions.Find("Grouped")), "can be rebuilt");
    }

    [Test]
    public static void SetAttributesKeepsAndRemovesLiveGroups(RhinoDoc doc, Action<string> note)
    {
        var (d, _) = Pair(doc, doc.Groups.Add("Chosen"));
        int groups = doc.Groups.Count;
        var obj = d.GetObjects().Single(o => o.Attributes.Name == "a");
        var a = obj.Attributes.Duplicate();
        a.SetUserString("Plugin.Key", "changed");
        Definitions.SetAttributes(doc, obj, a);
        Check.Equal("a[1/1] b[1/1]", Stored(doc), "kept");
        Check.Equal(groups, doc.Groups.Count, "no extra groups");

        obj = doc.InstanceDefinitions.Find("Grouped").GetObjects().Single(o => o.Attributes.Name == "a");
        a = obj.Attributes.Duplicate();
        a.RemoveFromAllGroups();
        Definitions.SetAttributes(doc, obj, a);
        Check.Equal("a[0/0] b[1/1]", Stored(doc), "removed");
    }

    /// <summary>Reports whether recorded groups are still in the document after two save and reopen rounds.</summary>
    [Test]
    public static void RecordedGroupsAcrossTwoReopens(RhinoDoc doc, Action<string> note)
    {
        int group = doc.Groups.Add("Chosen");
        var d = Define(doc, "Grouped", Item(Box(0), "a", group), Item(Box(2), "b", group));
        Insert(doc, d, Transform.Identity, "g");
        using var first = Reopen(doc);
        using var second = Reopen(first);
        foreach (var (title, file) in new[] { ("first", first), ("second", second) })
        {
            var read = Definitions.Read(file, file.InstanceDefinitions.Find("Grouped"));
            note($"{title} reopen: {file.Groups.Count} group(s) in the file, a is in {read[0].Attributes.GroupCount}, " +
                 $"record kept {Recorded(file.InstanceDefinitions.Find("Grouped").GetObjects()[0]).Length == 1}");
        }
    }
}
