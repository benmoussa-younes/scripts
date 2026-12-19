// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;
using Scripts.Core;
using static Scripts.Runtime.ArgumentAccess;

namespace Scripts.Runtime;

internal static class ListFunctions
{
    public static void Register(Dictionary<string, StdlibImplementation> table)
    {
        table["list<T>.length"] = (context, arguments) => IntegerValue.From(List(arguments, 0).Items.Count);
        table["list<T>.get_at_index"] = Get;
        table["list<T>.append"] = Append;
        table["list<T>.contains"] = Contains;
        table["list<string>.join"] = Join;
        table["list<T>.filter"] = Filter;
        table["list<T>.transform"] = Transform;
        table["list<T>.fold"] = Fold;
        table["list<T>.sorted"] = Sorted;
        table["list<T>.reversed"] = Reversed;
        table["list<T>.sorted_by"] = SortedBy;
        table["list<result<T,E>>.collect"] = Collect;
        table["list<T>.any_match"] = Any;
        table["list<T>.all_match"] = All;
        table["list<T>.count"] = Count;
        table["list<T>.find_first"] = Find;
        table["list<integer>.sum"] = Sum;
        table["list<float>.sum_floats"] = SumFloats;
        table["list<T>.minimum"] = Min;
        table["list<T>.maximum"] = Max;
        table["list<T>.slice"] = Slice;
        table["list<T>.insert_at"] = InsertAt;
        table["list<T>.remove_at"] = RemoveAt;
        table["list<T>.distinct"] = Distinct;
        table["list<list<T>>.flatten"] = Flatten;
        table["list<T>.chunked"] = Chunked;
        table["list<T>.group_by"] = GroupBy;
    }

    private static Value Slice(RuntimeContext context, Value[] arguments)
    {
        var items = List(arguments, 0).Items;
        var startIndex = Integer(arguments, 1);
        var count = Integer(arguments, 2);
        if (startIndex < 0 || count < 0 || startIndex > items.Count || count > items.Count - startIndex)
        {
            return ResultValue.Error(ErrorValues.Error("out_of_range", "", $"slice [{startIndex}, {startIndex + count}) is outside a list of length {items.Count}"));
        }

        var result = new List<Value>((int)count);
        for (var index = (int)startIndex; index < startIndex + count; index++)
        {
            result.Add(items[index].DeepCopy());
        }

        return ResultValue.Ok(new ListValue(result));
    }

    private static Value Chunked(RuntimeContext context, Value[] arguments)
    {
        var items = List(arguments, 0).Items;
        var size = Integer(arguments, 1);
        if (size <= 0)
        {
            return ResultValue.Error(ErrorValues.Error(
                "invalid_argument",
                string.Empty,
                "chunk size must be positive"));
        }

        if (items.Count == 0)
        {
            return ResultValue.Ok(new ListValue([]));
        }

        var chunkSize = (int)Math.Min(size, items.Count);
        var chunkCount = (items.Count + chunkSize - 1) / chunkSize;
        SizeLimits.EnsureListLength(chunkCount);
        var result = new List<Value>(chunkCount);
        for (var offset = 0; offset < items.Count; offset += chunkSize)
        {
            var length = Math.Min(chunkSize, items.Count - offset);
            var chunk = new List<Value>(length);
            for (var index = 0; index < length; index++)
            {
                chunk.Add(items[offset + index].DeepCopy());
            }

            result.Add(new ListValue(chunk));
        }

        return ResultValue.Ok(new ListValue(result));
    }

    private static Value InsertAt(RuntimeContext context, Value[] arguments)
    {
        var items = List(arguments, 0).Items;
        var index = Integer(arguments, 1);
        if (index < 0 || index > items.Count)
        {
            return ResultValue.Error(ErrorValues.Error("out_of_range", "", $"index {index} is outside 0..{items.Count}"));
        }

        SizeLimits.EnsureListLength((long)items.Count + 1);
        items.Insert((int)index, arguments[2].DeepCopy());
        return ResultValue.Ok(UnitValue.Instance);
    }

    private static Value RemoveAt(RuntimeContext context, Value[] arguments)
    {
        var items = List(arguments, 0).Items;
        var index = Integer(arguments, 1);
        if (index < 0 || index >= items.Count)
        {
            return ResultValue.Error(ErrorValues.Error("missing_index", "", $"missing index {index} in a list of length {items.Count}"));
        }

        var removed = items[(int)index].DeepCopy();
        items.RemoveAt((int)index);
        return ResultValue.Ok(removed);
    }

    private static Value Distinct(RuntimeContext context, Value[] arguments)
    {
        var items = List(arguments, 0).Items;
        var seen = new HashSet<Value>();
        var unique = new List<Value>(items.Count);
        foreach (var item in items)
        {
            if (seen.Add(item))
            {
                unique.Add(item.DeepCopy());
            }
        }

        return new ListValue(unique);
    }

    private static Value Flatten(RuntimeContext context, Value[] arguments)
    {
        var flattened = new List<Value>();
        foreach (var inner in List(arguments, 0).Items)
        {
            foreach (var item in ((ListValue)inner).Items)
            {
                flattened.Add(item.DeepCopy());
                SizeLimits.EnsureListLength(flattened.Count);
            }
        }

        return new ListValue(flattened);
    }

    private static Value GroupBy(RuntimeContext context, Value[] arguments)
    {
        var keyFunction = Function(arguments, 1);
        var groups = new MapValue();
        foreach (var item in List(arguments, 0).Items)
        {
            var key = context.InvokeOne(keyFunction, item);
            if (groups.TryGet(key, out var existing))
            {
                ((ListValue)existing).Items.Add(item.DeepCopy());
                continue;
            }

            groups.Set(key.DeepCopy(), new ListValue([item.DeepCopy()]));
        }

        return groups;
    }

    private static Value Any(RuntimeContext context, Value[] arguments)
    {
        var predicate = Function(arguments, 1);
        var items = List(arguments, 0).Items;
        var snapshot = predicate.IsPure ? null : items.ToArray();
        var count = snapshot?.Length ?? items.Count;
        for (var position = 0; position < count; position++)
        {
            var item = snapshot is null ? items[position] : snapshot[position];
            if (((BooleanValue)context.InvokeOne(predicate, item)).Flag)
            {
                return BooleanValue.True;
            }
        }

        return BooleanValue.False;
    }

    private static Value All(RuntimeContext context, Value[] arguments)
    {
        var predicate = Function(arguments, 1);
        var items = List(arguments, 0).Items;
        var snapshot = predicate.IsPure ? null : items.ToArray();
        var count = snapshot?.Length ?? items.Count;
        for (var position = 0; position < count; position++)
        {
            var item = snapshot is null ? items[position] : snapshot[position];
            if (!((BooleanValue)context.InvokeOne(predicate, item)).Flag)
            {
                return BooleanValue.False;
            }
        }

        return BooleanValue.True;
    }

    private static Value Count(RuntimeContext context, Value[] arguments)
    {
        var predicate = Function(arguments, 1);
        var items = List(arguments, 0).Items;
        var snapshot = predicate.IsPure ? null : items.ToArray();
        var count = snapshot?.Length ?? items.Count;
        var matching = 0L;
        for (var position = 0; position < count; position++)
        {
            var item = snapshot is null ? items[position] : snapshot[position];
            if (((BooleanValue)context.InvokeOne(predicate, item)).Flag)
            {
                matching++;
            }
        }

        return IntegerValue.From(matching);
    }

    private static Value Find(RuntimeContext context, Value[] arguments)
    {
        var predicate = Function(arguments, 1);
        var items = List(arguments, 0).Items;
        var snapshot = predicate.IsPure ? null : items.ToArray();
        var count = snapshot?.Length ?? items.Count;
        for (var position = 0; position < count; position++)
        {
            var item = snapshot is null ? items[position] : snapshot[position];
            if (((BooleanValue)context.InvokeOne(predicate, item)).Flag)
            {
                return ResultValue.Ok(item.DeepCopy());
            }
        }

        return ResultValue.Error(ErrorValues.Error("not_found", "", "no element satisfies the predicate"));
    }

    private static Value Sum(RuntimeContext context, Value[] arguments)
    {
        Value total = IntegerValue.From(0);
        foreach (var item in List(arguments, 0).Items)
        {
            total = ArithmeticOperations.Add(total, item);
        }

        return total;
    }

    private static Value SumFloats(RuntimeContext context, Value[] arguments)
    {
        var total = 0.0;
        foreach (var item in List(arguments, 0).Items)
        {
            total += ((FloatValue)item).Number;
            if (!double.IsFinite(total))
            {
                return ResultValue.Error(ErrorValues.Error("out_of_range", string.Empty, "float sum overflows to infinity"));
            }
        }

        return ResultValue.Ok(new FloatValue(total == 0.0 ? 0.0 : total));
    }

    private static Value Min(RuntimeContext context, Value[] arguments) =>
        Extremum(List(arguments, 0).Items, smaller: true);

    private static Value Max(RuntimeContext context, Value[] arguments) =>
        Extremum(List(arguments, 0).Items, smaller: false);

    private static Value Extremum(IReadOnlyList<Value> items, bool smaller)
    {
        if (items.Count == 0)
        {
            return ResultValue.Error(ErrorValues.Error("not_found", "", "the list is empty"));
        }

        var chosen = items[0];
        for (var index = 1; index < items.Count; index++)
        {
            var ordering = ValueComparison.Ordering.Compare(items[index], chosen);
            if (smaller ? ordering < 0 : ordering > 0)
            {
                chosen = items[index];
            }
        }

        return ResultValue.Ok(chosen.DeepCopy());
    }

    private static Value Collect(RuntimeContext context, Value[] arguments)
    {
        var items = List(arguments, 0).Items;
        var collected = new List<Value>(items.Count);
        foreach (var item in items)
        {
            var element = (ResultValue)item;
            if (!element.IsOk)
            {
                return element.DeepCopy();
            }

            collected.Add(element.Payload.DeepCopy());
        }

        return ResultValue.Ok(new ListValue(collected));
    }

    private static Value Get(RuntimeContext context, Value[] arguments)
    {
        var items = List(arguments, 0).Items;
        var index = Integer(arguments, 1);
        if (index >= 0 && index < items.Count)
        {
            return ResultValue.Ok(items[(int)index].DeepCopy());
        }

        return ResultValue.Error(ErrorValues.Error(
            "missing_index", "",
            $"missing index: {index} for a list of length {items.Count}"));
    }

    private static Value Append(RuntimeContext context, Value[] arguments)
    {
        var items = List(arguments, 0).Items;
        SizeLimits.EnsureListLength((long)items.Count + 1);
        items.Add(arguments[1].DeepCopy());
        return UnitValue.Instance;
    }

    private static Value Contains(RuntimeContext context, Value[] arguments)
    {
        var searched = arguments[1];
        foreach (var item in List(arguments, 0).Items)
        {
            if (ValueComparison.AreEqual(item, searched))
            {
                return BooleanValue.True;
            }
        }

        return BooleanValue.False;
    }

    private static Value Join(RuntimeContext context, Value[] arguments)
    {
        var items = List(arguments, 0).Items;
        var separator = Text(arguments, 1);
        var totalLength = items.Count == 0 ? 0L : (long)separator.Length * (items.Count - 1);
        foreach (var item in items)
        {
            totalLength += ((StringValue)item).Text.Length;
        }

        SizeLimits.EnsureStringLength(totalLength);
        var builder = new StringBuilder((int)totalLength);
        for (var index = 0; index < items.Count; index++)
        {
            if (index > 0)
            {
                builder.Append(separator);
            }

            builder.Append(((StringValue)items[index]).Text);
        }

        return new StringValue(builder.ToString());
    }

    private static Value Filter(RuntimeContext context, Value[] arguments)
    {
        var predicate = Function(arguments, 1);
        var items = List(arguments, 0).Items;
        var snapshot = predicate.IsPure ? null : items.ToArray();
        var count = snapshot?.Length ?? items.Count;
        var kept = new List<Value>();
        for (var position = 0; position < count; position++)
        {
            var item = snapshot is null ? items[position] : snapshot[position];
            if (((BooleanValue)context.InvokeOne(predicate, item)).Flag)
            {
                kept.Add(item.DeepCopy());
            }
        }

        return new ListValue(kept);
    }

    private static Value Transform(RuntimeContext context, Value[] arguments)
    {
        var mapper = Function(arguments, 1);
        var items = List(arguments, 0).Items;
        var snapshot = mapper.IsPure ? null : items.ToArray();
        var count = snapshot?.Length ?? items.Count;
        var converted = new List<Value>(count);
        for (var position = 0; position < count; position++)
        {
            var item = snapshot is null ? items[position] : snapshot[position];
            converted.Add(context.InvokeOne(mapper, item));
        }

        return new ListValue(converted);
    }

    private static Value Fold(RuntimeContext context, Value[] arguments)
    {
        var combiner = Function(arguments, 2);
        var items = List(arguments, 0).Items;
        var snapshot = combiner.IsPure ? null : items.ToArray();
        var count = snapshot?.Length ?? items.Count;
        var accumulator = arguments[1];
        for (var position = 0; position < count; position++)
        {
            var item = snapshot is null ? items[position] : snapshot[position];
            accumulator = context.InvokeTwo(combiner, accumulator, item);
        }

        return accumulator;
    }

    private static Value Sorted(RuntimeContext context, Value[] arguments) =>
        new ListValue(List(arguments, 0).Items.OrderBy(item => item, ValueComparison.Ordering).ToList());

    private static Value SortedBy(RuntimeContext context, Value[] arguments)
    {
        var key = Function(arguments, 1);
        var items = List(arguments, 0).Items;
        var snapshot = key.IsPure ? null : items.ToArray();
        var count = snapshot?.Length ?? items.Count;
        var keyed = new (Value Item, Value Key)[count];
        for (var index = 0; index < count; index++)
        {
            var item = snapshot is null ? items[index] : snapshot[index];
            keyed[index] = (item, context.InvokeOne(key, item));
        }

        return new ListValue(
            keyed.OrderBy(entry => entry.Key, ValueComparison.Ordering).Select(entry => entry.Item.DeepCopy()).ToList());
    }

    private static Value Reversed(RuntimeContext context, Value[] arguments)
    {
        var items = List(arguments, 0).Items;
        var reversed = new List<Value>(items.Count);
        for (var index = items.Count - 1; index >= 0; index--)
        {
            reversed.Add(items[index].DeepCopy());
        }

        return new ListValue(reversed);
    }
}
