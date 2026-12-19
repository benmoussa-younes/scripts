// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;
using Scripts.Runtime.Platform;
using static Scripts.Runtime.Tests.SystemFunctions.SystemCalls;

namespace Scripts.Runtime.Tests.SystemFunctions;

[Collection(SystemTestCollection.Name)]
public sealed class SystemSecretSourceTests
{
    [Fact]
    public void Get_secret_reads_utf8_bytes_without_a_string_and_redacts_on_release()
    {
        WithEnvironment("SCRIPTS_SPEC_SECRET_VALUE", "välue", () =>
        {
            var secret = Ok<SecretValue>(Call("environment.get_secret", Text("SCRIPTS_SPEC_SECRET_VALUE")));
            var bytes = Ok<BytesValue>(Call("crypto.secret_to_bytes", secret));
            Assert.Equal(Encoding.UTF8.GetBytes("välue"), bytes.Data.ToArray());
            Assert.Equal("secret(redacted)", secret.ToString());
            Call("crypto.release", secret);
            AssertIoError(Call("crypto.secret_to_bytes", secret), "released_secret");
        });
    }

    [Fact]
    public void Get_secret_reports_missing_and_invalid_names()
    {
        AssertIoError(Call("environment.get_secret", Text("SCRIPTS_SPEC_SECRET_ABSENT")), "not_found", "SCRIPTS_SPEC_SECRET_ABSENT");
        AssertIoError(Call("environment.get_secret", Text("A=B")), "invalid_argument", "A=B");
    }

    [Fact]
    public void Read_standard_input_secret_reads_raw_bytes_and_shares_stream_state()
    {
        var input = new byte[] { (byte)'l', (byte)'i', (byte)'n', (byte)'e', (byte)'\n', (byte)'r', (byte)'a', (byte)'w', 0xFF };
        var position = 0;
        using var context = NewContext();
        context.StandardInput = new StandardInputReader((buffer, offset, count) =>
        {
            if (position >= input.Length)
            {
                return 0;
            }

            var take = Math.Min(count, input.Length - position);
            input.AsSpan(position, take).CopyTo(buffer.AsSpan(offset, take));
            position += take;
            return take;
        });

        var line = Ok<StringValue>(Call(context, "io.read_standard_input_line"));
        Assert.Equal("line", line.Text);
        var secret = Ok<SecretValue>(Call(context, "io.read_standard_input_secret", Integer(16)));
        var bytes = Ok<BytesValue>(Call(context, "crypto.secret_to_bytes", secret));
        Assert.Equal(new byte[] { (byte)'r', (byte)'a', (byte)'w', 0xFF }, bytes.Data.ToArray());
    }

    [Fact]
    public void Read_standard_input_secret_clears_and_zeroizes_an_oversized_pending_remainder()
    {
        var input = new byte[] { (byte)'l', (byte)'i', (byte)'n', (byte)'e', (byte)'\n', (byte)'s', (byte)'e', (byte)'c', (byte)'r', (byte)'e', (byte)'t' };
        var position = 0;
        byte[]? captured = null;
        using var context = NewContext();
        context.StandardInput = new StandardInputReader((buffer, offset, count) =>
        {
            captured ??= buffer;
            if (position >= input.Length)
            {
                return 0;
            }

            var take = Math.Min(count, input.Length - position);
            input.AsSpan(position, take).CopyTo(buffer.AsSpan(offset, take));
            position += take;
            return take;
        });

        Assert.Equal("line", Ok<StringValue>(Call(context, "io.read_standard_input_line")).Text);
        AssertIoError(Call(context, "io.read_standard_input_secret", Integer(1)), "too_large");
        Assert.NotNull(captured);
        Assert.All(captured.AsSpan(5, 6).ToArray(), item => Assert.Equal(0, item));
        Assert.Equal(string.Empty, Ok<StringValue>(Call(context, "io.read_standard_input")).Text);
    }

    [Fact]
    public void Read_standard_input_secret_accepts_invalid_utf8_and_enforces_the_bound()
    {
        var payload = new byte[] { 0xFF, 0x00, 0x41 };
        using (var context = NewContext())
        {
            var position = 0;
            context.StandardInput = new StandardInputReader((buffer, offset, count) =>
            {
                if (position >= payload.Length)
                {
                    return 0;
                }

                var take = Math.Min(count, payload.Length - position);
                payload.AsSpan(position, take).CopyTo(buffer.AsSpan(offset, take));
                position += take;
                return take;
            });
            var secret = Ok<SecretValue>(Call(context, "io.read_standard_input_secret", Integer(3)));
            var bytes = Ok<BytesValue>(Call(context, "crypto.secret_to_bytes", secret));
            Assert.Equal(payload, bytes.Data.ToArray());
        }

        using (var context = NewContext())
        {
            var position = 0;
            context.StandardInput = new StandardInputReader((buffer, offset, count) =>
            {
                if (position >= payload.Length)
                {
                    return 0;
                }

                var take = Math.Min(count, payload.Length - position);
                payload.AsSpan(position, take).CopyTo(buffer.AsSpan(offset, take));
                position += take;
                return take;
            });
            AssertIoError(Call(context, "io.read_standard_input_secret", Integer(2)), "too_large");
        }

        using (var context = NewContext())
        {
            AssertIoError(Call(context, "io.read_standard_input_secret", Integer(0)), "invalid_argument");
        }
    }
}
