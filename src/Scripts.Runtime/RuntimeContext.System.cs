// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.CompilerServices;
using Scripts.Runtime.Output;
using Scripts.Runtime.Platform;
using Scripts.Runtime.Processes;
using Scripts.Runtime.Signals;

namespace Scripts.Runtime;

public sealed partial class RuntimeContext : IDisposable
{
    private static readonly TimeSpan ForcedExitFlushTimeout = TimeSpan.FromMilliseconds(200);

    public RuntimeContext()
        : this(FileDescriptorOutputChannel.ForStandardOutput(), FileDescriptorOutputChannel.ForStandardError(), [])
    {
    }

    public RuntimeContext(
        ITrackedOutputChannel standardOutput,
        ITrackedOutputChannel standardError,
        IReadOnlyList<string> scriptArguments,
        bool capturesChildStreams = false,
        Action<int>? forceExit = null,
        TimeSpan? watchdogDelay = null)
    {
        StandardOutput = standardOutput;
        StandardError = standardError;
        ScriptArguments = scriptArguments;
        CapturesChildStreams = capturesChildStreams;
        Interruption = new InterruptionMonitor(forceExit ?? ForceProcessExit, watchdogDelay ?? InterruptionMonitor.DefaultWatchdogDelay);
        Interruption.Interrupted += OnInterrupted;
        StandardInput = new StandardInputReader(Interruption);
    }

    public ITrackedOutputChannel StandardOutput { get; }

    public ITrackedOutputChannel StandardError { get; }

    public IReadOnlyList<string> ScriptArguments { get; }

    public string ScriptPath { get; internal set; } = string.Empty;

    public bool CapturesChildStreams { get; }

    public InterruptionMonitor Interruption { get; }

    internal StandardInputReader StandardInput { get; set; } = new();

    internal ChildProcessTable ChildProcesses { get; } = new();

    internal SpawnedProcessTable SpawnedProcesses { get; } = new();

    public static RuntimeContext CreateForConsole(IReadOnlyList<string> scriptArguments, bool listenForSignals = true)
    {
        var context = new RuntimeContext(
            FileDescriptorOutputChannel.ForStandardOutput(),
            FileDescriptorOutputChannel.ForStandardError(),
            scriptArguments);
        return context.StartListening(listenForSignals);
    }

    public static RuntimeContext CreateForCapture(IReadOnlyList<string> scriptArguments, out CapturedOutput capturedOutput, bool listenForSignals = true)
    {
        var standardOutput = new MemoryOutputChannel();
        var standardError = new MemoryOutputChannel();
        capturedOutput = new CapturedOutput(standardOutput, standardError);
        var context = new RuntimeContext(standardOutput, standardError, scriptArguments, capturesChildStreams: true);
        return context.StartListening(listenForSignals);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ThrowIfInterrupted() => Interruption.ThrowIfInterrupted();

    public void FlushAll()
    {
        try
        {
            StandardOutput.Flush();
        }
        finally
        {
            StandardError.Flush();
        }
    }

    public void Shutdown()
    {
        ChildProcesses.TerminateAllAndWait();
        FlushAll();
    }

    public void Dispose()
    {
        httpTransport?.Dispose();
        httpTransport = null;
        Interruption.Dispose();
    }

    private RuntimeContext StartListening(bool listenForSignals)
    {
        if (listenForSignals)
        {
            Interruption.ListenForSignals();
        }

        return this;
    }

    private void OnInterrupted() => ChildProcesses.TerminateAllAfterInterruption();

    private void ForceProcessExit(int exitCode)
    {
        StandardOutput.TryFlush(ForcedExitFlushTimeout);
        StandardError.TryFlush(ForcedExitFlushTimeout);
        Environment.Exit(exitCode);
    }
}
