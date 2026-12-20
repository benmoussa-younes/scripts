// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers;
using System.Globalization;
using System.Text.Json;
using Core.Serialization.Codecs.Json;
using Core.Serialization.Values;

namespace Scripts.Runtime.Json;

internal static class ScriptsJsonWriter
{
    private sealed class NotEncodableException : Exception
    {
    }

    public static bool TryWriteUtf8(Value value, out byte[]? bytes, out string? errorKind)
    {
        bytes = null;
        errorKind = null;
        var buffer = new ArrayBufferWriter<byte>();
        try
        {
            using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { SkipValidation = true, Encoder = JsonEscaping.Utf8Raw }))
            {
                WriteValue(writer, value);
                writer.Flush();
            }

            bytes = buffer.WrittenSpan.ToArray();
            return true;
        }
        catch (NotEncodableException)
        {
            errorKind = "not_encodable";
            return false;
        }
        catch (InvalidOperationException)
        {
            errorKind = "depth_exceeded";
            return false;
        }
        catch (ArgumentException exception)
        {
            errorKind = exception.Message.Contains("too large", StringComparison.OrdinalIgnoreCase)
                ? "too_large"
                : "not_encodable";
            return false;
        }
    }

    private static void WriteValue(Utf8JsonWriter writer, Value value)
    {
        switch (value)
        {
            case StringValue text:
                writer.WriteStringValue(text.Text);
                break;
            case PathValue path:
                writer.WriteStringValue(path.Text);
                break;
            case IntegerValue integer:
                writer.WriteNumberValue(integer.Number);
                break;
            case FloatValue number:
                WriteFloat(writer, number.Number);
                break;
            case BooleanValue boolean:
                writer.WriteBooleanValue(boolean.Flag);
                break;
            case UnitValue:
                writer.WriteNullValue();
                break;
            case ListValue list:
                writer.WriteStartArray();
                for (var position = 0; position < list.Items.Count; position++)
                {
                    WriteValue(writer, list.Items[position]);
                }

                writer.WriteEndArray();
                break;
            case MapValue map:
                writer.WriteStartObject();
                for (var position = 0; position < map.Count; position++)
                {
                    writer.WritePropertyName(TextRenderer.Render(map.Keys[position]));
                    WriteValue(writer, map.Values[position]);
                }

                writer.WriteEndObject();
                break;
            case ResultValue result:
                writer.WriteStartObject();
                writer.WritePropertyName(result.IsOk ? "ok" : "error");
                WriteValue(writer, result.Payload);
                writer.WriteEndObject();
                break;
            case OptionValue option:
                if (option.IsSome)
                {
                    WriteValue(writer, option.Payload);
                }
                else
                {
                    writer.WriteNullValue();
                }

                break;
            case JsonValue json:
                WriteNode(writer, json.Node);
                break;
            case RecordValue record:
                writer.WriteStartObject();
                foreach (var fieldName in record.FieldNames)
                {
                    writer.WritePropertyName(fieldName);
                    WriteValue(writer, record.Get(fieldName));
                }

                writer.WriteEndObject();
                break;
            case EnumValue item:
                writer.WriteStringValue(item.MemberName);
                break;
            default:
                throw new NotEncodableException();
        }
    }

    private static void WriteNode(Utf8JsonWriter writer, DataNode node)
    {
        switch (node.Kind)
        {
            case DataNodeKind.Scalar:
                WriteScalar(writer, node.Value);
                break;
            case DataNodeKind.List:
                writer.WriteStartArray();
                foreach (var item in node.Items)
                {
                    WriteNode(writer, item);
                }

                writer.WriteEndArray();
                break;
            case DataNodeKind.Map:
                writer.WriteStartObject();
                foreach (var property in node.Properties)
                {
                    writer.WritePropertyName(property.Name);
                    WriteNode(writer, property.Value);
                }

                writer.WriteEndObject();
                break;
        }
    }

    private static void WriteScalar(Utf8JsonWriter writer, DataValue value)
    {
        switch (value.Kind)
        {
            case DataKind.Null:
                writer.WriteNullValue();
                break;
            case DataKind.Boolean:
                value.TryGetBoolean(out var boolean);
                writer.WriteBooleanValue(boolean);
                break;
            case DataKind.Integer:
                value.TryGetInteger(out var integer);
                writer.WriteNumberValue(integer);
                break;
            case DataKind.Number:
                value.TryGetNumber(out var number);
                WriteFloat(writer, number);
                break;
            case DataKind.Decimal:
                value.TryGetDecimal(out var decimalValue);
                writer.WriteNumberValue(decimalValue);
                break;
            case DataKind.Text:
                value.TryGetText(out var text);
                writer.WriteStringValue(text);
                break;
            case DataKind.Date:
                value.TryGetDate(out var date);
                writer.WriteStringValue(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                break;
            case DataKind.Time:
                value.TryGetTime(out var time);
                writer.WriteStringValue(time.ToString("HH:mm:ss.fffffff", CultureInfo.InvariantCulture));
                break;
            case DataKind.Timestamp:
                value.TryGetTimestamp(out var timestamp);
                writer.WriteStringValue(timestamp.ToString("O", CultureInfo.InvariantCulture));
                break;
            case DataKind.Node:
                value.TryGetNode(out var child);
                WriteNode(writer, child!);
                break;
        }
    }

    private static void WriteFloat(Utf8JsonWriter writer, double number) =>
        writer.WriteRawValue(FloatFormatter.Render(number), skipInputValidation: false);
}
