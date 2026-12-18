// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Scripts.Runtime.Interpreter;

/// <summary>Lexical scope: a few bindings are kept in arrays, a dictionary takes over once the scope grows.</summary>
internal sealed class Scope(Scope? parent, FileEnvironment fileEnvironment)
{
    private const int LinearSearchCapacity = 8;

    private string[]? names;
    private Binding[]? bindings;
    private string?[]? slotNames;
    private Binding?[]? slots;
    private int count;
    private int slotCount;
    private Dictionary<string, Binding>? index;

    public Scope? Parent { get; } = parent;

    public FileEnvironment FileEnvironment { get; } = fileEnvironment;

    public void Declare(string name, Binding binding)
    {
        if (index is not null)
        {
            index[name] = binding;
            return;
        }

        if (count == LinearSearchCapacity)
        {
            PromoteToDictionary();
            index![name] = binding;
            return;
        }

        names ??= new string[4];
        bindings ??= new Binding[4];
        if (count == names.Length)
        {
            Array.Resize(ref names, count * 2);
            Array.Resize(ref bindings, count * 2);
        }

        names[count] = name;
        bindings[count] = binding;
        count++;
    }

    public void DeclareAt(int slot, string name, Binding binding)
    {
        var required = slot + 1;
        if (slots is null)
        {
            var initial = Math.Max(4, required);
            slotNames = new string?[initial];
            slots = new Binding?[initial];
        }
        else if (required > slots.Length)
        {
            var grown = Math.Max(required, slots.Length * 2);
            Array.Resize(ref slotNames, grown);
            Array.Resize(ref slots, grown);
        }

        slotNames![slot] = name;
        slots![slot] = binding;
        if (slot >= slotCount)
        {
            slotCount = required;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Binding GetAt(int slot) => slots![slot] ?? throw UnboundSlot(slot);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static InvalidOperationException UnboundSlot(int slot) =>
        new($"unbound slot {slot}");

    public bool TryGetLocal(string name, [MaybeNullWhen(false)] out Binding binding)
    {
        if (index is not null)
        {
            return index.TryGetValue(name, out binding);
        }

        var localNames = names;
        for (var position = count - 1; position >= 0; position--)
        {
            if (ReferenceEquals(localNames![position], name)
                || string.Equals(localNames[position], name, StringComparison.Ordinal))
            {
                binding = bindings![position];
                return true;
            }
        }

        binding = null;
        return false;
    }

    public Binding? Find(string name)
    {
        for (var scope = this; scope is not null; scope = scope.Parent)
        {
            if (scope.index is not null)
            {
                if (scope.index.TryGetValue(name, out var indexed))
                {
                    return indexed;
                }
            }
            else
            {
                var localNames = scope.names;
                var localBindings = scope.bindings;
                for (var position = scope.count - 1; position >= 0; position--)
                {
                    if (ReferenceEquals(localNames![position], name)
                        || string.Equals(localNames[position], name, StringComparison.Ordinal))
                    {
                        return localBindings![position];
                    }
                }
            }

            if (scope.TryGetSlot(name, out var slotted))
            {
                return slotted;
            }
        }

        return null;
    }

    private bool TryGetSlot(string name, [MaybeNullWhen(false)] out Binding binding)
    {
        var localNames = slotNames;
        for (var position = slotCount - 1; position >= 0; position--)
        {
            if (ReferenceEquals(localNames![position], name)
                || string.Equals(localNames[position], name, StringComparison.Ordinal))
            {
                binding = slots![position]!;
                return true;
            }
        }

        binding = null;
        return false;
    }

    private void PromoteToDictionary()
    {
        index = new Dictionary<string, Binding>(count * 2, StringComparer.Ordinal);
        for (var position = 0; position < count; position++)
        {
            index[names![position]] = bindings![position];
        }

        names = null;
        bindings = null;
    }
}
