// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Core;

namespace Scripts.Runtime.Interpreter;

internal enum ExecutionStatus
{
    Normal,
    Break,
    Continue,
    Return,
}

internal enum CopyMode
{
    None,

    Owned,

    ForImmutableBinding,
}

internal sealed class PropagationSignal(Value propagatedValue) : Exception("value propagation")
{
    public Value PropagatedValue { get; } = propagatedValue;
}

internal sealed class ControlSignal(ExecutionStatus status) : Exception("control flow")
{
    public ExecutionStatus Status { get; } = status;
}

internal sealed record ResolvedStandardCall(StdlibEntry Entry, StdlibImplementation Implementation, bool IsMethod)
{
    public bool MutatesReceiver { get; } = IsMethod && Entry.Name is "append" or "remove_key" or "insert_at" or "remove_at";
}
