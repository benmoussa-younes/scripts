// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.CompilerServices;
using System.Text;
using Scripts.Core;

namespace Scripts.Runtime;

public abstract class Value
{
    public abstract override bool Equals(object? other);

    public abstract override int GetHashCode();

    public virtual Value DeepCopy() => this;

}

public sealed class StringValue : Value
{
    private string text;

    private StringBuilder? builder;

    private bool pending;

    public StringValue(string text) => this.text = text;

    public string Text
    {
        get
        {
            if (pending)
            {
                text = builder!.ToString();
                pending = false;
            }

            builder = null;
            return text;
        }
    }

    internal bool HasAppendBuffer => builder is not null;

    public override bool Equals(object? other) => other is StringValue value && string.Equals(Text, value.Text, StringComparison.Ordinal);

    public override int GetHashCode() => Text.GetHashCode(StringComparison.Ordinal);

    public override Value DeepCopy() => new StringValue(Text);

    internal void RetireBufferRoot() => _ = Text;

    public static StringValue StartAppendBuffer(StringValue value)
    {
        var buffered = new StringBuilder(value.Text);
        return new StringValue(buffered);
    }

    private StringValue(StringBuilder builder)
    {
        text = string.Empty;
        this.builder = builder;
        pending = true;
    }

    public static StringValue Concatenate(StringValue left, StringValue right)
    {
        var rightText = right.Text;
        var leftLength = left.pending ? left.builder!.Length : left.text.Length;
        SizeLimits.EnsureStringLength((long)leftLength + rightText.Length);

        if (left.builder is not null)
        {
            left.builder.Append(rightText);
            left.pending = true;
            return left;
        }

        return new StringValue(string.Concat(left.text, rightText));
    }
}

public sealed class BytesValue(byte[] data) : Value
{
    private readonly byte[] data = data;

    public ReadOnlyMemory<byte> Data => data;

    public int Length => data.Length;

    public byte[] ToArray() => (byte[])data.Clone();

    public override Value DeepCopy() => this;

    public override bool Equals(object? other) =>
        other is BytesValue value && data.AsSpan().SequenceEqual(value.data);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var item in data)
        {
            hash.Add(item);
        }

        return hash.ToHashCode();
    }
}

public sealed class SecretValue : Value
{
    private byte[]? material;

    public SecretValue(string kind, byte[] material)
    {
        Kind = kind;
        this.material = material;
    }

    public string Kind { get; }

    public bool IsReleased => Volatile.Read(ref material) is null;

    public bool Matches(string kind) => !IsReleased && string.Equals(Kind, kind, StringComparison.Ordinal);

    public ReadOnlySpan<byte> Span => Volatile.Read(ref material) ?? throw new ObjectDisposedException(nameof(SecretValue));

    public byte[] CopyMaterial() => ((byte[])Span.ToArray());

    public void Release()
    {
        var buffer = Interlocked.Exchange(ref material, null);
        if (buffer is not null)
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(buffer);
        }
    }

    public override Value DeepCopy() => this;

    public override bool Equals(object? other) => ReferenceEquals(this, other);

    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);

    public override string ToString() => "secret(redacted)";
}

public sealed class PathValue(string text) : Value
{
    public string Text { get; } = text;

    public override bool Equals(object? other) => other is PathValue value && string.Equals(Text, value.Text, StringComparison.Ordinal);

    public override int GetHashCode() => HashCode.Combine(1, Text.GetHashCode(StringComparison.Ordinal));
}

public sealed class IntegerValue(long number) : Value
{
    private const int Low = -128;

    private const int High = 255;

    private static readonly IntegerValue[] Cache = BuildCache();

    public long Number { get; } = number;

    private static IntegerValue[] BuildCache()
    {
        var entries = new IntegerValue[High - Low + 1];
        for (var index = 0; index < entries.Length; index++)
        {
            entries[index] = new IntegerValue(Low + index);
        }

        return entries;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static IntegerValue From(long number) =>
        number >= Low && number <= High ? Cache[number - Low] : new IntegerValue(number);

    public override bool Equals(object? other) => other is IntegerValue value && Number == value.Number;

    public override int GetHashCode() => Number.GetHashCode();
}

public sealed class FloatValue(double number) : Value
{
    public double Number { get; } = number;

    public override bool Equals(object? other) => other is FloatValue value && Number == value.Number;

    public override int GetHashCode() => Number.GetHashCode();
}

public sealed class BooleanValue : Value
{
    public static readonly BooleanValue True = new(true);
    public static readonly BooleanValue False = new(false);

    private BooleanValue(bool flag) => Flag = flag;

    public bool Flag { get; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BooleanValue From(bool flag) => flag ? True : False;

    public override bool Equals(object? other) => other is BooleanValue value && Flag == value.Flag;

    public override int GetHashCode() => Flag.GetHashCode();
}

public sealed class UnitValue : Value
{
    public static readonly UnitValue Instance = new();

    private UnitValue()
    {
    }

    public override bool Equals(object? other) => other is UnitValue;

    public override int GetHashCode() => 0;
}

public sealed class ListValue(List<Value> items) : Value
{
    public ListValue()
        : this([])
    {
    }

    public List<Value> Items { get; } = items;

    public override Value DeepCopy()
    {
        var copies = new List<Value>(Items.Count);
        foreach (var item in Items)
        {
            copies.Add(item.DeepCopy());
        }

        return new ListValue(copies);
    }

    public override bool Equals(object? other)
    {
        if (other is not ListValue value || value.Items.Count != Items.Count)
        {
            return false;
        }

        for (var index = 0; index < Items.Count; index++)
        {
            if (!Items[index].Equals(value.Items[index]))
            {
                return false;
            }
        }

        return true;
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var item in Items)
        {
            hash.Add(item);
        }

        return hash.ToHashCode();
    }
}

public sealed class MapValue : Value
{
    private readonly List<Value> keys = [];
    private readonly List<Value> values = [];
    private readonly Dictionary<Value, int> positions = [];

    public int Count => keys.Count;

    public IReadOnlyList<Value> Keys => keys;

    public IReadOnlyList<Value> Values => values;

    public bool TryGet(Value key, out Value value)
    {
        if (positions.TryGetValue(key, out var position))
        {
            value = values[position];
            return true;
        }

        value = UnitValue.Instance;
        return false;
    }

    public bool ContainsKey(Value key) => positions.ContainsKey(key);

    public void Set(Value key, Value value)
    {
        if (positions.TryGetValue(key, out var position))
        {
            values[position] = value;
            return;
        }

        positions[key] = keys.Count;
        keys.Add(key);
        values.Add(value);
    }

    public bool Remove(Value key)
    {
        if (!positions.TryGetValue(key, out var position))
        {
            return false;
        }

        keys.RemoveAt(position);
        values.RemoveAt(position);
        positions.Clear();
        for (var index = 0; index < keys.Count; index++)
        {
            positions[keys[index]] = index;
        }

        return true;
    }

    public override Value DeepCopy()
    {
        var copy = new MapValue();
        for (var index = 0; index < keys.Count; index++)
        {


            copy.Set(keys[index].DeepCopy(), values[index].DeepCopy());
        }

        return copy;
    }

    public override bool Equals(object? other)
    {
        if (other is not MapValue value || value.Count != Count)
        {
            return false;
        }

        for (var index = 0; index < keys.Count; index++)
        {
            if (!value.TryGet(keys[index], out var otherValue) || !values[index].Equals(otherValue))
            {
                return false;
            }
        }

        return true;
    }

    public override int GetHashCode()
    {
        var hash = 0;
        for (var index = 0; index < keys.Count; index++)
        {
            hash ^= HashCode.Combine(keys[index], values[index]);
        }

        return hash;
    }
}

public sealed class ResultValue : Value
{
    private ResultValue(bool isOk, Value payload)
    {
        IsOk = isOk;
        Payload = payload;
    }

    public bool IsOk { get; }

    public Value Payload { get; }

    public static ResultValue Ok(Value payload) => new(true, payload);

    public static ResultValue Error(Value payload) => new(false, payload);

    public override Value DeepCopy() => new ResultValue(IsOk, Payload.DeepCopy());

    public override bool Equals(object? other) => other is ResultValue value && IsOk == value.IsOk && Payload.Equals(value.Payload);

    public override int GetHashCode() => HashCode.Combine(IsOk, Payload);
}

public sealed class OptionValue : Value
{
    private OptionValue(bool isSome, Value payload)
    {
        IsSome = isSome;
        Payload = payload;
    }

    public bool IsSome { get; }

    public Value Payload { get; }

    public static OptionValue Some(Value payload) => new(true, payload);

    public static OptionValue None { get; } = new(false, UnitValue.Instance);

    public override Value DeepCopy() => new OptionValue(IsSome, Payload.DeepCopy());

    public override bool Equals(object? other) => other is OptionValue value && IsSome == value.IsSome && Payload.Equals(value.Payload);

    public override int GetHashCode() => HashCode.Combine(IsSome, Payload);
}

public sealed class RecordValue : Value
{
    private readonly Value[] fieldValues;
    private readonly IReadOnlyList<string> fieldNames;
    private readonly bool structural;

    public RecordValue(string typeName, params Value[] fieldValues)
        : this(typeName, BuiltinTypes.FieldNamesOf(typeName), fieldValues, structural: false)
    {
    }

    public static RecordValue CreateUser(string typeName, IReadOnlyList<string> fieldNames, Value[] fieldValues) =>
        new(typeName, fieldNames, fieldValues, structural: true);

    private RecordValue(string typeName, IReadOnlyList<string> fieldNames, Value[] fieldValues, bool structural)
    {
        if (fieldNames.Count != fieldValues.Length)
        {
            throw new ArgumentException($"{typeName} expects {fieldNames.Count} fields, {fieldValues.Length} given", nameof(fieldValues));
        }

        TypeName = typeName;
        this.fieldNames = fieldNames;
        this.fieldValues = fieldValues;
        this.structural = structural;
    }

    public string TypeName { get; }

    public IReadOnlyList<string> FieldNames => fieldNames;

    public Value Get(string fieldName)
    {
        for (var index = 0; index < fieldNames.Count; index++)
        {
            if (fieldNames[index] == fieldName)
            {
                return fieldValues[index];
            }
        }

        throw new ArgumentException($"{TypeName} has no field {fieldName}", nameof(fieldName));
    }

    public string GetText(string fieldName) => ((StringValue)Get(fieldName)).Text;

    public long GetInteger(string fieldName) => ((IntegerValue)Get(fieldName)).Number;

    public override Value DeepCopy()
    {
        var copies = new Value[fieldValues.Length];
        for (var index = 0; index < fieldValues.Length; index++)
        {
            copies[index] = fieldValues[index].DeepCopy();
        }

        return new RecordValue(TypeName, fieldNames, copies, structural);
    }

    public override bool Equals(object? other)
    {
        if (!structural)
        {
            return ReferenceEquals(this, other);
        }

        if (other is not RecordValue record || record.TypeName != TypeName || record.fieldNames.Count != fieldNames.Count)
        {
            return false;
        }

        for (var index = 0; index < fieldNames.Count; index++)
        {
            if (record.fieldNames[index] != fieldNames[index] || !record.fieldValues[index].Equals(fieldValues[index]))
            {
                return false;
            }
        }

        return true;
    }

    public override int GetHashCode()
    {
        if (!structural)
        {
            return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
        }

        var hash = new HashCode();
        hash.Add(TypeName, StringComparer.Ordinal);
        for (var index = 0; index < fieldNames.Count; index++)
        {
            hash.Add(fieldNames[index], StringComparer.Ordinal);
            hash.Add(fieldValues[index]);
        }

        return hash.ToHashCode();
    }
}

public sealed class EnumValue(string typeName, string memberName) : Value
{
    public string TypeName { get; } = typeName;

    public string MemberName { get; } = memberName;

    public override Value DeepCopy() => this;

    public override bool Equals(object? other) =>
        other is EnumValue value && value.TypeName == TypeName && value.MemberName == MemberName;

    public override int GetHashCode() => HashCode.Combine(TypeName, MemberName);
}

public sealed class JsonValue(global::Core.Serialization.Values.DataNode node) : Value
{
    public global::Core.Serialization.Values.DataNode Node { get; } = node;

    public override Value DeepCopy() => this;

    public override bool Equals(object? other) => ReferenceEquals(this, other);

    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
}

public sealed class FileLockValue(int descriptor, string lockPath) : Value
{
    private int fileDescriptor = descriptor;

    public string LockPath { get; } = lockPath;

    public int FileDescriptor => Volatile.Read(ref fileDescriptor);

    public bool IsReleased => FileDescriptor < 0;

    public int TakeFileDescriptor() => Interlocked.Exchange(ref fileDescriptor, -1);

    public override Value DeepCopy() => this;

    public override bool Equals(object? other) => ReferenceEquals(this, other);

    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
}

public sealed class CliArgumentsValue : Value
{
    private readonly IReadOnlyDictionary<string, string> values;
    private readonly IReadOnlyDictionary<string, string> kinds;

    public CliArgumentsValue(
        IReadOnlyDictionary<string, string> values,
        IReadOnlyDictionary<string, string> kinds,
        string helpText,
        bool isHelp)
    {
        this.values = values;
        this.kinds = kinds;
        HelpText = helpText;
        IsHelp = isHelp;
    }

    public string HelpText { get; }

    public bool IsHelp { get; }

    public bool Has(string name) => values.ContainsKey(name);

    public bool TryGet(string name, out string value) => values.TryGetValue(name, out value!);

    public string? KindOf(string name) => kinds.TryGetValue(name, out var kind) ? kind : null;

    public override Value DeepCopy() => this;

    public override bool Equals(object? other) => ReferenceEquals(this, other);

    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);

    public override string ToString() => "cli_arguments";
}

public sealed class TemporaryDirectoryValue : Value
{
    private string? directoryPath;

    public TemporaryDirectoryValue(string directoryPath) => this.directoryPath = directoryPath;

    public bool IsReleased => Volatile.Read(ref directoryPath) is null;

    public string DirectoryPath =>
        Volatile.Read(ref directoryPath) ?? throw new ObjectDisposedException(nameof(TemporaryDirectoryValue));

    public void MarkReleased() => Interlocked.Exchange(ref directoryPath, null);

    public override Value DeepCopy() => this;

    public override bool Equals(object? other) => ReferenceEquals(this, other);

    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);

    public override string ToString() => "temporary_directory";
}

public abstract class FunctionValue : Value
{
    public abstract int Arity { get; }

    public virtual bool IsPure => false;

    public override bool Equals(object? other) => ReferenceEquals(this, other);

    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
}
