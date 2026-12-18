// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Core;

namespace Scripts.Runtime.Interpreter;

internal sealed partial class ProgramExecution
{
    private Value EvaluateMatchExpression(MatchExpression match, Scope scope)
    {
        var scrutinee = Evaluate(match.Scrutinee, scope);
        var arm = SelectArm(match, scrutinee, scope, out var armScope);
        if (arm.BodyBlock is not null)
        {
            return EvaluateValueBlock(arm.BodyBlock.Statements, armScope ?? new Scope(scope, scope.FileEnvironment));
        }

        if (arm.BodyExpression is null)
        {
            throw InternalError("match expression arm without an expression body");
        }

        return EvaluateOwned(arm.BodyExpression, armScope ?? scope);
    }

    /// <summary>Block arm of a `match` expression (L1): the statements run in order and the last line gives the value.</summary>
    private Value EvaluateValueBlock(IReadOnlyList<Statement> statements, Scope blockScope)
    {
        for (var position = 0; position < statements.Count - 1; position++)
        {
            var status = ExecuteStatement(statements[position], blockScope);
            if (status != ExecutionStatus.Normal)
            {
                throw new ControlSignal(status);
            }
        }

        if (statements.Count > 0 && statements[^1] is ExpressionStatement { Expression: not MatchExpression { IsStatement: true } } last)
        {
            State.CurrentSpan = last.Span;
            return EvaluateOwned(last.Expression, blockScope);
        }

        // The checker accepts any other last line only when it diverges (`never`).
        var lastStatus = statements.Count > 0 ? ExecuteStatement(statements[^1], blockScope) : ExecutionStatus.Normal;
        if (lastStatus == ExecutionStatus.Normal)
        {
            throw InternalError("match block arm without a value");
        }

        throw new ControlSignal(lastStatus);
    }

    private ExecutionStatus ExecuteMatchStatement(MatchExpression match, Scope scope)
    {
        currentSpan = new Span(match.Span.Start, match.Scrutinee.Span.End);
        var scrutinee = Evaluate(match.Scrutinee, scope);
        var arm = SelectArm(match, scrutinee, scope, out var armScope);
        if (arm.BodyBlock is not null)
        {
            return ExecuteStatements(arm.BodyBlock.Statements, armScope ?? new Scope(scope, scope.FileEnvironment));
        }

        if (arm.BodyExpression is null)
        {
            throw InternalError("match arm without a body");
        }

        return TryEvaluateStatementValue(arm.BodyExpression, armScope ?? scope, CopyMode.None, out _)
            ? ExecutionStatus.Normal
            : ExecutionStatus.Return;
    }

    /// <summary>First arm whose pattern matches (DESIGN 5.2); the arm scope holds its bindings and is null when it binds nothing.</summary>
    private static MatchArm SelectArm(MatchExpression match, Value scrutinee, Scope scope, out Scope? armScope)
    {
        foreach (var arm in match.Arms)
        {
            armScope = null;
            if (TryMatch(arm.Pattern, scrutinee, scope, ref armScope))
            {
                return arm;
            }
        }

        throw InternalError("no match arm matched the scrutinee");
    }

    private static bool TryMatch(Pattern pattern, Value value, Scope scope, ref Scope? armScope)
    {
        switch (pattern)
        {
            case WildcardPattern:
                return true;
            case BindingPattern binding:
                armScope ??= new Scope(scope, scope.FileEnvironment);
                armScope.Declare(binding.Name, new Binding(value, false));
                return true;
            case LiteralPattern literal:
                return LiteralEquals(literal.Literal, value);
            case AlternativePattern alternatives:
                foreach (var alternative in alternatives.Alternatives)
                {
                    if (TryMatch(alternative, value, scope, ref armScope))
                    {
                        return true;
                    }
                }

                return false;
            case ResultPattern resultPattern:
                return value is ResultValue result
                    && result.IsOk == resultPattern.IsOk
                    && TryMatch(resultPattern.Inner, result.Payload, scope, ref armScope);
            case SomePattern somePattern:
                return value is OptionValue option
                    && option.IsSome
                    && TryMatch(somePattern.Inner, option.Payload, scope, ref armScope);
            case NonePattern:
                return value is OptionValue none && !none.IsSome;
            case EnumPattern enumPattern:
                var enumName = enumPattern.TypeName[(enumPattern.TypeName.LastIndexOf('.') + 1)..];
                return value is EnumValue item
                    && item.TypeName == enumName
                    && item.MemberName == enumPattern.MemberName;
            case RecordPattern recordPattern:
                if (value is not RecordValue record || record.TypeName != recordPattern.TypeName)
                {
                    return false;
                }

                armScope ??= new Scope(scope, scope.FileEnvironment);
                foreach (var field in recordPattern.Fields)
                {
                    armScope.Declare(field.Name, new Binding(record.Get(field.Name), false));
                }

                return true;
            default:
                throw InternalError($"unsupported pattern {pattern.GetType().Name}");
        }
    }

    private static bool LiteralEquals(Expression literal, Value value) => literal switch
    {
        IntegerLiteral integer => value is IntegerValue integerValue && integerValue.Number == integer.Value,
        StringLiteral text => value is StringValue textValue && string.Equals(textValue.Text, text.Value, StringComparison.Ordinal),
        BooleanLiteral boolean => value is BooleanValue booleanValue && booleanValue.Flag == boolean.Value,
        _ => throw InternalError($"unsupported literal pattern {literal.GetType().Name}"),
    };
}
