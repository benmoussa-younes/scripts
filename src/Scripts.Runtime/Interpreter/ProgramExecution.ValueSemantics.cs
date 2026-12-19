// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.CompilerServices;
using Scripts.Core;

namespace Scripts.Runtime.Interpreter;

internal sealed partial class ProgramExecution
{
    private Value EvaluateOwned(Expression expression, Scope scope) =>
        Prepare(expression, Evaluate(expression, scope), CopyMode.Owned, scope);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Value Prepare(Expression expression, Value value, CopyMode mode, Scope scope)
    {
        if (mode == CopyMode.None || IsFresh(expression) || !HoldsMutableContainer(value))
        {
            return value;
        }

        if (mode == CopyMode.ForImmutableBinding && RootIsImmutable(expression, scope))
        {
            return value;
        }

        return value.DeepCopy();
    }

    private static Value SnapshotBeforeLaterEvaluation(Expression operand, Value value, Expression laterExpression, Scope scope) =>
        value is ListValue or MapValue && !IsFresh(operand) && MayHaveSideEffects(laterExpression) && !RootIsImmutable(operand, scope)
            ? value.DeepCopy()
            : value;

    private static Value SnapshotBeforeLaterEvaluation(Expression operand, Value value, IReadOnlyList<Expression> laterExpressions, Scope scope)
    {
        if (value is not (ListValue or MapValue) || IsFresh(operand) || RootIsImmutable(operand, scope))
        {
            return value;
        }

        foreach (var laterExpression in laterExpressions)
        {
            if (MayHaveSideEffects(laterExpression))
            {
                return value.DeepCopy();
            }
        }

        return value;
    }

    private static Value SnapshotBeforeLaterEvaluation(Expression operand, Value value, IReadOnlyList<CallArgument> laterArguments, Scope scope)
    {
        if (value is not (ListValue or MapValue) || IsFresh(operand) || RootIsImmutable(operand, scope))
        {
            return value;
        }

        foreach (var laterArgument in laterArguments)
        {
            if (MayHaveSideEffects(laterArgument.Expression))
            {
                return value.DeepCopy();
            }
        }

        return value;
    }

    private static bool HoldsMutableContainer(Value value) => value switch
    {


        StringValue or ListValue or MapValue => true,
        ResultValue result => HoldsMutableContainer(result.Payload),
        OptionValue option => option.IsSome && HoldsMutableContainer(option.Payload),


        RecordValue or EnumValue or BytesValue => true,
        _ => false,
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsFresh(Expression expression) => expression switch
    {
        IdentifierExpression or IndexExpression or MemberAccessExpression => false,
        PropagateExpression propagate => IsFresh(propagate.Operand),
        OrExitExpression orExit => IsFresh(orExit.Operand),
        _ => true,
    };

    private static bool RootIsImmutable(Expression expression, Scope scope) => expression switch
    {
        IdentifierExpression identifier => scope.Find(identifier.Name) is not { IsMutable: true },
        IndexExpression index => RootIsImmutable(index.Target, scope),
        MemberAccessExpression member => (member.Target is IdentifierExpression qualifier && scope.FileEnvironment.Imports.ContainsKey(qualifier.Name))
            || RootIsImmutable(member.Target, scope),
        PropagateExpression propagate => RootIsImmutable(propagate.Operand, scope),
        OrExitExpression orExit => RootIsImmutable(orExit.Operand, scope),
        _ => false,
    };

    internal static bool MayHaveSideEffects(BlockStatement body) => MayHaveSideEffects(body.Statements);

    internal static bool MayHaveSideEffects(IReadOnlyList<Statement> statements)
    {
        for (var position = 0; position < statements.Count; position++)
        {
            if (MayHaveSideEffects(statements[position]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MayHaveSideEffects(Statement statement) => statement switch
    {
        LetStatement declaration => MayHaveSideEffects(declaration.Initializer),
        DestructuringLetStatement declaration => MayHaveSideEffects(declaration.Initializer),
        ReturnStatement returned => returned.Value is not null && MayHaveSideEffects(returned.Value),
        ExpressionStatement expression => MayHaveSideEffects(expression.Expression),
        BlockStatement block => MayHaveSideEffects(block.Statements),
        BreakStatement or ContinueStatement or RecordDeclaration or EnumDeclaration => false,
        _ => true,
    };

    internal static bool MayHaveSideEffects(Expression expression) => expression switch
    {
        IntegerLiteral or FloatLiteral or BooleanLiteral or StringLiteral or IdentifierExpression or LambdaExpression => false,
        BinaryExpression binary => MayHaveSideEffects(binary.Left) || MayHaveSideEffects(binary.Right),
        UnaryExpression unary => MayHaveSideEffects(unary.Operand),
        IndexExpression index => MayHaveSideEffects(index.Target) || MayHaveSideEffects(index.Index),
        MemberAccessExpression member => MayHaveSideEffects(member.Target),
        ListLiteral list => list.Elements.Any(MayHaveSideEffects),
        MapLiteral map => map.Entries.Any(entry => MayHaveSideEffects(entry.Key) || MayHaveSideEffects(entry.Value)),
        InterpolatedString interpolated => PartsMayHaveSideEffects(interpolated.Parts),
        PathLiteral path => PartsMayHaveSideEffects(path.Parts),
        OkExpression okExpression => okExpression.Value is not null && MayHaveSideEffects(okExpression.Value),
        ErrorExpression errorExpression => MayHaveSideEffects(errorExpression.Value),
        ErrorConstructorExpression errorConstructor => MayHaveSideEffects(errorConstructor.Kind)
            || MayHaveSideEffects(errorConstructor.Subject)
            || MayHaveSideEffects(errorConstructor.Message),
        _ => true,
    };

    private static bool PartsMayHaveSideEffects(IReadOnlyList<StringPart> parts) =>
        parts.Any(part => part is InterpolationPart interpolation && MayHaveSideEffects(interpolation.Expression));
}
