// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Runtime.Http;
using Scripts.Runtime.Platform;

namespace Scripts.Runtime.Stdlib;

internal static class HttpFunctions
{
    public static void Register(Dictionary<string, StdlibImplementation> table)
    {
        table["http.new_request"] = NewRequest;
        table["http.header"] = Header;
        table["http.request"] = Request;
        table["http.request_to_file"] = RequestToFile;
        table["http.get"] = Get;
        table["http.post"] = Post;
        table["http.put"] = Put;
        table["http.patch"] = Patch;
        table["http.delete"] = Delete;
        table["http.head"] = Head;
        table["http.options"] = Options;
        table["http_request.with_header"] = WithHeader;
        table["http_request.with_headers"] = WithHeaders;
        table["http_request.with_body"] = WithBody;
        table["http_request.with_timeout"] = WithTimeout;
        table["http_request.without_decompression"] = WithoutDecompression;
    }

    private static Value NewRequest(RuntimeContext context, Value[] arguments) =>
        new RecordValue(
            "http_request",
            new StringValue(SystemValues.TextAt(arguments, 0)),
            new StringValue(SystemValues.TextAt(arguments, 1)),
            new ListValue(),
            new BytesValue([]),
            IntegerValue.From(0),
            BooleanValue.True);

    private static Value Header(RuntimeContext context, Value[] arguments) =>
        new RecordValue("http_header", new StringValue(SystemValues.TextAt(arguments, 0)), arguments[1]);

    private static Value Request(RuntimeContext context, Value[] arguments) =>
        Execute(context, HttpRequestData.FromRecord((RecordValue)arguments[0]));

    private static Value RequestToFile(RuntimeContext context, Value[] arguments)
    {
        var request = HttpRequestData.FromRecord((RecordValue)arguments[0]);
        var destinationPath = SystemValues.PathAt(arguments, 1);
        try
        {
            return ResultValue.Ok(HttpOperations.SendToFile(context, request, destinationPath));
        }
        catch (HttpFailureException failure)
        {
            return ResultValue.Error(ErrorValues.Error(failure.Kind, failure.Subject, failure.Reason));
        }
        catch (IoFailureException failure)
        {
            return SystemValues.IoFailure(failure);
        }
    }

    private static Value Get(RuntimeContext context, Value[] arguments) =>
        Execute(context, new HttpRequestData("GET", SystemValues.TextAt(arguments, 0), [], new BytesValue([]), 0));

    private static Value Post(RuntimeContext context, Value[] arguments) =>
        Execute(context, new HttpRequestData("POST", SystemValues.TextAt(arguments, 0), [], (BytesValue)arguments[1], 0));

    private static Value Put(RuntimeContext context, Value[] arguments) =>
        Execute(context, new HttpRequestData("PUT", SystemValues.TextAt(arguments, 0), [], (BytesValue)arguments[1], 0));

    private static Value Patch(RuntimeContext context, Value[] arguments) =>
        Execute(context, new HttpRequestData("PATCH", SystemValues.TextAt(arguments, 0), [], (BytesValue)arguments[1], 0));

    private static Value Delete(RuntimeContext context, Value[] arguments) =>
        Execute(context, new HttpRequestData("DELETE", SystemValues.TextAt(arguments, 0), [], new BytesValue([]), 0));

    private static Value Head(RuntimeContext context, Value[] arguments) =>
        Execute(context, new HttpRequestData("HEAD", SystemValues.TextAt(arguments, 0), [], new BytesValue([]), 0));

    private static Value Options(RuntimeContext context, Value[] arguments) =>
        Execute(context, new HttpRequestData("OPTIONS", SystemValues.TextAt(arguments, 0), [], new BytesValue([]), 0));

    private static Value Execute(RuntimeContext context, HttpRequestData request)
    {
        try
        {
            return ResultValue.Ok(HttpOperations.Send(context, request));
        }
        catch (HttpFailureException failure)
        {
            return ResultValue.Error(ErrorValues.Error(failure.Kind, failure.Subject, failure.Reason));
        }
    }

    private static Value WithHeader(RuntimeContext context, Value[] arguments)
    {
        var request = (RecordValue)arguments[0];
        var headers = (ListValue)((ListValue)request.Get("headers")).DeepCopy();
        headers.Items.Add(arguments[1].DeepCopy());
        return CopyRequest(request, headers);
    }

    private static Value WithHeaders(RuntimeContext context, Value[] arguments)
    {
        var request = (RecordValue)arguments[0];
        var headers = (ListValue)((ListValue)request.Get("headers")).DeepCopy();
        foreach (var header in ((ListValue)arguments[1]).Items)
        {
            headers.Items.Add(header.DeepCopy());
        }

        return CopyRequest(request, headers);
    }

    private static Value WithBody(RuntimeContext context, Value[] arguments) =>
        CopyRequest((RecordValue)arguments[0], body: arguments[1]);

    private static Value WithTimeout(RuntimeContext context, Value[] arguments) =>
        CopyRequest((RecordValue)arguments[0], timeout: IntegerValue.From(SystemValues.IntegerAt(arguments, 1)));

    private static Value WithoutDecompression(RuntimeContext context, Value[] arguments) =>
        CopyRequest((RecordValue)arguments[0], decompression: BooleanValue.False);

    private static RecordValue CopyRequest(
        RecordValue request,
        ListValue? headers = null,
        Value? body = null,
        IntegerValue? timeout = null,
        Value? decompression = null) =>
        new(
            "http_request",
            request.Get("method"),
            request.Get("url"),
            headers ?? ((ListValue)request.Get("headers")).DeepCopy(),
            body ?? request.Get("body"),
            timeout ?? request.Get("timeout_milliseconds"),
            decompression ?? request.Get("decompression"));
}
