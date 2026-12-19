// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.CompilerServices;
using System.Text;
using Core.Results;
using Scripts.Runtime.Json;
using global::Core.Serialization.Values;
using Scripts.Core;

namespace Scripts.Runtime;

internal static class RecordJson
{
    private sealed class ProgramTables
    {
        public required Dictionary<string, RecordDeclaration> Records { get; init; }

        public required Dictionary<string, EnumDeclaration> Enums { get; init; }

        public required Dictionary<RecordDeclaration, string[]> FieldNames { get; init; }
    }

    private static readonly ConditionalWeakTable<LoadedProgram, ProgramTables> Tables = new();

    private static ProgramTables GetTables(LoadedProgram program) =>
        Tables.GetValue(program, static loaded =>
        {
            var records = new Dictionary<string, RecordDeclaration>(StringComparer.Ordinal);
            var enums = new Dictionary<string, EnumDeclaration>(StringComparer.Ordinal);
            var fieldNames = new Dictionary<RecordDeclaration, string[]>(ReferenceEqualityComparer.Instance);
            foreach (var file in loaded.AllFilesInLoadOrder())
            {
                foreach (var statement in file.Program.Statements)
                {
                    if (statement is RecordDeclaration record)
                    {
                        records.Add(record.Name, record);
                        fieldNames[record] = record.Fields.Select(field => field.Name).ToArray();
                    }
                    else if (statement is EnumDeclaration enumDeclaration)
                    {
                        enums.Add(enumDeclaration.Name, enumDeclaration);
                    }
                }
            }

            return new ProgramTables { Records = records, Enums = enums, FieldNames = fieldNames };
        });

    internal static string[] FieldNamesFor(LoadedProgram program, RecordDeclaration record)
    {
        var tables = GetTables(program);
        return tables.FieldNames.TryGetValue(record, out var names)
            ? names
            : record.Fields.Select(field => field.Name).ToArray();
    }

    public static Value Decode(string text, RecordDeclaration record, LoadedProgram program)
    {
        var tables = GetTables(program);
        if (text.Length > Limits.MaximumJsonBytes)
        {
            return Failure("too_large", record.Name, $"the JSON text exceeds {Limits.MaximumJsonBytes} bytes");
        }

        if (Encoding.UTF8.GetByteCount(text) > Limits.MaximumJsonBytes)
        {
            return Failure("too_large", record.Name, $"the JSON text exceeds {Limits.MaximumJsonBytes} bytes");
        }

        var bytes = Encoding.UTF8.GetBytes(text);
        var parsed = ScriptsJsonReader.ReadNode(bytes, Limits.MaximumValueDepth, Limits.MaximumJsonNodes);
        if (parsed.IsFailure)
        {
            if (parsed.Error.Code == CoreErrorCodes.SerializationDepthExceeded)
            {
                return Failure("depth_exceeded", string.Empty, "the document nesting exceeds the maximum");
            }

            if (parsed.Error.Code == ScriptsJsonReader.TooLargeCode)
            {
                return Failure("too_large", record.Name, "the JSON document has too many nodes");
            }

            return Failure("invalid_syntax", string.Empty, "the text is not a valid JSON document");
        }

        if (!TryDecodeRecord(parsed.Value, record, tables, out var decoded))
        {
            return Failure("invalid_format", record.Name, "the JSON document does not match the record");
        }

        return ResultValue.Ok(decoded);
    }

    private static bool TryDecodeRecord(
        DataNode node,
        RecordDeclaration record,
        ProgramTables tables,
        out Value value)
    {
        value = UnitValue.Instance;
        if (node.Kind != DataNodeKind.Map || record.ResolvedFieldTypes is not { } fieldTypes)
        {
            return false;
        }

        var names = tables.FieldNames.TryGetValue(record, out var cachedNames)
            ? cachedNames
            : record.Fields.Select(field => field.Name).ToArray();
        var values = new Value[names.Length];
        for (var index = 0; index < names.Length; index++)
        {
            if (!node.TryGetProperty(names[index], out var fieldNode) || fieldNode is null)
            {
                if (fieldTypes[index] is OptionType)
                {
                    values[index] = OptionValue.None;
                    continue;
                }

                return false;
            }

            if (!TryConvert(fieldNode, fieldTypes[index], tables, out values[index]))
            {
                return false;
            }
        }

        value = RecordValue.CreateUser(record.Name, names, values);
        return true;
    }

    private static bool TryConvert(
        DataNode node,
        ScriptType type,
        ProgramTables tables,
        out Value value)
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
            case OptionType option:
                if (node.Kind == DataNodeKind.Scalar && node.Value.IsNull)
                {
                    value = OptionValue.None;
                    return true;
                }

                if (!TryConvert(node, option.Element, tables, out var optionValue))
                {
                    return false;
                }

                value = OptionValue.Some(optionValue);
                return true;
            case ListType list:
                if (node.Kind != DataNodeKind.List)
                {
                    return false;
                }

                var items = new List<Value>(node.Items.Count);
                foreach (var item in node.Items)
                {
                    if (!TryConvert(item, list.Element, tables, out var itemValue))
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
                    if (!TryConvert(property.Value, map.Value, tables, out var propertyValue))
                    {
                        return false;
                    }

                    table.Set(new StringValue(property.Name), propertyValue);
                }

                value = table;
                return true;
            case RecordType recordType:
                return tables.Records.TryGetValue(recordType.Name, out var nested)
                    && TryDecodeRecord(node, nested, tables, out value);
            case EnumType enumType:
                if (node.Kind == DataNodeKind.Scalar
                    && node.Value.TryGetText(out var tag)
                    && tables.Enums.TryGetValue(enumType.Name, out var declaration)
                    && declaration.Members.Any(member => member.Name == tag))
                {
                    value = new EnumValue(enumType.Name, tag!);
                    return true;
                }

                return false;
            default:
                return false;
        }
    }

    private static ResultValue Failure(string kind, string subject, string message) =>
        ResultValue.Error(ErrorValues.Error(kind, subject, message));
}
