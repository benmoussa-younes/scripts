// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Net.Http;
using Scripts.Core;

namespace Scripts.Runtime.Http;

internal sealed class HttpTransport(ScriptsPolicy policy) : IDisposable
{
    private readonly object gate = new();
    private readonly HttpClient?[] clients = new HttpClient?[2];

    public HttpClient GetClient(bool decompressionEnabled)
    {
        var index = decompressionEnabled ? 1 : 0;
        lock (gate)
        {
            return clients[index] ??= new HttpClient(
                HttpOperations.CreateHandler(policy, decompressionEnabled),
                disposeHandler: true)
            {
                Timeout = System.Threading.Timeout.InfiniteTimeSpan,
            };
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            for (var index = 0; index < clients.Length; index++)
            {
                clients[index]?.Dispose();
                clients[index] = null;
            }
        }
    }
}
