// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Scripts.Core;

namespace Scripts.Runtime;

internal static class BytesFunctions
{
    public static void Register(Dictionary<string, StdlibImplementation> table)
    {
        table["bytes.length"] = Length;
        table["bytes.get_at_index"] = GetAtIndex;
        table["bytes.slice"] = Slice;
        table["bytes.to_string"] = ToStringValue;
        table["bytes.to_hex"] = ToHex;
        table["bytes.sha256"] = Sha256;
        table["bytes.hmac_sha256"] = HmacSha256;
        table["bytes.constant_time_equal"] = ConstantTimeEqual;
        table["string.to_bytes"] = StringToBytes;
    }

    private static Value Length(RuntimeContext context, Value[] arguments) =>
        IntegerValue.From(BytesAt(arguments, 0).Length);

    private static Value GetAtIndex(RuntimeContext context, Value[] arguments)
    {
        var bytes = BytesAt(arguments, 0);
        var index = ((IntegerValue)arguments[1]).Number;
        if (index < 0 || index >= bytes.Length)
        {
            return ResultValue.Error(ErrorValues.Error("missing_index", index.ToString(System.Globalization.CultureInfo.InvariantCulture), "the byte index is outside the bytes value"));
        }

        return ResultValue.Ok(IntegerValue.From(bytes.Data.Span[(int)index]));
    }

    private static Value Slice(RuntimeContext context, Value[] arguments)
    {
        var bytes = BytesAt(arguments, 0);
        var start = ((IntegerValue)arguments[1]).Number;
        var count = ((IntegerValue)arguments[2]).Number;
        if (start < 0 || count < 0 || start > bytes.Length || count > bytes.Length - start)
        {
            return ResultValue.Error(ErrorValues.Error("out_of_range", "bytes.slice", "the slice is outside the bytes value"));
        }

        return ResultValue.Ok(new BytesValue(bytes.Data.Slice((int)start, (int)count).ToArray()));
    }

    private static Value ToStringValue(RuntimeContext context, Value[] arguments)
    {
        try
        {
            var text = new UTF8Encoding(false, true).GetString(BytesAt(arguments, 0).Data.Span);
            return ResultValue.Ok(new StringValue(text));
        }
        catch (DecoderFallbackException)
        {
            return ResultValue.Error(ErrorValues.Error("invalid_encoding", string.Empty, "the bytes are not valid UTF-8"));
        }
    }

    private static Value ToHex(RuntimeContext context, Value[] arguments) =>
        new StringValue(Convert.ToHexString(BytesAt(arguments, 0).Data.Span).ToLowerInvariant());

    private static Value Sha256(RuntimeContext context, Value[] arguments) =>
        new StringValue(Convert.ToHexString(SHA256.HashData(BytesAt(arguments, 0).Data.Span)).ToLowerInvariant());

    private static Value HmacSha256(RuntimeContext context, Value[] arguments)
    {
        var message = BytesAt(arguments, 0).Data.Span;
        var key = BytesAt(arguments, 1).Data.Span;
        return new StringValue(Convert.ToHexString(HMACSHA256.HashData(key, message)).ToLowerInvariant());
    }

    private static Value ConstantTimeEqual(RuntimeContext context, Value[] arguments)
    {
        var left = BytesAt(arguments, 0).Data.Span;
        var right = BytesAt(arguments, 1).Data.Span;
        if (left.Length != right.Length)
        {
            return BooleanValue.False;
        }

        ulong difference = 0;
        var index = 0;
        if (left.Length >= sizeof(ulong))
        {
            var leftWords = MemoryMarshal.Cast<byte, ulong>(left);
            var rightWords = MemoryMarshal.Cast<byte, ulong>(right);
            for (var wordIndex = 0; wordIndex < leftWords.Length; wordIndex++)
            {
                difference |= leftWords[wordIndex] ^ rightWords[wordIndex];
            }

            index = leftWords.Length * sizeof(ulong);
        }

        for (; index < left.Length; index++)
        {
            difference |= (ulong)(uint)(left[index] ^ right[index]);
        }

        return BooleanValue.From(difference == 0);
    }

    private static Value StringToBytes(RuntimeContext context, Value[] arguments) =>
        new BytesValue(Encoding.UTF8.GetBytes(((StringValue)arguments[0]).Text));

    private static BytesValue BytesAt(Value[] arguments, int position) => (BytesValue)arguments[position];
}
