// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace Scripts.Core;

/// <summary>
/// Conservative closure scan over a block. A closure literal captures its lexical
/// scope by reference, so a loop body that contains one anywhere needs a fresh
/// iteration scope. An unknown node answers true, so a new AST kind can never make
/// the scan under-approximate.
/// </summary>
public static class ClosureAnalysis
{
    public static bool ContainsClosure(BlockStatement body) => ContainsClosure(body.Statements);

    private static bool ContainsClosure(IReadOnlyList<Statement> statements)
    {
        for (var position = 0; position < statements.Count; position++)
        {
            if (ContainsClosure(statements[position]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsClosure(Statement statement) => statement switch
    {
        FunctionDeclaration => true,
        LetStatement declaration => ContainsClosure(declaration.Initializer),
        DestructuringLetStatement declaration => ContainsClosure(declaration.Initializer),
        AssignmentStatement assignment => ContainsClosure(assignment.Indexes) || ContainsClosure(assignment.Value),
        IfStatement branch => ContainsClosure(branch),
        WhileStatement loop => ContainsClosure(loop.Condition) || ContainsClosure(loop.Body),
        ForStatement loop => ContainsClosure(loop.Iterable) || ContainsClosure(loop.Body),
        ReturnStatement returned => returned.Value is not null && ContainsClosure(returned.Value),
        ExpressionStatement expression => ContainsClosure(expression.Expression),
        BlockStatement block => ContainsClosure(block.Statements),
        BreakStatement or ContinueStatement or RecordDeclaration or EnumDeclaration => false,
        _ => true,
    };

    private static bool ContainsClosure(IfStatement statement)
    {
        for (var position = 0; position < statement.Branches.Count; position++)
        {
            var branch = statement.Branches[position];
            if (ContainsClosure(branch.Condition) || ContainsClosure(branch.Body))
            {
                return true;
            }
        }

        return statement.ElseBlock is not null && ContainsClosure(statement.ElseBlock);
    }

    private static bool ContainsClosure(Expression expression) => expression switch
    {
        LambdaExpression => true,
        BlockExpression block => ContainsClosure(block.Body),
        MatchExpression match => ContainsClosure(match),
        CallExpression call => ContainsClosure(call.Callee) || ContainsClosure(call.Arguments),
        BinaryExpression binary => ContainsClosure(binary.Left) || ContainsClosure(binary.Right),
        UnaryExpression unary => ContainsClosure(unary.Operand),
        IndexExpression index => ContainsClosure(index.Target) || ContainsClosure(index.Index),
        MemberAccessExpression member => ContainsClosure(member.Target),
        PropagateExpression propagate => ContainsClosure(propagate.Operand),
        OkExpression ok => ok.Value is not null && ContainsClosure(ok.Value),
        ErrorExpression error => ContainsClosure(error.Value),
        ErrorConstructorExpression error =>
            ContainsClosure(error.Kind) || ContainsClosure(error.Subject) || ContainsClosure(error.Message),
        ListLiteral list => ContainsClosure(list.Elements),
        MapLiteral map => ContainsClosure(map.Entries),
        InterpolatedString text => ContainsClosure(text.Parts),
        PathLiteral path => ContainsClosure(path.Parts),
        IntegerLiteral or FloatLiteral or BooleanLiteral or StringLiteral or IdentifierExpression => false,
        _ => true,
    };

    private static bool ContainsClosure(IReadOnlyList<CallArgument> arguments)
    {
        for (var position = 0; position < arguments.Count; position++)
        {
            if (ContainsClosure(arguments[position].Expression))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsClosure(IReadOnlyList<Expression> expressions)
    {
        for (var position = 0; position < expressions.Count; position++)
        {
            if (ContainsClosure(expressions[position]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsClosure(IReadOnlyList<MapEntry> entries)
    {
        for (var position = 0; position < entries.Count; position++)
        {
            if (ContainsClosure(entries[position].Key) || ContainsClosure(entries[position].Value))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsClosure(IReadOnlyList<StringPart> parts)
    {
        for (var position = 0; position < parts.Count; position++)
        {
            if (parts[position] is InterpolationPart interpolation && ContainsClosure(interpolation.Expression))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsClosure(MatchExpression match)
    {
        if (ContainsClosure(match.Scrutinee))
        {
            return true;
        }

        for (var position = 0; position < match.Arms.Count; position++)
        {
            var arm = match.Arms[position];
            if (arm.BodyExpression is not null && ContainsClosure(arm.BodyExpression))
            {
                return true;
            }

            if (arm.BodyBlock is not null && ContainsClosure(arm.BodyBlock))
            {
                return true;
            }
        }

        return false;
    }
}
