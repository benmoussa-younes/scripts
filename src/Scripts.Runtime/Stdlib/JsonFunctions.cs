// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Core.Results;
using global::Core.Serialization.Codecs.Json;
using Scripts.Runtime.Json;
using global::Core.Serialization.Values;
using Scripts.Core;
using CoreDataKind = global::Core.Serialization.Values.DataKind;

namespace Scripts.Runtime;

internal static class JsonFunctions
{
    public static void Register(Dictionary<string, StdlibImplementation> table)
    {
        table["json.encode"] = Encode;
        table["json.encode_pretty"] = EncodePretty;
        table["json.encode_bytes"] = EncodeBytesFunction;
        table["json.decode"] = Decode;
        table["json.decode_bytes"] = DecodeBytes;
        table["json.null_value"] = NullValue;
        table["json.from_string"] = FromString;
        table["json.from_integer"] = FromInteger;
        table["json.from_float"] = FromFloat;
        table["json.from_boolean"] = FromBoolean;
        table["json.array"] = Array;
        table["json.object"] = Object;
        table["json_value.kind"] = Kind;
        table["json_value.as_string"] = AsString;
        table["json_value.as_integer"] = AsInteger;
        table["json_value.as_float"] = AsFloat;
        table["json_value.as_boolean"] = AsBoolean;
        table["json_value.as_list"] = AsList;
        table["json_value.as_map"] = AsMap;
    }



    private static Value NullValue(RuntimeContext context, Value[] arguments) =>
        new JsonValue(Scalar(DataValue.Null));

    private static Value FromString(RuntimeContext context, Value[] arguments) =>
        new JsonValue(Scalar(DataValue.From(ArgumentAccess.Text(arguments, 0))));

    private static Value FromInteger(RuntimeContext context, Value[] arguments) =>
        new JsonValue(Scalar(DataValue.From(ArgumentAccess.Integer(arguments, 0))));

    private static Value FromFloat(RuntimeContext context, Value[] arguments) =>
        new JsonValue(Scalar(DataValue.From(ArgumentAccess.Float(arguments, 0))));

    private static Value FromBoolean(RuntimeContext context, Value[] arguments) =>
        new JsonValue(Scalar(DataValue.From(((BooleanValue)arguments[0]).Flag)));

    private static Value Array(RuntimeContext context, Value[] arguments)
    {
        var list = ArgumentAccess.List(arguments, 0);
        var items = new List<DataNode>(list.Items.Count);
        foreach (var item in list.Items)
        {
            items.Add(JsonNode(item));
        }

        return new JsonValue(DataNode.List(items));
    }

    private static Value Object(RuntimeContext context, Value[] arguments)
    {
        var map = ArgumentAccess.Map(arguments, 0);
        var properties = new List<DataProperty>(map.Count);
        for (var position = 0; position < map.Count; position++)
        {
            properties.Add(new DataProperty(TextRenderer.Render(map.Keys[position]), JsonNode(map.Values[position])));
        }

        return new JsonValue(DataNode.Map(properties));
    }

    private static DataNode JsonNode(Value value) => ((JsonValue)value).Node;



    private static Value Encode(RuntimeContext context, Value[] arguments) => EncodeCore(arguments[0], pretty: false);

    private static Value EncodePretty(RuntimeContext context, Value[] arguments) => EncodeCore(arguments[0], pretty: true);

    private static Value EncodeBytesFunction(RuntimeContext context, Value[] arguments) =>
        EncodeBytes(arguments[0], pretty: false);

    internal static Value EncodeBytes(Value value, bool pretty)
    {
        if (!TryToNode(value, out var node))
        {
            return Error("not_encodable", string.Empty, "this value has no JSON form");
        }

        var result = JsonDataWriter.WriteNodeToUtf8Bytes(
            node!, JsonNumberFormat.From(FloatFormatter.Render), JsonEscaping.Utf8Raw);
        if (!result.IsSuccess)
        {
            return EncodeFailure(result.Error);
        }

        var bytes = pretty ? PrettyJsonUtf8(result.Value) : result.Value;
        if (bytes.Length > Limits.MaximumJsonBytes)
        {
            return Error("too_large", string.Empty, $"the JSON text exceeds {Limits.MaximumJsonBytes} bytes");
        }

        return ResultValue.Ok(new BytesValue(bytes));
    }

    private static Value EncodeCore(Value value, bool pretty)
    {
        var encoded = EncodeBytes(value, pretty);
        if (encoded is not ResultValue { IsOk: true } result)
        {
            return encoded;
        }

        var text = Encoding.UTF8.GetString(((BytesValue)result.Payload).Data.Span);
        SizeLimits.EnsureStringLength(text.Length);
        return ResultValue.Ok(new StringValue(text));
    }

    private static byte[] PrettyJsonUtf8(byte[] compact)
    {
        var output = new byte[Math.Max(64, compact.Length + (compact.Length / 2))];
        var length = 0;
        var depth = 0;
        for (var index = 0; index < compact.Length; index++)
        {
            var character = compact[index];
            if (character == (byte)'"')
            {
                var stringStart = index++;
                while (index < compact.Length)
                {
                    var current = compact[index];
                    if (current == (byte)'\\')
                    {
                        index += 2;
                        continue;
                    }

                    if (current == (byte)'"')
                    {
                        index++;
                        break;
                    }

                    index++;
                }

                if (index > compact.Length)
                {
                    index = compact.Length;
                }

                var stringLength = index - stringStart;
                EnsureCapacity(ref output, ref length, stringLength);
                compact.AsSpan(stringStart, stringLength).CopyTo(output.AsSpan(length));
                length += stringLength;
                index--;
                continue;
            }

            switch (character)
            {
                case (byte)'{':
                case (byte)'[':
                    var closing = character == (byte)'{' ? (byte)'}' : (byte)']';
                    if (NextSignificantByte(compact, index + 1) == closing)
                    {
                        EnsureCapacity(ref output, ref length, 2);
                        output[length++] = character;
                        output[length++] = closing;
                        index++;
                        break;
                    }

                    depth++;
                    EnsureCapacity(ref output, ref length, 2 + (depth * 2));
                    output[length++] = character;
                    output[length++] = (byte)'\n';
                    output.AsSpan(length, depth * 2).Fill((byte)' ');
                    length += depth * 2;
                    break;
                case (byte)'}':
                case (byte)']':
                    depth--;
                    EnsureCapacity(ref output, ref length, 2 + (depth * 2));
                    output[length++] = (byte)'\n';
                    output.AsSpan(length, depth * 2).Fill((byte)' ');
                    length += depth * 2;
                    output[length++] = character;
                    break;
                case (byte)',':
                    EnsureCapacity(ref output, ref length, 2 + (depth * 2));
                    output[length++] = (byte)',';
                    output[length++] = (byte)'\n';
                    output.AsSpan(length, depth * 2).Fill((byte)' ');
                    length += depth * 2;
                    break;
                case (byte)':':
                    EnsureCapacity(ref output, ref length, 2);
                    output[length++] = (byte)':';
                    output[length++] = (byte)' ';
                    break;
                case (byte)' ':
                case (byte)'\n':
                case (byte)'\r':
                case (byte)'\t':
                    break;
                default:
                    EnsureCapacity(ref output, ref length, 1);
                    output[length++] = character;
                    break;
            }
        }

        if (length == output.Length)
        {
            return output;
        }

        var result = new byte[length];
        output.AsSpan(0, length).CopyTo(result);
        return result;
    }

    private static void EnsureCapacity(ref byte[] output, ref int length, int extra)
    {
        var required = length + extra;
        if (required > output.Length)
        {
            System.Array.Resize(ref output, Math.Max(required, output.Length * 2));
        }
    }

    private static byte NextSignificantByte(byte[] text, int start)
    {
        for (var index = start; index < text.Length; index++)
        {
            if (text[index] is not ((byte)' ' or (byte)'\n' or (byte)'\r' or (byte)'\t'))
            {
                return text[index];
            }
        }

        return 0;
    }

    private static ResultValue EncodeFailure(CoreError error) =>
        error.Code == CoreErrorCodes.SerializationDepthExceeded
            ? Error("depth_exceeded", string.Empty, "the value nests containers beyond the limit of 1000")
            : error.Code == CoreErrorCodes.SerializationTooLarge
              || (error.Code == CoreErrorCodes.SerializationInvalidDocument
                  && error.Message.Contains("too large", StringComparison.OrdinalIgnoreCase))
                ? Error("too_large", string.Empty, "the JSON text exceeds the writer's single-value limit")
                : Error("not_encodable", string.Empty, "this value has no JSON form");

    private static bool TryToNode(Value value, out DataNode? node)
    {
        switch (value)
        {
            case StringValue text:
                node = Scalar(DataValue.From(text.Text));
                return true;
            case PathValue path:
                node = Scalar(DataValue.From(path.Text));
                return true;
            case IntegerValue integer:
                node = Scalar(DataValue.From(integer.Number));
                return true;
            case FloatValue number:
                node = Scalar(DataValue.From(number.Number));
                return true;
            case BooleanValue boolean:
                node = Scalar(DataValue.From(boolean.Flag));
                return true;
            case UnitValue:
                node = Scalar(DataValue.Null);
                return true;
            case ListValue list:
                var items = new List<DataNode>(list.Items.Count);
                foreach (var item in list.Items)
                {
                    if (!TryToNode(item, out var itemNode))
                    {
                        node = null;
                        return false;
                    }

                    items.Add(itemNode!);
                }

                node = DataNode.List(items);
                return true;
            case MapValue map:
                var properties = new List<DataProperty>(map.Count);
                for (var position = 0; position < map.Count; position++)
                {
                    if (!TryToNode(map.Values[position], out var propertyNode))
                    {
                        node = null;
                        return false;
                    }

                    properties.Add(new DataProperty(TextRenderer.Render(map.Keys[position]), propertyNode!));
                }

                node = DataNode.Map(properties);
                return true;
            case ResultValue result:
                if (!TryToNode(result.Payload, out var payloadNode))
                {
                    node = null;
                    return false;
                }

                node = DataNode.Map([new DataProperty(result.IsOk ? "ok" : "error", payloadNode!)]);
                return true;
            case OptionValue option:
                if (!option.IsSome)
                {
                    node = Scalar(DataValue.Null);
                    return true;
                }

                return TryToNode(option.Payload, out node);
            case JsonValue json:
                node = json.Node;
                return true;
            case RecordValue record:
                var fields = new List<DataProperty>();
                foreach (var fieldName in record.FieldNames)
                {
                    if (!TryToNode(record.Get(fieldName), out var fieldNode))
                    {
                        node = null;
                        return false;
                    }

                    fields.Add(new DataProperty(fieldName, fieldNode!));
                }

                node = DataNode.Map(fields);
                return true;
            case EnumValue item:
                node = Scalar(DataValue.From(item.MemberName));
                return true;
            default:
                node = null;
                return false;
        }
    }

    private static DataNode Scalar(DataValue value) => DataNode.Scalar(value);



    private static Value Decode(RuntimeContext context, Value[] arguments)
    {
        var text = ArgumentAccess.Text(arguments, 0);
        if (text.Length > Limits.MaximumJsonBytes)
        {
            return Error("too_large", string.Empty, $"the JSON text exceeds {Limits.MaximumJsonBytes} bytes");
        }

        if (Encoding.UTF8.GetByteCount(text) > Limits.MaximumJsonBytes)
        {
            return Error("too_large", string.Empty, $"the JSON text exceeds {Limits.MaximumJsonBytes} bytes");
        }

        return DecodeUtf8(Encoding.UTF8.GetBytes(text), string.Empty);
    }

    private static Value DecodeBytes(RuntimeContext context, Value[] arguments) =>
        DecodeUtf8(((BytesValue)arguments[0]).Data.Span, string.Empty);

    internal static Value DecodeUtf8(ReadOnlySpan<byte> utf8, string subject)
    {
        if (utf8.Length > Limits.MaximumJsonBytes)
        {
            return Error("too_large", subject, $"the JSON text exceeds {Limits.MaximumJsonBytes} bytes");
        }

        var result = ScriptsJsonReader.ReadNode(utf8, Limits.MaximumValueDepth, Limits.MaximumJsonNodes);
        if (result.IsFailure)
        {
            return DecodeFailure(result.Error, subject);
        }

        return ResultValue.Ok(new JsonValue(result.Value));
    }

    private static ResultValue DecodeFailure(CoreError error, string subject) =>
        error.Code == CoreErrorCodes.SerializationDepthExceeded
            ? Error("depth_exceeded", subject, $"the nesting exceeds the maximum depth of {Limits.MaximumValueDepth}")
            : error.Code == ScriptsJsonReader.OutOfRangeCode
                ? Error("out_of_range", subject, "a number is outside the range of 64-bit integers or finite floats")
                : error.Code == ScriptsJsonReader.TooLargeCode
                    ? Error("too_large", subject, $"the document exceeds {Limits.MaximumJsonNodes} nodes")
                    : Error("invalid_syntax", subject, "the text is not a valid JSON document");



    private static Value Kind(RuntimeContext context, Value[] arguments) =>
        new StringValue(KindOf(Json(arguments, 0).Node));

    private static string KindOf(DataNode node) => node.Kind switch
    {
        DataNodeKind.List => "list",
        DataNodeKind.Map => "map",
        _ => node.Value.Kind switch
        {
            CoreDataKind.Text => "string",
            CoreDataKind.Integer => "integer",
            CoreDataKind.Number => "float",
            CoreDataKind.Boolean => "boolean",
            _ => "null",
        },
    };

    private static Value AsString(RuntimeContext context, Value[] arguments) =>
        Json(arguments, 0).Node is { Kind: DataNodeKind.Scalar, Value.Kind: CoreDataKind.Text } scalar
            ? ResultValue.Ok(new StringValue(scalar.Value.ToInvariantText()))
            : WrongKind("string");

    private static Value AsInteger(RuntimeContext context, Value[] arguments) =>
        Json(arguments, 0).Node is { Kind: DataNodeKind.Scalar, Value.Kind: CoreDataKind.Integer } scalar
            ? ResultValue.Ok(IntegerValue.From(scalar.Value.TryGetInteger(out var number) ? number : 0))
            : WrongKind("integer");

    private static Value AsFloat(RuntimeContext context, Value[] arguments) =>
        Json(arguments, 0).Node is { Kind: DataNodeKind.Scalar, Value.Kind: CoreDataKind.Number } scalar
            ? ResultValue.Ok(new FloatValue(scalar.Value.TryGetNumber(out var number) ? number : 0))
            : WrongKind("float");

    private static Value AsBoolean(RuntimeContext context, Value[] arguments) =>
        Json(arguments, 0).Node is { Kind: DataNodeKind.Scalar, Value.Kind: CoreDataKind.Boolean } scalar
            ? ResultValue.Ok(BooleanValue.From(scalar.Value.TryGetBoolean(out var flag) && flag))
            : WrongKind("boolean");

    private static Value AsList(RuntimeContext context, Value[] arguments)
    {
        var node = Json(arguments, 0).Node;
        if (node.Kind != DataNodeKind.List)
        {
            return WrongKind("list");
        }

        var items = new List<Value>(node.Items.Count);
        foreach (var item in node.Items)
        {
            items.Add(new JsonValue(item));
        }

        return ResultValue.Ok(new ListValue(items));
    }

    private static Value AsMap(RuntimeContext context, Value[] arguments)
    {
        var node = Json(arguments, 0).Node;
        if (node.Kind != DataNodeKind.Map)
        {
            return WrongKind("map");
        }

        var map = new MapValue();
        foreach (var property in node.Properties)
        {
            map.Set(new StringValue(property.Name), new JsonValue(property.Value));
        }

        return ResultValue.Ok(map);
    }

    private static JsonValue Json(Value[] arguments, int position) => (JsonValue)arguments[position];

    private static ResultValue WrongKind(string expected) => Error("not_encodable", string.Empty, $"the value is not of type {expected}");

    private static ResultValue Error(string kind, string subject, string message) =>
        ResultValue.Error(ErrorValues.Error(kind, subject, message));
}
