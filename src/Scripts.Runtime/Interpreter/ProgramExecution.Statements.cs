// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Core;

namespace Scripts.Runtime.Interpreter;

internal sealed partial class ProgramExecution
{
    private ExecutionStatus ExecuteStatement(Statement statement, Scope scope)
    {


        var state = State;
        state.CurrentEnvironment = scope.FileEnvironment;
        state.CurrentSpan = statement.Span;
        context.ThrowIfInterrupted();

        try
        {
            switch (statement)
            {
                case ExpressionStatement { Expression: MatchExpression { IsStatement: true } match }:
                    return ExecuteMatchStatement(match, scope);
                case ExpressionStatement expressionStatement:
                    return TryEvaluateStatementValue(expressionStatement.Expression, scope, CopyMode.None, out _)
                        ? ExecutionStatus.Normal
                        : ExecutionStatus.Return;
                case LetStatement letStatement:
                    return ExecuteLet(letStatement, scope);
                case DestructuringLetStatement destructuring:
                    return ExecuteDestructuringLet(destructuring, scope);
                case AssignmentStatement assignment:
                    return ExecuteAssignment(assignment, scope);
                case IfStatement ifStatement:
                    return ExecuteIf(ifStatement, scope);
                case ReturnStatement returnStatement:
                    return ExecuteReturn(returnStatement, scope);
                case ForStatement forStatement:
                    return ExecuteFor(forStatement, scope);
                case WhileStatement whileStatement:
                    return ExecuteWhile(whileStatement, scope);
                case BreakStatement:
                    return ExecutionStatus.Break;
                case ContinueStatement:
                    return ExecutionStatus.Continue;
                case FunctionDeclaration declaration:
                    scope.Declare(declaration.Name, new Binding(new UserFunctionValue(declaration.Name, declaration.Parameters, declaration.Body, scope, declaration), false));
                    return ExecutionStatus.Normal;
                case RecordDeclaration:
                case EnumDeclaration:
                    return ExecutionStatus.Normal;
                case BlockStatement block:
                    return ExecuteBlock(block, scope);
                default:
                    throw InternalError($"unsupported statement {statement.GetType().Name}");
            }
        }
        catch (ControlSignal signal)
        {
            return signal.Status;
        }
    }

    private ExecutionStatus ExecuteStatements(IReadOnlyList<Statement> statements, Scope scope)
    {
        if (statements is List<Statement> list)
        {
            for (var position = 0; position < list.Count; position++)
            {
                var status = ExecuteStatement(list[position], scope);
                if (status != ExecutionStatus.Normal)
                {
                    return status;
                }
            }

            return ExecutionStatus.Normal;
        }

        var count = statements.Count;
        for (var position = 0; position < count; position++)
        {
            var status = ExecuteStatement(statements[position], scope);
            if (status != ExecutionStatus.Normal)
            {
                return status;
            }
        }

        return ExecutionStatus.Normal;
    }

    private static bool BlockIntroducesBinding(BlockStatement block)
    {
        var statements = block.Statements;
        if (statements is List<Statement> list)
        {
            for (var position = 0; position < list.Count; position++)
            {
                if (list[position] is FunctionDeclaration or LetStatement { Name: not "_" } or DestructuringLetStatement)
                {
                    return true;
                }
            }

            return false;
        }

        var count = statements.Count;
        for (var position = 0; position < count; position++)
        {
            if (statements[position] is FunctionDeclaration or LetStatement { Name: not "_" } or DestructuringLetStatement)
            {
                return true;
            }
        }

        return false;
    }

    private ExecutionStatus ExecuteBlock(BlockStatement block, Scope scope) =>
        ExecuteStatements(block.Statements, BlockIntroducesBinding(block) ? new Scope(scope, scope.FileEnvironment) : scope);

    private ExecutionStatus ExecuteDestructuringLet(DestructuringLetStatement statement, Scope scope)
    {
        var value = Evaluate(statement.Initializer, scope);
        if (value is not RecordValue record)
        {
            throw InternalError("destructuring a value that is not a record");
        }

        foreach (var field in statement.Pattern.Fields)
        {
            scope.Declare(field.Name, new Binding(record.Get(field.Name), false));
        }

        return ExecutionStatus.Normal;
    }

    private ExecutionStatus ExecuteLet(LetStatement letStatement, Scope scope)
    {
        var mode = letStatement.Name == "_"
            ? CopyMode.None
            : letStatement.IsMutable ? CopyMode.Owned : CopyMode.ForImmutableBinding;
        if (!TryEvaluateStatementValue(letStatement.Initializer, scope, mode, out var value))
        {
            return ExecutionStatus.Return;
        }

        if (letStatement.Name != "_")
        {
            var binding = new Binding(value, letStatement.IsMutable);
            if (letStatement.Slot >= 0)
            {
                scope.DeclareAt(letStatement.Slot, letStatement.Name, binding);
            }
            else
            {
                scope.Declare(letStatement.Name, binding);
            }
        }

        return ExecutionStatus.Normal;
    }

    private ExecutionStatus ExecuteIf(IfStatement ifStatement, Scope scope)
    {
        var state = State;
        var branches = ifStatement.Branches;
        if (branches is List<IfBranch> list)
        {
            for (var position = 0; position < list.Count; position++)
            {
                var branch = list[position];
                state.CurrentSpan = new Span(branch.Span.Start, branch.Condition.Span.End);
                if (EvaluateCondition(branch.Condition, scope))
                {
                    return ExecuteBlock(branch.Body, scope);
                }
            }
        }
        else
        {
            var count = branches.Count;
            for (var position = 0; position < count; position++)
            {
                var branch = branches[position];
                state.CurrentSpan = new Span(branch.Span.Start, branch.Condition.Span.End);
                if (EvaluateCondition(branch.Condition, scope))
                {
                    return ExecuteBlock(branch.Body, scope);
                }
            }
        }

        return ifStatement.ElseBlock is null ? ExecutionStatus.Normal : ExecuteBlock(ifStatement.ElseBlock, scope);
    }

    private ExecutionStatus ExecuteWhile(WhileStatement whileStatement, Scope scope)
    {
        var state = State;
        var headerSpan = new Span(whileStatement.Span.Start, whileStatement.Condition.Span.End);

        var bodyIntroducesBinding = BlockIntroducesBinding(whileStatement.Body);
        while (true)
        {
            state.CurrentEnvironment = scope.FileEnvironment;
            state.CurrentSpan = headerSpan;
            context.ThrowIfInterrupted();
            if (!EvaluateCondition(whileStatement.Condition, scope))
            {
                return ExecutionStatus.Normal;
            }


            var status = bodyIntroducesBinding
                ? ExecuteStatements(whileStatement.Body.Statements, new Scope(scope, scope.FileEnvironment))
                : ExecuteStatements(whileStatement.Body.Statements, scope);
            if (status == ExecutionStatus.Break)
            {
                return ExecutionStatus.Normal;
            }

            if (status == ExecutionStatus.Return)
            {
                return status;
            }
        }
    }

    private ExecutionStatus ExecuteFor(ForStatement forStatement, Scope scope)
    {
        var state = State;
        state.CurrentSpan = new Span(forStatement.Span.Start, forStatement.Iterable.Span.End);
        var headerSpan = state.CurrentSpan;
        var iterable = Prepare(forStatement.Iterable, Evaluate(forStatement.Iterable, scope), CopyMode.ForImmutableBinding, scope);
        var snapshot = iterable as ListValue ?? throw InternalError("for expects a list");
        var bindsVariable = forStatement.VariableName != "_";



        var bodyIntroducesBinding = BlockIntroducesBinding(forStatement.Body);
        var needsIterationScope = bindsVariable || bodyIntroducesBinding;
        var reuseIterationScope = bindsVariable && !forStatement.NeedsFreshIterationScope;
        Scope? sharedScope = null;
        Binding? sharedBinding = null;
        if (reuseIterationScope && snapshot.Items.Count > 0)
        {
            sharedScope = new Scope(scope, scope.FileEnvironment);
            sharedBinding = new Binding(snapshot.Items[0], false);
            if (forStatement.VariableSlot >= 0)
            {
                sharedScope.DeclareAt(forStatement.VariableSlot, forStatement.VariableName, sharedBinding);
            }
            else
            {
                sharedScope.Declare(forStatement.VariableName, sharedBinding);
            }
        }

        for (var position = 0; position < snapshot.Items.Count; position++)
        {
            state.CurrentEnvironment = scope.FileEnvironment;
            state.CurrentSpan = headerSpan;
            context.ThrowIfInterrupted();
            Scope iterationScope = scope;
            if (needsIterationScope)
            {
                if (reuseIterationScope)
                {
                    sharedBinding!.Value = snapshot.Items[position];
                    iterationScope = sharedScope!;
                }
                else
                {
                    iterationScope = new Scope(scope, scope.FileEnvironment);
                    if (bindsVariable)
                    {
                        var binding = new Binding(snapshot.Items[position], false);
                        if (forStatement.VariableSlot >= 0)
                        {
                            iterationScope.DeclareAt(forStatement.VariableSlot, forStatement.VariableName, binding);
                        }
                        else
                        {
                            iterationScope.Declare(forStatement.VariableName, binding);
                        }
                    }
                }
            }

            var status = ExecuteStatements(forStatement.Body.Statements, iterationScope);
            if (status == ExecutionStatus.Break)
            {
                return ExecutionStatus.Normal;
            }

            if (status == ExecutionStatus.Return)
            {
                return status;
            }
        }

        return ExecutionStatus.Normal;
    }

    private ExecutionStatus ExecuteReturn(ReturnStatement returnStatement, Scope scope)
    {
        var state = State;
        if (returnStatement.Value is null)
        {
            state.ReturnValue = UnitValue.Instance;
            return ExecutionStatus.Return;
        }

        if (!TryEvaluateStatementValue(returnStatement.Value, scope, CopyMode.Owned, out var value))
        {
            return ExecutionStatus.Return;
        }

        state.ReturnValue = value;
        return ExecutionStatus.Return;
    }

    private bool TryEvaluateStatementValue(Expression expression, Scope scope, CopyMode mode, out Value value)
    {
        var state = State;
        if (expression is PropagateExpression propagate && state.CallDepth > 0)
        {
            var operand = Evaluate(propagate.Operand, scope);
            if (operand is OptionValue option)
            {
                if (!option.IsSome)
                {
                    state.ReturnValue = Prepare(propagate.Operand, option, CopyMode.Owned, scope);
                    value = UnitValue.Instance;
                    return false;
                }

                value = Prepare(propagate, option.Payload, mode, scope);
                return true;
            }

            var result = AsResult(operand);
            if (!result.IsOk)
            {
                state.ReturnValue = Prepare(propagate.Operand, result, CopyMode.Owned, scope);
                value = UnitValue.Instance;
                return false;
            }

            value = Prepare(propagate, result.Payload, mode, scope);
            return true;
        }

        value = Prepare(expression, Evaluate(expression, scope), mode, scope);
        return true;
    }

    private bool EvaluateCondition(Expression expression, Scope scope) =>
        Evaluate(expression, scope) is BooleanValue condition
            ? condition.Flag
            : throw InternalError("condition is not a boolean");

    private static ResultValue AsResult(Value value) =>
        value as ResultValue ?? throw InternalError("? applied to a value that is not a result");
}
