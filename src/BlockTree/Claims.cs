// Copyright (c) 2026 Orinstar. SPDX-License-Identifier: MIT
using Rhino.DocObjects;

namespace BlockTree;

/// <summary>A plugin's claim on a block: it wants to open the block itself, with its own command.</summary>
public sealed record Claim(string Owner, string OpenCommand);

/// <summary>Thrown instead of opening a claimed block. The caller should run <see cref="Claim.OpenCommand"/>.</summary>
public sealed class BlockClaimedException(Claim claim)
    : Exception($"This block belongs to {claim.Owner}. Open it with {claim.OpenCommand}.")
{
    public Claim Claim { get; } = claim;
}

/// <summary>
/// The edit-claim hook. Claims are user text on the instance or the definition, so every plugin
/// sees them, whichever copy of BlockTree it loaded.
/// </summary>
public static class Claims
{
    public const string OwnerKey = "BlockTree.Owner";
    public const string CommandKey = "BlockTree.OpenCommand";

    /// <summary>Claims every instance of a definition.</summary>
    public static void Set(InstanceDefinition definition, Claim claim)
    {
        definition.SetUserString(OwnerKey, claim.Owner);
        definition.SetUserString(CommandKey, claim.OpenCommand);
    }

    /// <summary>The claim on an instance, or on its definition, or null.</summary>
    public static Claim? Find(InstanceObject instance)
    {
        string? owner = instance.Attributes.GetUserString(OwnerKey);
        string? command = instance.Attributes.GetUserString(CommandKey);
        if (string.IsNullOrEmpty(owner))
        {
            owner = instance.InstanceDefinition.GetUserString(OwnerKey);
            command = instance.InstanceDefinition.GetUserString(CommandKey);
        }
        return string.IsNullOrEmpty(owner) ? null : new Claim(owner, command ?? "");
    }
}
