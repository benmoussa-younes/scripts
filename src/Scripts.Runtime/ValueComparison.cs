// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace Scripts.Runtime;

public static class ValueComparison
{
    public static IComparer<Value> Ordering { get; } = Comparer<Value>.Create(Compare);

    public static int Compare(Value left, Value right)
    {
        if (left is IntegerValue leftInteger && right is IntegerValue rightInteger)
        {
            return leftInteger.Number.CompareTo(rightInteger.Number);
        }

        if (left is FloatValue leftFloat && right is FloatValue rightFloat)
        {
            return leftFloat.Number.CompareTo(rightFloat.Number);
        }

        if (left is StringValue leftString && right is StringValue rightString)
        {
            return string.CompareOrdinal(leftString.Text, rightString.Text);
        }

        if (left is PathValue leftPath && right is PathValue rightPath)
        {
            return string.CompareOrdinal(leftPath.Text, rightPath.Text);
        }

        throw new ArgumentException($"values not orderable: {left.GetType().Name} and {right.GetType().Name}");
    }

    public static bool AreEqual(Value left, Value right)
    {
        if (left is IntegerValue leftInteger && right is IntegerValue rightInteger)
        {
            return leftInteger.Number == rightInteger.Number;
        }

        if (left is StringValue leftString && right is StringValue rightString)
        {
            return string.Equals(leftString.Text, rightString.Text, StringComparison.Ordinal);
        }

        if (left is BooleanValue leftBoolean && right is BooleanValue rightBoolean)
        {
            return leftBoolean.Flag == rightBoolean.Flag;
        }

        if (left is PathValue leftPath && right is PathValue rightPath)
        {
            return string.Equals(leftPath.Text, rightPath.Text, StringComparison.Ordinal);
        }

        return left.Equals(right);
    }
}
