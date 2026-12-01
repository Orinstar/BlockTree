// Copyright (c) 2026 Orinstar. SPDX-License-Identifier: MIT
using System.Text.Json;
using Rhino;
using Rhino.DocObjects;

namespace BlockTree;

/// <summary>
/// Group membership of objects inside definitions, kept in user text as well as in Rhino.
///
/// Rhino 8 drops this membership when a file is opened, and its definition calls drop it on write.
/// Rhino 9 keeps it, but makes new groups when attributes carrying groups are written.
/// So BlockTree always writes definition objects without groups, adds them back afterwards, and
/// records them under <see cref="Key"/> so they can be rebuilt in Rhino 8.
/// </summary>
internal static class GroupRecord
{
    public const string Key = "BlockTree.Groups";

    private sealed record Entry(Guid Id, string? Name);

    /// <summary>Live groups in a document by id. Built once per operation.</summary>
    public sealed class Table
    {
        private readonly RhinoDoc _doc;
        private readonly Dictionary<Guid, int> _byId = new();
        private readonly Dictionary<Guid, int> _created = new();

        public Table(RhinoDoc doc)
        {
            _doc = doc;
            for (int i = 0; i < doc.Groups.Count; i++)
                if (!doc.Groups.IsDeleted(i) && doc.Groups.FindIndex(i) is { } group)
                    _byId[group.Id] = i;
        }

        /// <summary>
        /// Brings the record on <paramref name="attributes"/> up to date before they are stored:
        /// the groups the object is to be in, plus any group it already recorded that is not in the
        /// document. Such an entry is all that is left of that grouping, so it is never dropped.
        /// A recorded group that is in the document but not among <paramref name="groups"/> was
        /// taken away, and goes, unless <paramref name="liveBefore"/> is given and does not have it
        /// either: Rhino dropped that membership, so the caller never had it to take away.
        /// </summary>
        public void Record(ObjectAttributes attributes, int[] groups, int[]? liveBefore = null)
        {
            var entries = groups.Select(i =>
                {
                    var g = _doc.Groups.FindIndex(i);
                    return new Entry(g.Id, g.Name);
                })
                .ToList();
            entries.AddRange(Parse(attributes.GetUserString(Key)).Where(e =>
                !_byId.TryGetValue(e.Id, out int index)
                || (liveBefore is not null && !liveBefore.Contains(index) && !groups.Contains(index))));
            Set(attributes, [.. entries]);
        }

        /// <summary>True once <see cref="Read"/> has created a lost group again.</summary>
        public bool MadeGroups => _created.Count > 0;

        /// <summary>True when the object records one of those groups by the id it had before.</summary>
        public bool NamesMadeGroup(RhinoObject obj)
            => Parse(obj.Attributes.GetUserString(Key)).Any(e => _created.ContainsKey(e.Id));

        /// <summary>True when the object records a group that is no longer in the document.</summary>
        public bool NamesLostGroup(RhinoObject obj)
            => Parse(obj.Attributes.GetUserString(Key)).Any(e => !_byId.ContainsKey(e.Id));

        /// <summary>
        /// Leaves on <paramref name="attributes"/> only the entries for groups that are not in the
        /// document. The others are carried by group membership once the object has been read, so
        /// that removing a membership removes it from the record too.
        /// </summary>
        public void KeepOnlyMissing(ObjectAttributes attributes)
        {
            var recorded = Parse(attributes.GetUserString(Key));
            if (recorded.Length > 0)
                Set(attributes, recorded.Where(e => !_byId.ContainsKey(e.Id) && !_created.ContainsKey(e.Id)).ToArray());
        }

        /// <summary>
        /// The record <paramref name="text"/> with each group created again by <see cref="Read"/>
        /// named by its new id, so that it is not created a second time.
        /// </summary>
        public string Renamed(string? text)
            => JsonSerializer.Serialize(Parse(text).Select(e => _created.TryGetValue(e.Id, out int index)
                ? new Entry(_doc.Groups.FindIndex(index).Id, e.Name)
                : e));

        private static void Set(ObjectAttributes attributes, Entry[] entries)
        {
            if (entries.Length > 0) attributes.SetUserString(Key, JsonSerializer.Serialize(entries));
            else attributes.DeleteUserString(Key);
        }

        /// <summary>
        /// The group indices a record names. A group no longer in the document is skipped, or
        /// created again with the same name when <paramref name="createMissing"/> is set.
        /// </summary>
        public List<int> Read(string? text, bool createMissing)
        {
            var result = new List<int>();
            foreach (var e in Parse(text))
            {
                if (_byId.TryGetValue(e.Id, out int index) || _created.TryGetValue(e.Id, out index))
                    result.Add(index);
                else if (createMissing)
                {
                    index = string.IsNullOrEmpty(e.Name) ? _doc.Groups.Add() : _doc.Groups.Add(e.Name);
                    if (index < 0) continue;
                    _created[e.Id] = index;
                    result.Add(index);
                }
            }
            return result;
        }

        /// <summary>True when the object is missing a recorded membership, or a recorded group is gone.</summary>
        public bool NeedsRebuild(RhinoObject obj)
        {
            var recorded = Parse(obj.Attributes.GetUserString(Key));
            if (recorded.Length == 0) return false;
            var live = obj.Attributes.GetGroupList() ?? [];
            return recorded.Any(e => !_byId.TryGetValue(e.Id, out int index) || !live.Contains(index));
        }

        private static Entry[] Parse(string? text)
        {
            if (string.IsNullOrEmpty(text)) return [];
            try { return JsonSerializer.Deserialize<Entry[]>(text) ?? []; }
            catch (JsonException) { return []; }
        }
    }
}
