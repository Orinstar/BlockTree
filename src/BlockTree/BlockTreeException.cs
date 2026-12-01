// Copyright (c) 2026 Orinstar. SPDX-License-Identifier: MIT
namespace BlockTree;

/// <summary>A request BlockTree refused or could not carry out. The message is written for the user.</summary>
public sealed class BlockTreeException(string message) : Exception(message);
