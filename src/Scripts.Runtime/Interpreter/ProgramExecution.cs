// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using Scripts.Core;
using Scripts.Core.Reporting;

namespace Scripts.Runtime.Interpreter;

internal sealed partial class ProgramExecution(
    LoadedProgram program,
    RuntimeContext context)
{
    private readonly Dictionary<LoadedFile, FileEnvironment> environments = [];
    private int deferredDrainRounds;

    [ThreadStatic]
    private static EvaluationState? evaluationState;

    private static EvaluationState State => evaluationState!;

    internal static void ResetEvaluationState() => evaluationState = new EvaluationState();

    private int callDepth
    {
        get => State.CallDepth;
        set => State.CallDepth = value;
    }

    private FileEnvironment? currentEnvironment
    {
        get => State.CurrentEnvironment;
        set => State.CurrentEnvironment = value;
    }

    private Span currentSpan
    {
        get => State.CurrentSpan;
        set => State.CurrentSpan = value;
    }

    private Value returnValue
    {
        get => State.ReturnValue;
        set => State.ReturnValue = value;
    }

    private sealed class EvaluationState
    {
        public int CallDepth;

        public FileEnvironment? CurrentEnvironment;

        public Span CurrentSpan;

        public Value ReturnValue = UnitValue.Instance;

        public CallFrameSlot?[]? FramePool;

        public CallTarget?[]? DirectCallKeys;

        public UserFunctionValue?[]? DirectCallValues;
    }

    private sealed class CallFrameSlot
    {
        public Scope? Scope;

        public Binding? FirstParameter;

        public Binding? SecondParameter;

        public Binding[]? Parameters;

        public int ParameterCount;
    }

    private const int MaximumDeferredDrainRounds = 64;

    public ExecutionOutcome Execute()
    {

        context.ScriptPath = program.Entry.CanonicalPath;
        return RunGuarded(() =>
        {
            evaluationState = new EvaluationState();
            ConstantAnalysis.MarkConstants(program);
            context.FunctionInvoker = InvokeFromStandardLibrary;
            CreateEnvironments();
            EvaluateConstants();
            return ExecuteEntryScript();
        });
    }

    private ExecutionOutcome RunGuarded(Func<Value?> body)
    {
        ExecutionOutcome outcome;
        try
        {
            outcome = new ExecutionOutcome(ExitCodes.Success, RunTermination.Normal, null, body());
        }
        catch (ScriptExit exit)
        {
            outcome = new ExecutionOutcome(exit.ExitCode, RunTermination.ExitScript, null, null);
        }
        catch (RuntimeFailure failure)
        {
            outcome = RuntimeErrorOutcome(failure.Code, failure.Arguments);
        }
        catch (OutOfMemoryException)
        {
            outcome = RuntimeErrorOutcome(ErrorCodes.Runtime0015, []);
        }
        catch (BrokenPipeTermination)
        {
            outcome = new ExecutionOutcome(ExitCodes.BrokenPipe, RunTermination.Signal, null, null);
        }
        catch (InterruptionTermination interruption)
        {
            var diagnostic = CreateDiagnostic(
                ErrorCodes.Runtime0018,
                ("signal", interruption.SignalName),
                ("exit_code", interruption.ExitCode.ToString(CultureInfo.InvariantCulture)));
            outcome = new ExecutionOutcome(interruption.ExitCode, RunTermination.Signal, diagnostic, null);
        }
        catch (Exception exception) when (exception is not InvalidOperationException)
        {
            throw new InvalidOperationException($"Internal interpreter error: {exception.Message}", exception);
        }

        return DrainDeferredActions(outcome);
    }

    private ExecutionOutcome DrainDeferredActions(ExecutionOutcome outcome)
    {
        var actions = context.TakeDeferredActionsInReverseOrder();
        if (actions.Count == 0)
        {
            return outcome;
        }




        context.AllowChildrenForDeferredActions();
        using (context.SuspendingInterruptionForDeferredActions())
        {
            var batch = actions;
            while (batch.Count > 0)
            {
                foreach (var action in batch)
                {
                    RunDeferredAction(action, ref outcome);
                }



                batch = context.TakeDeferredActionsInReverseOrder();
                if (++deferredDrainRounds > MaximumDeferredDrainRounds)
                {
                    break;
                }
            }
        }

        return outcome;
    }

    private void RunDeferredAction(FunctionValue action, ref ExecutionOutcome outcome)
    {
        try
        {

            InvokeFunction(action, []);
        }
        catch (RuntimeFailure failure)
        {
            LogDeferredActionFailure($"{failure.Code} : {Diagnostics.Create(failure.Code, null, default, failure.Arguments).Message}");
            if (outcome is { ExitCode: ExitCodes.Success, Termination: RunTermination.Normal })
            {
                outcome = RuntimeErrorOutcome(failure.Code, failure.Arguments);
            }
        }
        catch (ScriptExit exit)
        {
            LogDeferredActionFailure($"process.exit_with_code({exit.ExitCode}) ignored");
        }
        catch (BrokenPipeTermination)
        {

            context.RecordDeferredBrokenPipe();
        }
        catch (InterruptionTermination interruption)
        {
            LogDeferredActionFailure($"interruption by {interruption.SignalName} ignored");
        }
        catch (OutOfMemoryException)
        {
            LogDeferredActionFailure("out of memory (SCRIPTS-RUNTIME-0015) ignored");
        }
    }

    private void LogDeferredActionFailure(string reason)
    {
        try
        {
            context.StandardError.Flush();
            context.StandardError.Write($"scripts: deferred action: {reason}\n");
        }
        catch (Exception)
        {

        }
    }

    private static InvalidOperationException InternalError(string message) => new($"Internal interpreter error: {message}");

    private ExecutionOutcome RuntimeErrorOutcome(string code, (string Name, string Value)[] placeholders) =>
        new(ExitCodes.RuntimeFailure, RunTermination.RuntimeError, CreateDiagnostic(code, placeholders), null);

    private Diagnostic CreateDiagnostic(string code, params (string Name, string Value)[] placeholders) =>
        Diagnostics.Create(code, currentEnvironment?.Source, currentSpan, placeholders);

    private void CreateEnvironments()
    {
        foreach (var file in program.AllFilesInLoadOrder())
        {
            environments[file] = new FileEnvironment(file);
        }

        foreach (var environment in environments.Values)
        {
            foreach (var statement in environment.LoadedFile.Program.Statements)
            {
                if (statement is FunctionDeclaration declaration)
                {
                    environment.Functions[declaration.Name] =
                        new UserFunctionValue(declaration.Name, declaration.Parameters, declaration.Body, environment.ConstantScope, declaration);
                }
            }

            foreach (var (alias, module) in environment.LoadedFile.Imports)
            {
                environment.Imports[alias] = environments[module];
            }
        }
    }

    private void EvaluateConstants()
    {
        foreach (var file in program.AllFilesInLoadOrder())
        {
            var environment = environments[file];
            foreach (var statement in file.Program.Statements)
            {
                if (statement is LetStatement { IsConstant: true } constant)
                {
                    EvaluateConstant(constant, environment);
                }
            }
        }
    }

    private void EvaluateConstant(LetStatement constant, FileEnvironment environment)
    {
        currentEnvironment = environment;
        currentSpan = constant.Span;
        try
        {
            var value = EvaluateOwned(constant.Initializer, environment.ConstantScope);
            environment.ConstantScope.Declare(constant.Name, new Binding(value, false));
        }
        catch (RuntimeFailure failure)
        {
            var cause = Diagnostics.Create(failure.Code, null, default, failure.Arguments).Message;
            throw new RuntimeFailure(ErrorCodes.Runtime0020, ("name", constant.Name), ("cause_message", cause));
        }
    }

    private Value? ExecuteEntryScript()
    {
        var entryEnvironment = environments[program.Entry];
        var scriptScope = new Scope(entryEnvironment.ConstantScope, entryEnvironment);
        foreach (var statement in program.Entry.Program.Statements)
        {
            if (statement is FunctionDeclaration or LetStatement { IsConstant: true })
            {
                continue;
            }

            var status = ExecuteStatement(statement, scriptScope);
            if (status == ExecutionStatus.Return)
            {
                return TakeReturnValue();
            }

            if (status != ExecutionStatus.Normal)
            {
                throw InternalError("break or continue outside a loop");
            }
        }

        return null;
    }

    private Value TakeReturnValue()
    {
        var value = returnValue;
        returnValue = UnitValue.Instance;
        return value;
    }
}
