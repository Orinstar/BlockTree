using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;
using static BlockTree.Tests.Scene;

namespace BlockTree.Tests;

/// <summary>
/// Show and Unlock during a session. Headless documents raise no command or object events, so these
/// do what the commands do and then call <see cref="Sessions.HoldOutside"/>, which there looks at
/// every held object. The commands themselves, and finding what changed from Rhino's events, are
/// tried in a Rhino window.
/// </summary>
public static class HoldTests
{
    private static List<RhinoObject> All(RhinoDoc doc)
        => doc.Objects.GetObjectList(new ObjectEnumeratorSettings { NormalObjects = true, LockedObjects = true, HiddenObjects = true }).ToList();

    private static RhinoObject Part(RhinoDoc doc, string name)
        => All(doc).SingleOrDefault(o => o.Attributes.Name == name && o.IsNormal && Sessions.IsTemporary(o))
           ?? throw new TestFailure($"no editable '{name}'");

    private static string Modes(RhinoDoc doc)
        => string.Join(" ", All(doc).Select(o => $"{o.Id}:{o.Attributes.Mode}").Order());

    private static void ShowAndUnlockAll(RhinoDoc doc)
    {
        foreach (var id in All(doc).Where(o => o.Attributes.Mode == ObjectMode.Hidden).Select(o => o.Id).ToList())
            doc.Objects.Show(id, true);
        foreach (var id in All(doc).Where(o => o.Attributes.Mode == ObjectMode.Locked).Select(o => o.Id).ToList())
            doc.Objects.Unlock(id, true);
    }

    private static (Guid Root, Guid Free, Guid Locked, Guid Hidden) Build(RhinoDoc doc)
    {
        var chair = Define(doc, "Chair", Item(Box(0, 0, 0, 0.5), "leg"));
        var room = Define(doc, "Room", Item(Box(0), "seat"), Item(Box(0, 0, 3), "lamp"),
            Place(chair, Transform.Translation(4, 0, 0), "chair"));
        var root = Insert(doc, room, Transform.Translation(0, 0, 10), "R");
        var free = doc.Objects.AddBrep(Box(100), Named("free"));
        var locked = doc.Objects.AddBrep(Box(103), Named("locked"));
        var hidden = doc.Objects.AddBrep(Box(106), Named("hidden"));
        doc.Objects.Lock(locked, true);
        doc.Objects.Hide(hidden, true);
        return (root, free, locked, hidden);
    }

    [Test]
    public static void ShowAndUnlockCannotBringBackWhatASessionHolds(RhinoDoc doc, Action<string> note)
    {
        foreach (var mode in new[] { OpenMode.Copy, OpenMode.Lazy })
        foreach (var outside in new[] { Outside.Lock, Outside.Hide })
        foreach (var nested in new[] { false, true })
        {
            using var d = RhinoDoc.CreateHeadless(null);
            var (root, _, _, _) = Build(d);
            var before = Modes(d);
            Sessions.OpenObject(d, root, outside, mode: mode);
            if (mode == OpenMode.Lazy) Sessions.ExtractAll(d);
            if (nested) Sessions.OpenObject(d, Part(d, "chair").Id, outside, mode: mode);
            if (nested && mode == OpenMode.Lazy) Sessions.ExtractAll(d);
            var open = Modes(d);
            string where = $"{mode}/{outside}/{(nested ? "nested" : "one level")}";

            ShowAndUnlockAll(d);
            Check.That(Sessions.HoldOutside(d) > 0, where + ": something was put back");
            Check.Equal(open, Modes(d), where + ": everything as it was before Show and Unlock");
            Check.Equal(0, Sessions.HoldOutside(d), where + ": nothing more to do");

            Sessions.CloseAll(d, save: true);
            Check.Equal(before, Modes(d), where + ": the model as it was after closing");
        }
    }

    [Test]
    public static void ObjectsBeingEditedStayShown(RhinoDoc doc, Action<string> note)
    {
        var (root, _, _, _) = Build(doc);
        Sessions.OpenObject(doc, root, Outside.Lock, mode: OpenMode.Copy);
        var lamp = Part(doc, "lamp").Id;
        var drawn = doc.Objects.AddBrep(Box(50), Named("drawn"));
        doc.Objects.Hide(lamp, true);
        doc.Objects.Hide(drawn, true);
        ShowAndUnlockAll(doc);
        Sessions.HoldOutside(doc);
        Check.Equal(ObjectMode.Normal, doc.Objects.FindId(lamp).Attributes.Mode, "a hidden object of the block comes back");
        Check.Equal(ObjectMode.Normal, doc.Objects.FindId(drawn).Attributes.Mode, "so does one drawn during the edit");
        Sessions.Save(doc);
        Check.Equal("seat lamp chair drawn", string.Join(" ", Names(doc.InstanceDefinitions.Find("Room"))), "block contents");
    }

    [Test]
    public static void NothingIsHeldWhileTheOutsideIsRevealed(RhinoDoc doc, Action<string> note)
    {
        var (root, free, _, _) = Build(doc);
        Sessions.OpenObject(doc, root, Outside.Lock, mode: OpenMode.Copy);
        using (Sessions.RevealOutside(doc))
        {
            Check.Equal(0, Sessions.HoldOutside(doc), "left alone while revealed");
            Check.Equal(ObjectMode.Normal, doc.Objects.FindId(free).Attributes.Mode, "still pickable");
        }
        Check.Equal(ObjectMode.Locked, doc.Objects.FindId(free).Attributes.Mode, "held again afterwards");
        doc.Objects.Unlock(free, true);
        Check.Equal(1, Sessions.HoldOutside(doc), "and holding works again");
        Sessions.Cancel(doc);
    }

    [Test]
    public static void ObjectsMovedInOrOutAreLeftWhereTheyWerePut(RhinoDoc doc, Action<string> note)
    {
        var (root, free, _, _) = Build(doc);
        Sessions.OpenObject(doc, root, Outside.Lock, mode: OpenMode.Copy);
        var movedIn = Sessions.Add(doc, [free]).Single();
        var movedOut = Sessions.Release(doc, [Part(doc, "lamp").Id]).Single();
        ShowAndUnlockAll(doc);
        Sessions.HoldOutside(doc);
        Check.Equal(ObjectMode.Hidden, doc.Objects.FindId(free).Attributes.Mode, "the original of what moved in stays hidden");
        Check.Equal(ObjectMode.Normal, doc.Objects.FindId(movedIn).Attributes.Mode, "its copy is editable");
        Check.Equal(ObjectMode.Normal, doc.Objects.FindId(movedOut).Attributes.Mode, "what moved out stays within reach");
        Sessions.Cancel(doc);
        Check.Equal("seat lamp chair", string.Join(" ", Names(doc.InstanceDefinitions.Find("Room"))), "cancel put the block back");
    }

    [Test]
    public static void ShownOnAHiddenLayerIsHeldOnceTheLayerComesBack(RhinoDoc doc, Action<string> note)
    {
        var (root, free, _, _) = Build(doc);
        int index = doc.Layers.Add(new Layer { Name = "away" });
        var attributes = doc.Objects.FindId(free).Attributes.Duplicate();
        attributes.LayerIndex = index;
        doc.Objects.ModifyAttributes(free, attributes, true);
        Sessions.OpenObject(doc, root, Outside.Lock, mode: OpenMode.Copy);
        doc.Layers[index].IsVisible = false;
        doc.Objects.Unlock(free, true);
        Sessions.HoldOutside(doc);
        doc.Layers[index].IsVisible = true;
        Sessions.HoldOutside(doc);
        Check.Equal(ObjectMode.Locked, doc.Objects.FindId(free).Attributes.Mode, "locked again");
        Sessions.Cancel(doc);
    }

    [Test]
    public static void AnOutsideObjectBroughtBackFromDeletionIsHeld(RhinoDoc doc, Action<string> note)
    {
        var (root, free, _, _) = Build(doc);
        Sessions.OpenObject(doc, root, Outside.Lock, mode: OpenMode.Copy);
        doc.Objects.Unlock(free, true);
        var gone = doc.Objects.FindId(free);
        Check.That(doc.Objects.Delete(gone, true), "deleted while unlocked");
        Check.Equal(0, Sessions.HoldOutside(doc), "nothing to put back while it is deleted");
        Check.That(doc.Objects.Undelete(gone.RuntimeSerialNumber), "brought back");
        Check.Equal(1, Sessions.HoldOutside(doc), "held again");
        Check.Equal(ObjectMode.Locked, doc.Objects.FindId(free).Attributes.Mode, "locked");
        Sessions.Cancel(doc);
    }

    [Test]
    public static void AGroupSessionHoldsTheOutsideToo(RhinoDoc doc, Action<string> note)
    {
        var a = doc.Objects.AddBrep(Box(0), Named("a"));
        var b = doc.Objects.AddBrep(Box(3), Named("b"));
        var other = doc.Objects.AddBrep(Box(10), Named("other"));
        int group = doc.Groups.Add([a, b]);
        Sessions.OpenGroup(doc, group, Outside.Hide);
        var open = Modes(doc);
        ShowAndUnlockAll(doc);
        Check.Equal(1, Sessions.HoldOutside(doc), "the outside object is put back");
        Check.Equal(open, Modes(doc), "members stay editable");
        Sessions.Save(doc);
        Check.Equal(ObjectMode.Normal, doc.Objects.FindId(other).Attributes.Mode, "shown again after closing");
    }
}
