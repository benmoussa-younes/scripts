using System.Text;
using Core.Results;
using global::Core.Serialization.Codecs.Json;
using global::Core.Serialization.Values;
using Scripts.Core;

namespace Scripts.Runtime;

internal static class RecordJson
{
    public static Value Decode(string text, RecordDeclaration record)
    {
        if (record.ResolvedFieldTypes is not { } fieldTypes)
        {
            return Failure("not_encodable", record.Name, "the record fields are not resolved");
        }

        var bytes = Encoding.UTF8.GetBytes(text);
        var parsed = JsonDataReader.ReadNode(bytes, Limits.MaximumValueDepth);
        if (parsed.IsFailure)
        {
            return parsed.Error.Code == CoreErrorCodes.SerializationDepthExceeded
                ? Failure("depth_exceeded", string.Empty, "the document nesting exceeds the maximum")
                : Failure("invalid_syntax", string.Empty, "the text is not a valid JSON document");
        }

        var root = parsed.Value;
        if (root.Kind != DataNodeKind.Map)
        {
            return Failure("invalid_format", record.Name, "the JSON document must be an object");
        }

        var names = record.Fields.Select(field => field.Name).ToArray();
        var values = new Value[names.Length];
        for (var index = 0; index < names.Length; index++)
        {
            if (!root.TryGetProperty(names[index], out var node) || node is null)
            {
                return Failure("invalid_format", names[index], "a required field is missing");
            }

            if (!TryConvert(node, fieldTypes[index], out values[index]))
            {
                return Failure("invalid_format", names[index], "the field has the wrong JSON shape");
            }
        }

        return ResultValue.Ok(RecordValue.CreateUser(record.Name, names, values));
    }

    private static bool TryConvert(DataNode node, ScriptType type, out Value value)
    {
        value = UnitValue.Instance;
        switch (type)
        {
            case PrimitiveType { Name: "string" }:
                if (node.Kind == DataNodeKind.Scalar && node.Value.TryGetText(out var text))
                {
                    value = new StringValue(text!);
                    return true;
                }

                return false;
            case PrimitiveType { Name: "integer" }:
                if (node.Kind == DataNodeKind.Scalar && node.Value.TryGetInteger(out var integer))
                {
                    value = IntegerValue.From(integer);
                    return true;
                }

                return false;
            case PrimitiveType { Name: "float" }:
                if (node.Kind == DataNodeKind.Scalar && node.Value.TryGetNumber(out var number) && double.IsFinite(number))
                {
                    value = new FloatValue(number);
                    return true;
                }

                return false;
            case PrimitiveType { Name: "boolean" }:
                if (node.Kind == DataNodeKind.Scalar && node.Value.TryGetBoolean(out var flag))
                {
                    value = BooleanValue.From(flag);
                    return true;
                }

                return false;
            case PrimitiveType { Name: "path" }:
                if (node.Kind == DataNodeKind.Scalar && node.Value.TryGetText(out var path))
                {
                    value = new PathValue(path!);
                    return true;
                }

                return false;
            case ListType list:
                if (node.Kind != DataNodeKind.List)
                {
                    return false;
                }

                var items = new List<Value>(node.Items.Count);
                foreach (var item in node.Items)
                {
                    if (!TryConvert(item, list.Element, out var itemValue))
                    {
                        return false;
                    }

                    items.Add(itemValue);
                }

                value = new ListValue(items);
                return true;
            case MapType map when map.Key is PrimitiveType { Name: "string" }:
                if (node.Kind != DataNodeKind.Map)
                {
                    return false;
                }

                var table = new MapValue();
                foreach (var property in node.Properties)
                {
                    if (!TryConvert(property.Value, map.Value, out var propertyValue))
                    {
                        return false;
                    }

                    table.Set(new StringValue(property.Name), propertyValue);
                }

                value = table;
                return true;
            default:
                return false;
        }
    }

    private static ResultValue Failure(string kind, string subject, string message) =>
        ResultValue.Error(ErrorValues.Error(kind, subject, message));
}
