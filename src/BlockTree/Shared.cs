// Copyright (c) 2026 Orinstar. SPDX-License-Identifier: MIT
using System.Collections.Concurrent;
using Rhino;

namespace BlockTree;

/// <summary>
/// What every copy of BlockTree in one Rhino has to know about the others. Plugins may each build
/// the source into themselves, so there can be several copies, of different versions, side by side.
///
/// Only .NET's own types are put here, so that one copy can read what another wrote. The names and
/// the form of the keys are a promise between versions: never change what they mean.
/// </summary>
internal static class Shared
{
    private const string Live = "BlockTree.Shared.LiveSessions";
    private const string Pending = "BlockTree.Shared.PendingUndo";

    public static string Key(RhinoDoc doc, Guid session) => $"{doc.RuntimeSerialNumber}/{session:N}";

    /// <summary>Sessions open now, in whichever copy.</summary>
    public static ConcurrentDictionary<string, bool> LiveSessions => Table(Live);

    /// <summary>Sessions that have closed and still have undo steps to make.</summary>
    public static ConcurrentDictionary<string, bool> PendingUndo => Table(Pending);

    public static bool Any(ConcurrentDictionary<string, bool> table, RhinoDoc doc)
        => table.Keys.Any(k => k.StartsWith($"{doc.RuntimeSerialNumber}/", StringComparison.Ordinal));

    public static void Forget(RhinoDoc doc)
    {
        foreach (var table in new[] { LiveSessions, PendingUndo })
            foreach (var key in table.Keys.Where(k => k.StartsWith($"{doc.RuntimeSerialNumber}/", StringComparison.Ordinal)))
                table.TryRemove(key, out _);
    }

    private static ConcurrentDictionary<string, bool> Table(string name)
    {
        // The lock is on the application domain, the one object every copy has in common.
        lock (AppDomain.CurrentDomain)
        {
            if (AppDomain.CurrentDomain.GetData(name) is ConcurrentDictionary<string, bool> table) return table;
            table = new ConcurrentDictionary<string, bool>();
            AppDomain.CurrentDomain.SetData(name, table);
            return table;
        }
    }
}
