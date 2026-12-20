// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Core;
using Scripts.Runtime.Platform;

namespace Scripts.Runtime.Stdlib;

internal static class JsonFileFunctions
{
    public static void Register(Dictionary<string, StdlibImplementation> table)
    {
        table["json.decode_file"] = DecodeFile;
        table["json.encode_file"] = EncodeFile;
        table["json.encode_pretty_file"] = EncodePrettyFile;
        table["json.for_each_document_file"] = ForEachDocumentFile;
    }

    private static Value DecodeFile(RuntimeContext context, Value[] arguments) =>
        SystemValues.GuardIo(() =>
        {
            var filePath = SystemValues.PathAt(arguments, 0);
            RequireRead(context, filePath);
            var bytes = FileContentOperations.ReadBytes(filePath, context.ThrowIfInterrupted);
            return JsonFunctions.DecodeUtf8(bytes, filePath);
        });

    private static Value EncodeFile(RuntimeContext context, Value[] arguments) =>
        EncodeFileCore(context, arguments, pretty: false);

    private static Value EncodePrettyFile(RuntimeContext context, Value[] arguments) =>
        EncodeFileCore(context, arguments, pretty: true);

    private static Value EncodeFileCore(RuntimeContext context, Value[] arguments, bool pretty) =>
        SystemValues.GuardIo(() =>
        {
            var destinationPath = SystemValues.PathAt(arguments, 1);
            RequireWrite(context, destinationPath);
            var encoded = JsonFunctions.EncodeBytes(arguments[0], pretty);
            if (encoded is not ResultValue { IsOk: true } result)
            {
                return encoded;
            }

            using var target = FileContentOperations.AtomicFileTarget.Create(destinationPath);
            target.Append(((BytesValue)result.Payload).Data.Span);
            target.Commit(() => context.ThrowIfInterrupted());
            return SystemValues.Success();
        });

    private static Value ForEachDocumentFile(RuntimeContext context, Value[] arguments) =>
        SystemValues.GuardIo(() =>
        {
            var filePath = SystemValues.PathAt(arguments, 0);
            var visit = (FunctionValue)arguments[1];
            RequireRead(context, filePath);
            Value? parseError = null;
            Value? visitorError = null;
            var lineNumber = 0;
            LineStream.ForEachLineBytes(
                filePath,
                Limits.MaximumJsonBytes,
                line =>
                {
                    lineNumber++;
                    if (IsBlank(line))
                    {
                        return true;
                    }

                    var decoded = JsonFunctions.DecodeUtf8(line, $"line {lineNumber}");
                    if (decoded is not ResultValue { IsOk: true } parsed)
                    {
                        parseError = decoded;
                        return false;
                    }

                    var visitResult = (ResultValue)context.InvokeOne(visit, parsed.Payload);
                    if (!visitResult.IsOk)
                    {
                        visitorError = visitResult.Payload;
                        return false;
                    }

                    return true;
                },
                context.ThrowIfInterrupted);

            if (parseError is not null)
            {
                return parseError;
            }

            return visitorError is not null ? ResultValue.Error(visitorError) : SystemValues.Success();
        });

    private static bool IsBlank(ReadOnlySpan<byte> line)
    {
        foreach (var value in line)
        {
            if (value is not ((byte)' ' or (byte)'\t' or (byte)'\r'))
            {
                return false;
            }
        }

        return true;
    }

    private static void RequireRead(RuntimeContext context, string path)
    {
        if (context.Policy is { } policy && !PolicyPathChecks.AllowsReadPath(policy, path, followLinks: true))
        {
            throw new IoFailureException(IoErrorKinds.PermissionDenied, path, "the capability policy does not allow this path");
        }
    }

    private static void RequireWrite(RuntimeContext context, string path)
    {
        if (context.Policy is { } policy && !PolicyPathChecks.AllowsWritePath(policy, path, followLinks: false))
        {
            throw new IoFailureException(IoErrorKinds.PermissionDenied, path, "the capability policy does not allow this path");
        }
    }
}
