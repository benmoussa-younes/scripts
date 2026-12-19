// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Scripts.Core;

namespace Scripts.Runtime.Interpreter;

internal sealed partial class ProgramExecution
{
    private Value EvaluateCall(CallExpression call, Scope scope) => EvaluateCallCore(call, scope);

    private Value EvaluateCallCore(CallExpression call, Scope scope)
    {
        if (call.Target is { Kind: CallTargetKind.RecordConstructor, Record: { } record })
        {
            return ConstructRecord(record, call.Arguments, scope);
        }

        if (call.Target is { Kind: CallTargetKind.RecordFromJson, Record: { } jsonRecord })
        {
            var text = Evaluate(call.Arguments[0].Expression, scope) as StringValue
                ?? throw InternalError("from_json expects a string");
            return RecordJson.Decode(text.Text, jsonRecord, program);
        }

        switch (call.Callee)
        {
            case IdentifierExpression identifier:
                return CallNamedFunction(call, identifier.Name, scope);
            case MemberAccessExpression member:
                return CallMember(call, member, scope);
            default:
                {
                    var callee = Evaluate(call.Callee, scope) as FunctionValue ?? throw InternalError("call of a value that is not a function");
                    return InvokeUserCall(callee, call.Arguments, scope);
                }
        }
    }

    private Value ConstructRecord(RecordDeclaration record, IReadOnlyList<CallArgument> arguments, Scope scope)
    {
        var names = RecordJson.FieldNamesFor(record);
        var values = new Value[names.Length];
        for (var position = 0; position < arguments.Count; position++)
        {
            var argument = arguments[position];
            var index = argument.Name is null ? position : Array.IndexOf(names, argument.Name);
            if (index < 0 || index >= values.Length)
            {
                throw InternalError($"unknown field {argument.Name} in record {record.Name}");
            }

            values[index] = EvaluateOwned(argument.Expression, scope);
        }

        return RecordValue.CreateUser(record.Name, names, values);
    }

    private Value CallNamedFunction(CallExpression call, string name, Scope scope)
    {


        var isAssert = name == "assert";
        Span savedSpan = default;
        FileEnvironment? savedEnvironment = null;
        if (isAssert)
        {
            savedSpan = currentSpan;
            savedEnvironment = currentEnvironment;
            currentSpan = call.Span;
            currentEnvironment = scope.FileEnvironment;
        }

        if (call.Target is { Kind: CallTargetKind.UserFunction, Declaration: { } declaration } target)
        {
            if (TryGetDirectFunction(target, name, declaration, scope, out var direct))
            {
                return InvokeUserCall(direct, call.Arguments, scope);
            }
        }

        if (TryGetStandardCall(call, out var cached))
        {
            var cachedValue = InvokeStandardCall(cached, null, null, call.Arguments, scope);
            if (isAssert)
            {
                currentSpan = savedSpan;
                currentEnvironment = savedEnvironment;
            }

            return cachedValue;
        }

        var function = FindVisibleFunction(name, scope);
        if (function is not null)
        {
            return InvokeUserCall(function, call.Arguments, scope);
        }

        var entry = StdlibCatalog.FindGlobalFunction(name) ?? throw InternalError($"unknown function {name}");
        var resolved = Remember(call, entry, isMethod: false);
        var value = InvokeStandardCall(resolved, null, null, call.Arguments, scope);
        if (isAssert)
        {
            currentSpan = savedSpan;
            currentEnvironment = savedEnvironment;
        }

        return value;
    }

    private Value CallMember(CallExpression call, MemberAccessExpression member, Scope scope)
    {
        var targetKind = call.Target?.Kind;
        if (targetKind is CallTargetKind.StdlibMethod)
        {
            var receiver = Evaluate(member.Target, scope);
            return CallMethod(call, member.Target, receiver, member.MemberName, call.Arguments, scope);
        }

        if (targetKind is CallTargetKind.StdlibFunction or CallTargetKind.ModuleFunction
            && member.Target is IdentifierExpression qualifier)
        {
            return CallModuleFunction(call, qualifier.Name, member.MemberName, null, null, call.Arguments, scope);
        }

        if (member.Target is IdentifierExpression fallbackQualifier
            && (scope.FileEnvironment.Imports.ContainsKey(fallbackQualifier.Name)
                || StdlibCatalog.IsModuleName(fallbackQualifier.Name)))
        {
            return CallModuleFunction(call, fallbackQualifier.Name, member.MemberName, null, null, call.Arguments, scope);
        }

        var fallbackReceiver = Evaluate(member.Target, scope);
        return CallMethod(call, member.Target, fallbackReceiver, member.MemberName, call.Arguments, scope);
    }

    private Value CallModuleFunction(
        Expression node,
        string moduleName,
        string functionName,
        Expression? leadExpression,
        Value? leadValue,
        IReadOnlyList<CallArgument> arguments,
        Scope scope)
    {
        if (scope.FileEnvironment.Imports.Count > 0 && scope.FileEnvironment.Imports.TryGetValue(moduleName, out var module))
        {
            return module.Functions.TryGetValue(functionName, out var moduleFunction)
                ? InvokeFunction(moduleFunction, EvaluateUserArguments(leadExpression, leadValue, arguments, NamesFor(moduleFunction, arguments), scope))
                : throw InternalError($"unknown module function {moduleName}.{functionName}");
        }


        var lookupName = moduleName;

        if (!TryGetStandardCall(node, out var resolved))
        {
            var entry = StdlibCatalog.FindModuleFunction(lookupName, functionName)
                ?? throw InternalError($"unknown module function {moduleName}.{functionName}");
            resolved = Remember(node, entry, isMethod: false);
        }

        return InvokeStandardCall(resolved, leadExpression, leadValue, arguments, scope);
    }

    private Value CallMethod(
        Expression node,
        Expression receiverExpression,
        Value receiver,
        string methodName,
        IReadOnlyList<CallArgument> arguments,
        Scope scope)
    {
        if (!TryGetStandardCall(node, out var resolved))
        {
            var entry = StdlibCatalog.FindMethod(ReceiverKindOf(receiver), methodName)
                ?? throw InternalError($"unknown method {methodName} on {receiver.GetType().Name}");
            resolved = Remember(node, entry, isMethod: true);
        }

        return CallResolvedMethod(resolved, receiverExpression, receiver, arguments, scope);
    }

    private Value CallResolvedMethod(
        ResolvedStandardCall resolved,
        Expression receiverExpression,
        Value receiver,
        IReadOnlyList<CallArgument> arguments,
        Scope scope)
    {
        if (!resolved.MutatesReceiver && receiver is ListValue or MapValue)
        {
            receiver = SnapshotBeforeLaterEvaluation(receiverExpression, receiver, arguments, scope);
        }

        var count = arguments.Count;
        var values = new Value[count + 1];
        values[0] = receiver;
        if (arguments is List<CallArgument> list)
        {
            if (!HasNamedArguments(list))
            {
                for (var position = 0; position < count; position++)
                {
                    values[1 + position] = EvaluateOwned(list[position].Expression, scope);
                }

                return resolved.Implementation(context, values);
            }

            var names = NamesFor(resolved.Entry, arguments);
            for (var position = 0; position < count; position++)
            {
                var argument = list[position];
                values[1 + TargetIndex(argument, names, position)] = EvaluateOwned(argument.Expression, scope);
            }

            return resolved.Implementation(context, values);
        }

        var fallbackNames = NamesFor(resolved.Entry, arguments);
        for (var position = 0; position < count; position++)
        {
            var argument = arguments[position];
            values[1 + TargetIndex(argument, fallbackNames, position)] = EvaluateOwned(argument.Expression, scope);
        }

        return resolved.Implementation(context, values);
    }

    private FunctionValue? FindVisibleFunction(string name, Scope scope)
    {
        if (scope.Find(name) is { } binding)
        {
            return binding.Value as FunctionValue;
        }

        return scope.FileEnvironment.Functions.TryGetValue(name, out var function) ? function : null;
    }

    private const int StandardCallCacheSize = 128;

    [ThreadStatic]
    private static Expression?[]? standardCallKeys;

    [ThreadStatic]
    private static ResolvedStandardCall?[]? standardCallValues;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryGetStandardCall(Expression node, out ResolvedStandardCall resolved)
    {
        var keys = standardCallKeys;
        if (keys is not null)
        {
            var slot = RuntimeHelpers.GetHashCode(node) & (StandardCallCacheSize - 1);
            if (ReferenceEquals(keys[slot], node))
            {
                resolved = standardCallValues![slot]!;
                return true;
            }
        }

        resolved = null!;
        return false;
    }

    private static void StoreStandardCall(Expression node, ResolvedStandardCall resolved)
    {
        var keys = standardCallKeys;
        if (keys is null)
        {
            keys = new Expression?[StandardCallCacheSize];
            standardCallKeys = keys;
            standardCallValues = new ResolvedStandardCall?[StandardCallCacheSize];
        }

        var slot = RuntimeHelpers.GetHashCode(node) & (StandardCallCacheSize - 1);
        keys[slot] = node;
        standardCallValues![slot] = resolved;
    }

    private ResolvedStandardCall Remember(Expression node, StdlibEntry entry, bool isMethod)
    {
        var resolved = new ResolvedStandardCall(entry, StdlibRegistry.Get(entry.QualifiedName), isMethod);
        StoreStandardCall(node, resolved);
        return resolved;
    }

    private static string ReceiverKindOf(Value receiver) => receiver switch
    {
        StringValue => "string",
        IntegerValue => "integer",
        FloatValue => "float",
        PathValue => "path",
        ListValue => "list",
        MapValue => "map",
        ResultValue => "result",
        OptionValue => "option",
        RecordValue { TypeName: "process_result" } => "process_result",
        RecordValue { TypeName: "pipeline_result" } => "pipeline_result",
        RecordValue { TypeName: "run_request" } => "run_request",
        RecordValue { TypeName: "http_request" } => "http_request",
        JsonValue => "json_value",
        FileLockValue => "file_lock",
        BytesValue => "bytes",
        CliArgumentsValue => "cli_arguments",
        TemporaryDirectoryValue => "temporary_directory",
        _ => throw InternalError($"no methods on {receiver.GetType().Name}"),
    };

    private const int DirectCallCacheSize = 128;

    private bool TryGetDirectFunction(CallTarget target, string name, FunctionDeclaration declaration, Scope scope, [NotNullWhen(true)] out UserFunctionValue? function)
    {
        var state = State;
        var slot = RuntimeHelpers.GetHashCode(target) & (DirectCallCacheSize - 1);
        var keys = state.DirectCallKeys;
        if (keys is not null && ReferenceEquals(keys[slot], target))
        {
            var cached = state.DirectCallValues![slot];
            if (cached is not null
                && ReferenceEquals(cached.Declaration, declaration)
                && ReferenceEquals(cached.ClosureScope.FileEnvironment, scope.FileEnvironment))
            {
                function = cached;
                return true;
            }
        }

        if (!scope.FileEnvironment.Functions.TryGetValue(name, out var found)
            || !ReferenceEquals(found.Declaration, declaration))
        {
            function = null;
            return false;
        }

        if (keys is null)
        {
            keys = new CallTarget?[DirectCallCacheSize];
            state.DirectCallKeys = keys;
            state.DirectCallValues = new UserFunctionValue?[DirectCallCacheSize];
        }

        keys[slot] = target;
        state.DirectCallValues![slot] = found;
        function = found;
        return true;
    }

    private static readonly Value[] NoArguments = [];

    private Value InvokeUserCall(FunctionValue function, IReadOnlyList<CallArgument> arguments, Scope scope)
    {
        if (arguments is List<CallArgument> list)
        {
            if (list.Count == 0)
            {
                return InvokeFunction(function, NoArguments);
            }

            if (list.Count == 1 && list[0].Name is null)
            {
                var only = list[0];
                var value = Prepare(only.Expression, Evaluate(only.Expression, scope), CopyMode.ForImmutableBinding, scope);
                return InvokeFunction(function, value);
            }

            if (list.Count == 2 && list[0].Name is null && list[1].Name is null)
            {
                var first = list[0];
                var firstValue = Prepare(first.Expression, Evaluate(first.Expression, scope), CopyMode.ForImmutableBinding, scope);
                var second = list[1];
                var secondValue = Prepare(second.Expression, Evaluate(second.Expression, scope), CopyMode.ForImmutableBinding, scope);
                return InvokeFunction(function, firstValue, secondValue);
            }
        }

        return InvokeFunction(function, EvaluateUserArguments(null, null, arguments, NamesFor(function, arguments), scope));
    }

    private Value[] EvaluateUserArguments(
        Expression? leadExpression,
        Value? leadValue,
        IReadOnlyList<CallArgument> arguments,
        IReadOnlyList<string> parameterNames,
        Scope scope)
    {
        var offset = leadExpression is null ? 0 : 1;
        var count = arguments.Count;
        var values = new Value[count + offset];
        if (leadExpression is not null)
        {
            values[0] = Prepare(leadExpression, leadValue!, CopyMode.ForImmutableBinding, scope);
        }

        if (arguments is List<CallArgument> list)
        {
            for (var position = 0; position < count; position++)
            {
                var argument = list[position];
                var value = Prepare(argument.Expression, Evaluate(argument.Expression, scope), CopyMode.ForImmutableBinding, scope);
                values[offset + TargetIndex(argument, parameterNames, position)] = value;
            }

            return values;
        }

        for (var position = 0; position < count; position++)
        {
            var argument = arguments[position];
            var value = Prepare(argument.Expression, Evaluate(argument.Expression, scope), CopyMode.ForImmutableBinding, scope);
            values[offset + TargetIndex(argument, parameterNames, position)] = value;
        }

        return values;
    }

    private Value InvokeStandardCall(
        ResolvedStandardCall resolved,
        Expression? leadExpression,
        Value? leadValue,
        IReadOnlyList<CallArgument> arguments,
        Scope scope)
    {
        if (arguments is List<CallArgument> list && !HasNamedArguments(list))
        {
            var offset = leadExpression is null ? 0 : 1;
            var count = arguments.Count;
            var values = new Value[count + offset];
            if (leadExpression is not null)
            {
                values[0] = Prepare(leadExpression, leadValue!, CopyMode.Owned, scope);
            }

            for (var position = 0; position < count; position++)
            {
                values[offset + position] = EvaluateOwned(list[position].Expression, scope);
            }

            return resolved.Implementation(context, values);
        }

        return resolved.Implementation(
            context,
            EvaluateStandardArguments(leadExpression, leadValue, arguments, NamesFor(resolved.Entry, arguments), scope));
    }

    private Value[] EvaluateStandardArguments(
        Expression? leadExpression,
        Value? leadValue,
        IReadOnlyList<CallArgument> arguments,
        IReadOnlyList<string> parameterNames,
        Scope scope)
    {
        var offset = leadExpression is null ? 0 : 1;
        var count = arguments.Count;
        var values = new Value[count + offset];
        if (leadExpression is not null)
        {
            values[0] = Prepare(leadExpression, leadValue!, CopyMode.Owned, scope);
        }

        if (arguments is List<CallArgument> list)
        {
            for (var position = 0; position < count; position++)
            {
                var argument = list[position];
                values[offset + TargetIndex(argument, parameterNames, position)] = EvaluateOwned(argument.Expression, scope);
            }

            return values;
        }

        for (var position = 0; position < count; position++)
        {
            var argument = arguments[position];
            values[offset + TargetIndex(argument, parameterNames, position)] = EvaluateOwned(argument.Expression, scope);
        }

        return values;
    }

    private static IReadOnlyList<CallArgument> Positional(IReadOnlyList<Expression> arguments) =>
        [.. arguments.Select(argument => new CallArgument(argument.Span, argument, null, null))];

    private static IReadOnlyList<string> NamesFor(FunctionValue function, IReadOnlyList<CallArgument> arguments) =>
        HasNamedArguments(arguments)
            ? function switch
            {
                UserFunctionValue user => [.. user.Parameters.Select(parameter => parameter.Name)],
                LambdaValue lambda => [.. lambda.Parameters.Select(parameter => parameter.Name)],
                _ => [],
            }
            : [];

    private static IReadOnlyList<string> NamesFor(StdlibEntry entry, IReadOnlyList<CallArgument> arguments) =>
        HasNamedArguments(arguments) ? [.. entry.Parameters.Select(parameter => parameter.Name)] : [];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HasNamedArguments(IReadOnlyList<CallArgument> arguments)
    {
        if (arguments is List<CallArgument> list)
        {
            for (var position = 0; position < list.Count; position++)
            {
                if (list[position].Name is not null)
                {
                    return true;
                }
            }

            return false;
        }

        var count = arguments.Count;
        for (var position = 0; position < count; position++)
        {
            if (arguments[position].Name is not null)
            {
                return true;
            }
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int TargetIndex(CallArgument argument, IReadOnlyList<string> parameterNames, int position)
    {
        if (argument.Name is null)
        {
            return position;
        }

        for (var index = 0; index < parameterNames.Count; index++)
        {
            if (string.Equals(parameterNames[index], argument.Name, StringComparison.Ordinal))
            {
                return index;
            }
        }

        throw InternalError($"unknown named argument {argument.Name}");
    }

    internal Value InvokeOneFromStandardLibrary(FunctionValue function, Value argument)
    {
        context.ThrowIfInterrupted();
        return InvokeFunction(function, argument.DeepCopy());
    }
    internal Value InvokeOneOwnedFromStandardLibrary(FunctionValue function, Value argument)
    {
        context.ThrowIfInterrupted();
        return InvokeFunction(function, argument);
    }


    internal Value InvokeTwoFromStandardLibrary(FunctionValue function, Value first, Value second)
    {
        context.ThrowIfInterrupted();
        return InvokeFunction(function, first.DeepCopy(), second.DeepCopy());
    }

    private Value InvokeFromStandardLibrary(FunctionValue function, IReadOnlyList<Value> arguments)
    {
        evaluationState ??= new EvaluationState();
        context.ThrowIfInterrupted();



        if (arguments is Value[] array)
        {
            for (var position = 0; position < array.Length; position++)
            {
                array[position] = array[position].DeepCopy();
            }

            return InvokeFunction(function, array);
        }

        var copies = new Value[arguments.Count];
        for (var position = 0; position < copies.Length; position++)
        {
            copies[position] = arguments[position].DeepCopy();
        }

        return InvokeFunction(function, copies);
    }

    private Value InvokeFunction(FunctionValue function, Value[] arguments)
    {


        var state = State;
        if (state.CallDepth >= Limits.MaximumCallDepth)
        {
            throw new RuntimeFailure(ErrorCodes.Runtime0011, ("function", function is UserFunctionValue named ? named.Name : "lambda"));
        }

        var callerEnvironment = state.CurrentEnvironment;
        var callerSpan = state.CurrentSpan;
        state.CallDepth++;
        var result = function switch
        {
            UserFunctionValue user => RunUserFunction(user, arguments),
            LambdaValue lambda => RunLambda(lambda, arguments),
            _ => throw InternalError($"unsupported function value {function.GetType().Name}"),
        };
        state.CallDepth--;
        state.CurrentEnvironment = callerEnvironment;
        state.CurrentSpan = callerSpan;
        return result;
    }

    private Value InvokeFunction(FunctionValue function, Value argument)
    {
        var state = State;
        if (state.CallDepth >= Limits.MaximumCallDepth)
        {
            throw new RuntimeFailure(ErrorCodes.Runtime0011, ("function", function is UserFunctionValue named ? named.Name : "lambda"));
        }

        var callerEnvironment = state.CurrentEnvironment;
        var callerSpan = state.CurrentSpan;
        state.CallDepth++;
        var result = function switch
        {
            UserFunctionValue user => RunUserFunction(user, argument),
            LambdaValue lambda => RunLambda(lambda, argument),
            _ => throw InternalError($"unsupported function value {function.GetType().Name}"),
        };
        state.CallDepth--;
        state.CurrentEnvironment = callerEnvironment;
        state.CurrentSpan = callerSpan;
        return result;
    }

    private Value InvokeFunction(FunctionValue function, Value first, Value second)
    {
        var state = State;
        if (state.CallDepth >= Limits.MaximumCallDepth)
        {
            throw new RuntimeFailure(ErrorCodes.Runtime0011, ("function", function is UserFunctionValue named ? named.Name : "lambda"));
        }

        var callerEnvironment = state.CurrentEnvironment;
        var callerSpan = state.CurrentSpan;
        state.CallDepth++;
        var result = function switch
        {
            UserFunctionValue user => RunUserFunction(user, first, second),
            LambdaValue lambda => RunLambda(lambda, first, second),
            _ => throw InternalError($"unsupported function value {function.GetType().Name}"),
        };
        state.CallDepth--;
        state.CurrentEnvironment = callerEnvironment;
        state.CurrentSpan = callerSpan;
        return result;
    }

    private static CallFrameSlot FrameSlotAtDepth()
    {
        var state = State;
        var depth = state.CallDepth - 1;
        var slots = state.FramePool;
        if (slots is null)
        {
            slots = new CallFrameSlot[16];
            state.FramePool = slots;
        }
        else if (depth >= slots.Length)
        {
            Array.Resize(ref slots, Math.Max(depth + 1, slots.Length * 2));
            state.FramePool = slots;
        }

        return slots[depth] ??= new CallFrameSlot();
    }

    private static Scope AcquireCallScope(Scope closureScope, bool closureFree, out CallFrameSlot? frame)
    {
        if (!closureFree)
        {
            frame = null;
            return new Scope(closureScope, closureScope.FileEnvironment);
        }

        frame = FrameSlotAtDepth();
        var scope = frame.Scope;
        if (scope is null)
        {
            scope = new Scope(closureScope, closureScope.FileEnvironment);
            frame.Scope = scope;
        }
        else
        {
            scope.Reset(closureScope, closureScope.FileEnvironment);
        }

        return scope;
    }

    private static Binding AcquireParameterBinding(CallFrameSlot frame, int position, Value argument)
    {
        Binding binding;
        if (position == 0)
        {
            binding = frame.FirstParameter ??= new Binding(argument, false);
        }
        else if (position == 1)
        {
            binding = frame.SecondParameter ??= new Binding(argument, false);
        }
        else
        {
            var parameters = frame.Parameters;
            if (parameters is null)
            {
                parameters = new Binding[position + 1];
                frame.Parameters = parameters;
            }
            else if (position >= parameters.Length)
            {
                Array.Resize(ref parameters, Math.Max(position + 1, parameters.Length * 2));
                frame.Parameters = parameters;
            }

            binding = parameters[position] ??= new Binding(argument, false);
        }

        binding.Reset(argument, false);
        return binding;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ClearFrameParameter(CallFrameSlot? frame, int position)
    {
        if (frame is null)
        {
            return;
        }

        if (position == 0)
        {
            if (frame.FirstParameter is not null)
            {
                frame.FirstParameter.Value = UnitValue.Instance;
            }
        }
        else if (position == 1)
        {
            if (frame.SecondParameter is not null)
            {
                frame.SecondParameter.Value = UnitValue.Instance;
            }
        }
        else if (frame.Parameters is { } parameters
            && position < parameters.Length
            && parameters[position] is { } binding)
        {
            binding.Value = UnitValue.Instance;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ReleaseUnusedParameters(CallFrameSlot? frame, int usedCount)
    {
        if (frame is null)
        {
            return;
        }

        var previous = frame.ParameterCount;
        if (previous == usedCount)
        {
            return;
        }

        if (previous > usedCount)
        {
            if (usedCount <= 0 && frame.FirstParameter is not null)
            {
                frame.FirstParameter.Value = UnitValue.Instance;
            }

            if (usedCount <= 1
                && previous > 1
                && frame.SecondParameter is not null)
            {
                frame.SecondParameter.Value = UnitValue.Instance;
            }

            if (frame.Parameters is { } parameters)
            {
                var first = Math.Max(2, usedCount);
                var end = Math.Min(previous, parameters.Length);
                for (var position = first; position < end; position++)
                {
                    if (parameters[position] is { } binding)
                    {
                        binding.Value = UnitValue.Instance;
                    }
                }
            }
        }

        frame.ParameterCount = usedCount;
    }

    private Value RunUserFunction(UserFunctionValue function, Value argument)
    {
        if (function.Parameters.Count != 1)
        {
            throw InternalError($"{function.Name} expects {function.Parameters.Count} arguments, got 1");
        }

        var functionScope = AcquireCallScope(function.ClosureScope, function.ClosureFree, out var frame);
        var parameter = function.Parameters[0];
        var binding = frame is null ? new Binding(argument, false) : AcquireParameterBinding(frame, 0, argument);
        ReleaseUnusedParameters(frame, 1);
        if (parameter.Slot >= 0)
        {
            functionScope.DeclareAt(parameter.Slot, parameter.Name, binding);
        }
        else
        {
            functionScope.Declare(parameter.Name, binding);
        }

        try
        {
            return ExecuteStatements(function.Body.Statements, functionScope) == ExecutionStatus.Return
                ? TakeReturnValue()
                : UnitValue.Instance;
        }
        catch (PropagationSignal signal)
        {
            return signal.PropagatedValue;
        }
    }

    private Value RunUserFunction(UserFunctionValue function, Value first, Value second)
    {
        if (function.Parameters.Count != 2)
        {
            throw InternalError($"{function.Name} expects {function.Parameters.Count} arguments, got 2");
        }

        var functionScope = AcquireCallScope(function.ClosureScope, function.ClosureFree, out var frame);
        BindUserParameter(functionScope, frame, 0, function.Parameters[0], first);
        BindUserParameter(functionScope, frame, 1, function.Parameters[1], second);
        ReleaseUnusedParameters(frame, 2);
        try
        {
            return ExecuteStatements(function.Body.Statements, functionScope) == ExecutionStatus.Return
                ? TakeReturnValue()
                : UnitValue.Instance;
        }
        catch (PropagationSignal signal)
        {
            return signal.PropagatedValue;
        }
    }

    private static void BindUserParameter(Scope scope, CallFrameSlot? frame, int position, Parameter parameter, Value argument)
    {
        var binding = frame is null ? new Binding(argument, false) : AcquireParameterBinding(frame, position, argument);
        if (parameter.Slot >= 0)
        {
            scope.DeclareAt(parameter.Slot, parameter.Name, binding);
        }
        else
        {
            scope.Declare(parameter.Name, binding);
        }
    }

    private Value RunLambda(LambdaValue lambda, Value argument)
    {
        if (lambda.Parameters.Count != 1)
        {
            throw InternalError($"lambda expects {lambda.Parameters.Count} arguments, got 1");
        }

        var lambdaScope = AcquireCallScope(lambda.ClosureScope, lambda.ClosureFree, out var frame);
        var parameter = lambda.Parameters[0];
        if (parameter.Name != "_")
        {
            var binding = frame is null ? new Binding(argument, false) : AcquireParameterBinding(frame, 0, argument);
            if (parameter.Slot >= 0)
            {
                lambdaScope.DeclareAt(parameter.Slot, parameter.Name, binding);
            }
            else
            {
                lambdaScope.Declare(parameter.Name, binding);
            }
        }
        else
        {
            ClearFrameParameter(frame, 0);
        }

        ReleaseUnusedParameters(frame, 1);
        return EvaluateOwned(lambda.Body, lambdaScope);
    }

    private Value RunLambda(LambdaValue lambda, Value first, Value second)
    {
        if (lambda.Parameters.Count != 2)
        {
            throw InternalError($"lambda expects {lambda.Parameters.Count} arguments, got 2");
        }

        var lambdaScope = AcquireCallScope(lambda.ClosureScope, lambda.ClosureFree, out var frame);
        BindLambdaParameter(lambdaScope, frame, 0, lambda.Parameters[0], first);
        BindLambdaParameter(lambdaScope, frame, 1, lambda.Parameters[1], second);
        ReleaseUnusedParameters(frame, 2);
        return EvaluateOwned(lambda.Body, lambdaScope);
    }

    private static void BindLambdaParameter(Scope scope, CallFrameSlot? frame, int position, LambdaParameter parameter, Value argument)
    {
        if (parameter.Name == "_")
        {
            ClearFrameParameter(frame, position);
            return;
        }

        var binding = frame is null ? new Binding(argument, false) : AcquireParameterBinding(frame, position, argument);
        if (parameter.Slot >= 0)
        {
            scope.DeclareAt(parameter.Slot, parameter.Name, binding);
        }
        else
        {
            scope.Declare(parameter.Name, binding);
        }
    }

    private Value RunUserFunction(UserFunctionValue function, Value[] arguments)
    {
        if (arguments.Length != function.Parameters.Count)
        {
            throw InternalError($"{function.Name} expects {function.Parameters.Count} arguments, got {arguments.Length}");
        }

        var functionScope = AcquireCallScope(function.ClosureScope, function.ClosureFree, out var frame);
        for (var position = 0; position < arguments.Length; position++)
        {
            var parameter = function.Parameters[position];
            var binding = frame is null ? new Binding(arguments[position], false) : AcquireParameterBinding(frame, position, arguments[position]);
            if (parameter.Slot >= 0)
            {
                functionScope.DeclareAt(parameter.Slot, parameter.Name, binding);
            }
            else
            {
                functionScope.Declare(parameter.Name, binding);
            }
        }

        ReleaseUnusedParameters(frame, arguments.Length);
        try
        {
            return ExecuteStatements(function.Body.Statements, functionScope) == ExecutionStatus.Return
                ? TakeReturnValue()
                : UnitValue.Instance;
        }
        catch (PropagationSignal signal)
        {
            return signal.PropagatedValue;
        }
    }

    private Value RunLambda(LambdaValue lambda, Value[] arguments)
    {
        if (arguments.Length != lambda.Parameters.Count)
        {
            throw InternalError($"lambda expects {lambda.Parameters.Count} arguments, got {arguments.Length}");
        }

        var lambdaScope = AcquireCallScope(lambda.ClosureScope, lambda.ClosureFree, out var frame);
        for (var position = 0; position < arguments.Length; position++)
        {
            var parameter = lambda.Parameters[position];
            if (parameter.Name != "_")
            {
                var binding = frame is null ? new Binding(arguments[position], false) : AcquireParameterBinding(frame, position, arguments[position]);
                if (parameter.Slot >= 0)
                {
                    lambdaScope.DeclareAt(parameter.Slot, parameter.Name, binding);
                }
                else
                {
                    lambdaScope.Declare(parameter.Name, binding);
                }
            }
            else
            {
                ClearFrameParameter(frame, position);
            }
        }

        ReleaseUnusedParameters(frame, arguments.Length);
        return EvaluateOwned(lambda.Body, lambdaScope);
    }
}
