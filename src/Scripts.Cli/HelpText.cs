// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Core;

namespace Scripts.Cli;

public static class HelpText
{
    public static string VersionLine => $"{LanguageReference.LanguageName} {LanguageReference.Version}";

    public static string Full { get; } = BuildFullText();

    private static string BuildFullText()
    {
        var lines = new List<string>();
        lines.Add($"{VersionLine} ({LanguageReference.ProductName})");
        lines.Add("Statically typed system scripting language for Linux, interpreted by one native binary.");
        lines.Add(string.Empty);
        lines.Add("USAGE");
        lines.Add("  scripts run [--errors-json] [--json-out] [--no-warnings] [--brief]");
        lines.Add("  [--profile FILE] [--] <script.scs>|- [argument…]");
        lines.Add("  scripts check [--errors-json] [--deny-warnings] [--no-warnings] [--brief] [--fix]");
        lines.Add("  [--module] [--effects] <script.scs>|-");
        lines.Add("  scripts explain [--json-out] <script.scs>");
        lines.Add("  scripts format [--check] <script.scs>|-");
        lines.Add("  scripts describe --format json [--name NAME] [--compact]");
        lines.Add("  scripts --version");
        lines.Add("  scripts version");
        lines.Add("  scripts --help");
        lines.Add("  scripts help");
        lines.Add("  scripts <command> --help");
        lines.Add(string.Empty);
        lines.Add("COMMANDS");
        lines.Add("  run       Checks then runs the script; nothing runs if a static error exists (code");
        lines.Add("            251). Warnings are printed even on success, unless --no-warnings.");
        lines.Add("  check     Analyzes the script without running it: syntax, types, calls, imports,");
        lines.Add("            visibility, mutability, returns, exhaustiveness and warnings. Code 0 if");
        lines.Add("            valid, 251 otherwise.");
        lines.Add("  format    Rewrites the script to the canonical layout and checks the result: LF, final");
        lines.Add("            newline, no BOM/tab/trailing space, four spaces per open brace. 0 on success,");
        lines.Add("            251 when the source cannot be tokenized or, with --check, the layout is not");
        lines.Add("            canonical. With --check it reports the violations and rewrites nothing; a");
        lines.Add("            final symbolic link is refused when rewriting.");
        lines.Add("  explain   Checks the script (same diagnostics as check), then describes it in");
        lines.Add("            English, one sentence per statement; flags destructive operations.");
        lines.Add("            --json-out writes the same steps as one JSON document.");
        lines.Add("  describe  Writes the complete language description as JSON to stdout: keywords,");
        lines.Add("            types, functions, groups, error codes, exit codes, limits, grammar.");
        lines.Add("  help      Prints this help (like --help).");
        lines.Add("  version   Prints the version (like --version).");
        lines.Add(string.Empty);
        lines.Add("OPTIONS");
        lines.Add("  --errors-json   (run, check) Diagnostics as JSON on one line: check writes them to");
        lines.Add("                  stdout, run to stderr (last line, only if there is a diagnostic).");
        lines.Add("                  Both documents carry exit_code; check adds applied when --fix wrote.");
        lines.Add("                  --compact keeps code, severity, message, file, line, column and");
        lines.Add("                  suggestion only; the full document is the default.");
        lines.Add("  --json-out      (run, explain) No human output: a single JSON document on stdout.");
        lines.Add("                  run:   schema_version, exit_code, success, termination, stdout,");
        lines.Add("                  stderr, result, errors, warnings.");
        lines.Add("                  explain: schema_version, exit_code, success, command, script,");
        lines.Add("                  steps (depth, kind, text, destructive, dangerous, line, column),");
        lines.Add("                  errors, warnings.");
        lines.Add("                  The error paths keep the same shape with an empty steps array.");
        lines.Add("                  termination is normal, exit_script, static_error, runtime_error");
        lines.Add("                  or signal; usage (250) and unreadable (252) both report");
        lines.Add("                  static_error. --errors-json and --json-out are mutually exclusive:");
        lines.Add("                  the --json-out document already carries errors and warnings.");
        lines.Add("  --no-warnings   (run, check) No warning block on stderr; errors still print, and");
        lines.Add("                  the JSON documents keep the warnings. With --deny-warnings, the");
        lines.Add("                  denied warning is still printed.");
        lines.Add("  --brief         (run, check) One line per human diagnostic, plus a suggestion line");
        lines.Add("                  when the catalogue has one; no source frame or cause paragraph.");
        lines.Add("  --deny-warnings (check) Fail with code 251 as soon as the script has a warning, as if");
        lines.Add("                  the warning were a static error; the warning rendering is unchanged.");
        lines.Add("  --fix           (check) Applies the safe fixes carried by the diagnostics to the script");
        lines.Add("                  file (never to the standard input), then checks it again. A final");
        lines.Add("                  symbolic link is refused. Under --errors-json the document reports");
        lines.Add("                  applied, the number of edits written.");
        lines.Add("  --module        (check) Checks the entry as a module: its `public` declarations and");
        lines.Add("                  imports are allowed. Without the flag, a file that declares `public` is");
        lines.Add("                  refused by check, run and explain.");
        lines.Add("  --effects       (check) Writes the transitive capability manifest as JSON on stdout;");
        lines.Add("                  the script is not run. The manifest carries schema_version, effects,");
        lines.Add("                  programs, paths (literal paths), unknown, warning_count and");
        lines.Add("                  denied_warnings; human warnings print only when --deny-warnings fails.");
        lines.Add("  --profile FILE  (run) Reads a JSON capability policy and enforces it with Landlock,");
        lines.Add("                  seccomp, rlimits, an environment allowlist and a per-child");
        lines.Add("                  namespace. It fails closed.");
        lines.Add("  --              (run) End of options; useful if the script is named -x.scs. check,");
        lines.Add("                  explain, format and describe reject it.");
        lines.Add("  -               (run, check, format --check) Reads the script from the standard input,");
        lines.Add("                  up to the end of the stream: scripts run - < script.scs. `format`");
        lines.Add("                  without --check needs a file to rewrite.");
        lines.Add("  --format json   (describe) Only format available; mandatory.");
        lines.Add("  --check         (format) Reports the layout violations and rewrites nothing; without it");
        lines.Add("                  `format` rewrites the file to the canonical layout.");
        lines.Add("  --name NAME     (describe) Keeps the entries of a namespace, a module, a receiver type");
        lines.Add("                  or a fully qualified name: --name process, --name list,");
        lines.Add("                  --name filesystem.read_file. It filters functions only; types,");
        lines.Add("                  groups and error codes stay complete. No match exits 0 with an");
        lines.Add("                  empty functions array.");
        lines.Add("  --compact       (describe) Emits only the requested functions with their signatures,");
        lines.Add("                  description, error kinds, effects and risk flags; no examples,");
        lines.Add("                  grammar or error table.");
        lines.Add("                  (run, check) With --errors-json, shortens each diagnostic to code,");
        lines.Add("                  severity, message, file, line, column and suggestion; --compact");
        lines.Add("                  cannot be used without --errors-json.");
        lines.Add("  --version       Prints the version (scripts " + LanguageReference.Version + ") and exits.");
        lines.Add("  --help          Prints this help and exits; scripts <command> --help does the same.");
        lines.Add(string.Empty);
        lines.Add("The entry script must be a regular file (or a character device such as /dev/null); a");
        lines.Add("pipe or process substitution is passed as -.");
        lines.Add(string.Empty);
        lines.Add("Options precede the script. run passes everything after the script path to the script,");
        lines.Add("including words starting with - (read with process.arguments()); a run option written");
        lines.Add("after the script and before a possible -- is rejected. check and explain accept no");
        lines.Add("argument after the script; format accepts --check before or after it. To pass an option");
        lines.Add("name to a run script, write: scripts run script.scs -- --json-out (the -- is itself an");
        lines.Add("argument). A shebang is \"#!/usr/bin/env -S scripts run\", or \"#!/usr/bin/scripts run\"");
        lines.Add("for the packaged binary.");
        lines.Add(string.Empty);
        lines.Add("EXIT CODES");
        foreach (var exitCode in LanguageReference.ExitCodeTable)
        {
            var label = exitCode.Code == exitCode.LastCode ? $"{exitCode.Code}" : $"{exitCode.Code}-{exitCode.LastCode}";
            lines.Add($"  {label,-6}  {exitCode.Meaning}");
        }

        lines.Add(string.Empty);
        lines.Add("EXAMPLES");
        lines.Add("  scripts run backup.scs /home /srv        Runs the script with two arguments");
        lines.Add("  scripts run - < script.scs               Runs the script read from the standard input");
        lines.Add("  scripts check --errors-json script.scs   Checks and writes diagnostics as JSON on stdout");
        lines.Add("  scripts run --json-out script.scs        Runs and writes the full result as JSON");
        lines.Add("  scripts run --profile agent.json script.scs  Runs under a capability policy");
        lines.Add("  scripts check --effects script.scs       Writes the capability manifest as JSON");
        lines.Add("  scripts explain script.scs               Describes in English what the script does");
        lines.Add("  scripts format script.scs               Rewrites the file to the canonical layout");
        lines.Add("  scripts format --check script.scs       Exit 251 if the layout is not canonical");
        lines.Add(string.Empty);
        lines.Add("REFERENCE");
        lines.Add("  scripts describe --format json provides the machine-readable reference.");
        return string.Join('\n', lines) + '\n';
    }
}
