// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Core;

namespace Scripts.Checker.Tests;

public sealed class EffectManifestTests
{
    [Fact]
    public void Direct_stdlib_calls_produce_effects_programs_and_paths()
    {
        var result = Checking.AssertClean("""
            let text = filesystem.read_file(p"/work/input.txt")?
            let request = process.request("echo", ["hello"])
            let outcome = process.run(request)?
            io.write_standard_output_line(outcome.standard_output)
            """);

        Assert.Contains("filesystem_read", result.Effects.Effects);
        Assert.Contains("process", result.Effects.Effects);
        Assert.Contains("stdout", result.Effects.Effects);
        Assert.Contains("echo", result.Effects.Programs);
        Assert.Contains("/work/input.txt", result.Effects.Paths);
        Assert.False(result.Effects.Unknown);
    }

    [Fact]
    public void Effect_of_a_function_body_is_transitive()
    {
        var result = Checking.AssertClean("""
            function load(path: path) -> result<string, error> {
                return filesystem.read_file(path)
            }
            let text = load(p"/work/input.txt")?
            io.write_standard_output_line(text)
            """);

        Assert.Contains("filesystem_read", result.Effects.Effects);
        Assert.Contains("stdout", result.Effects.Effects);
    }

    [Fact]
    public void Pipeline_destination_is_recorded_as_a_path()
    {
        var result = Checking.AssertClean("""
            let request = process.request("echo", ["hello"])
            let stages = process.pipeline_to_file_overwrite([request], p"/work/out.txt")?
            io.write_standard_output_line("{stages.length()}")
            """);

        Assert.Contains("/work/out.txt", result.Effects.Paths);
        Assert.Contains("process", result.Effects.Effects);
        Assert.False(result.Effects.Unknown);
    }

    [Fact]
    public void Dynamic_program_is_marked_unknown()
    {
        var result = Checking.AssertClean("""
            let program = environment.get_variable("PROGRAM")?
            let request = process.request(program, [])
            let outcome = process.run(request)?
            io.write_standard_output_line(outcome.standard_output)
            """);

        Assert.True(result.Effects.Unknown);
        Assert.Contains("process", result.Effects.Effects);
    }

    [Fact]
    public void Function_value_call_is_marked_unknown()
    {
        var result = Checking.AssertClean("""
            function apply(action: function() -> unit) {
                action()
            }
            function body() {
                io.write_standard_output_line("hi")
            }
            apply(body)
            """);

        Assert.True(result.Effects.Unknown);
    }

    [Fact]
    public void File_json_and_http_destination_paths_are_recorded()
    {
        var result = Checking.AssertClean("""
            function visit(document: json_value) -> result<unit, error> {
                return ok()
            }
            let document = json.decode_file(p"/work/input.json")?
            json.encode_file(document, p"/work/compact.json")?
            json.encode_pretty_file(document, p"/work/pretty.json")?
            json.for_each_document_file(p"/work/lines.jsonl", visit)?
            let request = http.new_request("GET", "https://example.com")
            match http.request_to_file(request, p"/work/download.bin") {
                ok(_) => io.write_standard_output_line("ok")
                error(failure) => io.write_standard_output_line(failure.kind)
            }
            """);

        Assert.Contains("filesystem_read", result.Effects.Effects);
        Assert.Contains("filesystem_write", result.Effects.Effects);
        Assert.Contains("network", result.Effects.Effects);
        Assert.Contains("/work/input.json", result.Effects.Paths);
        Assert.Contains("/work/compact.json", result.Effects.Paths);
        Assert.Contains("/work/pretty.json", result.Effects.Paths);
        Assert.Contains("/work/lines.jsonl", result.Effects.Paths);
        Assert.Contains("/work/download.bin", result.Effects.Paths);
        Assert.False(result.Effects.Unknown);
    }

    [Fact]
    public void Dynamic_json_and_http_destination_paths_are_marked_unknown()
    {
        var result = Checking.AssertClean("""
            let path = environment.get_variable("TARGET")?.to_path()
            match json.decode_file(path) {
                ok(_) => io.write_standard_output_line("ok")
                error(_) => io.write_standard_output_line("error")
            }
            """);

        Assert.True(result.Effects.Unknown);
        Assert.Contains("filesystem_read", result.Effects.Effects);
    }

    [Fact]
    public void Http_requests_contribute_the_network_effect()
    {
        var result = Checking.AssertClean("""
            let request = http.new_request("GET", "https://example.com")
            match http.request(request) {
                ok(_) => io.write_standard_output_line("ok")
                error(failure) => io.write_standard_output_line(failure.kind)
            }
            """);

        Assert.Contains("network", result.Effects.Effects);
        Assert.Contains("stdout", result.Effects.Effects);
        Assert.False(result.Effects.Unknown);
    }
}
