// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Core;
using Scripts.Runtime.Http;

namespace Scripts.Runtime.Tests.SystemFunctions;

public sealed class CookieJarTests
{
    [Fact]
    public void A_cookie_never_crosses_the_scheme_even_on_the_same_host_and_port()
    {
        var https = new HttpUrl(new Uri("https://127.0.0.1:443/"), "127.0.0.1", 443, true, "https://127.0.0.1:443/");
        var http = new HttpUrl(new Uri("http://127.0.0.1:443/"), "127.0.0.1", 443, false, "http://127.0.0.1:443/");
        var jar = new CookieJar(new CookieSettings(8, 4096));

        jar.Store(https, "session=alpha; Path=/");

        Assert.True(jar.TryBuildHeader(https, out var header));
        Assert.Equal("session=alpha", header);
        Assert.False(jar.TryBuildHeader(http, out _));
    }

    [Fact]
    public void A_plain_domain_attribute_changes_nothing_and_a_mismatch_is_rejected()
    {
        var url = new HttpUrl(new Uri("https://127.0.0.1:443/"), "127.0.0.1", 443, true, "https://127.0.0.1:443/");
        var jar = new CookieJar(new CookieSettings(8, 4096));

        jar.Store(url, "matching=1; Domain=127.0.0.1; Path=/");
        jar.Store(url, "other=2; Domain=127.0.0.2; Path=/");

        Assert.True(jar.TryBuildHeader(url, out var header));
        Assert.Equal("matching=1", header);
    }

    [Fact]
    public void An_absent_path_uses_the_rfc_default_path()
    {
        var setUrl = new HttpUrl(new Uri("https://127.0.0.1:443/deep/set"), "127.0.0.1", 443, true, "https://127.0.0.1:443/deep/set");
        var samePath = new HttpUrl(new Uri("https://127.0.0.1:443/deep/other"), "127.0.0.1", 443, true, "https://127.0.0.1:443/deep/other");
        var otherPath = new HttpUrl(new Uri("https://127.0.0.1:443/other"), "127.0.0.1", 443, true, "https://127.0.0.1:443/other");
        var jar = new CookieJar(new CookieSettings(8, 4096));

        jar.Store(setUrl, "session=alpha");

        Assert.True(jar.TryBuildHeader(samePath, out var header));
        Assert.Equal("session=alpha", header);
        Assert.False(jar.TryBuildHeader(otherPath, out _));
    }

    [Fact]
    public void An_invalid_path_attribute_uses_the_rfc_default_path()
    {
        var setUrl = new HttpUrl(new Uri("https://127.0.0.1:443/deep/set"), "127.0.0.1", 443, true, "https://127.0.0.1:443/deep/set");
        var samePath = new HttpUrl(new Uri("https://127.0.0.1:443/deep/other"), "127.0.0.1", 443, true, "https://127.0.0.1:443/deep/other");
        var otherPath = new HttpUrl(new Uri("https://127.0.0.1:443/other"), "127.0.0.1", 443, true, "https://127.0.0.1:443/other");
        var jar = new CookieJar(new CookieSettings(8, 4096));

        jar.Store(setUrl, "session=alpha; Path=not-absolute");

        Assert.True(jar.TryBuildHeader(samePath, out var header));
        Assert.Equal("session=alpha", header);
        Assert.False(jar.TryBuildHeader(otherPath, out _));
    }

    [Fact]
    public void The_context_creates_one_jar_for_concurrent_first_use()
    {
        var context = new RuntimeContext();
        var jars = new CookieJar[32];
        System.Threading.Tasks.Parallel.For(0, jars.Length, index =>
            jars[index] = context.GetOrCreateCookieJar(new CookieSettings(8, 4096)));

        Assert.All(jars, jar => Assert.Same(jars[0], jar));
    }
}
