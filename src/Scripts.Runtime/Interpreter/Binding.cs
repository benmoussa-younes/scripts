// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace Scripts.Runtime.Interpreter;

internal sealed class Binding(Value value, bool isMutable)
{
    public Value Value { get; set; } = value;

    public bool IsMutable { get; private set; } = isMutable;

    internal string? Name { get; set; }

    public void Reset(Value value, bool isMutable)
    {
        Value = value;
        IsMutable = isMutable;
    }
}
