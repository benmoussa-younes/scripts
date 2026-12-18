// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Linq;
using System.Text;
using Scripts.Checker;
using Scripts.Cli;
using Scripts.Core;
using Scripts.Core.Json;
using Scripts.Core.Reporting;
using Scripts.Runtime;
using Scripts.Runtime.Interpreter;
using Scripts.Runtime.Output;
using Scripts.Runtime.Platform;
using Scripts.Runtime.Processes;
using Scripts.Syntax;

namespace Scripts.App;

public static class ScriptsApplication
{
    public static int Run(IReadOnlyList<string> arguments)
    {
        standardOutputFailureReason = null;
        StandardOutputWasBrokenPipe = false;
        try
        {
            var exitCode = Dispatch(arguments);
            if (standardOutputFailureReason is { } reason)
            {
                WriteStandardError(DiagnosticReporter.RenderHuman(
                    [Diagnostics.Create(ErrorCodes.Runtime0019, null, default, ("stream", "stdout"), ("reason", reason))],
                    []));
            }

            return exitCode;
        }
        catch (Exception)
        {
            WriteStandardError("scripts internal error: command processing failed\n");
            return ExitCodes.InternalError;
        }
    }

    private static int Dispatch(IReadOnlyList<string> arguments)
    {
        if (arguments.Count > 0 && arguments[0] == "--internal-cgroup-janitor")
        {
            return CgroupJanitor.Run(arguments);
        }

        if (arguments.Count > 0 && arguments[0] == "--internal-sandbox-launcher")
        {
            return SandboxLauncher.Run();
        }

        var parseResult = CommandLineParser.Parse(arguments);
        if (parseResult is CommandLineRejected rejected)
        {
            if (arguments.Count == 0)
            {
                WriteStandardError(HelpText.Full);
            }

            if (arguments.Count > 0
                && arguments[0] == "check"
                && arguments.Contains("--errors-json", StringComparer.Ordinal))
            {
                return WriteCheckJson([rejected.Diagnostic], [], false, arguments.Contains("--compact", StringComparer.Ordinal));
            }

            return ReportCommandLineError(rejected.Diagnostic, arguments);
        }

        var command = ((CommandLineAccepted)parseResult).Command;
        return command switch
        {
            VersionCommand => WriteTextAndReturn(HelpText.VersionLine + "\n", ExitCodes.Success),
            HelpCommand => WriteTextAndReturn(HelpText.Full, ExitCodes.Success),
            DescribeCommand describe => WriteTextAndReturn(DescribeDocument.Render(describe.Name, describe.Compact), ExitCodes.Success),
            FormatCommand format => RunFormat(format),
            CheckCommand check => RunCheck(check),
            RunCommand run => RunScript(run),
            ExplainCommand explain => RunExplain(explain),
            _ => InternalError(),
        };
    }

    private static int WriteTextAndReturn(string text, int successCode) =>
        WriteStandardOutput(text) ? successCode : FailedOutputExitCode;


    private static LoadResult LoadProgram(string scriptPath, bool standardInput, bool isModule = false)
    {
        if (!standardInput)
        {
            scriptPath = ResolveScriptPath(scriptPath);
            if (RefuseNonRegularEntry(scriptPath) is { } refusal)
            {
                return new LoadResult(null, refusal);
            }

            return ProgramLoader.Load(scriptPath, new FileSystemSourceProvider(), isModule);
        }

        var reading = ReadScriptFromStandardInput();
        return reading.Succeeded
            ? ProgramLoader.LoadStandardInput(reading.Bytes, new FileSystemSourceProvider(), isModule)
            : new LoadResult(null, Diagnostics.Create(ErrorCodes.Cli0010, null, default, ("reason", reading.FailureReason)));
    }

    private static string ResolveScriptPath(string scriptPath)
    {
        if (Path.HasExtension(scriptPath) || File.Exists(scriptPath) || Directory.Exists(scriptPath))
        {
            return scriptPath;
        }

        var candidate = scriptPath + ".scs";
        return File.Exists(candidate) ? candidate : scriptPath;
    }

    private static Diagnostic? RefuseNonRegularEntry(string scriptPath) =>
        EntryFileProbe.IsLoadable(EntryFileProbe.Classify(scriptPath))
            ? null
            : Diagnostics.Create(
                ErrorCodes.Cli0009,
                null,
                default,
                ("path", scriptPath),
                ("reason", EntryFileProbe.NotRegularReason));

    private static StandardInputReadResult ReadScriptFromStandardInput() =>
        StandardInputSource.Read(Limits.MaximumSourceBytes + 1);

    private static int ReportLoadError(Diagnostic error, bool brief = false) =>
        IsUnreadableScript(error) ? ReportScriptUnreadable(error, brief) : ReportStaticErrors([error], [], brief);

    private static bool IsUnreadableScript(Diagnostic error) =>
        error.Code is ErrorCodes.Cli0009 or ErrorCodes.Cli0010;

    private static bool IsScriptIoError(Diagnostic error) =>
        IsUnreadableScript(error) || error.Code == ErrorCodes.Cli0014;

    private static int LoadErrorExitCode(Diagnostic error) =>
        IsScriptIoError(error) ? ExitCodes.ScriptUnreadable : ExitCodes.StaticError;

    private static int ReportScriptUnreadable(Diagnostic error, bool brief = false)
    {
        var text = RenderDiagnostics([error], [], brief);
        return WriteStandardError(text) ? ExitCodes.ScriptUnreadable : ExitCodes.RuntimeFailure;
    }

    private static int RunFormat(FormatCommand command)
    {
        byte[] bytes;
        string path;
        if (command.StandardInput)
        {
            var reading = ReadScriptFromStandardInput();
            if (!reading.Succeeded)
            {
                return ReportLoadError(Diagnostics.Create(ErrorCodes.Cli0010, null, default, ("reason", reading.FailureReason)));
            }

            bytes = reading.Bytes;
            path = ProgramLoader.StandardInputSourceName;
        }
        else
        {
            var scriptPath = ResolveScriptPath(command.ScriptPath);
            if (RefuseNonRegularEntry(scriptPath) is { } refusal)
            {
                return ReportLoadError(refusal);
            }

            if (!command.Check && NoFollowFileWriter.IsFinalSymbolicLink(scriptPath))
            {
                return ReportScriptUnreadable(Diagnostics.Create(
                    ErrorCodes.Cli0014,
                    null,
                    new Span(0, 0),
                    ("reason", NoFollowFileWriter.SymbolicLinkReason)));
            }

            var provider = new FileSystemSourceProvider();
            if (!provider.TryReadBytes(scriptPath, out bytes, out var reason))
            {
                return ReportLoadError(Diagnostics.Create(
                    ErrorCodes.Cli0009,
                    null,
                    default,
                    ("path", scriptPath),
                    ("reason", reason)));
            }

            path = scriptPath;
        }

        var source = SourceReading.Read(path, bytes);
        if (source.Error is not null)
        {
            return ReportLoadError(source.Error);
        }

        var hasByteOrderMark = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        if (command.Check)
        {
            var issues = CheckLayoutIssues(source.Source!.Text, hasByteOrderMark);
            return issues.Count == 0 ? ExitCodes.Success : ReportLayoutIssues(path, issues);
        }

        var canonical = LayoutCheck.Canonicalize(source.Source!.Text);
        if (canonical is null)
        {
            return ReportLayoutIssues(path, CheckLayoutIssues(source.Source!.Text, hasByteOrderMark));
        }

        var remaining = LayoutCheck.Check(canonical);
        if (remaining.Count > 0)
        {
            return ReportLayoutIssues(path, remaining);
        }

        if (canonical == source.Source!.Text && !hasByteOrderMark)
        {
            return ExitCodes.Success;
        }

        return WriteCanonicalLayout(path, canonical, hasByteOrderMark ? "\uFEFF" + source.Source!.Text : source.Source!.Text);
    }

    private static List<LayoutIssue> CheckLayoutIssues(string text, bool hasByteOrderMark)
    {
        var issues = LayoutCheck.Check(text).ToList();
        if (hasByteOrderMark)
        {
            issues.Insert(0, new LayoutIssue(1, 1, "UTF-8 byte-order mark is forbidden"));
        }

        return issues;
    }

    private static int ReportLayoutIssues(string path, IReadOnlyList<LayoutIssue> issues)
    {
        foreach (var issue in issues)
        {
            if (!WriteStandardError($"{path}:{issue.Line}:{issue.Column}: not canonical: {issue.Message}\n"))
            {
                return ExitCodes.RuntimeFailure;
            }
        }

        return ExitCodes.StaticError;
    }

    private static int WriteCanonicalLayout(string path, string canonical, string originalText)
    {
        try
        {
            using var stream = NoFollowFileWriter.OpenAndTruncate(path);
            try
            {
                stream.Write(new UTF8Encoding(false).GetBytes(canonical));
                stream.Flush(flushToDisk: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                TryRestore(stream, originalText);
                throw;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            var failure = Diagnostics.Create(ErrorCodes.Cli0014, null, new Span(0, 0), ("reason", exception.Message));
            return WriteStandardError(RenderDiagnostics([failure], [], brief: false))
                ? ExitCodes.ScriptUnreadable
                : ExitCodes.RuntimeFailure;
        }

        return ExitCodes.Success;
    }

    private static int RunCheck(CheckCommand command)
    {
        if (!command.StandardInput)
        {
            command = command with { ScriptPath = ResolveScriptPath(command.ScriptPath) };
        }

        if (command.Fix && command.StandardInput)
        {
            var diagnostic = Diagnostics.Create(ErrorCodes.Cli0012, null, new Span(0, 0));
            if (command.ErrorsJson)
            {
                return WriteCheckJson([diagnostic], [], command.DenyWarnings, command.Compact);
            }

            return WriteStandardError(RenderDiagnostics([diagnostic], [], command.Brief))
                ? ExitCodes.Usage
                : ExitCodes.RuntimeFailure;
        }

        if (command.Fix && NoFollowFileWriter.IsFinalSymbolicLink(command.ScriptPath))
        {
            var failure = Diagnostics.Create(
                ErrorCodes.Cli0014,
                null,
                new Span(0, 0),
                ("reason", NoFollowFileWriter.SymbolicLinkReason));
            if (command.ErrorsJson)
            {
                return WriteCheckJson([failure], [], command.DenyWarnings, command.Compact);
            }

            return WriteStandardError(RenderDiagnostics([failure], [], command.Brief))
                ? ExitCodes.ScriptUnreadable
                : ExitCodes.RuntimeFailure;
        }

        var loaded = LoadProgram(command.ScriptPath, command.StandardInput, command.Module);
        var applied = 0;

        while (command.Fix && loaded.Error?.Fix is { File: { } fixedFile } && fixedFile.Path == command.ScriptPath)
        {
            var textBefore = fixedFile.Text;
            int appliedToSyntax;
            try
            {
                appliedToSyntax = ApplySafeFixes(fixedFile, [loaded.Error]);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return ReportFixWriteFailure(command, exception);
            }

            if (appliedToSyntax == 0)
            {
                break;
            }

            applied += appliedToSyntax;
            loaded = LoadProgram(command.ScriptPath, false, command.Module);
            if (loaded.Error?.Fix?.File?.Text == textBefore)
            {
                break;
            }
        }

        if (loaded.Error is not null)
        {
            if (applied > 0 && !command.ErrorsJson &&
                !WriteStandardOutput($"applied {applied} fix(es) to {command.ScriptPath}\n"))
            {
                return ExitCodes.RuntimeFailure;
            }

            if (command.ErrorsJson)
            {
                return WriteCheckJson([loaded.Error], [], command.DenyWarnings, command.Compact, applied);
            }

            return ReportLoadError(loaded.Error, command.Brief);
        }

        var result = ProgramChecker.Check(loaded.Program!);
        if (command.Fix)
        {
            IReadOnlyList<Diagnostic> fixable = result.Errors.Count > 0 ? result.Errors : result.Warnings;
            var moduleFixes = fixable.Count(diagnostic => diagnostic.Fix is { File: not null }
                && diagnostic.Fix.File.Path != loaded.Program!.Entry.Source.Path);
            int appliedToProgram;
            try
            {
                appliedToProgram = ApplySafeFixes(loaded.Program!.Entry.Source, fixable);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return ReportFixWriteFailure(command, exception);
            }

            if (moduleFixes > 0 && !command.ErrorsJson)
            {
                WriteStandardError(
                    $"{moduleFixes} fix(es) in imported modules were not applied: --fix rewrites the entry script only\n");
            }

            if (appliedToProgram > 0)
            {
                var reloaded = LoadProgram(command.ScriptPath, false, command.Module);
                if (reloaded.Error is not null)
                {
                    if (command.ErrorsJson)
                    {
                        return WriteCheckJson([reloaded.Error], [], command.DenyWarnings, command.Compact, applied + appliedToProgram);
                    }

                    return ReportLoadError(reloaded.Error, command.Brief);
                }

                result = ProgramChecker.Check(reloaded.Program!);
            }

            applied += appliedToProgram;
            if (applied > 0 && !command.ErrorsJson &&
                !WriteStandardOutput($"applied {applied} fix(es) to {command.ScriptPath}\n"))
            {
                return ExitCodes.RuntimeFailure;
            }
        }

        if (command.Effects)
        {
            if (result.Errors.Count > 0)
            {
                var errorText = RenderDiagnostics(result.Errors, [], command.Brief);
                return WriteStandardError(errorText) ? ExitCodes.StaticError : ExitCodes.RuntimeFailure;
            }

            var effectsDocument = RenderEffects(result, command.DenyWarnings);
            if (command.DenyWarnings && result.Warnings.Count > 0 &&
                !WriteStandardError(RenderDiagnostics([], result.Warnings, command.Brief)))
            {
                return ExitCodes.RuntimeFailure;
            }

            var effectsWritten = WriteStandardOutput(effectsDocument + "\n");
            var effectsExit = command.DenyWarnings && result.Warnings.Count > 0 ? ExitCodes.StaticError : ExitCodes.Success;
            return effectsWritten ? effectsExit : FailedOutputExitCode;
        }

        if (command.ErrorsJson)
        {
            return WriteCheckJson(result.Errors, result.Warnings, command.DenyWarnings, command.Compact, applied);
        }

        var humanWarnings = command.NoWarnings && !command.DenyWarnings ? Array.Empty<Diagnostic>() : result.Warnings;
        if (result.Errors.Count > 0 || humanWarnings.Count > 0)
        {
            var text = RenderDiagnostics(result.Errors, humanWarnings, command.Brief);
            if (!WriteStandardError(text))
            {
                return ExitCodes.RuntimeFailure;
            }
        }

        var deniedWarning = command.DenyWarnings && result.Warnings.Count > 0;
        return result.Errors.Count == 0 && !deniedWarning ? ExitCodes.Success : ExitCodes.StaticError;
    }

    private static int ReportFixWriteFailure(CheckCommand command, Exception exception)
    {
        var failure = Diagnostics.Create(ErrorCodes.Cli0014, null, new Span(0, 0), ("reason", exception.Message));
        if (command.ErrorsJson)
        {
            return WriteCheckJson([failure], [], command.DenyWarnings, command.Compact);
        }

        return WriteStandardError(RenderDiagnostics([failure], [], command.Brief))
            ? ExitCodes.ScriptUnreadable
            : ExitCodes.RuntimeFailure;
    }

    private static int ApplySafeFixes(SourceFile entry, IReadOnlyList<Diagnostic> errors)
    {
        var entryPath = entry.Path;
        var fixes = errors
            .Select(error => error.Fix)
            .Where(fix => fix is { File: not null } && fix.File.Path == entryPath)
            .Select(fix => fix!)
            .OrderByDescending(fix => fix.Span.Start)
            .ToList();
        if (fixes.Count == 0)
        {
            return 0;
        }

        var text = entry.Text;
        var applied = 0;
        var editedFrom = text.Length;
        foreach (var fix in fixes)
        {
            if (fix.Span.Start < 0 || fix.Span.End > editedFrom || fix.Span.Start > fix.Span.End)
            {
                continue;
            }

            text = string.Concat(text.AsSpan(0, fix.Span.Start), fix.Replacement, text.AsSpan(fix.Span.End));
            editedFrom = fix.Span.Start;
            applied++;
        }

        if (applied > 0)
        {
            var originalText = entry.Text;
            if (StartsWithUtf8ByteOrderMark(entryPath))
            {
                originalText = "\uFEFF" + originalText;
                text = "\uFEFF" + text;
            }

            using var stream = NoFollowFileWriter.OpenAndTruncate(entryPath);
            try
            {
                stream.Write(new UTF8Encoding(false).GetBytes(text));
                stream.Flush(flushToDisk: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                TryRestore(stream, originalText);
                throw;
            }
        }

        return applied;
    }

    private static void TryRestore(FileStream stream, string originalText)
    {
        try
        {
            stream.Position = 0;
            stream.SetLength(0);
            stream.Write(new UTF8Encoding(false).GetBytes(originalText));
            stream.Flush(flushToDisk: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static bool StartsWithUtf8ByteOrderMark(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Span<byte> head = stackalloc byte[3];
        var read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        return read == head.Length && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF;
    }

    private static int WriteExplainJson(string script, IReadOnlyList<Diagnostic> errors, IReadOnlyList<Diagnostic> warnings)
    {
        var exitCode = errors.Count > 0 && errors.All(IsScriptIoError)
            ? LoadErrorExitCode(errors[0])
            : ExitCodes.StaticError;
        var document = ProgramExplainer.ExplainErrorJson(script, errors, warnings, exitCode);
        var written = WriteStandardOutput(document + "\n");
        return written ? exitCode : FailedOutputExitCode;
    }

    private static int WriteCheckJson(IReadOnlyList<Diagnostic> errors, IReadOnlyList<Diagnostic> warnings, bool denyWarnings, bool compact = false, int applied = 0)
    {
        var deniedWarning = denyWarnings && warnings.Count > 0;
        var exitCode = errors.Count > 0 && errors.All(IsScriptIoError)
            ? LoadErrorExitCode(errors[0])
            : errors.Count > 0 && errors.All(error => error.Code.StartsWith("SCRIPTS-CLI-", StringComparison.Ordinal))
                ? ExitCodes.Usage
                : errors.Count == 0 && !deniedWarning ? ExitCodes.Success : ExitCodes.StaticError;
        var document = DiagnosticReporter.RenderErrorsJsonDocument(errors, warnings, denyWarnings, compact, exitCode, applied);
        var written = WriteStandardOutput(document + "\n");
        return written ? exitCode : FailedOutputExitCode;
    }

    private static string RenderEffects(CheckResult check, bool denyWarnings)
    {
        var writer = new JsonWriter();
        writer.BeginObject();
        writer.WriteProperty("schema_version", LanguageReference.SchemaVersion);
        writer.WriteStringArrayProperty("effects", check.Effects.Effects);
        writer.WriteStringArrayProperty("programs", check.Effects.Programs);
        writer.WriteStringArrayProperty("paths", check.Effects.Paths);
        writer.WriteProperty("unknown", check.Effects.Unknown);
        writer.WriteProperty("warning_count", check.Warnings.Count);
        writer.WriteProperty("denied_warnings", denyWarnings && check.Warnings.Count > 0);
        writer.EndObject();
        return writer.ToString();
    }


    private static int RunScript(RunCommand command) =>
        command.JsonOut ? RunScriptJson(command) : RunScriptHuman(command);

    private static int RunScriptHuman(RunCommand command)
    {
        var policy = LoadPolicy(command, out var policyFailure);
        if (policyFailure is not null)
        {
            return ReportPolicyFailure(policyFailure, runJson: false, errorsJson: command.ErrorsJson, brief: command.Brief, compact: command.Compact);
        }

        ClearAmbientTrustStore(policy);
        var audit = OpenPolicyAudit(policy, command, out var auditFailure);
        if (auditFailure is not null)
        {
            return ReportPolicyFailure(auditFailure, runJson: false, errorsJson: command.ErrorsJson, brief: command.Brief, compact: command.Compact);
        }

        using var auditScope = audit;
        IDisposable? runCgroup = null;
        SandboxBroker? broker = null;
        if (policy is not null && !Sandbox.Apply(policy, command.PolicyFileDescriptor is null, out var sandboxReason, out runCgroup, out broker))
        {
            audit?.Record("sandbox", "refused", sandboxReason);
            return ReportPolicyFailure(CreatePolicyFailure(sandboxReason), runJson: false, errorsJson: command.ErrorsJson, brief: command.Brief, compact: command.Compact);
        }

        using var runCgroupScope = runCgroup;
        using var brokerScope = broker;
        var loaded = LoadProgram(command.ScriptPath, command.StandardInput);
        if (loaded.Error is not null)
        {
            var exitCode = ReportLoadError(loaded.Error, command.Brief);
            if (command.ErrorsJson)
            {
                WriteErrorsJsonLine([loaded.Error], [], exitCode, command.Compact);
            }

            return exitCode;
        }

        var check = ProgramChecker.Check(loaded.Program!);
        if (check.Errors.Count > 0)
        {
            var exitCode = ReportStaticErrors(check.Errors, command.NoWarnings ? Array.Empty<Diagnostic>() : check.Warnings, command.Brief);
            if (command.ErrorsJson)
            {
                WriteErrorsJsonLine(check.Errors, check.Warnings, exitCode, command.Compact);
            }

            return exitCode;
        }

        if (!command.NoWarnings && check.Warnings.Count > 0)
        {
            WriteStandardError(RenderDiagnostics([], check.Warnings, command.Brief));
        }

        var result = RunOnLargeStack(() =>
        {
            var context = RuntimeContext.CreateForConsole(command.ScriptArguments);
            context.Policy = policy;
            context.PolicyAudit = audit;
            context.Broker = broker;
            context.ScriptDepth = command.ScriptDepth;
            try
            {
                var outcome = ProgramInterpreter.Run(loaded.Program!, context);
                var shutdown = ShutdownAndCaptureFailure(context);
                return (
                    Outcome: outcome,
                    FlushFailure: shutdown.Failure,
                    OutputBrokenPipe: shutdown.BrokenPipe || context.DeferredBrokenPipe);
            }
            finally
            {
                context.Dispose();
            }
        });
        return ReportExecutionOutcome(
            result.Outcome, result.FlushFailure, result.OutputBrokenPipe, command.ErrorsJson, check.Warnings, command.Brief, command.Compact);
    }

    private static (ExecutionOutcome Outcome, Diagnostic? FlushFailure, bool OutputBrokenPipe) RunOnLargeStack(
        Func<(ExecutionOutcome Outcome, Diagnostic? FlushFailure, bool OutputBrokenPipe)> work)
    {
        try
        {
            return LargeStackThread.Run(work);
        }
        catch (RuntimeFailure failure)
        {
            var diagnostic = Diagnostics.Create(failure.Code, null, default, failure.Arguments);
            return (new ExecutionOutcome(ExitCodes.RuntimeFailure, RunTermination.RuntimeError, diagnostic, null), null, false);
        }
    }

    private static int RunScriptJson(RunCommand command)
    {
        var policy = LoadPolicy(command, out var policyFailure);
        if (policyFailure is not null)
        {
            return ReportPolicyFailure(policyFailure, runJson: true, errorsJson: false);
        }

        ClearAmbientTrustStore(policy);
        var audit = OpenPolicyAudit(policy, command, out var auditFailure);
        if (auditFailure is not null)
        {
            return ReportPolicyFailure(auditFailure, runJson: true, errorsJson: false);
        }

        using var auditScope = audit;
        IDisposable? runCgroup = null;
        SandboxBroker? broker = null;
        if (policy is not null && !Sandbox.Apply(policy, command.PolicyFileDescriptor is null, out var sandboxReason, out runCgroup, out broker))
        {
            audit?.Record("sandbox", "refused", sandboxReason);
            return ReportPolicyFailure(CreatePolicyFailure(sandboxReason), runJson: true, errorsJson: false);
        }

        using var runCgroupScope = runCgroup;
        using var brokerScope = broker;
        var loaded = LoadProgram(command.ScriptPath, command.StandardInput);
        if (loaded.Error is not null)
        {
            return ReportLoadErrorJson(loaded.Error);
        }

        var check = ProgramChecker.Check(loaded.Program!);
        if (check.Errors.Count > 0)
        {
            var staticDocument = DiagnosticReporter.RenderRunJsonDocument(
                ExitCodes.StaticError, RunTermination.StaticError, string.Empty, string.Empty, null, check.Errors, check.Warnings);
            WriteStandardOutput(staticDocument + "\n");
            return ExitCodes.StaticError;
        }

        (ExecutionOutcome Outcome, CapturedOutput Captured) result;
        try
        {
            result = LargeStackThread.Run(() =>
            {
                var context = RuntimeContext.CreateForCapture(command.ScriptArguments, out var captured);
                context.Policy = policy;
                context.PolicyAudit = audit;
                context.Broker = broker;
                context.ScriptDepth = command.ScriptDepth;
                try
                {
                    var outcome = ProgramInterpreter.Run(loaded.Program!, context);
                    return (Outcome: outcome, Captured: captured);
                }
                finally
                {
                    ShutdownAndCaptureFailure(context);
                    context.Dispose();
                }
            });
        }
        catch (RuntimeFailure failure)
        {
            var diagnostic = Diagnostics.Create(failure.Code, null, default, failure.Arguments);
            var failureDocument = DiagnosticReporter.RenderRunJsonDocument(
                ExitCodes.RuntimeFailure, RunTermination.RuntimeError, string.Empty, string.Empty, null, [diagnostic], check.Warnings);
            return WriteStandardOutput(failureDocument + "\n") ? ExitCodes.RuntimeFailure : FailedOutputExitCode;
        }

        var runtimeErrors = result.Outcome.Failure is null ? new List<Diagnostic>() : [result.Outcome.Failure];
        string? resultJson = null;
        if (result.Outcome.Result is { } value)
        {
            try
            {
                resultJson = ResultJson.Render(value);
            }
            catch (ResultJsonException failure)
            {
                var diagnostic = Diagnostics.Create(
                    ErrorCodes.Runtime0024, null, default, ("type", failure.TypeName));
                var failedDocument = DiagnosticReporter.RenderRunJsonDocument(
                    ExitCodes.RuntimeFailure,
                    RunTermination.RuntimeError,
                    result.Captured.ReadStandardOutput(),
                    result.Captured.ReadStandardError(),
                    null,
                    [.. runtimeErrors, diagnostic],
                    check.Warnings);
                return WriteStandardOutput(failedDocument + "\n") ? ExitCodes.RuntimeFailure : FailedOutputExitCode;
            }
        }

        var exitCode = result.Outcome.ExitCode;
        var document = DiagnosticReporter.RenderRunJsonDocument(
            exitCode,
            result.Outcome.Termination,
            result.Captured.ReadStandardOutput(),
            result.Captured.ReadStandardError(),
            resultJson,
            runtimeErrors,
            check.Warnings);
        return WriteStandardOutput(document + "\n") ? exitCode : FailedOutputExitCode;
    }

    private static void ClearAmbientTrustStore(ScriptsPolicy? policy)
    {
        if (policy is null)
        {
            return;
        }

        ClearUnallowedEnvironmentVariable("SSL_CERT_FILE", policy);
        ClearUnallowedEnvironmentVariable("SSL_CERT_DIR", policy);
    }

    private static void ClearUnallowedEnvironmentVariable(string name, ScriptsPolicy policy)
    {
        if (policy.AllowsEnvironment(name))
        {
            return;
        }

        Environment.SetEnvironmentVariable(name, null);
        _ = Libc.UnsetEnvironmentVariable(NativeText.ToNullTerminated(name));
    }

    private static ScriptsPolicy? LoadPolicy(RunCommand command, out Diagnostic? failure)
    {
        failure = null;
        if (command.PolicyFileDescriptor is { } descriptor)
        {
            if (!PolicyTransport.TryRead(descriptor, out var inherited, out var descriptorReason))
            {
                failure = CreatePolicyFailure(descriptorReason);
                return null;
            }

            return inherited;
        }

        if (command.PolicyPath is null)
        {
            return null;
        }

        var workspace = command.StandardInput
            ? Directory.GetCurrentDirectory()
            : Path.GetDirectoryName(Path.GetFullPath(ResolveScriptPath(command.ScriptPath))) ?? Directory.GetCurrentDirectory();
        if (!ScriptsPolicy.TryLoad(command.PolicyPath, workspace, out var policy, out var reason))
        {
            failure = CreatePolicyFailure(reason);
            return null;
        }

        return policy;
    }

    private static PolicyAudit? OpenPolicyAudit(ScriptsPolicy? policy, RunCommand command, out Diagnostic? failure)
    {
        failure = null;
        if (command.AuditFileDescriptor is { } auditDescriptor)
        {
            if (policy is null)
            {
                failure = CreatePolicyFailure("an inherited audit descriptor requires an inherited policy");
                return null;
            }

            try
            {
                return PolicyAudit.FromInheritedDescriptor(auditDescriptor, policy);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or ObjectDisposedException)
            {
                failure = CreatePolicyFailure($"cannot use the inherited audit descriptor {auditDescriptor}: {exception.Message}");
                return null;
            }
        }

        if (policy?.AuditPath is not { } auditPath)
        {
            return null;
        }

        if (!PolicyAudit.TryOpen(auditPath, policy, out var audit, out var reason))
        {
            failure = CreatePolicyFailure(reason);
            return null;
        }

        return audit;
    }

    private static Diagnostic CreatePolicyFailure(string reason) =>
        Diagnostics.Create(ErrorCodes.Runtime0023, null, default, ("reason", reason));

    private static int ReportPolicyFailure(Diagnostic failure, bool runJson, bool errorsJson, bool brief = false, bool compact = false)
    {
        if (runJson)
        {
            var document = DiagnosticReporter.RenderRunJsonDocument(
                ExitCodes.RuntimeFailure,
                RunTermination.RuntimeError,
                string.Empty,
                string.Empty,
                null,
                [failure],
                []);
            return WriteStandardOutput(document + "\n") ? ExitCodes.RuntimeFailure : FailedOutputExitCode;
        }

        if (errorsJson)
        {
            WriteErrorsJsonLine([failure], [], ExitCodes.RuntimeFailure, compact);
            return ExitCodes.RuntimeFailure;
        }

        return WriteStandardError(RenderDiagnostics([failure], [], brief))
            ? ExitCodes.RuntimeFailure
            : ExitCodes.InternalError;
    }

    private static int ReportLoadErrorJson(Diagnostic error)
    {
        var exitCode = LoadErrorExitCode(error);
        var document = DiagnosticReporter.RenderRunJsonDocument(
            exitCode, RunTermination.StaticError, string.Empty, string.Empty, null, [error], []);
        WriteStandardOutput(document + "\n");
        return exitCode;
    }


    private static int RunExplain(ExplainCommand command)
    {
        var loaded = LoadProgram(command.ScriptPath, standardInput: false);
        if (loaded.Error is not null)
        {
            return command.JsonOut ? WriteExplainJson(command.ScriptPath, [loaded.Error], []) : ReportLoadError(loaded.Error);
        }

        var check = ProgramChecker.Check(loaded.Program!);
        if (!command.JsonOut && (check.Errors.Count > 0 || check.Warnings.Count > 0))
        {
            WriteStandardError(DiagnosticReporter.RenderHuman(check.Errors, check.Warnings));
        }

        if (check.Errors.Count > 0)
        {
            return command.JsonOut ? WriteExplainJson(command.ScriptPath, check.Errors, check.Warnings) : ExitCodes.StaticError;
        }

        if (command.JsonOut)
        {
            var document = ProgramExplainer.ExplainJson(loaded.Program!, check.Warnings);
            return WriteStandardOutput(document + "\n") ? ExitCodes.Success : FailedOutputExitCode;
        }

        var explanation = ProgramExplainer.Explain(loaded.Program!, check.Warnings);
        return WriteTextAndReturn(explanation, ExitCodes.Success);
    }


    private static int ReportExecutionOutcome(
        ExecutionOutcome outcome,
        Diagnostic? flushFailure,
        bool outputBrokenPipe,
        bool errorsJson,
        IReadOnlyList<Diagnostic> warnings,
        bool brief = false,
        bool compact = false)
    {
        var failure = outcome.Failure ?? flushFailure;
        var exitCode = outcome.ExitCode;
        if (outputBrokenPipe && outcome.Failure is null && outcome.ExitCode == ExitCodes.Success)
        {
            exitCode = ExitCodes.BrokenPipe;
        }
        else if (flushFailure is not null && outcome.Failure is null)
        {
            exitCode = ExitCodes.RuntimeFailure;
        }

        if (failure is not null)
        {
            WriteStandardError(outcome.Termination == RunTermination.Signal
                ? DiagnosticReporter.RenderSignalHuman(failure)
                : RenderDiagnostics([failure], [], brief));
        }

        if (errorsJson && (failure is not null || warnings.Count > 0))
        {
            WriteErrorsJsonLine(failure is null ? [] : [failure], warnings, exitCode, compact);
        }

        return exitCode;
    }

    private static (Diagnostic? Failure, bool BrokenPipe) ShutdownAndCaptureFailure(RuntimeContext context)
    {
        try
        {
            context.Shutdown();
            return (null, false);
        }
        catch (BrokenPipeTermination)
        {
            return (null, true);
        }
        catch (RuntimeFailure failure)
        {
            return (Diagnostics.Create(failure.Code, null, default, failure.Arguments), false);
        }
    }


    private static int ReportCommandLineError(Diagnostic diagnostic, IReadOnlyList<string> arguments)
    {
        if (arguments.Count > 0
            && arguments[0] == "explain"
            && arguments.Contains("--json-out", StringComparer.Ordinal))
        {
            var script = arguments.Skip(1).FirstOrDefault(argument => !argument.StartsWith("-", StringComparison.Ordinal)) ?? string.Empty;
            var document = ProgramExplainer.ExplainErrorJson(script, [diagnostic], [], ExitCodes.Usage);
            return WriteStandardOutput(document + "\n") ? ExitCodes.Usage : FailedOutputExitCode;
        }

        if (arguments.Contains("--json-out", StringComparer.Ordinal))
        {
            var document = DiagnosticReporter.RenderRunJsonDocument(
                ExitCodes.Usage, RunTermination.StaticError, string.Empty, string.Empty, null, [diagnostic], []);
            return WriteStandardOutput(document + "\n") ? ExitCodes.Usage : FailedOutputExitCode;
        }

        WriteStandardError(DiagnosticReporter.RenderHuman([diagnostic], []));
        if (arguments.Contains("--errors-json", StringComparer.Ordinal))
        {
            WriteErrorsJsonLine([diagnostic], [], ExitCodes.Usage, arguments.Contains("--compact", StringComparer.Ordinal));
        }

        return ExitCodes.Usage;
    }

    private static int ReportStaticErrors(IReadOnlyList<Diagnostic> errors, IReadOnlyList<Diagnostic> warnings, bool brief = false)
    {
        var text = RenderDiagnostics(errors, warnings, brief);
        return WriteStandardError(text) ? ExitCodes.StaticError : ExitCodes.RuntimeFailure;
    }

    private static string RenderDiagnostics(IReadOnlyList<Diagnostic> errors, IReadOnlyList<Diagnostic> warnings, bool brief) =>
        brief ? DiagnosticReporter.RenderBrief(errors, warnings) : DiagnosticReporter.RenderHuman(errors, warnings);

    private static int InternalError()
    {
        WriteStandardError("internal error: unknown command\n");
        return ExitCodes.InternalError;
    }


    private static void WriteErrorsJsonLine(IReadOnlyList<Diagnostic> errors, IReadOnlyList<Diagnostic> warnings, int exitCode, bool compact = false)
    {
        var document = DiagnosticReporter.RenderErrorsJsonDocument(errors, warnings, denyWarnings: false, compact, exitCode);
        WriteStandardError("\n" + document + "\n");
    }

    internal static bool WriteStandardOutput(string text)
    {
        var channel = FileDescriptorOutputChannel.ForStandardOutput();
        try
        {
            channel.Write(text);
            channel.Flush();
            return true;
        }
        catch (BrokenPipeTermination)
        {
            StandardOutputWasBrokenPipe = true;
            return false;
        }
        catch (Exception exception) when (exception is RuntimeFailure or IOException)
        {
            standardOutputFailureReason ??= exception is RuntimeFailure failure
                ? failure.Arguments.FirstOrDefault(argument => argument.Name == "reason").Value ?? failure.Code
                : exception.Message;
            return false;
        }
    }

    private static bool StandardOutputWasBrokenPipe { get; set; }

    private static string? standardOutputFailureReason;

    internal static int FailedOutputExitCode => StandardOutputWasBrokenPipe ? ExitCodes.BrokenPipe : ExitCodes.RuntimeFailure;

    internal static bool WriteStandardError(string text)
    {
        var channel = FileDescriptorOutputChannel.ForStandardError();
        try
        {
            channel.Write(text);
            channel.Flush();
            return true;
        }
        catch (Exception exception) when (exception is RuntimeFailure or BrokenPipeTermination or IOException)
        {
            return false;
        }
    }
}
