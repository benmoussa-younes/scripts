// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Scripts.Runtime.Interpreter;

internal sealed class Scope(Scope? parent, FileEnvironment fileEnvironment)
{
    private const int LinearSearchCapacity = 8;
    private const int InlineSlotCount = 4;

    private Binding[]? bindings;
    private Binding? slot0;
    private Binding? slot1;
    private Binding? slot2;
    private Binding? slot3;
    private Binding?[]? overflowSlots;
    private int count;
    private int slotCount;
    private Dictionary<string, Binding>? index;

    public Scope? Parent { get; private set; } = parent;

    public FileEnvironment FileEnvironment { get; private set; } = fileEnvironment;

    public void Reset(Scope? parent, FileEnvironment fileEnvironment)
    {
        Parent = parent;
        FileEnvironment = fileEnvironment;
        slot0 = null;
        slot1 = null;
        slot2 = null;
        slot3 = null;
        if (overflowSlots is not null)
        {
            Array.Clear(overflowSlots);
        }

        slotCount = 0;
        bindings = null;
        count = 0;
        index = null;
    }

    public void Declare(string name, Binding binding)
    {
        binding.Name = name;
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

        bindings ??= new Binding[4];
        if (count == bindings.Length)
        {
            Array.Resize(ref bindings, count * 2);
        }

        bindings[count] = binding;
        count++;
    }

    public void DeclareAt(int slot, string name, Binding binding)
    {
        binding.Name = name;
        switch (slot)
        {
            case 0:
                slot0 = binding;
                break;
            case 1:
                slot1 = binding;
                break;
            case 2:
                slot2 = binding;
                break;
            case 3:
                slot3 = binding;
                break;
            default:
                var position = slot - InlineSlotCount;
                if (overflowSlots is null)
                {
                    overflowSlots = new Binding?[Math.Max(4, position + 1)];
                }
                else if (position >= overflowSlots.Length)
                {
                    Array.Resize(ref overflowSlots, Math.Max(position + 1, overflowSlots.Length * 2));
                }

                overflowSlots[position] = binding;
                break;
        }

        if (slot >= slotCount)
        {
            slotCount = slot + 1;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Binding GetAt(int slot)
    {
        var binding = SlotAt(slot);
        return binding ?? throw UnboundSlot(slot);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Binding? SlotAt(int slot) => slot switch
    {
        0 => slot0,
        1 => slot1,
        2 => slot2,
        3 => slot3,
        _ => overflowSlots is { } overflow && (uint)(slot - InlineSlotCount) < (uint)overflow.Length
            ? overflow[slot - InlineSlotCount]
            : null,
    };

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static InvalidOperationException UnboundSlot(int slot) =>
        new($"unbound slot {slot}");

    public bool TryGetLocal(string name, [MaybeNullWhen(false)] out Binding binding)
    {
        if (index is not null)
        {
            return index.TryGetValue(name, out binding);
        }

        var localBindings = bindings;
        for (var position = count - 1; position >= 0; position--)
        {
            var candidate = localBindings![position];
            if (ReferenceEquals(candidate.Name, name)
                || string.Equals(candidate.Name, name, StringComparison.Ordinal))
            {
                binding = candidate;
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
                var localBindings = scope.bindings;
                for (var position = scope.count - 1; position >= 0; position--)
                {
                    var candidate = localBindings![position];
                    if (ReferenceEquals(candidate.Name, name)
                        || string.Equals(candidate.Name, name, StringComparison.Ordinal))
                    {
                        return candidate;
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
        for (var position = slotCount - 1; position >= 0; position--)
        {
            var candidate = SlotAt(position);
            if (candidate is not null
                && (ReferenceEquals(candidate.Name, name)
                    || string.Equals(candidate.Name, name, StringComparison.Ordinal)))
            {
                binding = candidate;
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
            var binding = bindings![position];
            index[binding.Name!] = binding;
        }

        bindings = null;
    }
}
