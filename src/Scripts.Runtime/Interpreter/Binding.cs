// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace Scripts.Runtime.Interpreter;

/// <summary>Storage cell of a variable; closures capture the cell, so later assignments are visible to them.</summary>
internal sealed class Binding(Value value, bool isMutable)
{
    public Value Value { get; set; } = value;

    public bool IsMutable { get; } = isMutable;
}
