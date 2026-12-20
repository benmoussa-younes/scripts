// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;
using Scripts.Runtime.Json;
using static Scripts.Runtime.Tests.Pure.PureTestSupport;

namespace Scripts.Runtime.Tests.Pure;

public sealed class PureJsonAndSecretTests
{
    [Fact]
    public void Encode_bytes_matches_encode_text()
    {
        var value = List(new IntegerValue(1), new StringValue("é"), BooleanValue.True);

        var bytes = OkPayload(Call("json.encode_bytes", value));
        var text = OkText(Call("json.encode", value));

        Assert.Equal(Encoding.UTF8.GetBytes(text), Assert.IsType<BytesValue>(bytes).Data.ToArray());
    }

    [Fact]
    public void Encode_bytes_refuses_a_secret()
    {
        var failure = ErrorRecord(Call("json.encode_bytes", new SecretValue("raw_key", [1, 2])));

        Assert.Equal("not_encodable", ((StringValue)failure.Get("kind")).Text);
    }

    [Fact]
    public void Decode_bytes_parses_utf8_and_preserves_number_classification()
    {
        var document = OkPayload(Call("json.decode_bytes", new BytesValue(Encoding.UTF8.GetBytes("[1, 2]"))));
        Assert.Equal("out_of_range", ((StringValue)ErrorRecord(Call("json.decode_bytes", new BytesValue("9223372036854775808"u8.ToArray()))).Get("kind")).Text);
        Assert.Equal("integer", ((StringValue)Call("json_value.kind", OkPayload(Call("json.decode_bytes", new BytesValue("1"u8.ToArray()))))).Text);
        Assert.Equal("list", ((StringValue)Call("json_value.kind", document)).Text);
    }

    [Fact]
    public void Decode_bytes_rejects_invalid_syntax_duplicate_keys_and_depth()
    {
        Assert.Equal(
            "invalid_syntax",
            ((StringValue)ErrorRecord(Call("json.decode_bytes", new BytesValue("{\"a\":1,\"a\":2}"u8.ToArray()))).Get("kind")).Text);

        var deep = Encoding.UTF8.GetBytes(new string('[', 1001) + new string(']', 1001));
        Assert.Equal(
            "depth_exceeded",
            ((StringValue)ErrorRecord(Call("json.decode_bytes", new BytesValue(deep))).Get("kind")).Text);
    }

    [Fact]
    public void The_reader_enforces_a_node_budget()
    {
        var result = ScriptsJsonReader.ReadNode("[1,2,3,4,5]"u8, 100, maxNodes: 3);

        Assert.True(result.IsFailure);
        Assert.Equal(ScriptsJsonReader.TooLargeCode, result.Error.Code);
    }

    [Theory]
    [InlineData(1, "0c60c80f961f0e71f3a9b524af6012062fe037a6")]
    [InlineData(2, "ea6c014dc72d6f8ccd1ed92ace1d41f0d8de8957")]
    [InlineData(4096, "4b007901b765489abead49d926f721d065a429c1")]
    public void Pbkdf2_hmac_sha1_matches_rfc_6070(long iterations, string expected)
    {
        var password = Call("crypto.secret_from_bytes", new BytesValue("password"u8.ToArray()));
        var derived = OkPayload(Call("crypto.pbkdf2_hmac_sha1", password, new BytesValue("salt"u8.ToArray()), Integer(iterations), Integer(20)));

        Assert.Equal(expected, Convert.ToHexStringLower(Assert.IsType<BytesValue>(derived).Data.Span));
    }

    [Fact]
    public void Pbkdf2_hmac_sha1_validates_bounds_and_released_secret()
    {
        var password = Call("crypto.secret_from_bytes", new BytesValue("p"u8.ToArray()));
        AssertValueError(Call("crypto.pbkdf2_hmac_sha1", password, new BytesValue([]), Integer(0), Integer(16)), "invalid_argument");
        AssertValueError(Call("crypto.pbkdf2_hmac_sha1", password, new BytesValue("s"u8.ToArray()), Integer(1), Integer(0)), "invalid_length");
        AssertValueError(Call("crypto.pbkdf2_hmac_sha1", password, new BytesValue("s"u8.ToArray()), Integer(1), Integer(1025)), "invalid_length");
        Call("crypto.release", password);
        AssertValueError(Call("crypto.pbkdf2_hmac_sha1", password, new BytesValue("s"u8.ToArray()), Integer(1), Integer(16)), "released_secret");
    }

    [Fact]
    public void Constant_time_equal_checks_content_and_length()
    {
        var bytes = Enumerable.Range(0, 65).Select(index => (byte)index).ToArray();
        var left = new BytesValue(bytes);
        var same = new BytesValue(bytes.ToArray());
        var first = (byte[])bytes.Clone();
        first[0] ^= 1;
        var middle = (byte[])bytes.Clone();
        middle[32] ^= 1;
        var last = (byte[])bytes.Clone();
        last[^1] ^= 1;

        Assert.True(((BooleanValue)Call("bytes.constant_time_equal", left, same)).Flag);
        Assert.False(((BooleanValue)Call("bytes.constant_time_equal", left, new BytesValue(first))).Flag);
        Assert.False(((BooleanValue)Call("bytes.constant_time_equal", left, new BytesValue(middle))).Flag);
        Assert.False(((BooleanValue)Call("bytes.constant_time_equal", left, new BytesValue(last))).Flag);
        Assert.False(((BooleanValue)Call("bytes.constant_time_equal", left, new BytesValue(bytes[..64]))).Flag);
    }

    [Fact]
    public void Released_secrets_are_typed_errors_everywhere()
    {
        var secret = Call("crypto.secret_from_bytes", new BytesValue("0123456789abcdef0123456789abcdef"u8.ToArray()));
        var nonce = new BytesValue(new byte[12]);
        var sealedValue = RecordValueForAead();
        Call("crypto.release", secret);

        AssertValueError(Call("crypto.secret_to_bytes", secret), "released_secret");
        AssertValueError(Call("crypto.hkdf_sha256", secret, new BytesValue([]), new BytesValue([]), Integer(16)), "released_secret");
        AssertValueError(Call("crypto.aes_256_gcm_seal", secret, nonce, new BytesValue([]), new BytesValue([])), "released_secret");
        AssertValueError(Call("crypto.chacha20_poly1305_open", secret, nonce, sealedValue, new BytesValue([])), "released_secret");
        AssertValueError(Call("crypto.pbkdf2_hmac_sha1", secret, new BytesValue("s"u8.ToArray()), Integer(1), Integer(16)), "released_secret");
        AssertValueError(Call("crypto.composite_public_key", secret), "released_secret");
        AssertValueError(Call("crypto.composite_sign", secret, new BytesValue([]), new BytesValue([])), "released_secret");
    }

    private static RecordValue RecordValueForAead() =>
        new(
            "aead_sealed",
            new BytesValue([]),
            new BytesValue(new byte[16]));
}
