// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json;
using Core.Results;
using Core.Serialization.Values;

namespace Scripts.Runtime.Json;

public static class ScriptsJsonReader
{
    public const string OutOfRangeCode = "scripts.json.out_of_range";
    public const string TooLargeCode = "scripts.json.too_large";

    private sealed class JsonDepthException : Exception
    {
    }

    private sealed class JsonRangeException : Exception
    {
    }

    private sealed class JsonTooLargeException : Exception
    {
    }

    public static Result<DataNode> ReadNode(ReadOnlySpan<byte> utf8, int maxDepth, int maxNodes = 1 << 24)
    {
        try
        {
            var reader = new Utf8JsonReader(utf8, new JsonReaderOptions
            {
                MaxDepth = maxDepth + 2,
                CommentHandling = JsonCommentHandling.Disallow,
                AllowTrailingCommas = false,
            });

            if (!reader.Read())
            {
                return Failure(CoreErrorCodes.SerializationInvalidDocument, "the text is empty.");
            }

            var nodeCount = 0;
            HashSet<string>?[]? namesByDepth = null;
            var node = ReadValue(ref reader, maxDepth, 1, maxNodes, ref nodeCount, ref namesByDepth);
            if (reader.Read())
            {
                return Failure(CoreErrorCodes.SerializationInvalidDocument, "the text has trailing content.");
            }

            return Result<DataNode>.Success(node);
        }
        catch (JsonDepthException)
        {
            return Failure(CoreErrorCodes.SerializationDepthExceeded, "the value nests beyond the maximum depth.");
        }
        catch (JsonRangeException)
        {
            return Failure(OutOfRangeCode, "a number is outside the range of 64-bit integers or finite floats.");
        }
        catch (JsonTooLargeException)
        {
            return Failure(TooLargeCode, "the document has more nodes than the maximum.");
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or ArgumentException)
        {
            return Failure(CoreErrorCodes.SerializationInvalidDocument, exception.Message);
        }
    }

    private static DataNode ReadValue(
        ref Utf8JsonReader reader,
        int maxDepth,
        int depth,
        int maxNodes,
        ref int nodeCount,
        ref HashSet<string>?[]? namesByDepth)
    {
        if (depth > maxDepth)
        {
            throw new JsonDepthException();
        }

        nodeCount++;
        if (nodeCount > maxNodes)
        {
            throw new JsonTooLargeException();
        }

        switch (reader.TokenType)
        {
            case JsonTokenType.StartObject:
                var properties = new List<DataProperty>();
                namesByDepth ??= new HashSet<string>?[Math.Min(maxDepth + 1, 8)];
                if (depth >= namesByDepth.Length)
                {
                    System.Array.Resize(ref namesByDepth, Math.Min(maxDepth + 1, Math.Max(depth + 1, namesByDepth.Length * 2)));
                }

                var names = namesByDepth[depth] ??= new HashSet<string>(StringComparer.Ordinal);
                names.Clear();
                while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                {
                    if (reader.TokenType != JsonTokenType.PropertyName)
                    {
                        throw new JsonException("expected a property name.");
                    }

                    var name = reader.GetString()!;
                    if (!names.Add(name))
                    {
                        throw new JsonException($"duplicate object key `{name}`.");
                    }

                    if (!reader.Read())
                    {
                        throw new JsonException("expected a property value.");
                    }

                    properties.Add(new DataProperty(name, ReadValue(ref reader, maxDepth, depth + 1, maxNodes, ref nodeCount, ref namesByDepth)));
                }

                return DataNode.Map(properties);
            case JsonTokenType.StartArray:
                var items = new List<DataNode>();
                while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                {
                    items.Add(ReadValue(ref reader, maxDepth, depth + 1, maxNodes, ref nodeCount, ref namesByDepth));
                }

                return DataNode.List(items);
            case JsonTokenType.String:
                return DataNode.Scalar(DataValue.From(reader.GetString()!));
            case JsonTokenType.Number:
                return ReadNumber(ref reader);
            case JsonTokenType.True:
                return DataNode.Scalar(DataValue.From(true));
            case JsonTokenType.False:
                return DataNode.Scalar(DataValue.From(false));
            case JsonTokenType.Null:
                return DataNode.Scalar(DataValue.Null);
            default:
                throw new JsonException($"unexpected token {reader.TokenType}.");
        }
    }

    private static DataNode ReadNumber(ref Utf8JsonReader reader)
    {
        var run = reader.ValueSpan;
        var floatShaped = false;
        foreach (var value in run)
        {
            if (value is (byte)'.' or (byte)'e' or (byte)'E')
            {
                floatShaped = true;
                break;
            }
        }

        if (!floatShaped)
        {
            if (reader.TryGetInt64(out var integer))
            {
                return DataNode.Scalar(DataValue.From(integer));
            }

            throw new JsonRangeException();
        }

        if (reader.TryGetDouble(out var number) && double.IsFinite(number))
        {
            return DataNode.Scalar(DataValue.From(number));
        }

        throw new JsonRangeException();
    }

    private static Result<DataNode> Failure(string code, string message) =>
        Result<DataNode>.Failure(new CoreError(code, message));
}
