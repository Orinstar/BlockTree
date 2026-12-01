// Copyright (c) 2026 Orinstar. SPDX-License-Identifier: MIT
using System.Diagnostics;

namespace BlockTree;

/// <summary>
/// Optional timing of BlockTree's internal steps, for speed work. Off unless <see cref="Timer"/> is set.
/// </summary>
public static class Diagnostics
{
    /// <summary>Called with a step name and its milliseconds when set.</summary>
    public static Action<string, double>? Timer { get; set; }

    internal static Step Time(string name) => new(Timer is null ? null : name);

    internal readonly struct Step : IDisposable
    {
        private readonly string? _name;
        private readonly long _start;

        public Step(string? name)
        {
            _name = name;
            _start = name is null ? 0 : Stopwatch.GetTimestamp();
        }

        public void Dispose()
        {
            if (_name is not null) Timer?.Invoke(_name, Stopwatch.GetElapsedTime(_start).TotalMilliseconds);
        }
    }
}
